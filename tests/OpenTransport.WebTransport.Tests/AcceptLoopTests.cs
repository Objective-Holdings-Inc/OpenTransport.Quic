// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Round 2 of the Q2-1 review, finding B2: while the listener is not disposed, whatever one handshake ends with is the outcome of
/// that connection, and the accept loop goes on. The QUIC layer queues the exception of a failed handshake unchanged: a
/// <see cref="SocketException"/> for an unreachable peer, an <see cref="OperationCanceledException"/> when the handshake
/// timeout and the shutdown of the connection race, and so on. The tests make the accept of QUIC connections throw these, one
/// handshake at a time, and then connect a client.
/// </summary>
[NotInParallel]
public sealed class AcceptLoopTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    /// <summary>Makes the first accepts throw what the queue holds, and all the others go to the real accept.</summary>
    private static Func<
        Func<CancellationToken, ValueTask<QuicConnection>>,
        Func<CancellationToken, ValueTask<QuicConnection>>
    > ThrowFirst(ConcurrentQueue<Exception> failures) =>
        real =>
            cancellationToken =>
            {
                if (failures.TryDequeue(out Exception? failure))
                {
                    throw failure;
                }

                return real(cancellationToken);
            };

    private static async Task AssertServedAsync(
        LoopbackWebTransport server,
        CancellationToken cancellationToken
    )
    {
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("SocketException")]
    [Arguments("OperationCanceledException")]
    [Arguments("ObjectDisposedException")]
    [Arguments("InvalidOperationException")]
    [Arguments("IOException")]
    [Arguments("QuicException")]
    public async Task AHandshakeThatEndsWithAnyErrorDoesNotEndTheAcceptLoop(
        string failure,
        CancellationToken cancellationToken
    )
    {
        Exception exception = failure switch
        {
            "SocketException" => new SocketException((int)SocketError.HostUnreachable),
            "OperationCanceledException" => new OperationCanceledException(),
            "ObjectDisposedException" => new ObjectDisposedException("QuicConnection"),
            "InvalidOperationException" => new InvalidOperationException("a handshake"),
            "IOException" => new IOException("a handshake"),
            _ => new QuicException(QuicError.ConnectionAborted, null, "a handshake"),
        };
        ConcurrentQueue<Exception> failures = new([exception]);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            decorateAccept: ThrowFirst(failures)
        );

        await AssertServedAsync(server, cancellationToken);
        await Assert.That(failures).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFloodOfFailedHandshakesDoesNotDelayTheNextGoodClient(
        CancellationToken cancellationToken
    )
    {
        // Round 2 verification, B3: every failed handshake waits in the accept queue of QUIC (512 places) until the loop takes
        // it, so the loop must take them as fast as they come. 300 clients that refuse the certificate fail their handshakes
        // on the server too; a good client after them is served at once (the bound is generous: it was 4 ms for 300 failures and
        // a pause per failure made it 8 s for 100 and a refusal for 300).
        long dropped = 0;
        using MeterListener meters = new();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (
                instrument.Meter.Name == WebTransportDiagnostics.MeterName
                && instrument.Name == WebTransportDiagnostics.DroppedExceptionsName
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<long>(
            (_, measurement, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (
                        tag.Key == "operation"
                        && tag.Value is string name
                        && name.StartsWith("handshake-", StringComparison.Ordinal)
                    )
                    {
                        Interlocked.Add(ref dropped, measurement);
                    }
                }
            }
        );
        meters.Start();

        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        for (int batch = 0; batch < 10; batch++)
        {
            await Task.WhenAll(
                Enumerable
                    .Range(0, 30)
                    .Select(async _ =>
                    {
                        try
                        {
                            await RawHttp3Client.ConnectAsync(
                                server.Listener.LocalEndPoint,
                                new byte[32],
                                cancellationToken
                            );
                        }
                        catch (System.Security.Authentication.AuthenticationException) { }
                    })
            );
        }

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        await AssertServedAsync(server, cancellationToken);

        await Assert.That(watch.Elapsed).IsLessThan(TimeSpan.FromSeconds(2));
        await Assert.That(Interlocked.Read(ref dropped)).IsGreaterThan(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADisposedListenerEndsTheLoopAndAcceptAsyncSaysSo(
        CancellationToken cancellationToken
    )
    {
        LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportListener listener = server.Listener;
        Task<WebTransportSessionRequest> accepting = listener
            .AcceptAsync(cancellationToken)
            .AsTask()
            .Observed();

        await server.DisposeAsync();

        await Assert
            .That(async () => await accepting.WaitAsync(s_refusal, cancellationToken))
            .Throws<ObjectDisposedException>();
    }
}

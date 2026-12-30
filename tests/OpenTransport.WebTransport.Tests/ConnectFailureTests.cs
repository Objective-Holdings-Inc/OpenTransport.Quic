// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Issue #47: a client whose connect fails after the CONNECT stream was opened (the server rejects the session) must dispose
/// that stream. The native handle of a stream holds a reference on the handle of its connection, so a stream nobody disposes
/// keeps both allocated until the finalizer runs, and a client that reconnects against a server that rejects every attempt
/// piles them up. What the test reads is the gauge of streams msquic has allocated in the process (a meter of the QUIC layer), so
/// it needs no access to the stream: the failed connects must leave it where it was. No test in the process may run at the same
/// time (<see cref="NotInParallelAttribute"/>), as the gauge is process-wide.
/// </summary>
[NotInParallel]
public sealed class ConnectFailureTests
{
    private const int TimeoutMs = 120_000;
    private const int Rejections = 20;

    private static readonly TimeSpan s_settled = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARejectedConnectDisposesItsConnectStream(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        using StreamGauge streams = new();
        long before = streams.Read();

        for (int i = 0; i < Rejections; i++)
        {
            Task<WebTransportSession> connecting = WebTransportSession
                .ConnectAsync(
                    server.GetUri("/missing"),
                    server.CreateClientOptions(),
                    cancellationToken
                )
                .AsTask()
                .Observed();
            WebTransportSessionRequest request = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            await request.RejectAsync(404, cancellationToken: cancellationToken);

            WebTransportException? exception = await Assert
                .That(async () => await connecting)
                .Throws<WebTransportException>();
            await Assert.That(exception!.Error).IsEqualTo(WebTransportError.SessionRejected);
        }

        // The streams of the failed connects (the CONNECT stream and the control streams of both ends, which are disposed when
        // their connection ends) and the connections that carried them are given back once msquic has shut them down, not when the
        // garbage collector finalizes them (this test never collects): the gauge is back where it was
        await streams.WaitForAtMostAsync(before, s_settled, cancellationToken);
    }
}

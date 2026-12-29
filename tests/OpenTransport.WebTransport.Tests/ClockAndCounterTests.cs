// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Findings F15 (a best-effort step that fails because the peer is gone is counted, not dropped without a trace) and F16 (the
/// validity of a pinned certificate is read from the TimeProvider of the options, not from the system clock).
/// </summary>
[NotInParallel]
public sealed class ClockAndCounterTests
{
    private const int TimeoutMs = 120_000;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APinnedCertificateIsValidAtTheTimeOfTheClockOfTheOptions(
        CancellationToken cancellationToken
    )
    {
        // The certificate is valid from an hour ago to a day from now: the clock of the options says 2030
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions options = server.CreateClientOptions();
        options.TimeProvider = new ManualTimeProvider();

        // A server that answers the first request: a client that did not refuse the certificate would be connected at once
        Task answering = Task.Run(
                async () =>
                {
                    WebTransportSessionRequest request = await server.Listener.AcceptAsync(
                        cancellationToken
                    );
                    await using WebTransportSession accepted = await request.AcceptAsync(
                        cancellationToken: cancellationToken
                    );
                    await accepted.Closed;
                },
                cancellationToken
            )
            .Observed();

        WebTransportException? exception = await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    server.GetUri("/"),
                    options,
                    cancellationToken
                )
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
        await Assert.That(answering.IsCompleted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APinnedCertificateThatIsValidAtTheTimeOfTheClockOfTheOptionsIsAccepted(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        WebTransportClientOptions options = server.CreateClientOptions();
        options.TimeProvider = new ManualTimeProvider(DateTimeOffset.UtcNow);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession accepted = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession session = await connecting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        await Assert.That(session.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AChangeToTheOptionsAfterListenAsyncIsIgnored(
        CancellationToken cancellationToken
    )
    {
        // The listener copied the options when it started (finding F17): values that would break it are not read anymore
        WebTransportListenerOptions options = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(options);
        options.ReceivedDatagramQueueCapacity = 0;
        options.ReceivedDatagramQueueMaxBytes = 0;
        options.MaxPendingIncomingStreams = 0;
        options.MaxConnections = 0;

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ABestEffortCloseThatFailsBecauseTheConnectionIsGoneIsCounted(
        CancellationToken cancellationToken
    )
    {
        List<string?> operations = [];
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
            (_, _, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (tag.Key == "operation")
                    {
                        lock (operations)
                        {
                            operations.Add(tag.Value as string);
                        }
                    }
                }
            }
        );
        meters.Start();

        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        await using RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            server.LocalEndPoint,
            server.CertificateThumbprint,
            cancellationToken
        );
        QuicConnection quic = await server.AcceptAsync(cancellationToken);
        Http3Limits limits = Http3Limits.Create(
            TimeProvider.System,
            Http3Limits.DefaultSettingsTimeout,
            Http3Limits.DefaultStreamPrefaceTimeout,
            Http3Limits.DefaultBufferedStreamTimeout,
            Http3Limits.DefaultCapsuleReadTimeout,
            Http3Limits.DefaultNoSessionTimeout,
            100,
            16,
            100,
            Http3Limits.DefaultMaxConnectionMemory,
            WebTransportDraftProfiles.All
        );
        Http3Connection connection = new(quic, limits, onRequest: null);
        await connection.DisposeAsync();

        // The connection is disposed: closing it is a step that cannot succeed, and nobody is wrong for trying
        await connection.CloseAsync(Http3ErrorCode.NoError);

        string?[] counted;
        lock (operations)
        {
            counted = [.. operations];
        }

        await Assert.That(counted).Contains("close-connection");
    }
}

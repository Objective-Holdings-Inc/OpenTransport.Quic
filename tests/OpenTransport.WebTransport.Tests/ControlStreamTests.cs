// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Finding F18: the control stream of this endpoint is opened with the stream credit the peer grants. A peer that grants none
/// must not leave the connection without a reader, and the wait for the credit is bounded.
/// </summary>
[NotInParallel]
public sealed class ControlStreamTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_settings = TimeSpan.FromSeconds(11);
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClientThatGrantsNoUnidirectionalStreamsIsStillServed(
        CancellationToken cancellationToken
    )
    {
        // The server cannot open its control stream, but it reads the streams of the client: the request is processed
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken,
            maxInboundUnidirectionalStreams: 0
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await raw.SendRequestAsync(ListenerHardeningTests.ConnectFields(), cancellationToken);

        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheServerWaitForTheControlStreamCreditIsBounded(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SettingsTimeout = s_settings }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken,
            maxInboundUnidirectionalStreams: 0
        );

        // The listener does not wait for the SETTINGS of the peer to send its own, so two waits of the SETTINGS time are armed:
        // for the SETTINGS of the peer and for the credit of this endpoint. The peer sends its SETTINGS, so one is left.
        await time.WaitForPendingTimersAsync(s_settings, 2, cancellationToken);
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
        time.Advance(s_settings);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.StreamCreationError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APerPeerServerStartsTheCreditWaitWhenTheSettingsOfThePeerArrive(
        CancellationToken cancellationToken
    )
    {
        // A listener with a flow-control line (opt-in) answers the peer, so it waits for the SETTINGS first (one timer is armed);
        // when they arrive the wait for the credit starts (a second timer is created and the first ends)
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                TimeProvider = time,
                SettingsTimeout = s_settings,
                Drafts = [WebTransportDraft.Draft17, WebTransportDraft.Draft02],
            }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken,
            maxInboundUnidirectionalStreams: 0
        );

        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await time.WaitForTimersCreatedAsync(s_settings, 2, cancellationToken);
        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
        time.Advance(s_settings);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.StreamCreationError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientWaitForTheControlStreamCreditIsBounded(
        CancellationToken cancellationToken
    )
    {
        // The pinned certificate is valid for the real time of the day, which the clock of the client options must say
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using RawHttp3Server silent = await RawHttp3Server.StartAsync(
            cancellationToken,
            maxInboundUnidirectionalStreams: 0
        );
        WebTransportClientOptions options = silent.CreateClientOptions();
        options.TimeProvider = time;
        options.SettingsTimeout = s_settings;

        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(silent.GetUri("/"), options, cancellationToken)
            .AsTask();
        await using QuicConnection connection = await silent.AcceptAsync(cancellationToken);
        await time.WaitForPendingTimersAsync(s_settings, 2, cancellationToken);

        // The server sends its SETTINGS and grants the client no stream for its own
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
        time.Advance(s_settings);

        WebTransportException? exception = await Assert
            .That(async () => await connect.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
    }
}

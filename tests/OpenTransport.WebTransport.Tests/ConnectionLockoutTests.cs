// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Round 2 of the Q2-1 review, finding N1: one host must not be able to hold every place of MaxConnections with connections that
/// send their SETTINGS and then only QUIC PINGs (which keep the idle timeout of QUIC from ever running out). A connection that has
/// no session, no request and no WebTransport stream waiting for its session for NoSessionTimeout is closed with H3_NO_ERROR, and
/// MaxConnectionsPerAddress limits what one address may hold.
/// </summary>
[NotInParallel]
public sealed class ConnectionLockoutTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_noSession = TimeSpan.FromSeconds(17);
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConnectionsWithoutASessionAreClosedAndTheirPlacesServeTheNextClient(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                MaxConnections = 3,
                NoSessionTimeout = s_noSession,
                TimeProvider = time,
            }
        );

        // Three connections that send their SETTINGS and then nothing: they hold every place
        List<RawHttp3Client> idle = [];
        List<Task<QuicException>> closes = [];
        try
        {
            for (int i = 0; i < 3; i++)
            {
                RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                    server,
                    cancellationToken
                );
                idle.Add(raw);
                await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
                closes.Add(raw.WaitForCloseAsync(cancellationToken).Observed());
            }

            await time.WaitForPendingTimersAsync(s_noSession, 3, cancellationToken);
            time.Advance(s_noSession);

            foreach (Task<QuicException> close in closes)
            {
                QuicException exception = await close.WaitAsync(s_refusal, cancellationToken);
                await Assert.That(exception.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
            }

            // The fourth client is served
            (WebTransportSession client, WebTransportSession serverSession) = await server
                .ConnectAsync(cancellationToken)
                .WaitAsync(s_refusal, cancellationToken);
            await using WebTransportSession clientScope = client;
            await using WebTransportSession serverScope = serverSession;
            await Assert.That(serverSession.SessionId).IsEqualTo(0);
        }
        finally
        {
            foreach (RawHttp3Client raw in idle)
            {
                await raw.DisposeAsync();
            }
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AConnectionWithASessionIsNotClosedByTheTimeout(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { NoSessionTimeout = s_noSession, TimeProvider = time }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;

        // The session is there: no timer is armed, whatever the time
        await Assert.That(time.PendingTimers(s_noSession)).IsEqualTo(0);
        time.Advance(TimeSpan.FromHours(1));
        await client.DrainAsync(cancellationToken);
        await serverSession.Draining.WaitAsync(s_refusal, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASessionThatEndsLeavesAConnectionThatTheTimeoutCloses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { NoSessionTimeout = s_noSession, TimeProvider = time }
        );
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        Task<QuicException> closed = raw.WaitForCloseAsync(cancellationToken).Observed();
        await Assert.That(request).IsNotNull();

        // The session is there: no timer is armed. When the server ends it the connection has none, and its timer is armed again.
        await Assert.That(time.PendingTimers(s_noSession)).IsEqualTo(0);
        await session.CloseAsync(0, "done", cancellationToken);
        await session.DisposeAsync();
        await time.WaitForPendingTimersAsync(s_noSession, 1, cancellationToken);
        time.Advance(s_noSession);

        QuicException exception = await closed.WaitAsync(s_refusal, cancellationToken);
        await Assert.That(exception.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AConnectionBeyondTheLimitOfOneAddressIsRefusedBeforeItsHandshake(
        CancellationToken cancellationToken
    )
    {
        // The handshakes in progress count with the connections of their address (issue OpenTransport.Quic-archive#3), so the third connection of the
        // address is refused when its ClientHello arrives, whether the first two are still in their handshake or served
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionsPerAddress = 2 }
        );
        List<RawHttp3Client> raws = [];
        try
        {
            List<Task<QuicException>> closes = [];
            for (int i = 0; i < 2; i++)
            {
                RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                    server,
                    cancellationToken
                );
                raws.Add(raw);
                await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
                closes.Add(raw.WaitForCloseAsync(cancellationToken).Observed());
            }

            await Assert
                .That(async () =>
                    await ListenerHardeningTests
                        .ConnectAsync(server, cancellationToken)
                        .WaitAsync(s_refusal, cancellationToken)
                )
                .Throws<System.Security.Authentication.AuthenticationException>();
            await Assert.That(closes.Count(task => task.IsCompleted)).IsEqualTo(0);
        }
        finally
        {
            foreach (RawHttp3Client raw in raws)
            {
                await raw.DisposeAsync();
            }
        }
    }

    [Test]
    public async Task ThePerAddressLimitIsOffByDefault()
    {
        await Assert.That(new WebTransportListenerOptions().MaxConnectionsPerAddress).IsEqualTo(0);
        await Assert
            .That(new WebTransportListenerOptions().NoSessionTimeout)
            .IsEqualTo(TimeSpan.FromSeconds(30));
    }
}

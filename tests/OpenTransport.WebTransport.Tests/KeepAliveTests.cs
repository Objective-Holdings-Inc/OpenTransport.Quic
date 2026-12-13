// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Q2-4: <see cref="WebTransportListenerOptions.KeepAliveInterval"/> and
/// <see cref="WebTransportClientOptions.KeepAliveInterval"/> have the same semantics as
/// <see cref="OpenTransport.Quic.QuicConnectionOptions.KeepAliveInterval"/> and are copied onto the QUIC connection.
/// The default stays <see cref="Timeout.InfiniteTimeSpan"/> (never send); the session layer turns keep-alive on.
/// In-process loopback cannot drop packets without a CONNECTION_CLOSE, so a silent peer (ACKs stop) is not simulated:
/// idle timeout without keep-alive is the control, and an explicit close is still observed with keep-alive on.
/// </summary>
[NotInParallel]
public sealed class KeepAliveTests
{
    private const int TimeoutMs = 120_000;

    // Smallest idle timeout used with a 1 s keep-alive: above the keep-alive interval, still short for a real-time wait.
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan IdleSurviveWait = TimeSpan.FromSeconds(6); // 2 * IdleTimeout
    private static readonly TimeSpan IdleCloseWait = TimeSpan.FromSeconds(12); // 4 * IdleTimeout
    private static readonly TimeSpan PeerCloseWait = TimeSpan.FromSeconds(5);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DefaultKeepAliveIntervalIsInfinite(CancellationToken cancellationToken)
    {
        await Assert
            .That(new WebTransportListenerOptions().KeepAliveInterval)
            .IsEqualTo(Timeout.InfiniteTimeSpan);
        await Assert
            .That(new WebTransportClientOptions().KeepAliveInterval)
            .IsEqualTo(Timeout.InfiniteTimeSpan);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task NegativeKeepAliveIntervalIsRefusedOnTheClient(
        CancellationToken cancellationToken
    )
    {
        WebTransportClientOptions options = new() { KeepAliveInterval = TimeSpan.FromSeconds(-5) };
        options.ServerCertificateHashes.Add(new byte[32]);
        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    new Uri("https://127.0.0.1:1/"),
                    options,
                    cancellationToken
                )
            )
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task NegativeKeepAliveIntervalIsRefusedOnTheListener(
        CancellationToken cancellationToken
    )
    {
        using System.Security.Cryptography.X509Certificates.X509Certificate2 certificate =
            LoopbackCertificate.Create();
        WebTransportListenerOptions options = new()
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
            ServerCertificate = certificate,
            KeepAliveInterval = TimeSpan.FromSeconds(-5),
        };
        await Assert
            .That(async () => await WebTransportListener.ListenAsync(options, cancellationToken))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task IdleSessionSurvivesWhenBothEndsSendKeepAlive(
        CancellationToken cancellationToken
    )
    {
        await AssertIdleSessionSurvivesAsync(
            serverKeepAlive: KeepAliveInterval,
            clientKeepAlive: KeepAliveInterval,
            cancellationToken
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task IdleSessionSurvivesWhenOnlyTheServerSendsKeepAlive(
        CancellationToken cancellationToken
    )
    {
        await AssertIdleSessionSurvivesAsync(
            serverKeepAlive: KeepAliveInterval,
            clientKeepAlive: Timeout.InfiniteTimeSpan,
            cancellationToken
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task IdleSessionSurvivesWhenOnlyTheClientSendsKeepAlive(
        CancellationToken cancellationToken
    )
    {
        await AssertIdleSessionSurvivesAsync(
            serverKeepAlive: Timeout.InfiniteTimeSpan,
            clientKeepAlive: KeepAliveInterval,
            cancellationToken
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task IdleSessionClosesAtIdleTimeoutWhenKeepAliveIsInfinite(
        CancellationToken cancellationToken
    )
    {
        // Control: the same idle timeout without keep-alive must close, so the survive tests would fail without the feature.
        await using LoopbackWebTransport loopback = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { IdleTimeout = IdleTimeout }
        );
        WebTransportClientOptions options = loopback.CreateClientOptions();
        options.IdleTimeout = IdleTimeout;
        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(loopback.GetUri("/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await loopback
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connect.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        long started = Stopwatch.GetTimestamp();
        await Assert
            .That(async () => await client.Closed.WaitAsync(IdleCloseWait, cancellationToken))
            .Throws<WebTransportException>();
        TimeSpan elapsed = Stopwatch.GetElapsedTime(started);
        await Assert.That(elapsed).IsGreaterThanOrEqualTo(IdleTimeout);
        await Assert.That(elapsed).IsLessThan(IdleCloseWait);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ExplicitPeerCloseIsObservedWhileKeepAliveIsEnabled(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport loopback = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                IdleTimeout = IdleTimeout,
                KeepAliveInterval = KeepAliveInterval,
            }
        );
        WebTransportClientOptions options = loopback.CreateClientOptions();
        options.IdleTimeout = IdleTimeout;
        options.KeepAliveInterval = KeepAliveInterval;
        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(loopback.GetUri("/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await loopback
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connect.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        await using WebTransportStream stream = await client.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await stream.WriteAsync("x"u8.ToArray(), cancellationToken);
        await using WebTransportStream serverStream = await server
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await client.CloseAsync(errorCode: 1, reason: "done", cancellationToken);
        WebTransportCloseInfo close = await server.Closed.WaitAsync(
            PeerCloseWait,
            cancellationToken
        );
        await Assert.That(close).IsEqualTo(new WebTransportCloseInfo(1, "done"));
    }

    private static async Task AssertIdleSessionSurvivesAsync(
        TimeSpan serverKeepAlive,
        TimeSpan clientKeepAlive,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport loopback = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                IdleTimeout = IdleTimeout,
                KeepAliveInterval = serverKeepAlive,
            }
        );
        WebTransportClientOptions options = loopback.CreateClientOptions();
        options.IdleTimeout = IdleTimeout;
        options.KeepAliveInterval = clientKeepAlive;
        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(loopback.GetUri("/"), options, cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await loopback
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession server = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connect.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        await Task.Delay(IdleSurviveWait, cancellationToken);
        await Assert.That(client.Closed.IsCompleted).IsFalse();
        await Assert.That(server.Closed.IsCompleted).IsFalse();
        client.SendDatagram("alive"u8);
        ReadOnlyMemory<byte> received = await server
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(Encoding.UTF8.GetString(received.Span)).IsEqualTo("alive");
    }
}

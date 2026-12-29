// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// The deadlines and caps of the hardening package (docs/design/webtransport-lift.md, F10 and F12) are options with
/// validation: a value that cannot work is refused before anything is bound or sent, and an option that was copied when the
/// call started is not read again (F17).
/// </summary>
[NotInParallel]
public sealed class LimitOptionTests
{
    private const int TimeoutMs = 120_000;

    // The length of the window tests: more than the window of the server and the 64 KiB the QUIC layer buffers for its
    // application (ReceiveBuffers.MaxBufferedBytes) hold together, and less than the 1 MiB window of the control
    private const int WindowTestLength = 512 * 1024;

    // How long the stalled stream is watched. The check is one-sided: a load only makes the watch end sooner than the work,
    // and a window that is applied is never failed by a short wait; the control, with a window of 1 MiB, finishes without a
    // read, so a window that is ignored (the default is 64 KiB) fails it
    private static readonly TimeSpan s_watch = TimeSpan.FromMilliseconds(500);

    private static readonly TimeSpan[] s_invalidTimeouts =
    [
        TimeSpan.Zero,
        TimeSpan.FromSeconds(-1),
        System.Threading.Timeout.InfiniteTimeSpan,
        TimeSpan.FromHours(2),
    ];

    // The QUIC receive windows are powers of two (issue OpenTransport.Quic-archive#4)
    private static readonly int[] s_invalidWindows = [0, -1, 3, 100_000];

    private static IEnumerable<(
        string Name,
        Action<WebTransportListenerOptions> Apply
    )> InvalidListenerOptions()
    {
        foreach (TimeSpan timeout in s_invalidTimeouts)
        {
            yield return ($"SettingsTimeout {timeout}", o => o.SettingsTimeout = timeout);
            yield return ($"StreamPrefaceTimeout {timeout}", o => o.StreamPrefaceTimeout = timeout);
            yield return (
                $"BufferedStreamTimeout {timeout}",
                o => o.BufferedStreamTimeout = timeout
            );
            yield return ($"CapsuleReadTimeout {timeout}", o => o.CapsuleReadTimeout = timeout);
            yield return ($"HandshakeTimeout {timeout}", o => o.HandshakeTimeout = timeout);
        }

        foreach (int window in s_invalidWindows)
        {
            yield return (
                $"ConnectionReceiveWindow {window}",
                o => o.ConnectionReceiveWindow = window
            );
            yield return ($"StreamReceiveWindow {window}", o => o.StreamReceiveWindow = window);
        }

        yield return ("MaxConnections 0", o => o.MaxConnections = 0);
        yield return ("MaxHandshakesPerAddress -1", o => o.MaxHandshakesPerAddress = -1);
        yield return ("MaxSessionsPerConnection 0", o => o.MaxSessionsPerConnection = 0);
        yield return (
            "MaxSessionsPerConnection above MaxIncomingStreams",
            o =>
            {
                o.MaxIncomingStreams = 10;
                o.MaxSessionsPerConnection = 11;
            }
        );
        yield return (
            "MaxPendingRequestsPerConnection 0",
            o => o.MaxPendingRequestsPerConnection = 0
        );
        foreach (int window in s_invalidWindows)
        {
            yield return (
                $"ConnectionReceiveWindow {window}",
                o => o.ConnectionReceiveWindow = window
            );
            yield return ($"StreamReceiveWindow {window}", o => o.StreamReceiveWindow = window);
        }

        yield return ("MaxStreamsPerSession 0", o => o.MaxStreamsPerSession = 0);
        yield return (
            "ReceivedDatagramQueueMaxBytes 48 (an entry alone is 49)",
            o => o.ReceivedDatagramQueueMaxBytes = 48
        );
        yield return ("MaxConnectionMemory 1 KiB", o => o.MaxConnectionMemory = 1024);
        yield return ("TimeProvider null", o => o.TimeProvider = null!);
    }

    private static IEnumerable<(
        string Name,
        Action<WebTransportClientOptions> Apply
    )> InvalidClientOptions()
    {
        foreach (TimeSpan timeout in s_invalidTimeouts)
        {
            yield return ($"SettingsTimeout {timeout}", o => o.SettingsTimeout = timeout);
            yield return ($"StreamPrefaceTimeout {timeout}", o => o.StreamPrefaceTimeout = timeout);
            yield return (
                $"BufferedStreamTimeout {timeout}",
                o => o.BufferedStreamTimeout = timeout
            );
            yield return ($"CapsuleReadTimeout {timeout}", o => o.CapsuleReadTimeout = timeout);
        }

        foreach (int window in s_invalidWindows)
        {
            yield return (
                $"ConnectionReceiveWindow {window}",
                o => o.ConnectionReceiveWindow = window
            );
            yield return ($"StreamReceiveWindow {window}", o => o.StreamReceiveWindow = window);
        }

        yield return ("MaxStreamsPerSession 0", o => o.MaxStreamsPerSession = 0);
        yield return (
            "ReceivedDatagramQueueMaxBytes 48 (an entry alone is 49)",
            o => o.ReceivedDatagramQueueMaxBytes = 48
        );
        yield return ("MaxConnectionMemory 1 KiB", o => o.MaxConnectionMemory = 1024);
        yield return ("TimeProvider null", o => o.TimeProvider = null!);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheListenerRefusesALimitThatCannotWork(CancellationToken cancellationToken)
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        foreach (
            (string name, Action<WebTransportListenerOptions> apply) in InvalidListenerOptions()
        )
        {
            WebTransportListenerOptions options = new()
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ServerCertificate = certificate,
            };
            apply(options);

            ArgumentException? exception = await Assert
                .That(async () =>
                    await WebTransportListener.ListenAsync(options, cancellationToken)
                )
                .Throws<ArgumentException>()
                .Because(name);
            await Assert.That(exception).IsNotNull().Because(name);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientRefusesALimitThatCannotWorkBeforeItConnects(
        CancellationToken cancellationToken
    )
    {
        foreach ((string name, Action<WebTransportClientOptions> apply) in InvalidClientOptions())
        {
            WebTransportClientOptions options = new();
            apply(options);

            // Port 1 refuses a connection: only a refused option can throw an ArgumentException here
            ArgumentException? exception = await Assert
                .That(async () =>
                    await WebTransportSession.ConnectAsync(
                        new Uri("https://127.0.0.1:1/"),
                        options,
                        cancellationToken
                    )
                )
                .Throws<ArgumentException>()
                .Because(name);
            await Assert.That(exception).IsNotNull().Because(name);
        }
    }

    [Test]
    public async Task TheDefaultsAreTheDocumentedOnes()
    {
        WebTransportListenerOptions listener = new();
        await Assert.That(listener.SettingsTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.StreamPrefaceTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.BufferedStreamTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.CapsuleReadTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.HandshakeTimeout).IsEqualTo(TimeSpan.FromSeconds(10));
        await Assert.That(listener.ConnectionReceiveWindow).IsEqualTo(16 * 1024 * 1024);
        await Assert.That(listener.StreamReceiveWindow).IsEqualTo(64 * 1024);
        WebTransportClientOptions client = new();
        await Assert.That(client.ConnectionReceiveWindow).IsEqualTo(16 * 1024 * 1024);
        await Assert.That(client.StreamReceiveWindow).IsEqualTo(64 * 1024);
        await Assert.That(listener.MaxConnections).IsEqualTo(256);
        await Assert.That(listener.MaxHandshakesPerAddress).IsEqualTo(16);
        await Assert.That(listener.MaxSessionsPerConnection).IsEqualTo(100);
        await Assert.That(listener.MaxPendingRequestsPerConnection).IsEqualTo(16);
        await Assert.That(listener.MaxStreamsPerSession).IsEqualTo(100);
        await Assert.That(listener.MaxConnectionMemory).IsEqualTo(8 * 1024 * 1024);
        await Assert.That(listener.TimeProvider).IsEqualTo(TimeProvider.System);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheReceiveWindowsAreTheOnesOfTheQuicConnections(
        CancellationToken cancellationToken
    )
    {
        // Issue OpenTransport.Quic-archive#4: the windows QUIC holds for a peer are set from the options, on both ends, for every stream type
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                ConnectionReceiveWindow = 1024 * 1024,
                StreamReceiveWindow = 16 * 1024,
            }
        );
        OpenTransport.Quic.QuicReceiveWindowSizes listener = server
            .Listener
            .ConnectionOptions
            .InitialReceiveWindowSizes;
        await Assert.That(listener.Connection).IsEqualTo(1024 * 1024);
        await Assert.That(listener.LocallyInitiatedBidirectionalStream).IsEqualTo(16 * 1024);
        await Assert.That(listener.RemotelyInitiatedBidirectionalStream).IsEqualTo(16 * 1024);
        await Assert.That(listener.UnidirectionalStream).IsEqualTo(16 * 1024);

        WebTransportClientOptions options = new()
        {
            ConnectionReceiveWindow = 2 * 1024 * 1024,
            StreamReceiveWindow = 32 * 1024,
        };
        OpenTransport.Quic.QuicReceiveWindowSizes client = WebTransportSession
            .CreateQuicOptions("127.0.0.1", 443, options, [], null, TimeProvider.System)
            .InitialReceiveWindowSizes;
        await Assert.That(client.Connection).IsEqualTo(2 * 1024 * 1024);
        await Assert.That(client.LocallyInitiatedBidirectionalStream).IsEqualTo(32 * 1024);
        await Assert.That(client.RemotelyInitiatedBidirectionalStream).IsEqualTo(32 * 1024);
        await Assert.That(client.UnidirectionalStream).IsEqualTo(32 * 1024);

        // A session still works with small windows
        (WebTransportSession clientSession, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientScope = clientSession;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }

    // Issue #21, item 4: the test above reads the options handed to QUIC; these two put a window on the wire. The client writes
    // more than the small window of the server holds, with the end of the stream, while the server reads nothing. The write
    // itself returns when QUIC has buffered the data, so it says nothing about the peer; the writes of the stream are closed
    // when the peer has acknowledged all of it, the end of the stream included, and that needs the data to have been sent,
    // which the window of the peer allows only once its application reads.
    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASmallStreamReceiveWindowHoldsBackAPeerThatWritesMoreThanItHolds(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { StreamReceiveWindow = 16 * 1024 }
        );
        (WebTransportSession clientSession, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientScope = clientSession;
        await using WebTransportSession serverScope = serverSession;
        await using WebTransportStream opened = await clientSession.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await opened.WriteAsync(
            new byte[WindowTestLength],
            completeWrites: true,
            cancellationToken
        );
        await using WebTransportStream accepted = await serverSession.AcceptStreamAsync(
            cancellationToken
        );

        await Assert
            .That(async () => await opened.WritesClosed.WaitAsync(s_watch, cancellationToken))
            .Throws<TimeoutException>();

        // The server reads: the window opens again and the peer has all of it
        await Assert
            .That(await ReadToEndAsync(accepted, cancellationToken))
            .IsEqualTo(WindowTestLength);
        await opened.WritesClosed.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ALargeStreamReceiveWindowLetsAPeerFinishWhileTheServerReadsNothing(
        CancellationToken cancellationToken
    )
    {
        // The control of the test above: the same data fits into a window of 1 MiB, so the writes close with no read
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { StreamReceiveWindow = 1024 * 1024 }
        );
        (WebTransportSession clientSession, WebTransportSession serverSession) =
            await server.ConnectAsync(cancellationToken);
        await using WebTransportSession clientScope = clientSession;
        await using WebTransportSession serverScope = serverSession;
        await using WebTransportStream opened = await clientSession.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await opened.WriteAsync(
            new byte[WindowTestLength],
            completeWrites: true,
            cancellationToken
        );
        await using WebTransportStream accepted = await serverSession.AcceptStreamAsync(
            cancellationToken
        );
        await opened.WritesClosed.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
    }

    private static async Task<int> ReadToEndAsync(
        WebTransportStream stream,
        CancellationToken cancellationToken
    )
    {
        byte[] buffer = new byte[16 * 1024];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
        }

        return total;
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Issue OpenTransport.Quic-archive#3: every QUIC handshake the listener has started holds one of the 512 places of the QUIC accept backlog until it
/// ends, and a peer that sends its ClientHello and then nothing holds its place for the whole handshake timeout: 512 silent
/// handshakes in that time lock every other client out. The listener counts the handshakes in progress per address with the
/// connections it serves (<see cref="WebTransportListenerOptions.MaxConnectionsPerAddress"/>), refuses a connection it would
/// refuse anyway before its handshake goes on (finding N5 of the Q2-1 review), and bounds a handshake by
/// <see cref="WebTransportListenerOptions.HandshakeTimeout"/>. A flood comes from 127.0.0.2 and the good client from
/// 127.0.0.1: two hosts on one machine.
/// </summary>
[NotInParallel]
public sealed class HandshakeAdmissionTests
{
    private const int TimeoutMs = 120_000;
    private const int MoreThanTheBacklog = 600;

    private static readonly IPAddress s_floodAddress = IPAddress.Parse("127.0.0.2");
    private static readonly TimeSpan s_served = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_answered = TimeSpan.FromSeconds(60);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASilentFloodFromOneAddressDoesNotLockOutTheOthers(
        CancellationToken cancellationToken
    )
    {
        // Fails without the fix: the 600 handshakes of the flood all reach the listener, 512 of them hold every place of the
        // backlog, and the good client is not served within 10 s
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionsPerAddress = 4 }
        );
        await using SilentInitialPeer flood = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            s_floodAddress,
            MoreThanTheBacklog,
            cancellationToken
        );
        await flood.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
        await Assert.That(server.Listener.HandshakesInFlight).IsLessThanOrEqualTo(4);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheHandshakeTimeoutEndsASilentHandshakeAndGivesItsPlaceBack(
        CancellationToken cancellationToken
    )
    {
        // The handshake ends with the timeout of 2 s, not the default of 10 s: its failure reaches the accept loop (which counts
        // it) between 1.5 and 8 s after the server answered, and its place is given back
        TimeSpan handshakeTimeout = TimeSpan.FromSeconds(2);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { HandshakeTimeout = handshakeTimeout }
        );
        using FailedHandshakes failed = new();
        await using SilentInitialPeer silent = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            s_floodAddress,
            1,
            cancellationToken
        );
        await silent.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);
        Stopwatch held = Stopwatch.StartNew();

        await failed.WaitForAsync(1, cancellationToken).WaitAsync(s_answered, cancellationToken);
        await Assert.That(held.Elapsed).IsGreaterThan(TimeSpan.FromSeconds(1.5));
        await Assert.That(held.Elapsed).IsLessThan(TimeSpan.FromSeconds(8));
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task HandshakesAreForgottenWhenTheyEnd(CancellationToken cancellationToken)
    {
        // A handshake that succeeds ends when the accept loop takes its connection; one the client refuses ends when the
        // connection is shut down. Neither leaves a count behind.
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionsPerAddress = 1 }
        );
        using FailedHandshakes failed = new();
        await Assert
            .That(async () =>
                await RawHttp3Client.ConnectAsync(
                    server.Listener.LocalEndPoint,
                    new byte[32],
                    cancellationToken
                )
            )
            .Throws<AuthenticationException>();
        await failed.WaitForAsync(1, cancellationToken).WaitAsync(s_served, cancellationToken);
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);

        // The place of the address is free again: one connection is served
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AConnectionBeyondMaxConnectionsIsRefusedBeforeItsHandshake(
        CancellationToken cancellationToken
    )
    {
        // Finding N5: the listener serves one connection; the next handshake is refused when the ClientHello arrives, before
        // the server pays for the TLS handshake (the client sees the TLS alert user_canceled), and the refusal is counted
        long refusals = 0;
        using MeterListener meters = RefusalListener(
            "connections",
            () => Interlocked.Increment(ref refusals)
        );
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnections = 1 }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;

        await Assert
            .That(async () =>
                await ListenerHardeningTests
                    .ConnectAsync(server, cancellationToken)
                    .WaitAsync(s_served, cancellationToken)
            )
            .Throws<AuthenticationException>();
        await Assert.That(Interlocked.Read(ref refusals)).IsEqualTo(1);
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASilentFloodFromOneIPv6HostDoesNotLockOutTheOthers(
        CancellationToken cancellationToken
    )
    {
        // Review of PR OpenTransport.Quic-archive#36, security blocker 1: an IPv6 host counts under its /64. Loopback has one IPv6 address (::1), so the
        // wire test shows the IPv6 path of the count with it; AddressKeyTests covers addresses of one /64
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionsPerAddress = 4 },
            listenAddress: IPAddress.IPv6Any
        );
        await using SilentInitialPeer flood = await SilentInitialPeer.FloodAsync(
            new IPEndPoint(IPAddress.IPv6Loopback, server.Listener.LocalEndPoint.Port),
            IPAddress.IPv6Loopback,
            MoreThanTheBacklog,
            cancellationToken
        );
        await flood.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
        await Assert.That(server.Listener.HandshakesInFlight).IsLessThanOrEqualTo(4);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADisposedListenerGivesBackTheHandshakesItStillCounts(
        CancellationToken cancellationToken
    )
    {
        // Review of PR OpenTransport.Quic-archive#36, N1: a handshake that succeeded waits in the QUIC accept queue until the accept loop takes it. Here
        // the loop never does; when the listener is disposed that place and the process-wide count must be given back.
        long before = ReadHandshakesCounter();
        TaskCompletionSource never = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(decorateAccept: _ =>
            async token =>
            {
                await never.Task.WaitAsync(token);
                throw new InvalidOperationException("The accept is never taken.");
            }
        );
        await using (
            RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                server,
                cancellationToken
            )
        )
        {
            await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(1);
            await Assert.That(ReadHandshakesCounter()).IsEqualTo(before + 1);
            await server.DisposeAsync();
        }

        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);
        await Assert.That(ReadHandshakesCounter()).IsEqualTo(before);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DisposingTheListenerWhileHandshakesFailEnds(
        CancellationToken cancellationToken
    )
    {
        // Review of PR OpenTransport.Quic-archive#36, security blocker 2 (argued, not reproduced): the end of a failed handshake takes the lock of the
        // listener on an msquic thread, so nothing under that lock may close a connection. Clients that refuse the certificate
        // fail their handshakes while the listener is disposed; the dispose must end, and leave nothing counted.
        for (int round = 0; round < 5; round++)
        {
            LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
            List<Task> failing = [];
            for (int i = 0; i < 40; i++)
            {
                failing.Add(
                    Task.Run(
                        async () =>
                        {
                            try
                            {
                                await using RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
                                    server.Listener.LocalEndPoint,
                                    new byte[32],
                                    cancellationToken
                                );
                            }
                            // The three ends of a client in this race: its certificate check refused the server, the
                            // listener stopped during its handshake, or it was gone before (ICMP port unreachable)
                            catch (AuthenticationException) { }
                            catch (QuicException) { }
                            catch (System.Net.Sockets.SocketException) { }
                        },
                        cancellationToken
                    )
                );
            }

            await server.DisposeAsync().AsTask().WaitAsync(s_served, cancellationToken);
            await Task.WhenAll(failing).WaitAsync(s_answered, cancellationToken);
            await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);
        }
    }

    // The value of the process-wide observable counter of handshakes in progress, collected now
    private static long ReadHandshakesCounter()
    {
        long value = 0;
        using MeterListener meters = new();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (
                instrument.Meter.Name == WebTransportDiagnostics.MeterName
                && instrument.Name == WebTransportDiagnostics.HandshakesName
            )
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        meters.SetMeasurementEventCallback<long>((_, measurement, _, _) => value = measurement);
        meters.Start();
        meters.RecordObservableInstruments();
        return value;
    }

    private static MeterListener RefusalListener(string reason, Action onRefusal)
    {
        MeterListener meters = new();
        meters.InstrumentPublished = (instrument, listener) =>
        {
            if (
                instrument.Meter.Name == WebTransportDiagnostics.MeterName
                && instrument.Name == WebTransportDiagnostics.RefusalsName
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
                    if (tag.Key == "reason" && tag.Value is string value && value == reason)
                    {
                        onRefusal();
                    }
                }
            }
        );
        meters.Start();
        return meters;
    }

    // Counts the failed handshakes the accept loop takes (the dropped-exceptions counter, tag handshake-*): when one is counted,
    // the listener has already forgotten that handshake, because the QUIC listener disposes the connection (which cancels the
    // token of the options callback) before it queues the failure
    private sealed class FailedHandshakes : IDisposable
    {
        private readonly MeterListener _meters = new();
        private readonly SemaphoreSlim _counted = new(0);
        private int _count;

        public FailedHandshakes()
        {
            _meters.InstrumentPublished = (instrument, meterListener) =>
            {
                if (
                    instrument.Meter.Name == WebTransportDiagnostics.MeterName
                    && instrument.Name == WebTransportDiagnostics.DroppedExceptionsName
                )
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            };
            _meters.SetMeasurementEventCallback<long>(
                (_, _, tags, _) =>
                {
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (
                            tag.Key == "operation"
                            && tag.Value is string operation
                            && operation.StartsWith("handshake-", StringComparison.Ordinal)
                        )
                        {
                            Interlocked.Increment(ref _count);
                            _counted.Release();
                        }
                    }
                }
            );
            _meters.Start();
        }

        public async Task WaitForAsync(int count, CancellationToken cancellationToken)
        {
            while (Volatile.Read(ref _count) < count)
            {
                await _counted.WaitAsync(cancellationToken);
            }
        }

        public void Dispose()
        {
            _meters.Dispose();
            _counted.Dispose();
        }
    }
}

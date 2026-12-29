// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Net;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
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

    // Refused handshakes give their places back within milliseconds; the old order held them for the seconds msquic needs to
    // close a connection whose peer never answers (about 4 s)
    private static readonly TimeSpan s_settled = TimeSpan.FromSeconds(2);

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(1)]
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
    [SkipUnlessLoopbackAliases(1)]
    public async Task ASustainedFloodFromOneAddressKeepsTheBacklogFree(
        CancellationToken cancellationToken
    )
    {
        // Issue OpenTransport.Quic-archive#1, no option set. One host that echoes the Retry sends 600 handshakes in a row and never
        // answers one. The cap holds 16 of them and refuses the others in the options callback. What this test measures is the
        // places of the QUIC accept backlog that are taken while the flood runs, not the handshakes the listener tracks: a refused
        // connection that is still being closed (a peer that never answers the close keeps it for seconds) must not hold its place,
        // or the host keeps all 512 places with 16 counted. Red when the failed handshake is disposed before its result is queued
        // (the place is given back only when the accept loop reads it): the peak was in the hundreds. The good client connects while
        // the flood is going on, after 100 refusals
        int cap = new WebTransportListenerOptions().MaxHandshakesPerAddress;
        // A handshake timeout longer than the flood: the 16 held handshakes end with the timeout, and the places they free would
        // be taken by later handshakes of the flood instead of refusals (a flood that takes longer than the default of 10 s on a
        // slow host would count fewer refusals than the 584 asserted below)
        using var refusals = new RefusalCount("handshakes-per-address", target: 100);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { HandshakeTimeout = TimeSpan.FromMinutes(10) }
        );
        await using var backlog = new BacklogSampler(server.Listener);
        Task<SilentInitialPeer> flooding = SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            s_floodAddress,
            MoreThanTheBacklog,
            cancellationToken,
            settle: token =>
                FloodMeasurement.WaitForRefusedPlacesGivenBackAsync(
                    server.Listener,
                    s_settled,
                    token
                )
        );

        // A flood that fails (a window whose places were not given back) is reported at once, not as a missing refusal
        await Task.WhenAny(refusals.Reached, flooding).WaitAsync(s_answered, cancellationToken);
        if (flooding.IsFaulted)
        {
            await flooding;
        }

        await refusals.Reached.WaitAsync(s_answered, cancellationToken);
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);

        await using SilentInitialPeer flood = await flooding;
        await flood.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);
        await Assert.That(refusals.Count).IsGreaterThanOrEqualTo(MoreThanTheBacklog - cap);
        // The flood's own handshakes that wait for their first answer are the only other places: at most its window (each window
        // starts when the places of the previous one were given back), and one more for the handshake the options callback is
        // deciding on at that sample
        await Assert.That(backlog.Peak).IsLessThanOrEqualTo(cap + SilentInitialPeer.Window + 1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(1)]
    public async Task MaxHandshakesPerAddressZeroIsNoLimit(CancellationToken cancellationToken)
    {
        // The lever is off at 0: 40 handshakes of one address, more than the default of 16, are all kept, each in a place of
        // the QUIC backlog
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxHandshakesPerAddress = 0 }
        );
        await using SilentInitialPeer flood = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            s_floodAddress,
            40,
            cancellationToken
        );
        await flood.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);

        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(40);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(1)]
    public async Task ACapSizedForAReverseProxyKeepsAllConcurrentHandshakesOfOneAddress(
        CancellationToken cancellationToken
    )
    {
        // Issue #51: behind a reverse proxy every client arrives from the address of the proxy, so the default of 16 refused the
        // 17th concurrent handshake. A cap that the deployment sizes above its concurrent handshakes (64 here) keeps 40 of them
        // from one address and refuses none
        long refusals = 0;
        using MeterListener meters = FloodMeasurement.RefusalListener(
            "handshakes-per-address",
            () => Interlocked.Increment(ref refusals)
        );
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxHandshakesPerAddress = 64 }
        );
        await using SilentInitialPeer proxy = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            s_floodAddress,
            40,
            cancellationToken
        );
        await proxy.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);

        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(40);
        await Assert.That(Interlocked.Read(ref refusals)).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(1)]
    public async Task ACapSizedForAReverseProxyStillBoundsItsAddressAndTheOthersAreServed(
        CancellationToken cancellationToken
    )
    {
        // The proxy setting is a bound, not a switch: a flood of 600 handshakes through the address of the proxy holds the 64 places
        // of the cap, the rest are refused and counted, and a client of another address is served from the places that are left of
        // the 512 of the QUIC accept backlog. A handshake timeout longer than the flood keeps the 64 held handshakes held
        const int cap = 64;
        using var refusals = new RefusalCount("handshakes-per-address", target: 100);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                MaxHandshakesPerAddress = cap,
                HandshakeTimeout = TimeSpan.FromMinutes(10),
            }
        );
        // The flood goes on in windows, as in the sustained flood test: the next window starts when the places of the refused
        // handshakes of the last were given back, so the number of refusals does not depend on the speed of the host
        await using SilentInitialPeer proxy = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            s_floodAddress,
            MoreThanTheBacklog,
            cancellationToken,
            settle: token =>
                FloodMeasurement.WaitForRefusedPlacesGivenBackAsync(
                    server.Listener,
                    s_settled,
                    token
                )
        );
        await proxy.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);
        await refusals.Reached.WaitAsync(s_answered, cancellationToken);

        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(cap);
        await Assert.That(refusals.Count).IsGreaterThanOrEqualTo(MoreThanTheBacklog - cap);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ManyConcurrentClientsOfOneAddressAreServedWhenTheCapIsOff(
        CancellationToken cancellationToken
    )
    {
        // Issue #51 with real sessions: 40 clients of the address of the loopback connect at the same time, more than the 16 handshakes
        // of the default, and are all served when the deployment turned the cap off (MaxConnectionsPerAddress is off by default).
        // The default cannot be pinned the same way: it refuses only when 17 handshakes overlap, which a fast loopback does not
        // guarantee, so the refusal at the default is pinned with silent handshakes (ThirtyTwoHostsAtTheDefaultCap...)
        const int clients = 40;
        long refusals = 0;
        using MeterListener meters = FloodMeasurement.RefusalListener(
            "handshakes-per-address",
            () => Interlocked.Increment(ref refusals)
        );
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxHandshakesPerAddress = 0 }
        );

        Task<(WebTransportSession Client, WebTransportSession Server)>[] connecting = Enumerable
            .Range(0, clients)
            .Select(_ => server.ConnectAsync(cancellationToken))
            .ToArray();
        try
        {
            (WebTransportSession Client, WebTransportSession Server)[] pairs = await Task.WhenAll(
                    connecting
                )
                .WaitAsync(s_answered, cancellationToken);
            await Assert.That(pairs.Length).IsEqualTo(clients);
            await Assert.That(Interlocked.Read(ref refusals)).IsEqualTo(0);
        }
        finally
        {
            // The sessions of every connect that finished are disposed, also when another connect failed or the wait timed out
            foreach (var task in connecting.Where(task => task.IsCompletedSuccessfully))
            {
                (WebTransportSession client, WebTransportSession serverSession) = await task;
                await client.DisposeAsync();
                await serverSession.DisposeAsync();
            }
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(31)]
    public async Task ThirtyOneHostsAtTheDefaultCapDoNotFillTheBacklogAndTheGoodClientIsServed(
        CancellationToken cancellationToken
    )
    {
        // The arithmetic of the backlog behind section 4.4: 512 places, 16 for each host, so 31 hosts hold 496 and leave 16. Each host
        // sends exactly the cap, so this pins the places of the backlog, not the refusals of the cap (the sustained flood test does)
        await using LoopbackWebTransport server = await StartWithLongHandshakeTimeoutAsync();
        await using HostFloods floods = await HostFloods.StartAsync(
            server.Listener.LocalEndPoint,
            hosts: 31,
            cancellationToken
        );

        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(31 * s_defaultCap);
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(32)]
    public async Task ThirtyTwoHostsAtTheDefaultCapHoldAllPlacesAndTheGoodClientIsNotServed(
        CancellationToken cancellationToken
    )
    {
        // What the cap does not bound: 32 hosts that each own their address hold 32 x 16 = 512 places, all of the QUIC accept
        // backlog, and the ClientHello of the good client finds none: the QUIC listener refuses it and its connect fails
        await using LoopbackWebTransport server = await StartWithLongHandshakeTimeoutAsync();
        await using HostFloods floods = await HostFloods.StartAsync(
            server.Listener.LocalEndPoint,
            hosts: 32,
            cancellationToken
        );

        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(32 * s_defaultCap);
        await Assert
            .That(async () =>
                await WebTransportSession
                    .ConnectAsync(
                        server.GetUri("/"),
                        server.CreateClientOptions(),
                        cancellationToken
                    )
                    .AsTask()
                    .WaitAsync(s_served, cancellationToken)
            )
            .Throws<WebTransportException>();
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(32 * s_defaultCap);
    }

    // The default cap, 16, from the options: the tests of the bound read it from there, not from a copy
    private static readonly int s_defaultCap =
        new WebTransportListenerOptions().MaxHandshakesPerAddress;

    // A handshake timeout longer than the floods of 32 hosts need (about 9 s, close to the default of 10 s): no place is given back
    // by the timeout while they are sent
    private static Task<LoopbackWebTransport> StartWithLongHandshakeTimeoutAsync() =>
        LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { HandshakeTimeout = TimeSpan.FromMinutes(10) }
        );

    // One flood for each of several hosts (127.0.0.2, 127.0.0.3, ...), each of exactly the default cap of handshakes, with the
    // ClientHello of one recording. A handshake beyond the cap is refused, and a peer that never answers the close keeps the
    // closing connection in msquic for seconds, so no host sends more than the cap. The hosts start in groups of four, a group
    // after the other: a burst of all of them makes the server drop datagrams and refuse handshakes for other reasons than the cap.
    // The places of a silent handshake are given back by msquic after about 16 to 20 s whatever the handshake timeout, so the
    // floods of all hosts must be in before the first of them ends; that is checked, not assumed
    private sealed class HostFloods : IAsyncDisposable
    {
        private const int Group = 4;
        private static readonly TimeSpan s_sendingBudget = TimeSpan.FromSeconds(12);
        private readonly List<SilentInitialPeer> _floods = [];

        public static async Task<HostFloods> StartAsync(
            IPEndPoint target,
            int hosts,
            CancellationToken cancellationToken
        )
        {
            var floods = new HostFloods();
            try
            {
                IPAddress[] sources = new IPAddress[hosts];
                for (int host = 0; host < hosts; host++)
                {
                    sources[host] = new IPAddress([127, 0, 0, (byte)(2 + host)]);
                }

                var recorded = await SilentInitialPeer.RecordClientHelloAsync(
                    sources[0],
                    cancellationToken
                );
                var sending = Stopwatch.StartNew();
                foreach (IPAddress[] group in sources.Chunk(Group))
                {
                    Task<SilentInitialPeer>[] starting = new Task<SilentInitialPeer>[group.Length];
                    for (int i = 0; i < group.Length; i++)
                    {
                        starting[i] = SilentInitialPeer.FloodAsync(
                            target,
                            group[i],
                            s_defaultCap,
                            cancellationToken,
                            recorded: recorded
                        );
                    }

                    SilentInitialPeer[] started = await Task.WhenAll(starting);
                    floods._floods.AddRange(started);
                    foreach (SilentInitialPeer flood in started)
                    {
                        await flood
                            .WaitAnsweredAsync(cancellationToken)
                            .WaitAsync(s_answered, cancellationToken);
                    }
                }

                if (sending.Elapsed > s_sendingBudget)
                {
                    throw new InvalidOperationException(
                        $"The floods of {hosts} hosts took {sending.Elapsed.TotalSeconds:F1} s: the first handshakes would end before the last host has sent its own."
                    );
                }
            }
            catch
            {
                await floods.DisposeAsync();
                throw;
            }

            return floods;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (SilentInitialPeer flood in _floods)
            {
                await flood.DisposeAsync();
            }
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(1)]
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
        await FloodMeasurement.WaitForNoHandshakesAsync(
            server.Listener,
            s_served,
            cancellationToken
        );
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
        await FloodMeasurement.WaitForNoHandshakesAsync(
            server.Listener,
            s_served,
            cancellationToken
        );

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
        using MeterListener meters = FloodMeasurement.RefusalListener(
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

    // Counts the failed handshakes the accept loop takes (the dropped-exceptions counter, tag handshake-*): when one is counted,
    // the listener has already forgotten that handshake, because the QUIC listener cancels the token of the options callback
    // before it queues the failure of a failed handshake (not when the handshake timeout ended it, or when the shutdown of the
    // connection is already cancelling the token on the msquic thread: the handshake can be counted for a moment longer)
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

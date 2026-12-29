// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;
using OpenTransport.WebTransport.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.AlwaysRetryTests;

/// <summary>
/// With Always Retry at its default (on), the per-address handshake cap (<see cref="WebTransportListenerOptions.MaxHandshakesPerAddress"/>,
/// 16 by default) counts only source addresses that received the Retry packet and echoed its token (docs/design/webtransport-lift.md,
/// section 4.4). With the switch off msquic sends a Retry only after about 33 handshakes, so the cap also counts addresses nobody has
/// validated. The counters and the retry memory limit are of the process, so the tests run one at a time.
/// </summary>
[NotInParallel]
public sealed class RetryAdmissionTests
{
    private const int TimeoutMs = 120_000;
    private const int Flood = 600;

    private static readonly TimeSpan s_served = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_answered = TimeSpan.FromSeconds(60);

    // Refused handshakes give their places back within milliseconds; the old order held them for the seconds msquic needs to
    // close a connection whose peer never answers (about 4 s)
    private static readonly TimeSpan s_settled = TimeSpan.FromSeconds(2);

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APeerThatNeverAnswersTheRetryHoldsNoPlaceOfTheVictimAddress(
        CancellationToken cancellationToken
    )
    {
        // The attack on the cap: a peer sends Initial packets with the source address of a victim, hoping to fill the 16 places of
        // that address so that the victim's own clients are refused. Here the flood comes from the very address of the good client
        // (127.0.0.1), and none of its 600 handshakes echoes the token of the Retry. This is the nearest a lab on one machine
        // comes to a spoofed source (sending one needs a raw socket): a spoofer never receives the Retry at all, and the server
        // sees the same in both cases, a Retry sent to the address and nothing back. With the switch off the first handshakes
        // before msquic starts to send Retry packets are counted against the address, and the good client can be refused
        using var refusals = new RefusalCount("handshakes-per-address", target: 1);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using var backlog = new BacklogSampler(server.Listener);
        await using SilentInitialPeer flood = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            IPAddress.Loopback,
            Flood,
            cancellationToken,
            answerRetry: false
        );
        await flood.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);

        await Assert.That(flood.Retries).IsGreaterThanOrEqualTo(Flood);
        // No handshake was ever counted, none was refused by the cap, and no place of the backlog was taken, at any sample
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(0);
        await Assert.That(refusals.Count).IsEqualTo(0);
        await Assert.That(backlog.Peak).IsEqualTo(0);
        // The good client connects after the flood was measured, so its own handshake is not in the peak
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [SkipUnlessLoopbackAliases(1)]
    public async Task APeerThatOwnsItsAddressAndAnswersTheRetryIsHeldByTheCap(
        CancellationToken cancellationToken
    )
    {
        // What the switch does not stop: a peer that receives the Retry and echoes its token owns its address, and is held like any
        // other, up to the cap: exactly 16 of its 600 handshakes are held, the others are refused and counted, and the places of
        // the backlog taken never go beyond what it holds and its window of handshakes that wait for a first answer. Every one of its
        // handshakes went through a Retry first. A handshake timeout longer than the flood keeps the 16 for the assertion
        int cap = new WebTransportListenerOptions().MaxHandshakesPerAddress;
        using var refusals = new RefusalCount("handshakes-per-address", target: Flood - cap);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { HandshakeTimeout = TimeSpan.FromMinutes(10) }
        );
        await using var backlog = new BacklogSampler(server.Listener);
        await using SilentInitialPeer flood = await SilentInitialPeer.FloodAsync(
            server.Listener.LocalEndPoint,
            IPAddress.Parse("127.0.0.2"),
            Flood,
            cancellationToken,
            settle: token =>
                FloodMeasurement.WaitForRefusedPlacesGivenBackAsync(
                    server.Listener,
                    s_settled,
                    token
                )
        );
        await flood.WaitAnsweredAsync(cancellationToken).WaitAsync(s_answered, cancellationToken);
        await refusals.Reached.WaitAsync(s_answered, cancellationToken);

        await Assert.That(flood.Retries).IsGreaterThanOrEqualTo(Flood);
        await Assert.That(server.Listener.HandshakesInFlight).IsEqualTo(cap);
        await Assert.That(refusals.Count).IsGreaterThanOrEqualTo(Flood - cap);
        // The cap, the flood's window of handshakes that wait for a first answer (each window starts when the places of the
        // previous one were given back), and the one the options callback decides on
        await Assert.That(backlog.Peak).IsLessThanOrEqualTo(cap + SilentInitialPeer.Window + 1);
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(s_served, cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AListenerWithTheCapDoesNotStartWhenAnotherUserSetsTheRetryLimitAgain(
        CancellationToken cancellationToken
    )
    {
        // The cap counts addresses that echoed a token only while msquic answers every connection with a Retry. Another user of
        // the msquic module of the process (a Kestrel HTTP/3 listener on Linux) can write the limit again: the listener reads it
        // back when it starts and refuses to start with the cap, instead of leaving the cap to count addresses nobody validated
        ushort inForce = MsQuicGlobals.RetryMemoryLimit();
        await Assert.That(inForce).IsEqualTo((ushort)0);
        MsQuicGlobals.SetRetryMemoryLimit(1);
        try
        {
            await Assert
                .That(async () => await LoopbackWebTransport.StartAsync())
                .Throws<InvalidOperationException>()
                .WithMessageContaining("Retry", StringComparison.Ordinal);

            // The cap at 0 does not need the Retry, and starts
            await using LoopbackWebTransport withoutCap = await LoopbackWebTransport.StartAsync(
                new WebTransportListenerOptions { MaxHandshakesPerAddress = 0 }
            );
        }
        finally
        {
            MsQuicGlobals.SetRetryMemoryLimit(inForce);
        }

        await using LoopbackWebTransport restored = await LoopbackWebTransport.StartAsync();
    }
}

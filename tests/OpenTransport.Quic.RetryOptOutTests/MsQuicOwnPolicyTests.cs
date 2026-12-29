// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;
using OpenTransport.WebTransport.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.RetryOptOutTests;

/// <summary>
/// With the <c>OpenTransport.Quic.AlwaysRetry</c> switch set to false (in the runtime configuration of this project) the library
/// leaves the retry memory limit of msquic untouched: msquic's own policy stays in force, which sends a Retry packet only while
/// the handshakes in progress hold more memory than that limit, so a lone connection is not sent one
/// (docs/design/webtransport-lift.md, section 4.4). The counters are of the process, so the tests run one at a time.
/// </summary>
[NotInParallel]
public sealed class MsQuicOwnPolicyTests
{
    private const int TimeoutMs = 60_000;

    [Test]
    public async Task TheRetryMemoryLimitIsLeftToMsQuic()
    {
        // The limit msquic starts with is not 0 (0 is what the switch sets): the library did not write it. The number itself is
        // msquic's, and this test does not copy it
        await Assert.That(MsQuicGlobals.RetryMemoryLimit()).IsNotEqualTo((ushort)0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ALoneConnectionIsNotSentARetry(CancellationToken cancellationToken)
    {
        long retriesBefore = MsQuicGlobals.Counter(QUIC_PERFORMANCE_COUNTERS.SEND_STATELESS_RETRY);

        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            datagrams: false,
            cancellationToken: cancellationToken
        );
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using QuicConnection clientConnection = client;
        await using QuicConnection serverConnection = server;

        await Assert
            .That(MsQuicGlobals.Counter(QUIC_PERFORMANCE_COUNTERS.SEND_STATELESS_RETRY))
            .IsEqualTo(retriesBefore);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AListenerWithTheCapDoesNotStartWithoutTheRetry(
        CancellationToken cancellationToken
    )
    {
        // The cap counts only addresses that echoed a Retry token while msquic answers every connection with one. With the switch set
        // to false msquic sends a Retry only under memory pressure, so the cap would count addresses nobody has validated, and a
        // peer that spoofs the address of a victim could get its clients refused: the listener does not start with the cap
        await Assert
            .That(async () => await LoopbackWebTransport.StartAsync())
            .Throws<InvalidOperationException>()
            .WithMessageContaining("AlwaysRetry", StringComparison.Ordinal);

        // Without the cap (the deployments that opt out need that anyway) it starts, and serves a client
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxHandshakesPerAddress = 0 }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server
            .ConnectAsync(cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await using WebTransportSession clientScope = client;
        await using WebTransportSession serverScope = serverSession;
        await Assert.That(serverSession.SessionId).IsEqualTo(0);
    }
}

// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Quic;
using OpenTransport.Quic.Tests;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.AlwaysRetryTests;

/// <summary>
/// With the <c>OpenTransport.Quic.AlwaysRetry</c> switch at its default (on; nothing is set in the runtime configuration of this
/// project), msquic holds the retry memory limit at 0 and answers the first Initial packet of every connection with a Retry packet: the client proves
/// its address with the token and connects one round trip later (docs/design/webtransport-lift.md, section 4.4). The counters are
/// process-wide, so the tests run one at a time.
/// </summary>
[NotInParallel]
public sealed class RetryEveryConnectionTests
{
    private const int TimeoutMs = 60_000;

    [Test]
    public async Task TheRetryMemoryLimitIsZeroByDefault()
    {
        await Assert.That(MsQuicGlobals.RetryMemoryLimit()).IsEqualTo((ushort)0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClientConnectsAndTransfersDataThroughTheRetry(
        CancellationToken cancellationToken
    )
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

        byte[] payload = [1, 2, 3, 4, 5, 6, 7, 8];
        await using QuicStream sending = await clientConnection.OpenOutboundStreamAsync(
            QuicStreamType.Unidirectional,
            cancellationToken
        );
        await sending.WriteAsync(payload, completeWrites: true, cancellationToken);
        await using QuicStream receiving = await serverConnection.AcceptInboundStreamAsync(
            cancellationToken
        );
        byte[] received = new byte[payload.Length];
        await receiving.ReadExactlyAsync(received, cancellationToken);

        await Assert.That(received).IsEquivalentTo(payload);
        // One connection: one Retry packet sent. The counter is of the whole process; the delta is exact because this project has no other
        // connection, and a client that retransmits its first Initial before the Retry arrives (a probe timeout on a stalled host) would make it 2.
        await Assert
            .That(MsQuicGlobals.Counter(QUIC_PERFORMANCE_COUNTERS.SEND_STATELESS_RETRY))
            .IsEqualTo(retriesBefore + 1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ABurstOfClientsAllConnectThroughTheirRetries(
        CancellationToken cancellationToken
    )
    {
        // Each Retry is a stateless operation, which msquic is thought to cap for each binding (about 1000 a second, from its
        // sources; section 4.4 of docs/design/webtransport-lift.md): a burst this size finishes well inside the handshake timeout.
        // The ported test of 1000 clients at once does not, with the default on (the functional test project opts out for that
        // reason; the cause is inferred, not measured: issue OpenTransport.Quic#25)
        const int clients = 250;
        long retriesBefore = MsQuicGlobals.Counter(QUIC_PERFORMANCE_COUNTERS.SEND_STATELESS_RETRY);

        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            datagrams: false,
            cancellationToken: cancellationToken
        );
        var connecting = new Task<(QuicConnection Client, QuicConnection Server)>[clients];
        for (int i = 0; i < clients; i++)
        {
            connecting[i] = loopback.ConnectAsync(cancellationToken);
        }

        var pairs = await Task.WhenAll(connecting);
        foreach ((QuicConnection client, QuicConnection server) in pairs)
        {
            await client.DisposeAsync();
            await server.DisposeAsync();
        }

        await Assert
            .That(MsQuicGlobals.Counter(QUIC_PERFORMANCE_COUNTERS.SEND_STATELESS_RETRY))
            .IsGreaterThanOrEqualTo(retriesBefore + clients);
    }
}

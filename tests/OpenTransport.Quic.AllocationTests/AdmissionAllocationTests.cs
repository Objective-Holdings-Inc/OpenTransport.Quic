// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// Issue #21: with <see cref="WebTransportListenerOptions.MaxConnectionsPerAddress"/> above 0 the listener used to walk every
/// connection it serves on each ClientHello and to build an <see cref="System.Net.IPAddress"/> for each IPv6 one, under its lock, so
/// the cost of a ClientHello grew with the connections of the address. The gate measures what a connect and its close cost, over
/// the whole process, with no connection held and with many held by the same IPv6 address (whose key is allocated), and holds the
/// difference to a limit that the old walk exceeds many times over. The limit is in <see cref="AllocationBudgets"/>.
/// </summary>
[NotInParallel]
[OptimizedLibraries]
public sealed class AdmissionAllocationTests
{
    private const int TimeoutMs = 300_000;

    // The connections of one address held while the probes connect: below MaxConnections (256) with the probe, and below the cap; the
    // headroom of 5 absorbs a probe whose server end the listener has not removed yet
    private const int Held = 250;
    private const int Warmup = 20;
    private const int Probes = 100;

    [Test]
    [LinuxX64Only]
    [Timeout(TimeoutMs)]
    public async Task AClientHelloCostsTheSameWithManyConnectionsOfItsAddress(
        CancellationToken cancellationToken
    )
    {
        await using WebTransportLoopback loopback = await WebTransportLoopback.StartAsync(
            maxConnectionsPerAddress: Held + 5,
            ipv6: true,
            cancellationToken: cancellationToken
        );

        double empty = await ConnectAndCloseAsync(loopback, cancellationToken);

        List<(WebTransportSession Client, WebTransportSession Server)> held = [];
        double full;
        try
        {
            for (int i = 0; i < Held; i++)
            {
                held.Add(await loopback.ConnectAsync(cancellationToken));
            }

            full = await ConnectAndCloseAsync(loopback, cancellationToken);

            // The held connections are all still served (the QUIC idle timeout is 30 s): a slow run in which they dropped out would
            // measure nothing and pass
            await Assert.That(loopback.Listener.ConnectionsServed).IsGreaterThanOrEqualTo(Held);
        }
        finally
        {
            foreach ((WebTransportSession client, WebTransportSession server) in held)
            {
                await client.DisposeAsync();
                await server.DisposeAsync();
            }
        }

        Console.WriteLine(
            $"ALLOCATION connect and close with none held: {empty:0.##} B; with {Held} held: {full:0.##} B"
        );
        await AllocationMeter.CheckAsync(
            $"ClientHello: connect and close with {Held} connections of the address held, minus with none",
            full - empty,
            AllocationBudgets.ClientHelloGrowth
        );
    }

    // Bytes the whole process allocates per connect and close, after a warm-up
    private static async Task<double> ConnectAndCloseAsync(
        WebTransportLoopback loopback,
        CancellationToken cancellationToken
    )
    {
        for (int i = 0; i < Warmup; i++)
        {
            await OneAsync(loopback, cancellationToken);
        }

        long before = AllocationMeter.ProcessBytesNow();
        for (int i = 0; i < Probes; i++)
        {
            await OneAsync(loopback, cancellationToken);
        }

        long after = AllocationMeter.ProcessBytesNow();
        return (after - before) / (double)Probes;
    }

    private static async Task OneAsync(
        WebTransportLoopback loopback,
        CancellationToken cancellationToken
    )
    {
        (WebTransportSession client, WebTransportSession server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await client.DisposeAsync();
        await server.DisposeAsync();
    }
}

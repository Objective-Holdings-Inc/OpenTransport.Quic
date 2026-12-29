// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;

namespace OpenTransport.Benchmarks;

/// <summary>
/// B0, datagrams: <c>System.Net.Quic</c> has none, so the only comparison is with a round trip of the same size on a stream of
/// the same connection.
/// </summary>
[MemoryDiagnoser]
public class QuicDatagramBenchmarks
{
    private OpenTransportQuicHarness _harness = null!;

    [GlobalSetup]
    public async Task SetupAsync() =>
        _harness = await OpenTransportQuicHarness.StartAsync(datagrams: true);

    [GlobalCleanup]
    public async Task CleanupAsync() => await _harness.DisposeAsync();

    /// <summary>One datagram of 1,200 bytes to the peer and the echo of it back.</summary>
    [Benchmark]
    public ValueTask DatagramRoundTrip1200() => _harness.DatagramAsync(Datagrams.Size);

    /// <summary>One round trip of 1,200 bytes on a stream.</summary>
    [Benchmark]
    public ValueTask StreamRoundTrip1200() => _harness.EchoAsync(Datagrams.Size);
}

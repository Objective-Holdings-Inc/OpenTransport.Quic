// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;

namespace OpenTransport.Benchmarks;

/// <summary>The libraries B0 compares.</summary>
public enum QuicLibrary
{
    /// <summary><c>System.Net.Quic</c> of the SDK.</summary>
    SystemNetQuic,

    /// <summary><c>OpenTransport.Quic</c>, the lift of it, with the options of the other row: datagrams are not enabled.</summary>
    OpenTransportQuic,

    /// <summary><c>OpenTransport.Quic</c> with datagram receive enabled on both ends: what the extra feature costs on the same rows.</summary>
    OpenTransportQuicDatagrams,
}

/// <summary>
/// B0, the QUIC layer: this library against <c>System.Net.Quic</c> of the SDK, in one process, on loopback, on the same msquic.
/// Every row exists for both libraries (the parameter), so the same row of the two is the comparison.
/// </summary>
[MemoryDiagnoser]
public class QuicBenchmarks
{
    private IEchoHarness _harness = null!;

    /// <summary>The library under test.</summary>
    [ParamsAllValues]
    public QuicLibrary Library { get; set; }

    [GlobalSetup]
    public async Task SetupAsync() =>
        _harness = Library switch
        {
            QuicLibrary.SystemNetQuic => await SystemNetQuicHarness.StartAsync(),
            QuicLibrary.OpenTransportQuic => await OpenTransportQuicHarness.StartAsync(
                datagrams: false
            ),
            _ => await OpenTransportQuicHarness.StartAsync(datagrams: true),
        };

    [GlobalCleanup]
    public async Task CleanupAsync() => await _harness.DisposeAsync();

    /// <summary>Connect, accept, close both ends.</summary>
    [Benchmark]
    public ValueTask Handshake() => _harness.ConnectAsync();

    /// <summary>One round trip of 1 KiB on one stream.</summary>
    [Benchmark]
    public ValueTask Echo1KiB() => _harness.EchoAsync(1024);

    /// <summary>One round trip of 64 KiB on one stream.</summary>
    [Benchmark]
    public ValueTask Echo64KiB() => _harness.EchoAsync(64 * 1024);

    /// <summary>One round trip of 1 MiB on one stream.</summary>
    [Benchmark]
    public ValueTask Echo1MiB() => _harness.EchoAsync(1024 * 1024);

    /// <summary>One round trip of 1 KiB on each of 100 streams at the same time.</summary>
    [Benchmark]
    public ValueTask Echo1KiBOn100Streams() => _harness.EchoManyAsync(1024);
}

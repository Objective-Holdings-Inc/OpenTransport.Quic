// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;

namespace OpenTransport.Benchmarks;

/// <summary>The layers R1 compares.</summary>
public enum TransportLayer
{
    /// <summary>The streams and datagrams of one QUIC connection of this library.</summary>
    Quic,

    /// <summary>The streams and datagrams of one WebTransport session on this library.</summary>
    WebTransport,
}

/// <summary>
/// R1, the WebTransport layer against the raw QUIC rows it is built on (the same harness and the same stream work): the difference
/// of a row is the cost of the HTTP/3 and WebTransport framing and of the session. The rows of the QUIC layer are those of B0.
/// </summary>
[MemoryDiagnoser]
public class WebTransportBenchmarks
{
    private IEchoHarness _harness = null!;

    /// <summary>The layer under test.</summary>
    [ParamsAllValues]
    public TransportLayer Layer { get; set; }

    [GlobalSetup]
    public async Task SetupAsync() =>
        _harness =
            Layer == TransportLayer.Quic
                ? await OpenTransportQuicHarness.StartAsync(datagrams: true)
                : await WebTransportHarness.StartAsync();

    [GlobalCleanup]
    public async Task CleanupAsync() => await _harness.DisposeAsync();

    /// <summary>
    /// A new connection, accepted and closed. For the WebTransport layer this includes the HTTP/3 SETTINGS exchange and the CONNECT
    /// request of the session: the client of this layer always opens a new connection, so a session on a warm connection cannot be measured.
    /// </summary>
    [Benchmark]
    public ValueTask ColdConnect() => _harness.ConnectAsync();

    /// <summary>One round trip of 1 KiB on one stream.</summary>
    [Benchmark]
    public ValueTask Echo1KiB() => _harness.EchoAsync(1024);

    /// <summary>One round trip of 64 KiB on one stream.</summary>
    [Benchmark]
    public ValueTask Echo64KiB() => _harness.EchoAsync(64 * 1024);

    /// <summary>One round trip of 1 KiB on each of 100 streams at the same time.</summary>
    [Benchmark]
    public ValueTask Echo1KiBOn100Streams() => _harness.EchoManyAsync(1024);

    /// <summary>One datagram of 1,200 bytes to the peer and the echo of it back.</summary>
    [Benchmark]
    public ValueTask DatagramRoundTrip1200() =>
        ((IDatagramHarness)_harness).DatagramAsync(Datagrams.Size);
}

/// <summary>The draft lists R1 compares for the cold connect.</summary>
public enum DraftList
{
    /// <summary>The default: one static SETTINGS frame sent at once (draft 13, 07 and 02).</summary>
    Default,

    /// <summary>Draft 17 only, on both ends: the server answers after the SETTINGS of the peer (open points Q2-Q25, Q2-Q27).</summary>
    Draft17,
}

/// <summary>R1, the per-draft overhead: a cold session with the static default SETTINGS frame against a Draft17 opt-in handshake.</summary>
[MemoryDiagnoser]
public class WebTransportDraftBenchmarks
{
    private WebTransportLoopback _loopback = null!;

    /// <summary>The draft list of the listener and the client.</summary>
    [ParamsAllValues]
    public DraftList Drafts { get; set; }

    [GlobalSetup]
    public async Task SetupAsync() =>
        _loopback = await WebTransportLoopback.StartAsync(
            Drafts == DraftList.Draft17
                ? new List<WebTransportDraft> { WebTransportDraft.Draft17 }
                : null
        );

    [GlobalCleanup]
    public async Task CleanupAsync() => await _loopback.DisposeAsync();

    /// <summary>A new connection and session, accepted and closed.</summary>
    [Benchmark]
    public async Task ColdConnect()
    {
        (WebTransportSession client, WebTransportSession server) = await _loopback.ConnectAsync();
        await client.DisposeAsync();
        await server.DisposeAsync();
    }
}

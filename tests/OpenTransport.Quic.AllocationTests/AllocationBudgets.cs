// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// The allocation limit of every gated path, in bytes per operation, measured on linux-x64 with msquic 2.6.4 (the transport
/// limits are measured there only: <see cref="LinuxX64OnlyAttribute"/>). Policy (docs/design/benchmarks.md, section 3):
/// a path that allocates nothing is held to exactly 0; a parser path that runs on one thread repeats to the byte, so its limit
/// is the measured value plus 16 bytes (the size of the smallest allocation: an object header and one field), which makes any
/// added allocation fail; a transport path varies a little from run to run, so its limit is the largest value measured in at
/// least eight runs, half of them on a single core, plus 10 percent, rounded up. A limit is raised only together with the
/// change that causes it, and the reason goes in the change.
/// </summary>
internal static class AllocationBudgets
{
    // Exact: these paths allocate nothing
    internal const double VariableLengthInteger = 0;
    internal const double DataFrame = 0;
    internal const double BufferedFrameHeader = 0;
    internal const double UnknownCapsule = 0;
    internal const double QuicSendDatagram = 0;
    internal const double WebTransportSendDatagram = 0;

    // Parsers, measured value plus 16: the payload array, the settings object and its dictionary, the field list and its strings,
    // the copy of a 1,200-byte capsule value (1,200 + 24), the reason string and its tuple
    internal const double HeadersFramePayload = 128; // measured 112
    internal const double SettingsParse = 552; // measured 536
    internal const double QPackDecodeConnect = 656; // measured 640 (1,376 before the span decode of issue OpenTransport.Quic-archive#16)
    internal const double DatagramCapsule = 1240; // measured 1,224
    internal const double CloseCapsule = 144; // measured 128

    // Transport (whole process, per round trip: two operations, one on each end), neither end takes a token
    internal const double QuicStreamRoundTrip = 515; // measured, largest of 8 runs 467.4
    internal const double QuicDatagramRoundTrip = 14; // measured, largest of 12 runs 12.62 (from 6.66: a few bytes per receive vary by run; 300.5 before the pooled receive of issue OpenTransport.Quic-archive#13)
    internal const double WebTransportStreamRoundTrip = 630; // measured, largest of 8 runs 572.07 (1,020.2 before the pooled wrappers of issue OpenTransport.Quic-archive#14)

    // Issue #21: what a connect and its close cost more with 250 connections of one IPv6 address held than with none (about 285 KB for
    // the connect itself, so the difference is read against noise of up to about 1 KB). The walk over every connection allocated the
    // key of each one on each ClientHello: +18.7 to +20.5 KB in 6 runs; the count kept with the connections: -1,030 to +118 B in 8 runs
    // (none pinned to one core). It is a difference gate: the limit is not the largest value plus 10 percent (130 B, below the noise)
    // but 2,000 B, more than 9 times below the old walk and above the observed spread (policy in docs/design/benchmarks.md, section 3)
    internal const double ClientHelloGrowth = 2000;

    // The headroom (285 B) is as large as the gain of the pooled builder (288 B): this row stays within a few bytes of its limit when the pooled builder is removed (3,129.9 B before it against 3,127 now), so it does not protect that gain; the QUIC datagram row above does (296.9 B against its limit of 14)
    internal const double WebTransportDatagramRoundTrip = 3127; // measured, largest of 8 runs 2,841.97 (3,129.9 before issue OpenTransport.Quic-archive#13)
}

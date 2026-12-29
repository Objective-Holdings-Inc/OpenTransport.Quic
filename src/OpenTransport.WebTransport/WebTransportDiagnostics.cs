// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Diagnostics.Metrics;

namespace OpenTransport.WebTransport;

// What the library counts instead of swallowing silently (findings F14 and F15): a background task that failed in a way
// nobody expected, a best-effort step that failed because the peer was gone, and a peer that was refused by a cap. The
// meter is read by MeterListener, OpenTelemetry or dotnet-counters.
internal static class WebTransportDiagnostics
{
    internal const string MeterName = "OpenTransport.WebTransport";
    internal const string UnexpectedExceptionsName =
        "opentransport.webtransport.unexpected_exceptions";
    internal const string DroppedExceptionsName = "opentransport.webtransport.dropped_exceptions";
    internal const string RefusalsName = "opentransport.webtransport.refusals";
    internal const string HandshakesName = "opentransport.webtransport.handshakes";

    private static readonly Meter s_meter = new(MeterName);

    private static readonly Counter<long> s_unexpected = s_meter.CreateCounter<long>(
        UnexpectedExceptionsName,
        unit: "{exception}",
        description: "Exceptions of background tasks that are not the end of a connection or a stream: each one closes its connection with H3_INTERNAL_ERROR"
    );

    private static readonly Counter<long> s_dropped = s_meter.CreateCounter<long>(
        DroppedExceptionsName,
        unit: "{exception}",
        description: "Exceptions of best-effort steps (closing, answering, disposing) that failed because the peer or the connection was gone"
    );

    private static readonly Counter<long> s_refusals = s_meter.CreateCounter<long>(
        RefusalsName,
        unit: "{refusal}",
        description: "Connections, requests, sessions and streams refused because a cap or a budget was reached"
    );

    // The handshakes in progress of every listener of the process. Read when a listener collects (an observable instrument):
    // a handshake can end on the msquic thread that completes the shutdown of its connection, where no listener callback may
    // run (an exception there would skip the rest of that shutdown).
    private static long s_handshakesInFlight;

    internal static readonly ObservableUpDownCounter<long> s_handshakes =
        s_meter.CreateObservableUpDownCounter(
            HandshakesName,
            static () => Volatile.Read(ref s_handshakesInFlight),
            unit: "{handshake}",
            description: "QUIC handshakes in progress: each holds one of the 512 places of the QUIC accept backlog until it ends, and a new connection that finds no place is refused"
        );

    public static void HandshakeStarted() => Interlocked.Increment(ref s_handshakesInFlight);

    public static void HandshakeEnded() => Interlocked.Decrement(ref s_handshakesInFlight);

    public static void Unexpected(string operation) =>
        s_unexpected.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public static void Dropped(string operation) =>
        s_dropped.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public static void Refused(string reason) =>
        s_refusals.Add(1, new KeyValuePair<string, object?>("reason", reason));
}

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

    public static void Unexpected(string operation) =>
        s_unexpected.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public static void Dropped(string operation) =>
        s_dropped.Add(1, new KeyValuePair<string, object?>("operation", operation));

    public static void Refused(string reason) =>
        s_refusals.Add(1, new KeyValuePair<string, object?>("reason", reason));
}

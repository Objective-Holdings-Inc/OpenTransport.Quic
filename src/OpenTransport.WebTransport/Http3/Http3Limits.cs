// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using OpenTransport.Quic;

namespace OpenTransport.WebTransport.Http3;

// The deadlines and caps of one HTTP/3 connection. They are copied from the options when the listener starts or the client
// connects and validated there, so a change to an options object afterwards has no effect (finding F17), and the
// connection never sees a value the options refuse.
internal sealed record Http3Limits(
    TimeProvider TimeProvider,
    TimeSpan SettingsTimeout,
    TimeSpan StreamPrefaceTimeout,
    TimeSpan BufferedStreamTimeout,
    TimeSpan CapsuleReadTimeout,
    TimeSpan NoSessionTimeout,
    int MaxSessions,
    int MaxPendingRequests,
    int MaxStreamsPerSession,
    int MaxConnectionMemory,
    // The lines this endpoint speaks, in its order of preference
    IReadOnlyList<WebTransportDraftProfile> Drafts
)
{
    public static readonly TimeSpan DefaultSettingsTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultStreamPrefaceTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultBufferedStreamTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultCapsuleReadTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan DefaultNoSessionTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DefaultHandshakeTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromHours(1);

    public const int DefaultMaxConnections = 256;
    public const int DefaultMaxHandshakesPerAddress = 16;
    public const int DefaultMaxPendingRequestsPerConnection = 16;
    public const int DefaultMaxStreamsPerSession = 100;
    public const int DefaultMaxConnectionMemory = 8 * 1024 * 1024;

    // The smallest budget that holds a full field section (64 KiB) with the buffers of a few streams
    public const int MinConnectionMemory = 256 * 1024;

    // A deadline is finite and positive: a deadline that cannot expire is no deadline (named options, not an off switch)
    public static void ThrowIfInvalidTimeout(TimeSpan timeout, string name)
    {
        if (timeout <= TimeSpan.Zero || timeout > MaxTimeout)
            throw new ArgumentOutOfRangeException(
                name,
                timeout,
                $"The timeout is greater than zero and at most {MaxTimeout}."
            );
    }

    // The receive windows of QUIC: the bytes a peer may send that the application has not read yet, per stream and for the
    // whole connection (issue OpenTransport.Quic-archive#4)
    public const int DefaultConnectionReceiveWindow = 16 * 1024 * 1024;
    public const int DefaultStreamReceiveWindow = 64 * 1024;

    // QUIC takes a power of two (QuicReceiveWindowSizes); it is checked here, before anything is bound or sent
    public static void ThrowIfInvalidReceiveWindow(int window, string name)
    {
        if (window <= 0 || (window & (window - 1)) != 0)
            throw new ArgumentOutOfRangeException(name, window, "The window is a power of two.");
    }

    // The same window for every stream type: a WebTransport stream can be opened by either peer and be of either type
    public static QuicReceiveWindowSizes ReceiveWindowSizes(int connection, int stream) =>
        new()
        {
            Connection = connection,
            LocallyInitiatedBidirectionalStream = stream,
            RemotelyInitiatedBidirectionalStream = stream,
            UnidirectionalStream = stream,
        };

    // Validates the values the listener and the client options share, and returns them as the limits of a connection
    public static Http3Limits Create(
        TimeProvider? timeProvider,
        TimeSpan settingsTimeout,
        TimeSpan streamPrefaceTimeout,
        TimeSpan bufferedStreamTimeout,
        TimeSpan capsuleReadTimeout,
        TimeSpan noSessionTimeout,
        int maxSessions,
        int maxPendingRequests,
        int maxStreamsPerSession,
        int maxConnectionMemory,
        IReadOnlyList<WebTransportDraftProfile> drafts
    )
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ThrowIfInvalidTimeout(settingsTimeout, "SettingsTimeout");
        ThrowIfInvalidTimeout(streamPrefaceTimeout, "StreamPrefaceTimeout");
        ThrowIfInvalidTimeout(bufferedStreamTimeout, "BufferedStreamTimeout");
        ThrowIfInvalidTimeout(capsuleReadTimeout, "CapsuleReadTimeout");
        ThrowIfInvalidTimeout(noSessionTimeout, "NoSessionTimeout");
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSessions, 1, "MaxSessionsPerConnection");
        ArgumentOutOfRangeException.ThrowIfLessThan(
            maxPendingRequests,
            1,
            "MaxPendingRequestsPerConnection"
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(
            maxStreamsPerSession,
            1,
            "MaxStreamsPerSession"
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(
            maxConnectionMemory,
            MinConnectionMemory,
            "MaxConnectionMemory"
        );
        return new Http3Limits(
            timeProvider,
            settingsTimeout,
            streamPrefaceTimeout,
            bufferedStreamTimeout,
            capsuleReadTimeout,
            noSessionTimeout,
            maxSessions,
            maxPendingRequests,
            maxStreamsPerSession,
            maxConnectionMemory,
            drafts
        );
    }
}

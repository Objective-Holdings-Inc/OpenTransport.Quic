// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/Http3Connection.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Security.Authentication;
using OpenTransport.Quic;

namespace OpenTransport.WebTransport.Http3;

// The HTTP/3 layer of a QUIC connection, reduced to what WebTransport needs (RFC 9114, draft-ietf-webtrans-http3): the
// control streams and their SETTINGS, the QPACK streams (ignored: the dynamic table has capacity 0), the CONNECT
// requests, and the routing of the WebTransport streams and datagrams to their session.
internal sealed class Http3Connection : IAsyncDisposable
{
    public const int MaxFieldSectionSize = 64 * 1024;

    // The SETTINGS of a peer are a few dozen bytes (the largest capture is 40): a frame beyond this is H3_EXCESSIVE_LOAD
    public const int MaxSettingsPayloadSize = 4 * 1024;

    // The largest datagram this endpoint accepts, on QUIC and in a DATAGRAM capsule: msquic sends packets of at most 1,500
    // bytes, so no QUIC datagram is longer; a longer capsule payload is dropped as a datagram too large for the path
    // (RFC 9297, section 3.5: a receiver may drop it)
    public const int MaxDatagramLength = 1500;

    // QuicConnectionOptions.DatagramMaxReceiveLength of every connection: the datagram and the quarter stream identifier before it
    public const int MaxDatagramReceiveLength = MaxDatagramLength + 8;

    // The QUIC layer accepts zero (its default), a positive time and Timeout.InfiniteTimeSpan (idle timeout off / never send
    // keep-alive), and no other negative value; the same rule here, so a refused option costs no connection
    public static void ThrowIfInvalidIdleTimeout(TimeSpan idleTimeout) =>
        ThrowIfInvalidConnectionTimeSpan(
            idleTimeout,
            nameof(idleTimeout),
            "The idle timeout is zero, positive or Timeout.InfiniteTimeSpan."
        );

    public static void ThrowIfInvalidKeepAliveInterval(TimeSpan keepAliveInterval) =>
        ThrowIfInvalidConnectionTimeSpan(
            keepAliveInterval,
            nameof(keepAliveInterval),
            "The keep-alive interval is zero, positive or Timeout.InfiniteTimeSpan."
        );

    private static void ThrowIfInvalidConnectionTimeSpan(
        TimeSpan value,
        string paramName,
        string message
    )
    {
        if (value < TimeSpan.Zero && value != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(paramName, value, message);
    }

    // The streams that reference a session this endpoint does not know yet (the CONNECT request is not processed yet)
    private const int MaxBufferedStreams = 32;

    private readonly TaskCompletionSource<Http3Settings> _peerSettings = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<long, WebTransportSession> _sessions = [];
    private readonly Dictionary<long, List<BufferedStream>> _bufferedStreams = [];
    private readonly TaskCompletionSource _closed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    // The sessions that ended and the CONNECT requests that did not become sessions: their streams are rejected. Only
    // the most recent ones are kept, so a peer cannot grow the set: the streams of an older one are buffered (and
    // rejected once the buffer is full).
    private const int MaxClosedSessionIds = 1024;

    private readonly HashSet<long> _closedSessionIds = [];
    private readonly Queue<long> _closedSessionIdOrder = new();
    private readonly Action<
        Http3Connection,
        QuicStream,
        Http3FrameReader,
        List<QPackField>,
        IReadOnlyList<WebTransportDraftProfile>
    >? _onRequest;
    private int _bufferedStreamCount;
    private int _hasPeerControlStream;
    private int _hasPeerQPackEncoderStream;
    private int _hasPeerQPackDecoderStream;
    private long _lastGoAwayId = VariableLengthInteger.MaxValue;

    // The largest push identifier the client allowed (RFC 9114, section 7.2.7); -1 until it sent MAX_PUSH_ID, and always for a client
    private long _maxPushId = -1;
    private QuicStream? _controlStream;
    private Exception? _closeException;
    private readonly Http3Limits _limits;
    private int _pendingRequests;

    // What the SETTINGS of the peer announced: the lines of Limits.Drafts the peer speaks, in the order of preference, and the number
    // of sessions the connection allows for them. Both are set before the SETTINGS are published (PeerSettings completes), so
    // whoever awaited them reads them.
    private WebTransportDraftProfile[] _peerDrafts = [];
    private int _sessionLimit;
    private ITimer? _noSessionTimer; // guarded by _lock
    private bool _closingForIdle; // guarded by _lock: the no-session timeout closes the connection
    private int _disposed;

    // limits.MaxSessions is the number of sessions the peer can open on the connection (SETTINGS_WEBTRANSPORT_MAX_SESSIONS)
    public Http3Connection(
        QuicConnection connection,
        Http3Limits limits,
        Action<
            Http3Connection,
            QuicStream,
            Http3FrameReader,
            List<QPackField>,
            IReadOnlyList<WebTransportDraftProfile>
        >? onRequest
    )
    {
        Quic = connection;
        _limits = limits;
        _sessionLimit = limits.MaxSessions;
        _onRequest = onRequest;
        Budget = new ByteBudget(limits.MaxConnectionMemory);
    }

    public ByteBudget Budget { get; }

    public Http3Limits Limits => _limits;

    public QuicConnection Quic { get; }

    public bool IsServer => _onRequest is not null;

    public Task<Http3Settings> PeerSettings => _peerSettings.Task;

    // The lines the peer announced and this endpoint speaks, best first: valid once PeerSettings completed
    public IReadOnlyList<WebTransportDraftProfile> PeerDrafts => _peerDrafts;

    public Exception? CloseException => _closeException;

    // Completes when the QUIC connection ended (System.Net.Quic has no Closed task: the end of the inbound stream loop is the signal)
    public Task Closed => _closed.Task;

    // The datagram members of the QUIC connection are used here only (the migration to a System.Net.Quic datagram API
    // changes this file, and the two places that switch datagram receive on in the connection options)
    public int MaxDatagramSendLength => Quic.DatagramMaxSendLength;

    public void SendDatagram(ReadOnlySpan<byte> datagram) => Quic.SendDatagram(datagram);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // The streams of the peer are read before this endpoint opens its own control stream: a peer that grants no stream
        // credit (finding F18) must not leave the connection without a reader. The peer has a time to send its SETTINGS and
        // this endpoint has the same time to get the credit for its control stream; a connection that fails either is closed.
        if (IsServer)
        {
            StartNoSessionTimer();
        }

        Observe(AcceptStreamsAsync());
        Observe(ReceiveDatagramsAsync());
        Observe(EnforceSettingsDeadlineAsync());
        await OpenControlStreamAsync(cancellationToken).ConfigureAwait(false);
    }

    // A server connection that has no session and no request waiting for NoSessionTimeout is closed with H3_NO_ERROR: one host
    // could otherwise hold every place of MaxConnections with connections that only send QUIC PINGs, which the idle timeout
    // of QUIC does not end. The timer runs only while the connection is idle.
    private void StartNoSessionTimer()
    {
        lock (_lock)
        {
            _noSessionTimer = _limits.TimeProvider.CreateTimer(
                static state => ((Http3Connection)state!).OnNoSessionTimeout(),
                this,
                _limits.NoSessionTimeout,
                Timeout.InfiniteTimeSpan
            );
        }
    }

    private bool IsIdle()
    {
        lock (_lock)
        {
            return _sessions.Count == 0 && Volatile.Read(ref _pendingRequests) == 0;
        }
    }

    // Called whenever a session or a waiting request starts or ends
    private void UpdateNoSessionTimer()
    {
        lock (_lock)
        {
            _noSessionTimer?.Change(
                IsIdle() ? _limits.NoSessionTimeout : Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan
            );
        }
    }

    private void OnNoSessionTimeout()
    {
        // The decision is made under the lock that a request takes to be reserved: a request is either seen here, and the
        // connection stays, or it finds the connection closing and is answered 503, which tells the client it was not processed
        lock (_lock)
        {
            if (!IsIdle())
                return;

            _closingForIdle = true;
        }

        WebTransportDiagnostics.Refused("no-session-timeout");
        CloseOnProtocolError(
            new Http3ProtocolException(
                Http3ErrorCode.NoError,
                "The connection had no session for too long."
            )
        );
    }

    private void DisposeNoSessionTimer()
    {
        lock (_lock)
        {
            _noSessionTimer?.Dispose();
            _noSessionTimer = null;
        }
    }

    private async Task OpenControlStreamAsync(CancellationToken cancellationToken)
    {
        // A client announces everything it speaks and does not wait. A server whose lines need no flow-control settings sends one
        // static frame, the union of its lines, at once (RFC 9114 section 7.2.4.2: an endpoint does not wait for data from the peer
        // before it sends its SETTINGS). A server with a line that sends flow-control settings (15 and 17, opt-in) answers each peer
        // after the peer's SETTINGS, so that a peer that refuses those settings (Safari) does not get them: that is a deviation from
        // the RFC, bounded by the deadline of EnforceSettingsDeadlineAsync, and open point Q2-Q25 asks the owner to confirm it.
        byte[] settings;
        if (!IsServer)
        {
            settings = WebTransportDraftProfiles.EncodeSettings(
                MaxFieldSectionSize,
                _limits.Drafts,
                sessionLimit: 1
            );
        }
        else if (!WebTransportDraftProfiles.AnswersPerPeer(_limits.Drafts))
        {
            settings = WebTransportDraftProfiles.EncodeSettings(
                MaxFieldSectionSize,
                _limits.Drafts,
                WebTransportDraftProfiles.SessionLimit(_limits.Drafts, _limits.MaxSessions)
            );
        }
        else
        {
            if (await WaitForPeerSettingsAsync(cancellationToken).ConfigureAwait(false) is null)
                return;

            settings = WebTransportDraftProfiles.EncodeSettings(
                MaxFieldSectionSize,
                _peerDrafts,
                _sessionLimit
            );
        }

        using var deadline = new CancellationTokenSource(
            _limits.SettingsTimeout,
            _limits.TimeProvider
        );
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            deadline.Token
        );
        try
        {
            _controlStream = await Quic.OpenOutboundStreamAsync(
                    QuicStreamType.Unidirectional,
                    linked.Token
                )
                .ConfigureAwait(false);
            var buffer = new byte[1 + settings.Length];
            buffer[0] = (byte)Http3StreamType.Control;
            settings.CopyTo(buffer, 1);

            // The control stream stays open for the lifetime of the connection: closing it is a connection error
            await _controlStream.WriteAsync(buffer, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            WebTransportDiagnostics.Refused("control-stream-timeout");
            CloseOnProtocolError(
                new Http3ProtocolException(
                    Http3ErrorCode.StreamCreationError,
                    "The peer did not allow this endpoint to open its control stream in time."
                )
            );
        }
    }

    // null when the connection ended before the SETTINGS arrived
    private async Task<Http3Settings?> WaitForPeerSettingsAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _peerSettings.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (WebTransportException)
        {
            return null;
        }
    }

    private async Task EnforceSettingsDeadlineAsync()
    {
        try
        {
            await _peerSettings
                .Task.WaitAsync(
                    _limits.SettingsTimeout,
                    _limits.TimeProvider,
                    _disposeCancellation.Token
                )
                .ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            WebTransportDiagnostics.Refused("settings-timeout");
            CloseOnProtocolError(
                new Http3ProtocolException(
                    Http3ErrorCode.MissingSettings,
                    "The peer did not send its SETTINGS in time.",
                    ex
                )
            );
        }
        catch (Exception ex) when (ex is WebTransportException or OperationCanceledException)
        {
            // The connection ended before the SETTINGS arrived: its closing is reported elsewhere
        }
    }

    // A task nobody awaits (finding F14): what it throws is observed here, never left unobserved. The end of a connection or
    // a stream is counted as a dropped exception. Anything else is a defect of this library, no peer input needs to reach
    // it: it is counted, kept as the reason the connection closed, and the connection is closed with H3_INTERNAL_ERROR.
    internal void Observe(Task task) =>
        _ = task.ContinueWith(
            static (completed, state) =>
                ((Http3Connection)state!).OnBackgroundFault(completed.Exception!.InnerException!),
            this,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

    // What the end of a connection looks like to the code that uses it: the QUIC layer fails an operation with a QuicException, a
    // cancellation, a disposed object, or an AuthenticationException when the peer ended the connection with a TLS alert (a server
    // that refuses the certificate of a client after the client considers itself connected, or a peer that sends such a close at any
    // time). None of them is a defect of this library, so none is counted as an unexpected exception
    internal static bool IsConnectionEnd(Exception exception) =>
        exception
            is QuicException
                or OperationCanceledException
                or ObjectDisposedException
                or AuthenticationException;

    private void OnBackgroundFault(Exception exception)
    {
        if (IsConnectionEnd(exception))
        {
            WebTransportDiagnostics.Dropped("background");
            return;
        }

        Fault(exception);
    }

    public void Fault(Exception exception)
    {
        WebTransportDiagnostics.Unexpected(exception.GetType().Name);

        // A connection that is already closing has its reason: a failure of the closing itself must not start it again
        if (_closeException is not null)
            return;

        CloseOnProtocolError(
            new Http3ProtocolException(
                Http3ErrorCode.InternalError,
                "An unexpected error closed the connection.",
                exception
            )
        );
    }

    // Returns false when this endpoint is a server and the peer has as many sessions as the SETTINGS allowed (the request is
    // then answered with 503 and the session is not registered)
    public bool RegisterSession(WebTransportSession session)
    {
        List<BufferedStream>? buffered;
        lock (_lock)
        {
            if (IsServer && _sessions.Count >= _sessionLimit)
            {
                WebTransportDiagnostics.Refused("sessions-per-connection");
                return false;
            }

            _sessions[session.SessionId] = session;
            if (_bufferedStreams.Remove(session.SessionId, out buffered))
            {
                _bufferedStreamCount -= buffered.Count;
            }
        }

        UpdateNoSessionTimer();

        if (buffered is not null)
        {
            foreach (var entry in buffered)
            {
                entry.Timer?.Dispose();
                session.OnIncomingStream(entry.Stream);
            }
        }

        return true;
    }

    // What the decoded fields of a request hold in memory: the characters of the names and values are UTF-16, and each field is a
    // few objects (the strings and an entry of the list)
    public static long HeldSize(List<QPackField> fields)
    {
        const int FieldOverhead = 64;
        var size = 0L;
        foreach (var field in fields)
        {
            size += 2L * (field.Name.Length + field.Value.Length) + FieldOverhead;
        }

        return size;
    }

    // A request holds its decoded fields and one of the places the connection has for waiting requests from the moment its HEADERS
    // frame is read (it waits for the SETTINGS of the peer, then for the application in the queue of the listener) until it is
    // taken or refused
    public bool TryReservePendingRequest(long bytes)
    {
        bool admitted;
        lock (_lock)
        {
            admitted =
                !_closingForIdle
                && Interlocked.Increment(ref _pendingRequests) <= _limits.MaxPendingRequests;
            if (!admitted && !_closingForIdle)
            {
                Interlocked.Decrement(ref _pendingRequests);
            }
        }

        if (!admitted)
        {
            WebTransportDiagnostics.Refused("pending-requests-per-connection");
            return false;
        }

        if (!Budget.TryReserve(bytes))
        {
            Interlocked.Decrement(ref _pendingRequests);
            WebTransportDiagnostics.Refused("connection-memory");
            return false;
        }

        UpdateNoSessionTimer();
        return true;
    }

    public void ReleasePendingRequest(long bytes)
    {
        Interlocked.Decrement(ref _pendingRequests);
        Budget.Release(bytes);
        UpdateNoSessionTimer();
    }

    public void UnregisterSession(WebTransportSession session)
    {
        lock (_lock)
        {
            if (
                _sessions.TryGetValue(session.SessionId, out var registered)
                && ReferenceEquals(registered, session)
            )
            {
                _sessions.Remove(session.SessionId);
            }
        }

        UpdateNoSessionTimer();
        CloseSessionId(session.SessionId);
    }

    public bool HasSessions
    {
        get
        {
            lock (_lock)
            {
                return _sessions.Count > 0;
            }
        }
    }

    public static async Task WriteHeadersAsync(
        QuicStream stream,
        IEnumerable<QPackField> fields,
        bool completeWrites,
        CancellationToken cancellationToken
    )
    {
        var frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Headers,
            QPackEncoder.Encode(fields)
        );
        await stream.WriteAsync(frame, completeWrites, cancellationToken).ConfigureAwait(false);
    }

    // Budget for skipped frames before HEADERS, control frames after SETTINGS, and skipped/empty frames on a CONNECT
    // stream (RFC 9114 section 10.5, finding F11): 64 KiB burst (one field section), 8 bytes per frame header,
    // refilling at 2 KiB/s on long-lived streams (control and CONNECT). A single frame over 65,528 bytes of payload
    // or sustained traffic above 2 KiB/s (256 empty frames/s) is refused with H3_EXCESSIVE_LOAD.
    public const int MaxSkippedFrameBytes = MaxFieldSectionSize;
    public const int FrameHeaderCost = 8;
    public const int SkippedFrameRefillBytesPerSecond = 2 * 1024;

    // Draft 17 requires H3_FRAME_UNEXPECTED for frame type 0x41 outside the start of a bidirectional stream;
    // drafts 07, 13 and 15 require H3_FRAME_ERROR.
    internal long UnexpectedWebTransportStreamErrorCode =>
        (
            _peerDrafts.Length > 0
                ? _peerDrafts[0].Draft == WebTransportDraft.Draft17
                : _limits.Drafts.Count == 1 && _limits.Drafts[0].Draft == WebTransportDraft.Draft17
        )
            ? Http3ErrorCode.FrameUnexpected
            : Http3ErrorCode.FrameError;

    // Reads the frames of a request or response up to its HEADERS frame (RFC 9114, section 4.1)
    public static async Task<List<QPackField>> ReadHeadersAsync(
        Http3FrameReader reader,
        long? firstFrameType,
        CancellationToken cancellationToken,
        long webTransportStreamErrorCode = Http3ErrorCode.FrameError
    )
    {
        var skipped = 0L;
        while (true)
        {
            long type;
            long length;
            if (firstFrameType is { } knownType)
            {
                type = knownType;
                length = await reader
                    .ReadVariableLengthIntegerAsync(cancellationToken)
                    .ConfigureAwait(false);
                firstFrameType = null;
            }
            else
            {
                var header = await reader
                    .ReadFrameHeaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (header is null)
                    throw new Http3ProtocolException(
                        Http3ErrorCode.RequestIncomplete,
                        "The stream ended before the HEADERS frame."
                    );

                (type, length) = header.Value;
            }

            switch (type)
            {
                case Http3FrameType.Headers:
                    var payload = await reader
                        .ReadPayloadAsync(length, MaxFieldSectionSize, cancellationToken)
                        .ConfigureAwait(false);
                    return QPackDecoder.Decode(payload, MaxFieldSectionSize);

                case Http3FrameType.Data:
                case Http3FrameType.Settings:
                case Http3FrameType.GoAway:
                case Http3FrameType.MaxPushId:
                case Http3FrameType.CancelPush:
                case Http3FrameType.PushPromise:
                    throw new Http3ProtocolException(
                        Http3ErrorCode.FrameUnexpected,
                        $"Unexpected frame 0x{type:X} before the HEADERS frame."
                    );

                case Http3FrameType.WebTransportStream:
                    throw new Http3ProtocolException(
                        webTransportStreamErrorCode,
                        "Unexpected WEBTRANSPORT_STREAM frame before the HEADERS frame."
                    );

                default:
                    if (Http3FrameType.IsReservedHttp2Type(type))
                        throw new Http3ProtocolException(
                            Http3ErrorCode.FrameUnexpected,
                            $"Unexpected frame 0x{type:X}."
                        );

                    // Unknown frame types are ignored (RFC 9114, section 9), but not without a limit: each costs a few bytes
                    // of header even when it is empty
                    if (length > MaxSkippedFrameBytes - skipped - FrameHeaderCost)
                    {
                        WebTransportDiagnostics.Refused("skipped-frames");
                        throw new Http3ProtocolException(
                            Http3ErrorCode.ExcessiveLoad,
                            "Too many frames of an unknown type before the HEADERS frame."
                        );
                    }

                    skipped += length + FrameHeaderCost;
                    await reader.SkipAsync(length, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    public async ValueTask CloseAsync(long errorCode)
    {
        try
        {
            await Quic.CloseAsync(errorCode).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            WebTransportDiagnostics.Dropped("close-connection");
        }
    }

    internal void CloseOnProtocolError(Http3ProtocolException exception)
    {
        _closeException ??= exception;
        Observe(CloseAsync(exception.ErrorCode).AsTask());
    }

    // Disposes a stream without letting the peer hold the caller (issue #59). Disposing a QUIC stream that is not finished completes
    // its write side gracefully (the data it still holds, then the end of the stream) and waits for the end of everything, and the
    // peer decides whether that ever comes: a peer whose transport goes silent (nothing acknowledged), or one that keeps a stream
    // open (a browser that closed its session and keeps the CONNECT stream). The disposal is waited for for CloseTimeout at most;
    // after that it goes on in the background, observed, and the caller is released. The CONNECT stream of a session is not
    // disposed this way: its close is bounded by CloseCapsuleTimeout, and its disposal is always in the background. What ends the
    // background disposal is the acknowledgement of the peer or the end of the connection. Not measured: an abort of the stream
    // before the disposal might release it sooner for a peer whose transport answers, but no test shows a case where the disposal
    // needs it, so it is not done
    internal async ValueTask DisposeStreamAsync(QuicStream stream, Action? whenDisposed = null)
    {
        var disposing = stream.DisposeAsync().AsTask();

        // Also when the wait below ends first: the stream is held by the caller's registration until its disposal has completed
        if (whenDisposed is not null)
        {
            _ = disposing.ContinueWith(
                static (_, state) => ((Action)state!)(),
                whenDisposed,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
        }

        try
        {
            await disposing
                .WaitAsync(WebTransportSession.CloseTimeout, _limits.TimeProvider)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Observe(disposing);
            WebTransportDiagnostics.Dropped("dispose-stream-timeout");
        }
    }

    // A stream nobody uses anymore: it is disposed in the background and what the disposal throws is observed (finding F14)
    internal void DisposeInObserve(QuicStream stream) => Observe(stream.DisposeAsync().AsTask());

    // The answer to a request that is refused (a 503 or a reject of the application). The write is bounded by CloseTimeout on the
    // clock of the connection: a peer that gives no credit on the stream must not hold the caller. When the bound ends, the QUIC
    // layer resets the stream, as it does for a caller's cancel.
    internal async Task WriteRefusalAsync(
        QuicStream stream,
        IEnumerable<QPackField> fields,
        CancellationToken cancellationToken
    )
    {
        using CancellationTokenSource timeout = new(
            WebTransportSession.CloseTimeout,
            _limits.TimeProvider
        );
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            timeout.Token
        );
        try
        {
            await WriteHeadersAsync(stream, fields, completeWrites: true, linked.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            WebTransportDiagnostics.Dropped("refusal-write-timeout");
        }
    }

    private async Task AcceptStreamsAsync()
    {
        try
        {
            while (true)
            {
                var stream = await Quic.AcceptInboundStreamAsync(_disposeCancellation.Token)
                    .ConfigureAwait(false);
                Observe(HandleInboundStreamAsync(stream));
            }
        }
        catch (Exception ex) when (IsConnectionEnd(ex))
        {
            // Also a TLS alert of the peer after the handshake of this end finished (a server that refuses the client certificate
            // once the client considers itself connected): whoever waits for the SETTINGS is told at once
            OnConnectionClosed(ex);
        }
        finally
        {
            // Whatever ended the loop, the connection is over: whoever waits for it is told (finding N3 of round 2)
            _closed.TrySetResult();
        }
    }

    private void OnConnectionClosed(Exception exception)
    {
        DisposeNoSessionTimer();
        _closeException ??= exception;
        _peerSettings.TrySetException(
            new WebTransportException(
                WebTransportError.ConnectionFailed,
                "The connection was closed before the server sent its SETTINGS.",
                exception
            )
        );
        _ = _peerSettings.Task.Exception;
        _closed.TrySetResult();

        WebTransportSession[] sessions;
        List<BufferedStream> buffered = [];
        lock (_lock)
        {
            sessions = [.. _sessions.Values];
            foreach (var list in _bufferedStreams.Values)
            {
                buffered.AddRange(list);
            }

            _bufferedStreams.Clear();
            _bufferedStreamCount = 0;
        }

        foreach (var session in sessions)
        {
            session.OnConnectionClosed(exception);
        }

        foreach (var entry in buffered)
        {
            entry.Timer?.Dispose();
            DisposeInObserve(entry.Stream);
        }
    }

    private async Task HandleInboundStreamAsync(QuicStream stream)
    {
        var cancellationToken = CancellationToken.None;
        var keepStream = false;
        var isCriticalStream = false;
        Http3FrameReader? reader = null;
        ReadDeadline? preface = null;
        try
        {
            // The token and the deadline are taken inside the try: a stream accepted while DisposeAsync disposes the source of
            // the token must still be disposed (finding N4 of round 2)
            cancellationToken = _disposeCancellation.Token;

            // The first bytes of a stream say what it is: a peer that sends them too slowly is reset (finding F10). The
            // deadline ends with the preface; what a stream does afterwards is bounded elsewhere.
            preface = new ReadDeadline(
                _limits.StreamPrefaceTimeout,
                _limits.TimeProvider,
                () =>
                    stream.Abort(
                        stream.Type is QuicStreamType.Bidirectional
                            ? QuicAbortDirection.Both
                            : QuicAbortDirection.Read,
                        stream.Type is QuicStreamType.Bidirectional
                            ? Http3ErrorCode.RequestIncomplete
                            : Http3ErrorCode.StreamCreationError
                    )
            );
            var first = await VariableLengthInteger
                .ReadAsync(stream, cancellationToken)
                .ConfigureAwait(false);
            if (first is not { } type)
                return;

            if (stream.Type is QuicStreamType.Unidirectional)
            {
                switch (type)
                {
                    case Http3StreamType.Control:
                        if (Interlocked.Exchange(ref _hasPeerControlStream, 1) == 1)
                            throw new Http3ProtocolException(
                                Http3ErrorCode.StreamCreationError,
                                "The peer opened a second control stream."
                            );

                        isCriticalStream = true;
                        preface.Dispose();
                        await ReadControlStreamAsync(stream, cancellationToken)
                            .ConfigureAwait(false);
                        return;

                    case Http3StreamType.QPackEncoder:
                    case Http3StreamType.QPackDecoder:
                        // Each endpoint opens at most one of each (RFC 9204, section 4.2)
                        var alreadyOpened =
                            type == Http3StreamType.QPackEncoder
                                ? Interlocked.Exchange(ref _hasPeerQPackEncoderStream, 1)
                                : Interlocked.Exchange(ref _hasPeerQPackDecoderStream, 1);
                        if (alreadyOpened == 1)
                            throw new Http3ProtocolException(
                                Http3ErrorCode.StreamCreationError,
                                "The peer opened a second QPACK stream of the same kind."
                            );

                        // The dynamic table has capacity 0: the instructions of these streams are ignored, but the
                        // streams are critical, so they are read until the connection ends (and disposed then, below)
                        isCriticalStream = true;
                        preface.Dispose();
                        // Read with a small buffer: CopyToAsync would rent 80 KiB for the life of the connection
                        var ignored = new byte[256];
                        while (
                            await stream.ReadAsync(ignored, cancellationToken).ConfigureAwait(false)
                            > 0
                        ) { }

                        // The end of a QPACK stream is a connection error (RFC 9204, section 4.2), unless it is our own shutdown
                        if (!cancellationToken.IsCancellationRequested)
                            throw new Http3ProtocolException(
                                Http3ErrorCode.ClosedCriticalStream,
                                "The peer closed a QPACK stream."
                            );

                        return;

                    case Http3StreamType.WebTransport:
                    {
                        var sessionId = await ReadSessionIdAsync(stream, cancellationToken)
                            .ConfigureAwait(false);
                        preface.Dispose();
                        keepStream = RouteStream(sessionId, stream);
                        return;
                    }

                    case Http3StreamType.Push:
                        // This endpoint never sends MAX_PUSH_ID, so the server cannot push (RFC 9114, section 4.6)
                        throw new Http3ProtocolException(
                            IsServer ? Http3ErrorCode.StreamCreationError : Http3ErrorCode.IdError,
                            "Unexpected push stream."
                        );

                    default:
                        // Unknown stream types are ignored (RFC 9114, section 6.2)
                        stream.Abort(QuicAbortDirection.Read, Http3ErrorCode.StreamCreationError);
                        return;
                }
            }

            if (type == Http3FrameType.WebTransportStream)
            {
                var sessionId = await ReadSessionIdAsync(stream, cancellationToken)
                    .ConfigureAwait(false);
                preface.Dispose();
                keepStream = RouteStream(sessionId, stream);
                return;
            }

            if (!IsServer)
                throw new Http3ProtocolException(
                    Http3ErrorCode.StreamCreationError,
                    "The server opened a bidirectional stream that is not a WebTransport stream."
                );

            // A request stream: the first integer is the type of its first frame
            reader = new Http3FrameReader(stream, Budget);
            List<QPackField> fields;
            try
            {
                fields = await ReadHeadersAsync(
                        reader,
                        type,
                        cancellationToken,
                        UnexpectedWebTransportStreamErrorCode
                    )
                    .ConfigureAwait(false);
            }
            catch (Http3ProtocolException ex)
                when (ex.ErrorCode
                        is Http3ErrorCode.RequestIncomplete
                            or Http3ErrorCode.MessageError
                )
            {
                stream.Abort(QuicAbortDirection.Both, ex.ErrorCode);
                CloseSessionId(stream.Id);
                return;
            }

            preface.Dispose();

            // The decoded fields are held from here until the application has taken or refused the request (the
            // listener, or the end of the wait below, gives them back): they count in the budget, and the request is one of the
            // few a connection may have waiting. A request that does not fit is answered 503 at once.
            var heldBytes = HeldSize(fields);
            if (!TryReservePendingRequest(heldBytes))
            {
                await WriteRefusalAsync(stream, [new(":status", "503")], cancellationToken)
                    .ConfigureAwait(false);
                stream.Abort(QuicAbortDirection.Read, Http3ErrorCode.NoError);
                CloseSessionId(stream.Id);
                return;
            }

            // A request is not processed before the SETTINGS of the peer arrived (draft-ietf-webtrans-http3, finding F9). The
            // wait ends when they do, or when the connection is closed: the deadline of the SETTINGS is the one of
            // EnforceSettingsDeadlineAsync.
            if (await WaitForPeerSettingsAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                ReleasePendingRequest(heldBytes);
                reader.Release();
                return;
            }

            keepStream = true;
            _onRequest!(this, stream, reader, fields, _peerDrafts);
        }
        catch (QuicException)
            when (preface is { IsExpired: true } && !cancellationToken.IsCancellationRequested)
        {
            // A peer too slow to say what its stream is: the callback of the deadline reset the stream, the connection stays
            WebTransportDiagnostics.Refused("stream-preface-timeout");
            if (stream.Type is QuicStreamType.Bidirectional)
            {
                CloseSessionId(stream.Id);
            }
        }
        catch (Http3ProtocolException ex)
        {
            CloseOnProtocolError(ex);
        }
        catch (QuicException ex)
            when (isCriticalStream
                && ex.QuicError is QuicError.StreamAborted
                && !cancellationToken.IsCancellationRequested
            )
        {
            // A reset of the control stream or of a QPACK stream (RFC 9114, section 6.2.1)
            CloseOnProtocolError(
                new Http3ProtocolException(
                    Http3ErrorCode.ClosedCriticalStream,
                    "The peer reset a critical stream.",
                    ex
                )
            );
        }
        catch (Exception ex) when (IsConnectionEnd(ex) || ex is EndOfStreamException)
        {
            // The stream or the connection was closed
        }
        finally
        {
            preface?.Dispose();
            if (!keepStream)
            {
                reader?.Release();
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task<long> ReadSessionIdAsync(
        QuicStream stream,
        CancellationToken cancellationToken
    )
    {
        var sessionId =
            await VariableLengthInteger.ReadAsync(stream, cancellationToken).ConfigureAwait(false)
            ?? throw new Http3ProtocolException(
                Http3ErrorCode.FrameError,
                "The WebTransport stream ends before its session identifier."
            );

        // The session identifier is the identifier of a client-initiated bidirectional stream (the CONNECT stream)
        if ((sessionId & 0x3) != 0)
            throw new Http3ProtocolException(
                Http3ErrorCode.IdError,
                "Invalid WebTransport session identifier."
            );

        return sessionId;
    }

    // Returns false when the stream was rejected (it is then disposed by the caller)
    private bool RouteStream(long sessionId, QuicStream stream)
    {
        WebTransportSession? session;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(sessionId, out session))
            {
                if (_closedSessionIds.Contains(sessionId))
                {
                    stream.Abort(QuicAbortDirection.Both, Http3ErrorCode.WebTransportSessionGone);
                    return false;
                }

                if (_bufferedStreamCount >= MaxBufferedStreams)
                {
                    stream.Abort(
                        QuicAbortDirection.Both,
                        Http3ErrorCode.WebTransportBufferedStreamRejected
                    );
                    return false;
                }

                if (!_bufferedStreams.TryGetValue(sessionId, out var list))
                {
                    list = [];
                    _bufferedStreams.Add(sessionId, list);
                }

                // The stream waits for its CONNECT request for a limited time (finding F10)
                var entry = new BufferedStream(sessionId, stream);
                entry.Timer = _limits.TimeProvider.CreateTimer(
                    _ => ExpireBufferedStream(entry),
                    null,
                    _limits.BufferedStreamTimeout,
                    Timeout.InfiniteTimeSpan
                );
                list.Add(entry);
                _bufferedStreamCount++;
                return true;
            }
        }

        session.OnIncomingStream(stream);
        return true;
    }

    // The session identifier has no session anymore (the session ended), or will never have one (its CONNECT request was
    // rejected or malformed): the streams buffered for it, and the ones that arrive later, are reset with WT_SESSION_GONE
    public void CloseSessionId(long sessionId)
    {
        List<BufferedStream>? buffered;
        lock (_lock)
        {
            if (_closedSessionIds.Add(sessionId))
            {
                _closedSessionIdOrder.Enqueue(sessionId);
                if (_closedSessionIdOrder.Count > MaxClosedSessionIds)
                {
                    _closedSessionIds.Remove(_closedSessionIdOrder.Dequeue());
                }
            }

            if (_bufferedStreams.Remove(sessionId, out buffered))
            {
                _bufferedStreamCount -= buffered.Count;
            }
        }

        if (buffered is not null)
        {
            foreach (var entry in buffered)
            {
                entry.Timer?.Dispose();
                entry.Stream.Abort(QuicAbortDirection.Both, Http3ErrorCode.WebTransportSessionGone);
                DisposeInObserve(entry.Stream);
            }
        }
    }

    // The timer of a buffered stream ran out: its session never came
    private void ExpireBufferedStream(BufferedStream entry)
    {
        lock (_lock)
        {
            if (!_bufferedStreams.TryGetValue(entry.SessionId, out var list) || !list.Remove(entry))
                return;

            _bufferedStreamCount--;
            if (list.Count == 0)
            {
                _bufferedStreams.Remove(entry.SessionId);
            }
        }

        WebTransportDiagnostics.Refused("buffered-stream-timeout");
        entry.Timer?.Dispose();
        entry.Stream.Abort(
            QuicAbortDirection.Both,
            Http3ErrorCode.WebTransportBufferedStreamRejected
        );
        DisposeInObserve(entry.Stream);
    }

    // A WebTransport stream whose session is not known yet, and the timer that bounds its wait
    private sealed class BufferedStream(long sessionId, QuicStream stream)
    {
        public long SessionId { get; } = sessionId;

        public QuicStream Stream { get; } = stream;

        public ITimer? Timer { get; set; }
    }

    private async Task ReadControlStreamAsync(
        QuicStream stream,
        CancellationToken cancellationToken
    )
    {
        var reader = new Http3FrameReader(stream, Budget);
        try
        {
            await ReadControlFramesAsync(reader, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            reader.Release();
        }
    }

    private async Task ReadControlFramesAsync(
        Http3FrameReader reader,
        CancellationToken cancellationToken
    )
    {
        var first = true;
        // Every control frame after SETTINGS that is not refused up front is charged to the refilling token bucket
        // (see MaxSkippedFrameBytes); refused frames close the connection immediately without charging.
        var budget = new FrameRateBudget(
            _limits.TimeProvider,
            MaxSkippedFrameBytes,
            SkippedFrameRefillBytesPerSecond
        );
        while (true)
        {
            var header = await reader.ReadFrameHeaderAsync(cancellationToken).ConfigureAwait(false);
            if (header is null)
                throw new Http3ProtocolException(
                    Http3ErrorCode.ClosedCriticalStream,
                    "The peer closed its control stream."
                );

            var (type, length) = header.Value;
            if (first)
            {
                if (type != Http3FrameType.Settings)
                    throw new Http3ProtocolException(
                        Http3ErrorCode.MissingSettings,
                        "The first frame of the control stream is not SETTINGS."
                    );

                var payload = await reader
                    .ReadPayloadAsync(length, MaxSettingsPayloadSize, cancellationToken)
                    .ConfigureAwait(false);
                var settings = Http3Settings.Parse(payload);
                _peerDrafts = WebTransportDraftProfiles.Announced(settings, _limits.Drafts);
                _sessionLimit = WebTransportDraftProfiles.SessionLimit(
                    _peerDrafts,
                    _limits.MaxSessions
                );
                _peerSettings.TrySetResult(settings);
                first = false;
                continue;
            }

            if (
                type
                    is Http3FrameType.Data
                        or Http3FrameType.Headers
                        or Http3FrameType.PushPromise
                        or Http3FrameType.Settings
                || (type == Http3FrameType.MaxPushId && !IsServer)
                || Http3FrameType.IsReservedHttp2Type(type)
            )
                throw new Http3ProtocolException(
                    Http3ErrorCode.FrameUnexpected,
                    $"Unexpected frame 0x{type:X} on the control stream."
                );

            if (type == Http3FrameType.WebTransportStream)
                throw new Http3ProtocolException(
                    UnexpectedWebTransportStreamErrorCode,
                    "Unexpected WEBTRANSPORT_STREAM frame on the control stream."
                );

            if (
                type
                    is Http3FrameType.GoAway
                        or Http3FrameType.MaxPushId
                        or Http3FrameType.CancelPush
                && length is < 1 or > 8
            )
                throw new Http3ProtocolException(
                    Http3ErrorCode.FrameError,
                    $"The 0x{type:X} frame is not one variable-length integer."
                );

            if (!budget.TryConsume(length, FrameHeaderCost))
            {
                WebTransportDiagnostics.Refused("control-frames");
                throw new Http3ProtocolException(
                    Http3ErrorCode.ExcessiveLoad,
                    "Too many frames on the control stream."
                );
            }

            switch (type)
            {
                case Http3FrameType.GoAway:
                {
                    // The payload is one variable-length integer (RFC 9114, section 7.2.6), and the identifiers of the
                    // successive GOAWAY frames do not grow (section 5.2). The GOAWAY of a server names the first request
                    // stream of the client it will not process, a multiple of four; the GOAWAY of a client names a push, so
                    // that rule is not asked of it.
                    var goAwayId = await ReadIntegerFrameAsync(
                            reader,
                            length,
                            "GOAWAY",
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    if (!IsServer && (goAwayId & 0x3) != 0)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.IdError,
                            "The identifier of a GOAWAY frame is not a request stream of the client."
                        );

                    if (goAwayId > _lastGoAwayId)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.IdError,
                            "The identifier of a GOAWAY frame is larger than the one before."
                        );

                    _lastGoAwayId = goAwayId;

                    // The sessions of a client drain when its server says it is going away; a client has no sessions here
                    if (!IsServer)
                    {
                        WebTransportSession[] sessions;
                        lock (_lock)
                        {
                            sessions = [.. _sessions.Values];
                        }

                        foreach (var session in sessions)
                        {
                            session.OnDrain();
                        }
                    }

                    break;
                }

                case Http3FrameType.MaxPushId:
                {
                    // Only a client sends it (RFC 9114, section 7.2.7), and the maximum does not decrease
                    var maxPushId = await ReadIntegerFrameAsync(
                            reader,
                            length,
                            "MAX_PUSH_ID",
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    if (maxPushId < _maxPushId)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.IdError,
                            "MAX_PUSH_ID decreased."
                        );

                    _maxPushId = maxPushId;
                    break;
                }

                case Http3FrameType.CancelPush:
                {
                    // This endpoint never pushes (RFC 9114, section 7.2.3): a push identifier is valid only up to the maximum a
                    // client sent, and a client is never sent one
                    var pushId = await ReadIntegerFrameAsync(
                            reader,
                            length,
                            "CANCEL_PUSH",
                            cancellationToken
                        )
                        .ConfigureAwait(false);
                    if (pushId > _maxPushId)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.IdError,
                            "CANCEL_PUSH names a push beyond the maximum push identifier."
                        );

                    break;
                }

                default:
                    await reader.SkipAsync(length, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    // The payload of a frame that is one variable-length integer, and nothing else (length 1..8 already checked)
    private static async Task<long> ReadIntegerFrameAsync(
        Http3FrameReader reader,
        long length,
        string frame,
        CancellationToken cancellationToken
    )
    {
        var payload = await reader
            .ReadPayloadAsync(length, 8, cancellationToken)
            .ConfigureAwait(false);
        if (
            !VariableLengthInteger.TryRead(payload, out var value, out var read)
            || read != payload.Length
        )
            throw new Http3ProtocolException(
                Http3ErrorCode.FrameError,
                $"The {frame} frame is not one variable-length integer."
            );

        return value;
    }

    private async Task ReceiveDatagramsAsync()
    {
        try
        {
            // The QUIC layer drops a datagram longer than DatagramMaxReceiveLength, so this buffer always holds the next one
            var buffer = new byte[MaxDatagramReceiveLength];
            while (true)
            {
                var received = await Quic.ReceiveDatagramAsync(buffer, _disposeCancellation.Token)
                    .ConfigureAwait(false);
                var datagram = buffer.AsMemory(0, received);

                // An HTTP datagram starts with the quarter stream identifier of its request (RFC 9297, section 2.1)
                if (
                    !VariableLengthInteger.TryRead(
                        datagram.Span,
                        out var quarterStreamId,
                        out var length
                    )
                    || quarterStreamId > VariableLengthInteger.MaxValue / 4
                )
                {
                    CloseOnProtocolError(
                        new Http3ProtocolException(
                            Http3ErrorCode.DatagramError,
                            "Invalid HTTP datagram."
                        )
                    );
                    return;
                }

                WebTransportSession? session;
                lock (_lock)
                {
                    _sessions.TryGetValue(quarterStreamId * 4, out session);
                }

                // A datagram of an unknown session is dropped; the buffer is reused, so the session gets a copy
                session?.OnDatagram(datagram[length..].ToArray());
            }
        }
        catch (Exception ex) when (IsConnectionEnd(ex)) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        await _disposeCancellation.CancelAsync().ConfigureAwait(false);
        await Quic.DisposeAsync().ConfigureAwait(false);
        if (_controlStream is not null)
        {
            await _controlStream.DisposeAsync().ConfigureAwait(false);
        }

        OnConnectionClosed(new ObjectDisposedException(nameof(Http3Connection)));
        _disposeCancellation.Dispose();
    }
}

// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/Http3Connection.cs.
// See THIRD-PARTY-NOTICES.md.
using OpenTransport.Quic;

namespace OpenTransport.WebTransport.Http3;

// The HTTP/3 layer of a QUIC connection, reduced to what WebTransport needs (RFC 9114, draft-ietf-webtrans-http3): the
// control streams and their SETTINGS, the QPACK streams (ignored: the dynamic table has capacity 0), the CONNECT
// requests, and the routing of the WebTransport streams and datagrams to their session.
internal sealed class Http3Connection : IAsyncDisposable
{
    public const int MaxFieldSectionSize = 64 * 1024;

    // The largest datagram this endpoint accepts, on QUIC and in a DATAGRAM capsule: msquic sends packets of at most 1,500
    // bytes, so no QUIC datagram is longer; a longer capsule payload is dropped as a datagram too large for the path
    // (RFC 9297, section 3.5: a receiver may drop it)
    public const int MaxDatagramLength = 1500;

    // The QUIC layer accepts zero (its default), a positive time and Timeout.InfiniteTimeSpan (idle timeout off), and no other
    // negative value; the same rule here, so a refused option costs no connection
    public static void ThrowIfInvalidIdleTimeout(TimeSpan idleTimeout)
    {
        if (idleTimeout < TimeSpan.Zero && idleTimeout != Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(
                nameof(idleTimeout),
                idleTimeout,
                "The idle timeout is zero, positive or Timeout.InfiniteTimeSpan."
            );
    }

    // The streams that reference a session this endpoint does not know yet (the CONNECT request is not processed yet)
    private const int MaxBufferedStreams = 32;

    private readonly TaskCompletionSource<Http3Settings> _peerSettings = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<long, WebTransportSession> _sessions = [];
    private readonly Dictionary<long, List<QuicStream>> _bufferedStreams = [];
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
        List<QPackField>
    >? _onRequest;
    private int _bufferedStreamCount;
    private int _hasPeerControlStream;
    private int _hasPeerQPackEncoderStream;
    private int _hasPeerQPackDecoderStream;
    private long _lastGoAwayId = VariableLengthInteger.MaxValue;
    private QuicStream? _controlStream;
    private Exception? _closeException;
    private readonly int _maxSessions;
    private int _disposed;

    // maxSessions is the number of sessions the peer can open on the connection (SETTINGS_WEBTRANSPORT_MAX_SESSIONS)
    public Http3Connection(
        QuicConnection connection,
        Action<Http3Connection, QuicStream, Http3FrameReader, List<QPackField>>? onRequest,
        int maxSessions
    )
    {
        Quic = connection;
        _onRequest = onRequest;
        _maxSessions = maxSessions;
    }

    public QuicConnection Quic { get; }

    public bool IsServer => _onRequest is not null;

    public Task<Http3Settings> PeerSettings => _peerSettings.Task;

    public Exception? CloseException => _closeException;

    // Completes when the QUIC connection ended (System.Net.Quic has no Closed task: the end of the inbound stream loop is the signal)
    public Task Closed => _closed.Task;

    // The datagram members of the QUIC connection are used here only (the migration to a System.Net.Quic datagram API
    // changes this file, and the two places that switch datagram receive on in the connection options)
    public int MaxDatagramSendLength => Quic.DatagramMaxSendLength;

    public void SendDatagram(ReadOnlySpan<byte> datagram) => Quic.SendDatagram(datagram);

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _controlStream = await Quic.OpenOutboundStreamAsync(
                QuicStreamType.Unidirectional,
                cancellationToken
            )
            .ConfigureAwait(false);
        var settings = Http3Settings.EncodeLocalSettings(MaxFieldSectionSize, _maxSessions);
        var buffer = new byte[1 + settings.Length];
        buffer[0] = (byte)Http3StreamType.Control;
        settings.CopyTo(buffer, 1);

        // The control stream stays open for the lifetime of the connection: closing it is a connection error
        await _controlStream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);

        _ = AcceptStreamsAsync();
        _ = ReceiveDatagramsAsync();
    }

    public void RegisterSession(WebTransportSession session)
    {
        List<QuicStream>? buffered;
        lock (_lock)
        {
            _sessions[session.SessionId] = session;
            if (_bufferedStreams.Remove(session.SessionId, out buffered))
            {
                _bufferedStreamCount -= buffered.Count;
            }
        }

        if (buffered is not null)
        {
            foreach (var stream in buffered)
            {
                session.OnIncomingStream(stream);
            }
        }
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

    // Reads the frames of a request or response up to its HEADERS frame (RFC 9114, section 4.1)
    public static async Task<List<QPackField>> ReadHeadersAsync(
        Http3FrameReader reader,
        long? firstFrameType,
        CancellationToken cancellationToken
    )
    {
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

                default:
                    if (Http3FrameType.IsReservedHttp2Type(type))
                        throw new Http3ProtocolException(
                            Http3ErrorCode.FrameUnexpected,
                            $"Unexpected frame 0x{type:X}."
                        );

                    // Unknown frame types are ignored (RFC 9114, section 9)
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
        catch (ObjectDisposedException) { }
    }

    private void CloseOnProtocolError(Http3ProtocolException exception)
    {
        _closeException ??= exception;
        _ = CloseAsync(exception.ErrorCode).AsTask();
    }

    private async Task AcceptStreamsAsync()
    {
        try
        {
            while (true)
            {
                var stream = await Quic.AcceptInboundStreamAsync(_disposeCancellation.Token)
                    .ConfigureAwait(false);
                _ = HandleInboundStreamAsync(stream);
            }
        }
        catch (Exception ex)
            when (ex is QuicException or OperationCanceledException or ObjectDisposedException)
        {
            OnConnectionClosed(ex);
        }
    }

    private void OnConnectionClosed(Exception exception)
    {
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
        List<QuicStream> buffered = [];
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

        foreach (var stream in buffered)
        {
            _ = stream.DisposeAsync().AsTask();
        }
    }

    private async Task HandleInboundStreamAsync(QuicStream stream)
    {
        var cancellationToken = _disposeCancellation.Token;
        var keepStream = false;
        var isCriticalStream = false;
        try
        {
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

                        keepStream = true;
                        isCriticalStream = true;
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
                        // streams are critical, so they are read until the connection ends
                        keepStream = true;
                        isCriticalStream = true;
                        await stream
                            .CopyToAsync(Stream.Null, cancellationToken)
                            .ConfigureAwait(false);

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
                keepStream = RouteStream(sessionId, stream);
                return;
            }

            if (!IsServer)
                throw new Http3ProtocolException(
                    Http3ErrorCode.StreamCreationError,
                    "The server opened a bidirectional stream that is not a WebTransport stream."
                );

            // A request stream: the first integer is the type of its first frame
            var reader = new Http3FrameReader(stream);
            List<QPackField> fields;
            try
            {
                fields = await ReadHeadersAsync(reader, type, cancellationToken)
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

            keepStream = true;
            _onRequest!(this, stream, reader, fields);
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
        catch (Exception ex)
            when (ex
                    is QuicException
                        or OperationCanceledException
                        or ObjectDisposedException
                        or EndOfStreamException
            )
        {
            // The stream or the connection was closed
        }
        finally
        {
            if (!keepStream)
            {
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

                list.Add(stream);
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
        List<QuicStream>? buffered;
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
            foreach (var stream in buffered)
            {
                stream.Abort(QuicAbortDirection.Both, Http3ErrorCode.WebTransportSessionGone);
                _ = stream.DisposeAsync().AsTask();
            }
        }
    }

    private async Task ReadControlStreamAsync(
        QuicStream stream,
        CancellationToken cancellationToken
    )
    {
        var reader = new Http3FrameReader(stream);
        var first = true;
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
                    .ReadPayloadAsync(length, MaxFieldSectionSize, cancellationToken)
                    .ConfigureAwait(false);
                _peerSettings.TrySetResult(Http3Settings.Parse(payload));
                first = false;
                continue;
            }

            switch (type)
            {
                case Http3FrameType.GoAway:
                {
                    // The payload is one variable-length integer (RFC 9114, section 7.2.6), and the identifiers
                    // of the successive GOAWAY frames do not grow (section 5.2)
                    var payload = await reader
                        .ReadPayloadAsync(length, 8, cancellationToken)
                        .ConfigureAwait(false);
                    if (
                        !VariableLengthInteger.TryRead(
                            payload,
                            out var goAwayId,
                            out var goAwayLength
                        )
                        || goAwayLength != payload.Length
                    )
                        throw new Http3ProtocolException(
                            Http3ErrorCode.FrameError,
                            "The GOAWAY frame is not one variable-length integer."
                        );

                    if (goAwayId > _lastGoAwayId)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.IdError,
                            "The identifier of a GOAWAY frame is larger than the one before."
                        );

                    _lastGoAwayId = goAwayId;
                    WebTransportSession[] sessions;
                    lock (_lock)
                    {
                        sessions = [.. _sessions.Values];
                    }

                    foreach (var session in sessions)
                    {
                        session.OnDrain();
                    }

                    break;
                }

                case Http3FrameType.Data:
                case Http3FrameType.Headers:
                case Http3FrameType.PushPromise:
                case Http3FrameType.Settings:
                case Http3FrameType.WebTransportStream:
                    throw new Http3ProtocolException(
                        Http3ErrorCode.FrameUnexpected,
                        $"Unexpected frame 0x{type:X} on the control stream."
                    );

                default:
                    if (Http3FrameType.IsReservedHttp2Type(type))
                        throw new Http3ProtocolException(
                            Http3ErrorCode.FrameUnexpected,
                            $"Unexpected frame 0x{type:X} on the control stream."
                        );

                    await reader.SkipAsync(length, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    private async Task ReceiveDatagramsAsync()
    {
        try
        {
            // A buffer of ushort.MaxValue bytes always holds the next datagram (the maximum the QUIC layer advertises)
            var buffer = new byte[ushort.MaxValue];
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
        catch (Exception ex)
            when (ex is QuicException or OperationCanceledException or ObjectDisposedException) { }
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

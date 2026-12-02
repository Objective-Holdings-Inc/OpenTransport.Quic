// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportListener.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading.Channels;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport;

/// <summary>Listens for WebTransport sessions over HTTP/3.</summary>
/// <remarks>
/// The listener accepts the QUIC connections and their WebTransport CONNECT requests. The other requests are answered
/// with a 501 response. A connection can carry several sessions.
/// </remarks>
public sealed class WebTransportListener : IAsyncDisposable
{
    private readonly QuicListener _listener;

    private readonly Func<CancellationToken, ValueTask<QuicConnection>> _accept;
    private readonly Http3Limits _limits;
    private readonly int _maxConnections;
    private readonly int _maxConnectionsPerAddress;
    private readonly int _datagramQueueCapacity;
    private readonly int _datagramQueueMaxBytes;
    private readonly int _pendingStreamCapacity;
    private readonly Channel<WebTransportSessionRequest> _requests;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly Lock _lock = new();
    private readonly List<Http3Connection> _connections = [];
    private int _disposed;

    // The options are copied here: a change to the options object after ListenAsync has no effect (finding F17)
    private WebTransportListener(
        QuicListener listener,
        WebTransportListenerOptions options,
        Http3Limits limits,
        Func<CancellationToken, ValueTask<QuicConnection>> accept
    )
    {
        _listener = listener;
        _accept = accept;
        _limits = limits;
        _maxConnections = options.MaxConnections;
        _maxConnectionsPerAddress = options.MaxConnectionsPerAddress;
        _datagramQueueCapacity = options.ReceivedDatagramQueueCapacity;
        _datagramQueueMaxBytes = options.ReceivedDatagramQueueMaxBytes;
        _pendingStreamCapacity = options.MaxPendingIncomingStreams;

        // A request nobody accepts is not held for ever: when the queue is full the request is answered with 503
        _requests = Channel.CreateBounded<WebTransportSessionRequest>(
            new BoundedChannelOptions(options.MaxPendingRequests)
            {
                FullMode = BoundedChannelFullMode.Wait,
            }
        );
        ObserveAcceptLoop(AcceptConnectionsAsync());
    }

    // The bytes the connections of the listener hold for their peers right now (the sum of their budgets)
    internal long InFlightBytes
    {
        get
        {
            lock (_lock)
            {
                return _connections.Sum(connection => connection.Budget.Used);
            }
        }
    }

    /// <summary>Gets the address the listener listens on.</summary>
    public IPEndPoint LocalEndPoint => _listener.LocalEndPoint;

    /// <summary>Starts listening.</summary>
    /// <exception cref="PlatformNotSupportedException">QUIC is not available.</exception>
    public static ValueTask<WebTransportListener> ListenAsync(
        WebTransportListenerOptions options,
        CancellationToken cancellationToken = default
    ) => ListenAsync(options, decorateAccept: null, cancellationToken);

    // The accept of QUIC connections can be wrapped by a caller inside the assembly, so the tests can make a handshake end with
    // the exceptions the QUIC layer queues for it
    internal static async ValueTask<WebTransportListener> ListenAsync(
        WebTransportListenerOptions options,
        Func<
            Func<CancellationToken, ValueTask<QuicConnection>>,
            Func<CancellationToken, ValueTask<QuicConnection>>
        >? decorateAccept,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.ServerCertificate is null)
            throw new ArgumentException(
                $"{nameof(WebTransportListenerOptions.ServerCertificate)} is required.",
                nameof(options)
            );

        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxPendingRequests, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxPendingIncomingStreams, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ReceivedDatagramQueueCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.ReceivedDatagramQueueMaxBytes,
            WebTransportSession.MinDatagramQueueMaxBytes
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxIncomingStreams, 1);
        Http3Connection.ThrowIfInvalidIdleTimeout(options.IdleTimeout);
        Http3Connection.ThrowIfInvalidKeepAliveInterval(options.KeepAliveInterval);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.MaxIncomingStreams,
            ushort.MaxValue - 3
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxConnections, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxConnectionsPerAddress);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.MaxSessionsPerConnection,
            options.MaxIncomingStreams
        );
        var limits = Http3Limits.Create(
            options.TimeProvider,
            options.SettingsTimeout,
            options.StreamPrefaceTimeout,
            options.BufferedStreamTimeout,
            options.CapsuleReadTimeout,
            options.NoSessionTimeout,
            options.MaxSessionsPerConnection,
            options.MaxPendingRequestsPerConnection,
            options.MaxStreamsPerSession,
            options.MaxConnectionMemory,
            WebTransportDraftProfiles.Resolve(options.Drafts, nameof(options))
        );

        var connectionOptions = new QuicServerConnectionOptions
        {
            DatagramReceiveEnabled = true,
            MaxInboundBidirectionalStreams = options.MaxIncomingStreams,
            MaxInboundUnidirectionalStreams = Math.Min(
                ushort.MaxValue,
                options.MaxIncomingStreams + 3
            ),
            IdleTimeout = options.IdleTimeout,
            KeepAliveInterval = options.KeepAliveInterval,
            DefaultCloseErrorCode = Http3ErrorCode.NoError,
            DefaultStreamErrorCode = Http3ErrorCode.WebTransportSessionGone,
            DatagramMaxReceiveLength = Http3Connection.MaxDatagramReceiveLength,
            ServerAuthenticationOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = options.ServerCertificate,
                ApplicationProtocols = [SslApplicationProtocol.Http3],
            },
        };

        var listenerOptions = new QuicListenerOptions
        {
            ListenEndPoint = options.ListenEndPoint,
            ApplicationProtocols = [SslApplicationProtocol.Http3],
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(connectionOptions),
        };
        var listener = await QuicListener
            .ListenAsync(listenerOptions, cancellationToken)
            .ConfigureAwait(false);
        Func<CancellationToken, ValueTask<QuicConnection>> accept = listener.AcceptConnectionAsync;
        return new WebTransportListener(
            listener,
            options,
            limits,
            decorateAccept is null ? accept : decorateAccept(accept)
        );
    }

    /// <summary>Waits for the next WebTransport CONNECT request.</summary>
    /// <exception cref="ObjectDisposedException">The listener is disposed.</exception>
    /// <exception cref="WebTransportException">The listener stopped accepting connections because of an unexpected error: see the inner exception.</exception>
    public async ValueTask<WebTransportSessionRequest> AcceptAsync(
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        try
        {
            var request = await _requests.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            request.OnDequeued();
            return request;
        }
        catch (ChannelClosedException ex) when (ex.InnerException is { } inner)
        {
            throw new WebTransportException(
                WebTransportError.ConnectionFailed,
                "The listener stopped accepting connections.",
                inner
            );
        }
        catch (ChannelClosedException ex)
        {
            throw new ObjectDisposedException(GetType().FullName, ex);
        }
    }

    // The accept loop is a task nobody awaits (finding F14): an exception it ends with is reported to AcceptAsync
    private void ObserveAcceptLoop(Task task) =>
        _ = task.ContinueWith(
            static (completed, state) =>
                ((WebTransportListener)state!).OnAcceptLoopFault(
                    completed.Exception!.InnerException!
                ),
            this,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );

    private void OnAcceptLoopFault(Exception exception)
    {
        WebTransportDiagnostics.Unexpected(exception.GetType().Name);
        _requests.Writer.TryComplete(exception);
    }

    // While the listener is not disposed, whatever AcceptConnectionAsync throws is the outcome of one handshake: the QUIC layer
    // queues the exception of each failed handshake as it is (a SocketException for an unreachable peer, an
    // OperationCanceledException when the handshake timeout and the shutdown of the connection race, an AuthenticationException,
    // a QuicException) and has already disposed that connection. It is counted, with the name of its type as the only tag, and
    // the loop goes on at once, because each failure holds one place of the QUIC backlog until it is taken; it ends only when the
    // listener is disposed (finding F19). It cannot spin: the accept waits while the queue is empty, and every exception is a
    // handshake that has been paid for already.
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The exception is the outcome of one handshake, which the QUIC layer queued for the accept; it is counted, and the listener must go on whatever its type."
    )]
    private async Task AcceptConnectionsAsync()
    {
        while (true)
        {
            QuicConnection quic;
            try
            {
                quic = await _accept(_disposeCancellation.Token).ConfigureAwait(false);
            }
            catch (Exception) when (_disposeCancellation.IsCancellationRequested || _disposed != 0)
            {
                return;
            }
            catch (Exception ex)
            {
                WebTransportDiagnostics.Dropped("handshake-" + ex.GetType().Name);

                continue;
            }

            var connection = new Http3Connection(quic, _limits, OnRequest);
            connection.Observe(ServeConnectionAsync(connection));
        }
    }

    private async Task ServeConnectionAsync(Http3Connection connection)
    {
        string? refusal = null;
        lock (_lock)
        {
            if (_disposed != 0)
            {
                connection.Observe(connection.DisposeAsync().AsTask());
                return;
            }

            if (_connections.Count >= _maxConnections)
            {
                refusal = "connections";
            }
            else if (
                _maxConnectionsPerAddress > 0
                && CountConnectionsOfAddress(connection) >= _maxConnectionsPerAddress
            )
            {
                refusal = "connections-per-address";
            }
            else
            {
                _connections.Add(connection);
            }
        }

        if (refusal is not null)
        {
            // The listener serves as many connections as it was told to: this one is told why it is closed
            WebTransportDiagnostics.Refused(refusal);
            try
            {
                await connection.CloseAsync(Http3ErrorCode.ExcessiveLoad).ConfigureAwait(false);
            }
            catch (QuicException)
            {
                WebTransportDiagnostics.Dropped("close-refused-connection");
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            return;
        }

        // The place of the connection is given back on every path out of here, so an exception nobody expects cannot lock the
        // listener out one place at a time (finding N3 of round 2)
        try
        {
            await connection.StartAsync(_disposeCancellation.Token).ConfigureAwait(false);
            await connection.Closed.ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is QuicException or OperationCanceledException or ObjectDisposedException)
        {
            WebTransportDiagnostics.Dropped("serve-connection");
        }
        finally
        {
            lock (_lock)
            {
                _connections.Remove(connection);
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The connections this listener serves that come from the address of this one (an IPv4 address mapped into IPv6 is the same
    // address); the caller holds the lock
    private int CountConnectionsOfAddress(Http3Connection connection)
    {
        var address = connection.Quic.RemoteEndPoint?.Address;
        if (address is null)
            return 0;

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        var count = 0;
        foreach (var other in _connections)
        {
            var otherAddress = other.Quic.RemoteEndPoint?.Address;
            if (otherAddress is not null)
            {
                otherAddress = otherAddress.IsIPv4MappedToIPv6
                    ? otherAddress.MapToIPv4()
                    : otherAddress;
                if (otherAddress.Equals(address))
                    count++;
            }
        }

        return count;
    }

    private void OnRequest(
        Http3Connection connection,
        QuicStream stream,
        Http3FrameReader reader,
        List<QPackField> fields,
        IReadOnlyList<WebTransportDraftProfile> peerDrafts
    )
    {
        connection.Observe(HandleRequestAsync(connection, stream, reader, fields, peerDrafts));
    }

    private async Task HandleRequestAsync(
        Http3Connection connection,
        QuicStream stream,
        Http3FrameReader reader,
        List<QPackField> fields,
        IReadOnlyList<WebTransportDraftProfile> peerDrafts
    )
    {
        string? method = null;
        string? protocol = null;
        WebTransportDraftProfile? draft = null;
        string? scheme = null;
        string? authority = null;
        string? path = null;
        var headers = new List<KeyValuePair<string, string>>();
        var heldBytes = Http3Connection.HeldSize(fields);
        var valid = true;
        var pseudoHeadersEnded = false;
        foreach (var field in fields)
        {
            // Names are lowercase tokens, values hold no NUL, CR or LF, connection-specific fields are refused (RFC 9114,
            // sections 4.2 and 10.3), and the pseudo-headers come first (section 4.3)
            if (!Http3FieldValidation.IsValid(field))
            {
                valid = false;
                break;
            }

            if (field.Name is [':', ..])
            {
                if (pseudoHeadersEnded)
                {
                    valid = false;
                    break;
                }

                switch (field.Name)
                {
                    case ":method" when method is null:
                        method = field.Value;
                        break;
                    case ":protocol" when protocol is null:
                        protocol = field.Value;
                        break;
                    case ":scheme" when scheme is null:
                        scheme = field.Value;
                        break;
                    case ":authority" when authority is null:
                        authority = field.Value;
                        break;
                    case ":path" when path is null:
                        path = field.Value;
                        break;
                    default:
                        valid = false;
                        break;
                }
            }
            else
            {
                pseudoHeadersEnded = true;

                // The fields an application reads as one value are not repeated: a proxy and the application would pick
                // different ones (review finding N5)
                if (
                    field.Name
                        is "host"
                            or "origin"
                            or "wt-available-protocols"
                            or WebTransportDraftProfiles.RequestHeaderName
                    && headers.Exists(header => header.Key == field.Name)
                )
                {
                    valid = false;
                    break;
                }

                headers.Add(KeyValuePair.Create(field.Name, field.Value));
            }
        }

        // RFC 9114 section 4.3.1: the path starts with a slash, the authority is a host and a port, and a host field says the
        // same as the authority
        if (
            valid
            && (
                path is { Length: > 0 } && path[0] != '/'
                || authority is { Length: > 0 } && !Http3FieldValidation.IsValidAuthority(authority)
                || headers.Exists(header =>
                    header.Key == "host" && authority is not null && header.Value != authority
                )
            )
        )
        {
            valid = false;
        }

        // The draft-02 request header says 1 or it is not a header of this protocol (matrix section 2, row 02)
        var draftHeader = headers
            .FirstOrDefault(header => header.Key == WebTransportDraftProfiles.RequestHeaderName)
            .Value;
        if (draftHeader is not null && draftHeader != WebTransportDraftProfiles.RequestHeaderValue)
        {
            valid = false;
        }

        // The protocols the client offers: as many and as long as a client of this library offers them, no more (the field is
        // at most a field section, and each protocol would be a string of its own)
        var protocolsHeader = headers
            .FirstOrDefault(header => header.Key == "wt-available-protocols")
            .Value;
        var protocols = protocolsHeader is null
            ? []
            : StructuredFieldStrings.ParseList(protocolsHeader) ?? [];
        if (
            protocols.Count > WebTransportSession.MaxProtocols
            || protocols.Exists(p => p.Length > WebTransportSession.MaxProtocolLength)
        )
        {
            valid = false;
        }

        try
        {
            // A request that does not open a session (malformed, or not WebTransport): the streams that reference it are rejected
            if (!valid || method is null)
            {
                connection.CloseSessionId(stream.Id);
                connection.ReleasePendingRequest(heldBytes);
                stream.Abort(QuicAbortDirection.Both, Http3ErrorCode.MessageError);
                reader.Release();
                await stream.DisposeAsync().ConfigureAwait(false);
                return;
            }

            // The listener serves WebTransport only, and only to a peer whose SETTINGS announce a draft this listener speaks and whose
            // request has the shape of that draft (matrix section 6, rules 2 and 4)
            var isWebTransportConnect =
                method == "CONNECT" && protocol is "webtransport" or "webtransport-h3";
            draft = isWebTransportConnect
                ? WebTransportDraftProfiles.Select(peerDrafts, protocol, draftHeader is not null)
                : null;
            if (
                draft is null
                || scheme != "https"
                || string.IsNullOrEmpty(authority)
                || string.IsNullOrEmpty(path)
            )
            {
                if (isWebTransportConnect && draft is null)
                {
                    WebTransportDiagnostics.Refused(
                        peerDrafts.Count == 0 ? "no-draft" : "draft-mismatch"
                    );
                }

                connection.CloseSessionId(stream.Id);
                connection.ReleasePendingRequest(heldBytes);
                var status = isWebTransportConnect ? "400" : "501";
                await Http3Connection
                    .WriteHeadersAsync(
                        stream,
                        [new(":status", status)],
                        completeWrites: true,
                        _disposeCancellation.Token
                    )
                    .ConfigureAwait(false);
                stream.Abort(QuicAbortDirection.Read, Http3ErrorCode.NoError);
                reader.Release();
                await stream.DisposeAsync().ConfigureAwait(false);
                return;
            }
        }
        catch (Exception ex)
            when (ex is QuicException or OperationCanceledException or ObjectDisposedException)
        {
            // The client is gone before it was answered
            WebTransportDiagnostics.Dropped("answer-request");
            connection.ReleasePendingRequest(heldBytes);
            reader.Release();
            await stream.DisposeAsync().ConfigureAwait(false);
            return;
        }

        var session = new WebTransportSession(
            connection,
            stream,
            reader,
            draft!.Draft,
            _datagramQueueCapacity,
            _datagramQueueMaxBytes,
            _pendingStreamCapacity,
            ownsConnection: false
        );
        var request = new WebTransportSessionRequest(
            session,
            stream,
            headers,
            authority,
            path,
            protocols,
            connection.Quic.RemoteEndPoint,
            heldBytes,
            echoDraftHeader: draftHeader is not null
        );

        // The caps: the sessions the SETTINGS allowed, the requests this connection may have waiting, the memory it may hold
        // for them, and the queue of the listener. A request that goes past one is answered with 503.
        if (!connection.RegisterSession(session))
        {
            request.OnDequeued();
            await request.RejectAsync(503).ConfigureAwait(false);
            return;
        }

        if (!_requests.Writer.TryWrite(request))
        {
            request.OnDequeued();
            await request.RejectAsync(503).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        await _disposeCancellation.CancelAsync().ConfigureAwait(false);
        _requests.Writer.TryComplete();
        await _listener.DisposeAsync().ConfigureAwait(false);
        Http3Connection[] connections;
        lock (_lock)
        {
            connections = [.. _connections];
            _connections.Clear();
        }

        foreach (var connection in connections)
        {
            await connection.CloseAsync(Http3ErrorCode.NoError).ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        while (_requests.Reader.TryRead(out var request))
        {
            request.OnDequeued();
            try
            {
                await request.RejectAsync(503).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // The application answered the request before the listener was disposed
                WebTransportDiagnostics.Dropped("reject-pending-request");
            }
        }

        _disposeCancellation.Dispose();
    }
}

// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportListener.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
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
    // The options of the QUIC connections: one object for all of them with a fixed certificate, or made for each connection from its
    // ClientHello with a certificate selector; exactly one of the two is set
    private readonly QuicServerConnectionOptions? _connectionOptions;
    private readonly Func<
        SslClientHelloInfo,
        QuicServerConnectionOptions
    >? _selectConnectionOptions;
    private readonly Http3Limits _limits;
    private readonly int _maxConnections;
    private readonly int _maxConnectionsPerAddress;
    private readonly int _maxHandshakesPerAddress;
    private readonly int _datagramQueueCapacity;
    private readonly int _datagramQueueMaxBytes;
    private readonly int _pendingStreamCapacity;
    private readonly Channel<WebTransportSessionRequest> _requests;
    private readonly CancellationTokenSource _disposeCancellation = new();

    // Guards the counts below; it is taken on msquic threads (the end of a handshake), so nothing under it may call into
    // msquic or wait for one of its threads: no close or dispose of a connection
    private readonly Lock _lock = new();

    // The connections served, each with the key of its address (computed once, when it is added); the counts of those keys
    private readonly Dictionary<Http3Connection, IPAddress> _connections = [];
    private readonly Dictionary<IPAddress, int> _connectionsPerAddress = [];

    // The QUIC handshakes in progress, from the connection options callback until the accept loop takes the connection or the
    // handshake ends, and their number per remote address; under _lock (issue OpenTransport.Quic-archive#3)
    private readonly Dictionary<QuicConnection, IPAddress> _handshakes = [];
    private readonly Dictionary<IPAddress, int> _handshakesPerAddress = [];

    // Set once by ListenAsync before the accept loop starts, so `null!` is never read: the options callback of the QUIC listener is
    // a method of this object, so this object exists before the QUIC listener does. The callback uses neither field (issue #21)
    private QuicListener _listener = null!;
    private Func<CancellationToken, ValueTask<QuicConnection>> _accept = null!;
    private int _disposed;

    // The options are copied here: a change to the options object after ListenAsync has no effect (finding F17)
    private WebTransportListener(
        WebTransportListenerOptions options,
        Http3Limits limits,
        QuicServerConnectionOptions? connectionOptions,
        Func<SslClientHelloInfo, QuicServerConnectionOptions>? selectConnectionOptions
    )
    {
        _connectionOptions = connectionOptions;
        _selectConnectionOptions = selectConnectionOptions;
        _limits = limits;
        _maxConnections = options.MaxConnections;
        _maxConnectionsPerAddress = options.MaxConnectionsPerAddress;
        _maxHandshakesPerAddress = options.MaxHandshakesPerAddress;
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
    }

    // The options of the QUIC connections the listener accepts (a listener with a certificate selector makes them for each connection)
    internal QuicServerConnectionOptions ConnectionOptions =>
        _connectionOptions
        ?? throw new InvalidOperationException(
            "The listener has a certificate selector: its connection options are made for each connection."
        );

    // The places of the QUIC accept backlog that are taken now: handshakes in progress and results the accept loop has not read yet
    internal int BacklogPlacesInUse => _listener.PendingConnections;

    // The QUIC handshakes in progress (issue OpenTransport.Quic-archive#3)
    internal int HandshakesInFlight
    {
        get
        {
            lock (_lock)
            {
                return _handshakes.Count;
            }
        }
    }

    // The connections the listener serves now: the ones that count in MaxConnections and in MaxConnectionsPerAddress
    internal int ConnectionsServed
    {
        get
        {
            lock (_lock)
            {
                return _connections.Count;
            }
        }
    }

    // The bytes the connections of the listener hold for their peers right now (the sum of their budgets)
    internal long InFlightBytes
    {
        get
        {
            lock (_lock)
            {
                return _connections.Keys.Sum(connection => connection.Budget.Used);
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
        if (options.ServerCertificate is null == options.ServerCertificateSelector is null)
            throw new ArgumentException(
                $"Exactly one of {nameof(WebTransportListenerOptions.ServerCertificate)} and {nameof(WebTransportListenerOptions.ServerCertificateSelector)} must be set.",
                nameof(options)
            );

        if (
            options.ClientCertificateValidationCallback is not null
            && !options.ClientCertificateRequired
        )
            throw new ArgumentException(
                $"{nameof(WebTransportListenerOptions.ClientCertificateValidationCallback)} is set, but {nameof(WebTransportListenerOptions.ClientCertificateRequired)} is false: it would never be called.",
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
        Http3Limits.ThrowIfInvalidTimeout(options.HandshakeTimeout, "HandshakeTimeout");
        Http3Limits.ThrowIfInvalidReceiveWindow(
            options.ConnectionReceiveWindow,
            "ConnectionReceiveWindow"
        );
        Http3Limits.ThrowIfInvalidReceiveWindow(options.StreamReceiveWindow, "StreamReceiveWindow");
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.MaxIncomingStreams,
            ushort.MaxValue - 3
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxConnections, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxConnectionsPerAddress);
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxHandshakesPerAddress);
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

        // The cap counts only addresses that echoed the token of a Retry packet when msquic sends one for every connection (the
        // OpenTransport.Quic.AlwaysRetry switch, on by default). With the switch set to false, or when another user of the msquic
        // module has set the limit again, it would count source addresses nobody has validated, and a spoofer could use it to get
        // the clients of a victim address refused: the listener does not start, it is not left to spoofing. The limit is read once
        if (
            options.MaxHandshakesPerAddress > 0
            && QuicListener.IsSupported
            && !MsQuicApi.EveryConnectionIsRetried()
        )
        {
            throw new InvalidOperationException(
                "MaxHandshakesPerAddress is above 0, but msquic does not answer every connection with a Retry packet: either "
                    + "OpenTransport.Quic.AlwaysRetry is set to false, or another user of the msquic module of this process set the Retry "
                    + "memory limit again. The limit would count source addresses that have not received a Retry packet, and a peer that "
                    + "spoofs the address of a victim could use it to get the clients of that address refused. Set "
                    + "MaxHandshakesPerAddress to 0 (the deployments that opt out of the Retry need that anyway), or remove the opt-out or "
                    + "the other setting."
            );
        }

        // What the options of a connection are made from is read now: a change to the options object after ListenAsync has no
        // effect (finding F17), also for the connections that a certificate selector serves later
        var maxIncomingStreams = options.MaxIncomingStreams;
        var idleTimeout = options.IdleTimeout;
        var keepAliveInterval = options.KeepAliveInterval;
        var handshakeTimeout = options.HandshakeTimeout;
        var connectionReceiveWindow = options.ConnectionReceiveWindow;
        var streamReceiveWindow = options.StreamReceiveWindow;
        var serverCertificate = options.ServerCertificate;
        var clientCertificateRequired = options.ClientCertificateRequired;
        var clientCertificateValidation = options.ClientCertificateValidationCallback;

        QuicServerConnectionOptions CreateConnectionOptions(X509Certificate2 certificate) =>
            new()
            {
                DatagramReceiveEnabled = true,
                MaxInboundBidirectionalStreams = maxIncomingStreams,
                MaxInboundUnidirectionalStreams = Math.Min(ushort.MaxValue, maxIncomingStreams + 3),
                IdleTimeout = idleTimeout,
                KeepAliveInterval = keepAliveInterval,
                HandshakeTimeout = handshakeTimeout,
                InitialReceiveWindowSizes = Http3Limits.ReceiveWindowSizes(
                    connectionReceiveWindow,
                    streamReceiveWindow
                ),
                DefaultCloseErrorCode = Http3ErrorCode.NoError,
                DefaultStreamErrorCode = Http3ErrorCode.WebTransportSessionGone,
                DatagramMaxReceiveLength = Http3Connection.MaxDatagramReceiveLength,
                ServerAuthenticationOptions = new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    ApplicationProtocols = [SslApplicationProtocol.Http3],
                    ClientCertificateRequired = clientCertificateRequired,
                    RemoteCertificateValidationCallback = clientCertificateValidation,

                    // The chain of a client certificate is built from what the client sends: the listener does not fetch the
                    // intermediate certificates a client names in its certificate (an address the client chose, asked for before any
                    // trust decision). Revocation is not checked, as in the default of the QUIC layer
                    CertificateChainPolicy = clientCertificateRequired
                        ? new X509ChainPolicy
                        {
                            DisableCertificateDownloads = true,
                            RevocationMode = X509RevocationMode.NoCheck,
                        }
                        : null,
                },
            };

        QuicServerConnectionOptions? connectionOptions = null;
        Func<SslClientHelloInfo, QuicServerConnectionOptions>? selectConnectionOptions = null;
        if (options.ServerCertificateSelector is { } selector)
        {
            selectConnectionOptions = clientHello =>
                CreateConnectionOptions(
                    selector(clientHello)
                        ?? throw new InvalidOperationException(
                            "The ServerCertificateSelector returned null."
                        )
                );
        }
        else
        {
            connectionOptions = CreateConnectionOptions(serverCertificate!);
        }

        // The callback is the listener's from the start: a handshake that arrives before the accept loop runs is counted too
        var webTransportListener = new WebTransportListener(
            options,
            limits,
            connectionOptions,
            selectConnectionOptions
        );
        var listenerOptions = new QuicListenerOptions
        {
            ListenEndPoint = options.ListenEndPoint,
            ApplicationProtocols = [SslApplicationProtocol.Http3],
            ConnectionOptionsCallback = webTransportListener.SelectConnectionOptions,
        };
        var listener = await QuicListener
            .ListenAsync(listenerOptions, cancellationToken)
            .ConfigureAwait(false);
        Func<CancellationToken, ValueTask<QuicConnection>> accept = listener.AcceptConnectionAsync;
        webTransportListener._listener = listener;
        webTransportListener._accept = decorateAccept is null ? accept : decorateAccept(accept);
        webTransportListener.ObserveAcceptLoop(webTransportListener.AcceptConnectionsAsync());
        return webTransportListener;
    }

    // Called by the QUIC listener for each new connection once its ClientHello has arrived, before the TLS handshake goes on:
    // each handshake holds one of the 512 places of the QUIC accept backlog until it ends, so a connection the listener would
    // refuse anyway is refused here, where its place is given back at once (issue OpenTransport.Quic-archive#3, finding N5 of round 2). A handshake that
    // goes on is counted with its address until the accept loop takes the connection, or until the token ends it (the QUIC
    // listener cancels the token when the handshake fails, times out or the listener stops; it is not cancelled after a
    // handshake that succeeded).
    private ValueTask<QuicServerConnectionOptions> SelectConnectionOptions(
        QuicConnection quic,
        SslClientHelloInfo clientHello,
        CancellationToken cancellationToken
    )
    {
        var address = AddressKey(quic.RemoteEndPoint.Address);
        string? refusal = null;
        lock (_lock)
        {
            if (_connections.Count >= _maxConnections)
            {
                refusal = "connections";
            }
            else if (
                _maxConnectionsPerAddress > 0
                && _connectionsPerAddress.GetValueOrDefault(address)
                    + _handshakesPerAddress.GetValueOrDefault(address)
                    >= _maxConnectionsPerAddress
            )
            {
                refusal = "connections-per-address";
            }
            else if (
                _maxHandshakesPerAddress > 0
                && _handshakesPerAddress.GetValueOrDefault(address) >= _maxHandshakesPerAddress
            )
            {
                refusal = "handshakes-per-address";
            }
            else
            {
                _handshakes.Add(quic, address);
                _handshakesPerAddress[address] =
                    _handshakesPerAddress.GetValueOrDefault(address) + 1;
                WebTransportDiagnostics.HandshakeStarted();
            }
        }

        if (refusal is not null)
        {
            WebTransportDiagnostics.Refused(refusal);
            return ValueTask.FromException<QuicServerConnectionOptions>(
                new WebTransportException(
                    WebTransportError.ConnectionFailed,
                    $"The listener refused the connection before its handshake ({refusal})."
                )
            );
        }

        // The token can be cancelled on the msquic thread that completes the shutdown of the connection: the registration
        // only takes the lock and updates the counts, which cannot throw
        cancellationToken.UnsafeRegister(
            static (state, _) =>
            {
                var (listener, connection) = ((WebTransportListener, QuicConnection))state!;
                lock (listener._lock)
                {
                    listener.EndHandshake(connection);
                }
            },
            (this, quic)
        );

        // With a selector, the certificate is chosen for this handshake from its ClientHello. The token is registered above, so a
        // selector that throws fails the handshake and the failure gives its count back like any failed handshake
        return ValueTask.FromResult(_connectionOptions ?? _selectConnectionOptions!(clientHello));
    }

    // Forgets a handshake once, whichever of its ends comes first; the caller holds the lock
    private void EndHandshake(QuicConnection quic)
    {
        if (!_handshakes.Remove(quic, out var address))
            return;

        var count = _handshakesPerAddress[address] - 1;
        if (count == 0)
            _handshakesPerAddress.Remove(address);
        else
            _handshakesPerAddress[address] = count;

        WebTransportDiagnostics.HandshakeEnded();
    }

    // The key one remote host is counted under for MaxConnectionsPerAddress: an IPv4 address (also when mapped into IPv6) is a
    // host; an IPv6 address counts under its /64 with its scope, because one host commonly owns a whole /64 and could otherwise
    // fill the QUIC backlog from 512 of its addresses (review of PR OpenTransport.Quic-archive#36, security blocker 1)
    internal static IPAddress AddressKey(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4();

        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
            return address;

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out _);
        bytes[8..].Clear();
        return new IPAddress(bytes, address.ScopeId);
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
        var listenerDisposed = false;
        var address = AddressKey(connection.Quic.RemoteEndPoint.Address);
        lock (_lock)
        {
            // The handshake ended: from here the connection counts in _connections, or is refused. The limit of its address
            // was checked when the handshake started, with the handshakes in progress, so it holds here; the limit of the
            // listener was not, because handshakes in progress do not count in it.
            EndHandshake(connection.Quic);
            if (_disposed != 0)
            {
                listenerDisposed = true;
            }
            else if (_connections.Count >= _maxConnections)
            {
                refusal = "connections";
            }
            else
            {
                _connections.Add(connection, address);
                _connectionsPerAddress[address] =
                    _connectionsPerAddress.GetValueOrDefault(address) + 1;
            }
        }

        // Nothing that can reach msquic runs under _lock: the registration of a handshake takes the lock on an msquic thread,
        // and closing a connection from another thread waits for that thread (review of PR OpenTransport.Quic-archive#36, security blocker 2)
        if (listenerDisposed)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            return;
        }

        if (refusal is not null)
        {
            // The listener serves as many connections as it was told to: this one is told why it is closed
            WebTransportDiagnostics.Refused(refusal);
            await connection.CloseAsync(Http3ErrorCode.ExcessiveLoad).ConfigureAwait(false);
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
        catch (Exception ex) when (Http3Connection.IsConnectionEnd(ex))
        {
            WebTransportDiagnostics.Dropped("serve-connection");
        }
        finally
        {
            lock (_lock)
            {
                if (_connections.Remove(connection, out var key))
                {
                    var count = _connectionsPerAddress[key] - 1;
                    if (count == 0)
                        _connectionsPerAddress.Remove(key);
                    else
                        _connectionsPerAddress[key] = count;
                }
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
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
        catch (Exception ex) when (Http3Connection.IsConnectionEnd(ex))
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
            connections = [.. _connections.Keys];
            _connections.Clear();
            _connectionsPerAddress.Clear();

            // The handshakes still counted are over for this listener: one that succeeded and waited in the QUIC accept queue
            // is never taken now and its token is no longer linked (review of PR OpenTransport.Quic-archive#36, N1). Each place is given back once;
            // a registration that fires later finds nothing to forget.
            foreach (var _ in _handshakes)
            {
                WebTransportDiagnostics.HandshakeEnded();
            }

            _handshakes.Clear();
            _handshakesPerAddress.Clear();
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

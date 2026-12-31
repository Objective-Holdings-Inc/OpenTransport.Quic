// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportSession.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport;

/// <summary>A WebTransport session over HTTP/3 (draft-ietf-webtrans-http3): bidirectional and unidirectional streams, and datagrams.</summary>
/// <remarks>
/// Connect to a server with <see cref="ConnectAsync"/>, or accept a session with
/// <see cref="WebTransportSessionRequest.AcceptAsync"/>. A client session has its own QUIC connection, closed with the
/// session. Dispose the session to close it.
/// </remarks>
public sealed class WebTransportSession : IAsyncDisposable
{
    // The memory of a queued datagram beyond its payload: the entry of the channel and the header of the array
    private const int DatagramEntryOverhead = 48;

    // The smallest queue that can hold a datagram of one byte
    internal const int MinDatagramQueueMaxBytes = DatagramEntryOverhead + 1;

    // The largest capsule that is buffered: CLOSE is at most 4 + 1,024 bytes, DATAGRAM at most a QUIC datagram. A DATAGRAM capsule
    // above that is skipped by its length, and so is a capsule of an unknown type.
    private const int MaxCapsuleSize = 2 * 1024;
    private const int MaxInterimResponses = 8;

    // The close of a session (OT-SES-240): the close capsule, its acknowledgement and the peer's end of CONNECT are all within this
    // bound, counted on the clock of the options. It is not a wait for the peer to finish: what is still open at the bound is reset
    internal static readonly TimeSpan CloseCapsuleTimeout = TimeSpan.FromSeconds(2);

    // The wait for a stream to be disposed (issue #59), and the wait for the write of an answer to a refused request
    internal static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private static readonly SslApplicationProtocol Http3Protocol = SslApplicationProtocol.Http3;

    private readonly Http3Connection _connection;
    private readonly QuicStream _connectStream;
    private readonly Http3FrameReader _connectReader;
    private readonly bool _ownsConnection;
    private readonly Channel<WebTransportStream> _incomingStreams;
    private readonly Channel<ReadOnlyMemory<byte>> _datagrams;
    private readonly int _datagramQueueMaxBytes;
    private long _datagramQueueBytes; // guarded by _datagramLock: queued, and reserved from the budget of the connection
    private bool _datagramBytesReleased; // guarded by _datagramLock: the session ended and gave its queue back to the budget
    private readonly Lock _datagramLock = new();
    private readonly TaskCompletionSource<WebTransportCloseInfo> _closed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly TaskCompletionSource _draining = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly Lock _lock = new();
    private readonly HashSet<WebTransportStream> _streams = [];

    // Not disposed on purpose (issue #59): a writer that still queues for it (a DrainAsync, the end of the stream) would wait for ever
    // on a semaphore that is gone, since disposing a SemaphoreSlim does not complete its waiters; it holds no handle (the wait
    // handle is never read), so there is nothing to release
    [SuppressMessage(
        "Usage",
        "CA2213:Disposable fields should be disposed",
        Justification = "A queued writer would wait for ever on a disposed semaphore; it holds no operating system handle."
    )]
    private readonly SemaphoreSlim _connectStreamWriteLock = new(1, 1);
    private WebTransportException? _closeException;
    private bool _isEstablished;
    private bool _isTerminated;
    private int _inboundStreamCount; // guarded by _lock: the streams the peer opened and the application did not dispose yet
    private int _disposed;

    // Close (OT-SES-240, OT-SES-945). _closeRequested is set in the same step that ends the session on the local side (Terminate),
    // so a DisposeAsync that finds the session ended knows whether the close is ours to reset. The capsule is written WITHOUT FIN:
    // the FIN (CompleteWrites) follows the capsule once WriteAsync has returned, so a reset that comes first reaches the peer as
    // a reset, not as the end of the stream (CloseCapsuleAbortTests). Acceptance of the capsule into a send buffer is not an
    // acknowledgement: within CloseCapsuleTimeout the peer must acknowledge the capsule and the FIN, and end CONNECT.
    // AbortUnfinishedConnect resets whatever is still open at the bound. A session that was never closed is not reset:
    // rejected or never-closed sessions used to hit H3_NO_ERROR and break CapTests / ConnectRejected.
    private volatile bool _closeRequested;

    internal WebTransportSession(
        Http3Connection connection,
        QuicStream connectStream,
        Http3FrameReader connectReader,
        WebTransportDraft draft,
        int datagramQueueCapacity,
        int datagramQueueMaxBytes,
        int pendingStreamCapacity,
        bool ownsConnection
    )
    {
        _connection = connection;
        _connectStream = connectStream;
        _connectReader = connectReader;
        Draft = draft;
        _ownsConnection = ownsConnection;

        // A stream the application does not accept is not held for ever: when the queue is full the stream is reset
        _incomingStreams = Channel.CreateBounded<WebTransportStream>(
            new BoundedChannelOptions(pendingStreamCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
            }
        );
        // Two writers: the QUIC datagrams of the connection, and the DATAGRAM capsules of the CONNECT stream
        // The queue is bounded in entries (the channel drops the oldest, and tells the counter) and in bytes (OnDatagram)
        _datagramQueueMaxBytes = datagramQueueMaxBytes;
        _datagrams = Channel.CreateBounded<ReadOnlyMemory<byte>>(
            new BoundedChannelOptions(datagramQueueCapacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
            },
            dropped => UncountDatagram(dropped.Length)
        );
    }

    /// <summary>Gets the identifier of the session: the identifier of its CONNECT stream.</summary>
    public long SessionId => _connectStream.Id;

    /// <summary>Gets the draft line this session speaks: the line the peer announced in its SETTINGS and the request used (see <see cref="WebTransportDraft"/>).</summary>
    public WebTransportDraft Draft { get; }

    /// <summary>
    /// Gets the HTTP/3 SETTINGS the peer sent, identifier to value, unknown and GREASE identifiers included. For diagnostics and
    /// interoperability reports; the library has read them already (see <see cref="Draft"/>).
    /// </summary>
    public IReadOnlyDictionary<long, long> PeerSettings =>
        _connection.PeerSettings.IsCompletedSuccessfully
            ? _connection.PeerSettings.Result.Values
            : System.Collections.ObjectModel.ReadOnlyDictionary<long, long>.Empty;

    /// <summary>Gets the application protocol the server picked from the protocols the client offered (<c>wt-protocol</c>), if any.</summary>
    public string? Protocol { get; private set; }

    /// <summary>Gets the headers of the response to the CONNECT request, without the pseudo-headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ResponseHeaders { get; private set; } = [];

    /// <summary>Gets the address of the peer.</summary>
    public IPEndPoint? RemoteEndPoint => _connection.Quic.RemoteEndPoint;

    /// <summary>Gets the certificate of the peer: the certificate of the server for a client session; for a session of a listener, the certificate of the client when the listener requires client certificates (<see cref="WebTransportListenerOptions.ClientCertificateRequired"/>), otherwise null.</summary>
    public X509Certificate? RemoteCertificate => _connection.Quic.RemoteCertificate;

    /// <summary>
    /// Gets a task that completes when the session is closed cleanly, with the error code and the reason of the
    /// CLOSE_WEBTRANSPORT_SESSION capsule (0 and an empty reason when the CONNECT stream ends without one). It faults
    /// with a <see cref="WebTransportException"/> when the session ends abruptly.
    /// </summary>
    public Task<WebTransportCloseInfo> Closed => _closed.Task;

    /// <summary>Gets a task that completes when the peer asks to end the session gracefully (DRAIN_WEBTRANSPORT_SESSION capsule, or GOAWAY).</summary>
    public Task Draining => _draining.Task;

    /// <summary>Gets the maximum size of a datagram payload. It can grow during the session, and is 0 when datagrams cannot be sent.</summary>
    public int MaxDatagramSize
    {
        get
        {
            var max =
                _connection.MaxDatagramSendLength
                - VariableLengthInteger.GetEncodedLength(SessionId / 4);
            return Math.Max(0, max);
        }
    }

    internal WebTransportException? CloseException => _closeException;

    internal Http3Connection Connection => _connection;

    /// <summary>Opens a WebTransport session to a server.</summary>
    /// <param name="uri">The <c>https</c> URL of the session.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    /// <exception cref="ArgumentException">The URL or an option is refused.</exception>
    /// <exception cref="WebTransportException">The connection failed, the server does not support WebTransport, or it rejected the session.</exception>
    /// <exception cref="PlatformNotSupportedException">QUIC is not available.</exception>
    public static async ValueTask<WebTransportSession> ConnectAsync(
        Uri uri,
        WebTransportClientOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (
            !uri.IsAbsoluteUri
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        )
            throw new ArgumentException("The URL must be an absolute https URL.", nameof(uri));

        if (!string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("The URL must not have a fragment.", nameof(uri));

        var host = ConnectHost(uri);
        options ??= new WebTransportClientOptions();

        // Everything is checked before the handshake: a refused option costs no connection
        var (certificateHashes, clientCertificates, limits) = ValidateOptions(options);
        var fields = BuildRequestFields(uri, options);

        // What is read after the handshake is read now: the options object is not looked at again (finding F17)
        var offeredProtocols = options.Protocols.ToArray();
        var datagramQueueCapacity = options.ReceivedDatagramQueueCapacity;
        var datagramQueueMaxBytes = options.ReceivedDatagramQueueMaxBytes;
        var pendingStreamCapacity = options.MaxPendingIncomingStreams;

        var quicOptions = CreateQuicOptions(
            host,
            uri.Port,
            options,
            certificateHashes,
            clientCertificates,
            limits.TimeProvider
        );

        QuicConnection quic;
        try
        {
            quic = await QuicConnection
                .ConnectAsync(quicOptions, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is QuicException or SocketException or AuthenticationException)
        {
            // A name that does not resolve is a SocketException, a refused certificate an AuthenticationException
            throw new WebTransportException(
                WebTransportError.ConnectionFailed,
                "The QUIC connection failed: " + ex.Message,
                ex
            );
        }

        // The server does not open sessions: the value only says that the client supports WebTransport
        var connection = new Http3Connection(quic, limits, onRequest: null);
        WebTransportSession? session = null;
        try
        {
            await connection.StartAsync(cancellationToken).ConfigureAwait(false);

            // The client waits for the SETTINGS of the server before sending a WebTransport request, and speaks the first draft of
            // its list that the server announced
            var settings = await connection
                .PeerSettings.WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            // The lines up to 06 do not need the server to enable extended CONNECT (Chrome does not ask, open point Q2-Q26)
            var connectProtocol = settings.Get(Http3SettingsIdentifier.EnableConnectProtocol) == 1;
            WebTransportDraftProfile? line = null;
            foreach (var announced in connection.PeerDrafts)
            {
                if (connectProtocol || !announced.RequiresConnectProtocol)
                {
                    line = announced;
                    break;
                }
            }

            if (line is null)
            {
                throw new WebTransportException(
                    WebTransportError.NotSupported,
                    connection.PeerDrafts.Count > 0
                        ? "The server does not support WebTransport over HTTP/3: its SETTINGS do not enable extended CONNECT."
                        : "The server announces none of the WebTransport drafts the client offers. Offered: "
                            + DraftNames(limits.Drafts)
                            + ". Announced by the server: "
                            + DraftNames(
                                WebTransportDraftProfiles.Announced(
                                    settings,
                                    WebTransportDraftProfiles.All
                                )
                            )
                            + "."
                );
            }

            fields = WithDraft(fields, line);

            var stream = await quic.OpenOutboundStreamAsync(
                    QuicStreamType.Bidirectional,
                    cancellationToken
                )
                .ConfigureAwait(false);
            var reader = new Http3FrameReader(stream);
            session = new WebTransportSession(
                connection,
                stream,
                reader,
                line.Draft,
                datagramQueueCapacity,
                datagramQueueMaxBytes,
                pendingStreamCapacity,
                ownsConnection: true
            );
            connection.RegisterSession(session);

            await Http3Connection
                .WriteHeadersAsync(stream, fields, completeWrites: false, cancellationToken)
                .ConfigureAwait(false);

            List<QPackField> response;
            int status;
            var interimResponses = 0;
            while (true)
            {
                response = await ReadResponseHeadersAsync(
                        stream,
                        reader,
                        limits,
                        connection.UnexpectedWebTransportStreamErrorCode,
                        cancellationToken
                    )
                    .ConfigureAwait(false);
                if (!response.TrueForAll(Http3FieldValidation.IsValid))
                    throw new Http3ProtocolException(
                        Http3ErrorCode.MessageError,
                        "The response has a malformed field."
                    );

                var statusValue = response.FirstOrDefault(field => field.Name == ":status").Value;
                if (
                    !int.TryParse(
                        statusValue,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out status
                    ) || status is < 100 or > 999
                )
                    throw new WebTransportException(
                        WebTransportError.ProtocolError,
                        "The response has no valid :status."
                    );

                // Interim responses are skipped, a few of them (finding F11)
                if (status is >= 200 or 101)
                    break;

                if (++interimResponses > MaxInterimResponses)
                    throw new Http3ProtocolException(
                        Http3ErrorCode.MessageError,
                        "The server sent too many interim responses."
                    );
            }

            if (status is < 200 or > 299)
                throw new WebTransportException(
                    WebTransportError.SessionRejected,
                    $"The server rejected the session with the status code {status}."
                )
                {
                    StatusCode = status,
                };

            var headers = response
                .Where(field => field.Name is not [':', ..])
                .Select(field => KeyValuePair.Create(field.Name, field.Value))
                .ToArray();
            CheckDraftHeader(headers, line);
            session.Protocol = SelectedProtocol(headers, offeredProtocols);
            session.ResponseHeaders = headers;
            session.Start();
            return session;
        }
        catch (Exception ex)
        {
            if (session is not null)
            {
                session.Terminate(
                    closeInfo: null,
                    new WebTransportException(
                        WebTransportError.SessionClosed,
                        "The session could not be established."
                    )
                );
            }

            var closeCode = ex is Http3ProtocolException protocolException
                ? protocolException.ErrorCode
                : Http3ErrorCode.NoError;
            await connection.CloseAsync(closeCode).ConfigureAwait(false);

            // The session owns the CONNECT stream and the connection: its disposal releases the reader, disposes the stream (the
            // native handle of a stream holds a reference on the connection handle) and then the connection (issue #47)
            if (session is not null)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }

            throw MapConnectFailure(ex);
        }
    }

    // The failure of a connect as its caller sees it. A connection the peer closed with a TLS alert (a server that refuses the
    // client certificate) fails the stream operation the connect is waiting on with an AuthenticationException
    // (QuicStream.HandleEventShutdownComplete, ThrowHelper.GetExceptionForMsQuicStatus); seen on macOS from the shutdown of a
    // stream inside a callback of msquic. It is the failure of the connection, like a QuicException
    internal static Exception MapConnectFailure(Exception exception) =>
        exception switch
        {
            WebTransportException or OperationCanceledException => exception,
            Http3ProtocolException protocolException => new WebTransportException(
                WebTransportError.ProtocolError,
                protocolException.Message,
                protocolException
            ),
            QuicException quicException => new WebTransportException(
                WebTransportError.ConnectionFailed,
                quicException.Message,
                quicException
            ),
            AuthenticationException authenticationException => new WebTransportException(
                WebTransportError.ConnectionFailed,
                authenticationException.Message,
                authenticationException
            ),
            _ => exception,
        };

    // The protocol the server picked: one string, and one of the protocols the client offered (draft-ietf-webtrans-http3,
    // application protocol negotiation). A response that has none, or a value the client cannot use, is refused.
    private static string? SelectedProtocol(
        KeyValuePair<string, string>[] headers,
        string[] offeredProtocols
    )
    {
        string? value = null;
        foreach (var header in headers)
        {
            if (header.Key != "wt-protocol")
                continue;

            if (value is not null)
                throw new Http3ProtocolException(
                    Http3ErrorCode.MessageError,
                    "The response has more than one wt-protocol field."
                );

            value = header.Value;
        }

        if (value is null)
            return null;

        var selected =
            StructuredFieldStrings.ParseItem(value)
            ?? throw new Http3ProtocolException(
                Http3ErrorCode.MessageError,
                "The wt-protocol field of the response is not a string."
            );
        if (!offeredProtocols.Contains(selected, StringComparer.Ordinal))
            throw new Http3ProtocolException(
                Http3ErrorCode.MessageError,
                "The server picked a protocol the client did not offer."
            );

        return selected;
    }

    // The wait for the first byte of a response has no deadline of its own: the application of the server decides how long it
    // takes to answer, and the token of the caller bounds it. The rest of the HEADERS frame has one (finding F10).
    private static async Task<List<QPackField>> ReadResponseHeadersAsync(
        QuicStream stream,
        Http3FrameReader reader,
        Http3Limits limits,
        long webTransportStreamErrorCode,
        CancellationToken cancellationToken
    )
    {
        await reader.WaitForDataAsync(cancellationToken).ConfigureAwait(false);
        using var deadline = new ReadDeadline(
            limits.StreamPrefaceTimeout,
            limits.TimeProvider,
            () => stream.Abort(QuicAbortDirection.Both, Http3ErrorCode.RequestIncomplete)
        );
        try
        {
            return await Http3Connection
                .ReadHeadersAsync(
                    reader,
                    firstFrameType: null,
                    cancellationToken,
                    webTransportStreamErrorCode
                )
                .ConfigureAwait(false);
        }
        catch (QuicException)
            when (deadline.IsExpired && !cancellationToken.IsCancellationRequested)
        {
            WebTransportDiagnostics.Refused("response-timeout");
            throw new Http3ProtocolException(
                Http3ErrorCode.RequestIncomplete,
                "The server did not finish its response in time."
            );
        }
    }

    // The limits of a request the client will send: a peer of this library accepts at most MaxFieldSectionSize of fields
    internal const int MaxProtocols = 32;
    internal const int MaxProtocolLength = 256;
    private const int Sha256Length = 32;

    // The client certificates are read once: copied, and each one checked, so what is checked is what is offered. The QUIC layer sends
    // no certificate that has no private key and says nothing, so a certificate that cannot be sent is refused here, before anything
    // is sent
    private static X509CertificateCollection? CopyClientCertificates(
        WebTransportClientOptions options
    )
    {
        if (options.ClientCertificates.Count == 0)
            return null;

        X509CertificateCollection copy = new();
        foreach (X509Certificate certificate in options.ClientCertificates)
        {
            if (certificate is not X509Certificate2 { HasPrivateKey: true })
                throw new ArgumentException(
                    "Each client certificate must be an X509Certificate2 with its private key.",
                    nameof(options)
                );

            copy.Add(certificate);
        }

        return copy;
    }

    // The QUIC options of the client connection, from the options and the copies ValidateOptions returned
    internal static QuicClientConnectionOptions CreateQuicOptions(
        string host,
        int port,
        WebTransportClientOptions options,
        byte[][] certificateHashes,
        X509CertificateCollection? clientCertificates,
        TimeProvider timeProvider
    ) =>
        new()
        {
            RemoteEndPoint = new DnsEndPoint(host, port),
            DatagramReceiveEnabled = true,
            DatagramMaxReceiveLength = Http3Connection.MaxDatagramReceiveLength,
            MaxInboundBidirectionalStreams = options.MaxIncomingStreams,

            // The control stream and the QPACK streams of the server
            MaxInboundUnidirectionalStreams = Math.Min(
                ushort.MaxValue,
                options.MaxIncomingStreams + 3
            ),
            IdleTimeout = options.IdleTimeout,
            KeepAliveInterval = options.KeepAliveInterval,
            SendBufferingEnabled = options.SendBufferingEnabled,
            InitialReceiveWindowSizes = Http3Limits.ReceiveWindowSizes(
                options.ConnectionReceiveWindow,
                options.StreamReceiveWindow
            ),
            DefaultCloseErrorCode = Http3ErrorCode.NoError,
            DefaultStreamErrorCode = Http3ErrorCode.WebTransportSessionGone,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [Http3Protocol],
                TargetHost = host,
                ClientCertificates = clientCertificates,
                RemoteCertificateValidationCallback =
                    certificateHashes.Length > 0
                        ? (_, certificate, _, _) =>
                            IsCertificateHashAllowed(
                                certificate,
                                certificateHashes,
                                timeProvider.GetUtcNow()
                            )
                        : options.RemoteCertificateValidationCallback,
            },
        };

    // Throws ArgumentException (or a subclass) for an option that cannot work; returns the certificate hashes, copied, and the
    // limits of the connection: the options are not read again after this call (finding F17)
    private static (
        byte[][] CertificateHashes,
        X509CertificateCollection? ClientCertificates,
        Http3Limits Limits
    ) ValidateOptions(WebTransportClientOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxIncomingStreams, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.MaxIncomingStreams,
            ushort.MaxValue - 3
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxPendingIncomingStreams, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ReceivedDatagramQueueCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            options.ReceivedDatagramQueueMaxBytes,
            MinDatagramQueueMaxBytes
        );
        Http3Connection.ThrowIfInvalidIdleTimeout(options.IdleTimeout);
        Http3Connection.ThrowIfInvalidKeepAliveInterval(options.KeepAliveInterval);
        Http3Limits.ThrowIfInvalidReceiveWindow(
            options.ConnectionReceiveWindow,
            "ConnectionReceiveWindow"
        );
        Http3Limits.ThrowIfInvalidReceiveWindow(options.StreamReceiveWindow, "StreamReceiveWindow");

        // The server does not open sessions: the session count and the request queue of the limits are not used by a client
        var limits = Http3Limits.Create(
            options.TimeProvider,
            options.SettingsTimeout,
            options.StreamPrefaceTimeout,
            options.BufferedStreamTimeout,
            options.CapsuleReadTimeout,
            Http3Limits.DefaultNoSessionTimeout,
            maxSessions: 1,
            maxPendingRequests: 1,
            options.MaxStreamsPerSession,
            options.MaxConnectionMemory,
            WebTransportDraftProfiles.Resolve(options.Drafts, nameof(options))
        );

        if (options.Protocols.Count > MaxProtocols)
            throw new ArgumentException(
                $"At most {MaxProtocols} protocols can be offered.",
                nameof(options)
            );

        foreach (var protocol in options.Protocols)
        {
            ArgumentException.ThrowIfNullOrEmpty(protocol, nameof(options));
            if (protocol.Length > MaxProtocolLength)
                throw new ArgumentException(
                    $"A protocol is at most {MaxProtocolLength} characters long.",
                    nameof(options)
                );
        }

        var hashes = new byte[options.ServerCertificateHashes.Count][];
        for (var i = 0; i < hashes.Length; i++)
        {
            var hash = options.ServerCertificateHashes[i];
            ArgumentNullException.ThrowIfNull(hash, nameof(options));
            if (hash.Length != Sha256Length)
                throw new ArgumentException(
                    $"A certificate hash is a SHA-256 hash of {Sha256Length} bytes.",
                    nameof(options)
                );

            hashes[i] = hash;
        }

        return (hashes, CopyClientCertificates(options), limits);
    }

    // The host that is resolved and named in TLS: a name in its IDN form, an IPv6 literal without its brackets. The host of a
    // URI holds no IPv6 zone identifier (RFC 3986 section 3.2.2; RFC 9844 obsoletes the RFC 6874 syntax that added one)
    private static string ConnectHost(Uri uri)
    {
        string host;
        try
        {
            host = uri.IdnHost;
        }
        catch (UriFormatException exception)
        {
            throw new ArgumentException(
                "The URL has a host with no IDN form.",
                nameof(uri),
                exception
            );
        }

        // Uri hands back a host it cannot read as a DNS name, such as one whose label starts with "-", as it is written
        if (uri.HostNameType != UriHostNameType.IPv6 && !Ascii.IsValid(host))
            throw new ArgumentException("The URL has a host with no IDN form.", nameof(uri));

        if (
            uri.HostNameType == UriHostNameType.IPv6
            && host.Contains('%', StringComparison.Ordinal)
        )
            throw new ArgumentException(
                "The URL must not have an IPv6 zone identifier (RFC 3986 section 3.2.2, RFC 9844).",
                nameof(uri)
            );

        // The unspecified address is not a destination (RFC 1122 section 3.2.1.3, RFC 4291 section 2.5.2), nor is it in its
        // IPv4-mapped form (RFC 4291 section 2.5.5.2)
        if (
            IPAddress.TryParse(host, out var address)
            && (
                IPAddress.Any.Equals(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
                || IPAddress.IPv6Any.Equals(address)
            )
        )
            throw new ArgumentException("The URL must not name a wildcard address.", nameof(uri));

        return host;
    }

    // The request without what the draft decides (the CONNECT token and the draft-02 header, see WithDraft)
    private static List<QPackField> BuildRequestFields(Uri uri, WebTransportClientOptions options)
    {
        // RFC 9114 section 4.3.1: a name in its IDN form, an IPv6 literal in brackets (Uri.Authority has them)
        var authority =
            uri.HostNameType != UriHostNameType.Dns ? uri.Authority
            : uri.IsDefaultPort ? uri.IdnHost
            : $"{uri.IdnHost}:{uri.Port}";
        var fields = new List<QPackField>
        {
            new(":method", "CONNECT"),
            new(":scheme", "https"),
            new(":authority", authority),
            new(":path", string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery),
        };

        if (options.Protocols.Count > 0)
        {
            fields.Add(
                new(
                    "wt-available-protocols",
                    StructuredFieldStrings.SerializeList(options.Protocols)
                )
            );
        }

        foreach (var header in options.Headers)
        {
            ArgumentException.ThrowIfNullOrEmpty(header.Key, nameof(options));
            ArgumentNullException.ThrowIfNull(header.Value, nameof(options));
            var name = Http3FieldValidation.LowercaseName(header.Key);
            Http3FieldValidation.ThrowIfInvalidOutgoing(name, header.Value, nameof(options));

            // The library sends the offered protocols from Protocols: a second field would be refused as a duplicate
            if (name == "wt-available-protocols")
                throw new ArgumentException(
                    "Offer protocols with Protocols, not with a header.",
                    nameof(options)
                );

            fields.Add(new(name, header.Value));
        }

        // The fields the draft adds are counted at their largest, so the request cannot grow past the limit once the draft is known
        if (
            fields.Sum(field => field.Size) + s_draftFieldsSize
            > Http3Connection.MaxFieldSectionSize
        )
            throw new ArgumentException(
                $"The request fields are larger than {Http3Connection.MaxFieldSectionSize} bytes.",
                nameof(options)
            );

        return fields;
    }

    private static string DraftNames(IReadOnlyList<WebTransportDraftProfile> lines) =>
        lines.Count == 0 ? "none" : string.Join(", ", lines.Select(line => line.Draft));

    private static readonly int s_draftFieldsSize =
        new QPackField(":protocol", "webtransport-h3").Size
        + new QPackField(
            WebTransportDraftProfiles.RequestHeaderName,
            WebTransportDraftProfiles.RequestHeaderValue
        ).Size;

    // The request of the draft the client speaks: its CONNECT token after :method, and its header after the pseudo-header fields
    private static List<QPackField> WithDraft(
        List<QPackField> fields,
        WebTransportDraftProfile line
    )
    {
        fields.Insert(1, new(":protocol", line.ProtocolToken));
        if (line.RequestHeader == DraftHeaderRule.Required)
        {
            fields.Insert(
                fields.FindLastIndex(field => field.Name is [':', ..]) + 1,
                new(
                    WebTransportDraftProfiles.RequestHeaderName,
                    WebTransportDraftProfiles.RequestHeaderValue
                )
            );
        }

        return fields;
    }

    // The draft-02 line may answer with sec-webtransport-http3-draft: draft02; the browsers connect without it, so it is not required
    // (open point Q2-Q22), but a reply that has it says draft02 once
    private static void CheckDraftHeader(
        KeyValuePair<string, string>[] headers,
        WebTransportDraftProfile line
    )
    {
        if (line.RequestHeader == DraftHeaderRule.Forbidden)
            return;

        var count = 0;
        foreach (var header in headers)
        {
            if (header.Key != WebTransportDraftProfiles.ResponseHeaderName)
                continue;

            if (++count > 1 || header.Value != WebTransportDraftProfiles.ResponseHeaderValue)
                throw new Http3ProtocolException(
                    Http3ErrorCode.MessageError,
                    "The response has a draft header that is not draft02, or more than one."
                );
        }
    }

    // The serverCertificateHashes rules of the WebTransport specification: the SHA-256 hash of the certificate is in the
    // list, the certificate is valid now, and its validity period is at most 14 days.
    private static bool IsCertificateHashAllowed(
        X509Certificate? certificate,
        byte[][] hashes,
        DateTimeOffset now
    )
    {
        if (certificate is not X509Certificate2 certificate2)
            return false;

        var notBefore = certificate2.NotBefore.ToUniversalTime();
        var notAfter = certificate2.NotAfter.ToUniversalTime();
        if (now < notBefore || now > notAfter || notAfter - notBefore > TimeSpan.FromDays(14))
            return false;

        var hash = SHA256.HashData(certificate2.RawDataMemory.Span);
        return hashes.Any(expected => expected.AsSpan().SequenceEqual(hash));
    }

    // Starts reading the capsules of the CONNECT stream, once the session is established
    internal void Start()
    {
        lock (_lock)
        {
            _isEstablished = true;
        }

        _connection.Observe(ReadConnectStreamAsync());
    }

    /// <summary>Queues a datagram for sending. Datagrams are not retransmitted and their fate is not reported: the peer may not receive it.</summary>
    /// <param name="datagram">The payload, at most <see cref="MaxDatagramSize"/> bytes.</param>
    /// <exception cref="WebTransportException">The session is closed, or the datagram is larger than <see cref="MaxDatagramSize"/>, or datagrams are not available.</exception>
    public void SendDatagram(ReadOnlySpan<byte> datagram)
    {
        ThrowIfClosed();
        var quarterStreamId = SessionId / 4;
        var buffer = ArrayPool<byte>.Shared.Rent(
            VariableLengthInteger.GetEncodedLength(quarterStreamId) + datagram.Length
        );
        try
        {
            var position = VariableLengthInteger.Write(buffer, quarterStreamId);
            datagram.CopyTo(buffer.AsSpan(position));
            _connection.SendDatagram(buffer.AsSpan(0, position + datagram.Length));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException)
        {
            // The peer does not accept datagrams, or the payload does not fit the path
            throw new WebTransportException(WebTransportError.DatagramNotSent, ex.Message, ex);
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            throw _closeException
                ?? new WebTransportException(WebTransportError.ConnectionFailed, ex.Message, ex);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>Waits for the next datagram of the session. When the queue is full, the oldest datagrams are dropped.</summary>
    /// <exception cref="WebTransportException">The session is closed.</exception>
    public async ValueTask<ReadOnlyMemory<byte>> ReceiveDatagramAsync(
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var datagram = await _datagrams
                .Reader.ReadAsync(cancellationToken)
                .ConfigureAwait(false);
            UncountDatagram(datagram.Length);
            return datagram;
        }
        catch (ChannelClosedException)
        {
            throw GetClosedException();
        }
    }

    /// <summary>Opens a bidirectional stream, waiting until the peer allows one more stream.</summary>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    public ValueTask<WebTransportStream> OpenBidirectionalStreamAsync(
        CancellationToken cancellationToken = default
    ) => OpenStreamAsync(QuicStreamType.Bidirectional, cancellationToken);

    /// <summary>Opens a unidirectional stream, waiting until the peer allows one more stream.</summary>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
    public ValueTask<WebTransportStream> OpenUnidirectionalStreamAsync(
        CancellationToken cancellationToken = default
    ) => OpenStreamAsync(QuicStreamType.Unidirectional, cancellationToken);

    private async ValueTask<WebTransportStream> OpenStreamAsync(
        QuicStreamType type,
        CancellationToken cancellationToken
    )
    {
        ThrowIfClosed();
        QuicStream stream;
        try
        {
            stream = await _connection
                .Quic.OpenOutboundStreamAsync(type, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            throw _closeException
                ?? new WebTransportException(WebTransportError.ConnectionFailed, ex.Message, ex);
        }

        // The header that associates the stream with the session: the signal of a WebTransport bidirectional stream or
        // the type of a WebTransport unidirectional stream, then the session identifier
        var signal =
            type is QuicStreamType.Bidirectional
                ? Http3FrameType.WebTransportStream
                : Http3StreamType.WebTransport;
        var header = new byte[
            VariableLengthInteger.GetEncodedLength(signal)
                + VariableLengthInteger.GetEncodedLength(SessionId)
        ];
        var position = VariableLengthInteger.Write(header, signal);
        VariableLengthInteger.Write(header.AsSpan(position), SessionId);

        var webTransportStream = new WebTransportStream(this, stream, isOutbound: true);
        if (!TryAddStream(webTransportStream))
        {
            await _connection.DisposeStreamAsync(stream).ConfigureAwait(false);
            throw GetClosedException();
        }

        try
        {
            await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        }
        catch (QuicException ex)
        {
            await webTransportStream.DisposeAsync().ConfigureAwait(false);
            throw webTransportStream.MapException(ex);
        }
        catch (AuthenticationException ex)
        {
            await webTransportStream.DisposeAsync().ConfigureAwait(false);
            throw webTransportStream.MapException(ex);
        }

        return webTransportStream;
    }

    /// <summary>Waits for the next stream the peer opens.</summary>
    /// <exception cref="WebTransportException">The session is closed.</exception>
    public async ValueTask<WebTransportStream> AcceptStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            return await _incomingStreams.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            throw GetClosedException();
        }
    }

    /// <summary>Asks the peer to end the session gracefully (DRAIN_WEBTRANSPORT_SESSION capsule). The session stays open.</summary>
    public async ValueTask DrainAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfClosed();
        await WriteCapsuleAsync(
                Capsule.Encode(Capsule.DrainWebTransportSession, []),
                isClose: false,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>Closes the session with an application error code and a reason (CLOSE_WEBTRANSPORT_SESSION capsule). Its streams are aborted. The peer has 2 seconds, on the clock of the options, to acknowledge the capsule and the FIN and to end its side of the CONNECT stream (OT-SES-240); what is still open at the end of that wait is reset. A session that owns its connection (a client session) closes the connection then.</summary>
    /// <param name="errorCode">The application error code.</param>
    /// <param name="reason">The reason, at most 1024 bytes in UTF-8.</param>
    /// <param name="cancellationToken">The token to stop sending the capsule and waiting for the peer to receive it and, for a session that owns its connection, to close the CONNECT stream.</param>
    /// <exception cref="ArgumentNullException"><paramref name="reason"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled. The session is closed all the same and a session that owns its connection has closed the connection, but the peer may have seen only the end of the connection, with no error code and no reason, when the capsule was not delivered.</exception>
    public async ValueTask CloseAsync(
        uint errorCode = 0,
        string reason = "",
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(reason);
        var capsule = Capsule.EncodeClose(errorCode, reason);
        if (
            !Terminate(
                new WebTransportCloseInfo(errorCode, reason),
                exception: null,
                closeRequested: true
            )
        )
            return;

        // The whole close is bounded by CloseCapsuleTimeout on the session clock (OT-SES-240): the write of the capsule, its
        // acknowledgement, and the peer's end of CONNECT. Acceptance of the capsule into a send buffer does not count (OT-SES-945)
        try
        {
            using CancellationTokenSource timeout = new(
                CloseCapsuleTimeout,
                _connection.Limits.TimeProvider
            );
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeout.Token
            );
            await WriteCapsuleAsync(capsule, isClose: true, linked.Token).ConfigureAwait(false);

            // WritesClosed completes once the capsule and the FIN are acknowledged. ReadsClosed completes once the peer's end is
            // read: a FIN, or a reset of its side, which ends the wait as the FIN does. Both kinds of session wait for it, so a
            // connection close does not race ahead of the peer reading the capsule (draft-ietf-webtrans-http3, section 6)
            await _connectStream.WritesClosed.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                await _connectStream.ReadsClosed.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted)
            {
                // The peer reset its side: a reset ends the wait as its end does
            }
        }
        catch (Exception ex)
            when (ex
                    is QuicException
                        or ObjectDisposedException
                        or InvalidOperationException
                        or AuthenticationException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            )
        {
            // The peer is gone or does not answer: the session is closed here all the same
            WebTransportDiagnostics.Dropped("close-session");
        }
        finally
        {
            // Whatever the peer has not acknowledged or ended when the wait ends (the bound, or the caller's cancel) is reset (OT-SES-240)
            AbortUnfinishedConnect();

            // The session is terminated and owns the connection, so the connection is closed whichever way the wait ends,
            // also when the caller cancelled it (issue #42)
            await CloseOwnedConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Closes the session if it is open, with error code 0, and releases its resources.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        bool isOpen;
        lock (_lock)
        {
            isOpen = _isEstablished && !_isTerminated;
        }

        if (isOpen)
        {
            await CloseAsync().ConfigureAwait(false);
        }
        else
        {
            Terminate(
                closeInfo: null,
                new WebTransportException(
                    WebTransportError.SessionClosed,
                    "The session is disposed."
                )
            );

            // A close that CloseAsync started may still wait (for the write lock, or for the peer). It is over for this disposal,
            // so what it has not finished is reset now (OT-SES-240). A session that was never closed is not reset.
            if (_closeRequested)
            {
                AbortUnfinishedConnect();
            }
        }

        _connectReader.Release();

        // The CONNECT stream is released in the background: the close is over at its bound, and the peer decides when the stream
        // ends (issue #59). Waiting for the disposal here would add its wait to the bound of the close (OT-SES-240). The write lock
        // is not disposed: a writer that still queues for it (a DrainAsync, the end of the stream) would wait for ever on a semaphore
        // that is gone, since disposing a SemaphoreSlim does not complete its waiters, and the lock holds no handle
        _connection.DisposeInObserve(_connectStream);
        if (_ownsConnection)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    // OT-SES-240: at the end of a close, or of the peer's close, the sending direction of CONNECT is reset with H3_NO_ERROR unless
    // the peer has acknowledged all of it and the FIN, and the receiving direction is stopped with WT_SESSION_GONE unless the peer
    // has ended it (FIN or reset). A side that is done is left alone; a direction that is already aborted is not aborted again.
    private void AbortUnfinishedConnect()
    {
        if (!_connectStream.WritesClosed.IsCompleted)
        {
            _connectStream.AbortEvenIfDisposing(QuicAbortDirection.Write, Http3ErrorCode.NoError);
        }

        if (!_connectStream.ReadsClosed.IsCompleted)
        {
            _connectStream.AbortEvenIfDisposing(
                QuicAbortDirection.Read,
                Http3ErrorCode.WebTransportSessionGone
            );
        }
    }

    private async Task WriteCapsuleAsync(
        byte[] capsule,
        bool isClose,
        CancellationToken cancellationToken
    )
    {
        var frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule);
        await _connectStreamWriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A writer that waited for the lock while the session was closed or disposed fails as one that arrives after it does
            // (ObjectDisposedException once the session is disposed, the close exception once it is closed), not with what the shut
            // down stream says (CloseAsync, which writes after the session is terminated, is the one caller with isClose)
            if (!isClose)
                ThrowIfClosed();

            if (isClose)
            {
                // The write of the close capsule is not given the caller's token: QuicStream's CancellationAction would abort it with
                // DefaultStreamErrorCode (WT_SESSION_GONE). Its wait is bounded by the close instead, and CloseAsync resets what is still
                // open at the bound with the codes of OT-SES-240. No FIN on this write (see the fields).
                var write = _connectStream
                    .WriteAsync(frame, completeWrites: false, CancellationToken.None)
                    .AsTask();
                try
                {
                    await write.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Abandoned at the bound: the reset of CloseAsync fails the write, and what that throws is observed here (finding F14)
                    _connection.Observe(write);
                    throw;
                }

                // Accepted: the FIN follows the capsule
                _connectStream.CompleteWrites();
            }
            else
            {
                await _connectStream
                    .WriteAsync(frame, completeWrites: false, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _connectStreamWriteLock.Release();
        }
    }

    private async Task CloseOwnedConnectionAsync()
    {
        if (_ownsConnection)
        {
            await _connection.CloseAsync(Http3ErrorCode.NoError).ConfigureAwait(false);
        }
    }

    // Reads the capsules of the CONNECT stream until it ends (RFC 9297, section 3.3)
    private async Task ReadConnectStreamAsync()
    {
        WebTransportCloseInfo? closeInfo = null;
        var closeHandled = false;

        // Armed while a frame header or a capsule is half read (finding F10): a stream that idles between frames is not slow
        ReadDeadline? deadline = null;
        long skipRemaining = 0;

        // What the assembly buffer holds in the budget: its capacity, not its count, because a list keeps what it grew to
        long chargedCapacity = 0;
        try
        {
            var capsuleBuffer = new List<byte>();
            var capsules = new List<Capsule>();

            void ChargeCapacity()
            {
                // An empty buffer gives its array back: the next capsule is a few hundred bytes
                if (capsuleBuffer.Count == 0)
                {
                    capsuleBuffer.Capacity = 0;
                }

                var capacity = capsuleBuffer.Capacity;
                if (capacity > chargedCapacity)
                {
                    _connection.Budget.Reserve(capacity - chargedCapacity);
                }
                else if (capacity < chargedCapacity)
                {
                    _connection.Budget.Release(chargedCapacity - capacity);
                }

                chargedCapacity = capacity;
            }

            var skippedFrames = new FrameRateBudget(
                _connection.Limits.TimeProvider,
                Http3Connection.MaxSkippedFrameBytes,
                Http3Connection.SkippedFrameRefillBytesPerSecond
            );
            var drained = false;

            while (true)
            {
                if (
                    !await _connectReader
                        .WaitForDataAsync(CancellationToken.None)
                        .ConfigureAwait(false)
                )
                    break;

                // A header that arrived whole needs no deadline; one that is half there has one
                if (!_connectReader.TryReadFrameHeader(out var type, out var length))
                {
                    // A capsule that is half read has its deadline already: it is not replaced by one for the header (the
                    // one it replaced would stay armed and end a session that is well)
                    if (deadline is null)
                    {
                        deadline = StartPartialReadDeadline();
                    }

                    var header = await _connectReader
                        .ReadFrameHeaderAsync(CancellationToken.None)
                        .ConfigureAwait(false);
                    if (capsuleBuffer.Count == 0)
                    {
                        deadline.Dispose();
                        deadline = null;
                    }

                    if (header is null)
                        break;

                    (type, length) = header.Value;
                }

                if (type == Http3FrameType.Data)
                {
                    if (closeInfo is not null)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.MessageError,
                            "Data follows the CLOSE_WEBTRANSPORT_SESSION capsule."
                        );

                    if (length == 0)
                    {
                        if (!skippedFrames.TryConsume(0, Http3Connection.FrameHeaderCost))
                        {
                            WebTransportDiagnostics.Refused("skipped-connect-frames");
                            throw new Http3ProtocolException(
                                Http3ErrorCode.ExcessiveLoad,
                                "Too many empty DATA frames on the CONNECT stream."
                            );
                        }

                        continue;
                    }

                    // The capsules are parsed after each chunk: a capsule larger than MaxCapsuleSize is rejected once its
                    // header is read, so the buffer stays bounded whatever the length of the DATA frame
                    var remaining = length;
                    while (remaining > 0)
                    {
                        var segment = await _connectReader
                            .ReadPayloadSegmentAsync(remaining, CancellationToken.None)
                            .ConfigureAwait(false);
                        remaining -= segment.Length;

                        // What is assembled here is held for the peer: it counts in the budget of the connection
                        capsuleBuffer.AddRange(segment.Span);
                        ChargeCapacity();

                        var consumed = Capsule.ReadCapsules(
                            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(capsuleBuffer),
                            capsules,
                            MaxCapsuleSize,
                            ref skipRemaining,
                            out var unknownCapsules
                        );
                        capsuleBuffer.RemoveRange(0, consumed);
                        ChargeCapacity();

                        for (var i = 0; i < unknownCapsules; i++)
                        {
                            if (!skippedFrames.TryConsume(0, Http3Connection.FrameHeaderCost))
                            {
                                WebTransportDiagnostics.Refused("skipped-connect-frames");
                                throw new Http3ProtocolException(
                                    Http3ErrorCode.ExcessiveLoad,
                                    "Too many unknown capsules on the CONNECT stream."
                                );
                            }
                        }

                        foreach (var capsule in capsules)
                        {
                            switch (capsule.Type)
                            {
                                case Capsule.CloseWebTransportSession:
                                    var (errorCode, reason) = Capsule.DecodeClose(
                                        capsule.Value.Span
                                    );
                                    closeInfo = new WebTransportCloseInfo(errorCode, reason);
                                    break;

                                case Capsule.DrainWebTransportSession:
                                    if (drained)
                                    {
                                        if (
                                            !skippedFrames.TryConsume(
                                                0,
                                                Http3Connection.FrameHeaderCost
                                            )
                                        )
                                        {
                                            WebTransportDiagnostics.Refused(
                                                "skipped-connect-frames"
                                            );
                                            throw new Http3ProtocolException(
                                                Http3ErrorCode.ExcessiveLoad,
                                                "Too many DRAIN_WEBTRANSPORT_SESSION capsules on the CONNECT stream."
                                            );
                                        }
                                    }
                                    else
                                    {
                                        drained = true;
                                        OnDrain();
                                    }

                                    break;

                                case Capsule.Datagram:
                                    OnDatagram(capsule.Value);
                                    break;
                            }
                        }

                        capsules.Clear();

                        // CLOSE_WEBTRANSPORT_SESSION is the last capsule of the stream: nothing may follow it in this
                        // chunk or in the rest of this DATA frame (draft-ietf-webtrans-http3, session termination).
                        if (
                            closeInfo is not null
                            && (capsuleBuffer.Count > 0 || skipRemaining > 0 || remaining > 0)
                        )
                            throw new Http3ProtocolException(
                                Http3ErrorCode.MessageError,
                                "Data follows the CLOSE_WEBTRANSPORT_SESSION capsule."
                            );

                        // A capsule that is not complete has a time to be, counted from its first byte (the stream may idle
                        // between capsules)
                        if (consumed > 0 || capsuleBuffer.Count == 0)
                        {
                            deadline?.Dispose();
                            deadline = null;
                        }

                        if (capsuleBuffer.Count > 0 && deadline is null)
                        {
                            deadline = StartPartialReadDeadline();
                        }

                        // The session ends when CLOSE is received, whether or not the peer ends the stream. The reader goes on to the
                        // end of CONNECT (its FIN completes ReadsClosed, which the completion waits for), so the completion runs in
                        // the background, bounded by CloseCapsuleTimeout (OT-SES-240)
                        if (closeInfo is not null && !closeHandled)
                        {
                            closeHandled = true;
                            if (Terminate(closeInfo, exception: null))
                            {
                                _connection.Observe(CompleteAfterPeerCloseAsync());
                            }
                        }
                    }
                }
                else if (
                    type
                        is Http3FrameType.Headers
                            or Http3FrameType.Settings
                            or Http3FrameType.GoAway
                            or Http3FrameType.MaxPushId
                            or Http3FrameType.CancelPush
                            or Http3FrameType.PushPromise
                    || Http3FrameType.IsReservedHttp2Type(type)
                )
                {
                    // RFC 9114 section 4.4: once CONNECT has completed, any known frame other than DATA is a
                    // connection error of type H3_FRAME_UNEXPECTED.
                    throw new Http3ProtocolException(
                        Http3ErrorCode.FrameUnexpected,
                        $"Unexpected frame 0x{type:X} on the CONNECT stream."
                    );
                }
                else if (type == Http3FrameType.WebTransportStream)
                {
                    throw new Http3ProtocolException(
                        _connection.UnexpectedWebTransportStreamErrorCode,
                        "Unexpected WEBTRANSPORT_STREAM frame on the CONNECT stream."
                    );
                }
                else
                {
                    if (closeInfo is not null)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.MessageError,
                            "A frame follows the CLOSE_WEBTRANSPORT_SESSION capsule."
                        );

                    if (!skippedFrames.TryConsume(length, Http3Connection.FrameHeaderCost))
                    {
                        WebTransportDiagnostics.Refused("skipped-connect-frames");
                        throw new Http3ProtocolException(
                            Http3ErrorCode.ExcessiveLoad,
                            "Too many skipped frames on the CONNECT stream."
                        );
                    }

                    await _connectReader
                        .SkipAsync(length, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }

            // A stream that ends inside a capsule is malformed (RFC 9297, section 3.3)
            if (capsuleBuffer.Count != 0 || skipRemaining != 0)
                throw new Http3ProtocolException(
                    Http3ErrorCode.MessageError,
                    "The CONNECT stream ends inside a capsule."
                );

            // The end of the CONNECT stream closes the session; without a capsule, the error code is 0
            if (Terminate(closeInfo ?? new WebTransportCloseInfo(0, ""), exception: null))
            {
                // The endpoint that receives the capsule closes its side of the CONNECT stream
                await CompleteAfterPeerCloseAsync().ConfigureAwait(false);
            }
        }
        catch (Http3ProtocolException ex)
        {
            await FailConnectStreamAsync(ex, closeInfo).ConfigureAwait(false);
        }
        catch (QuicException) when (deadline is { IsExpired: true })
        {
            WebTransportDiagnostics.Refused("capsule-read-timeout");
            await FailConnectStreamAsync(
                    new Http3ProtocolException(
                        Http3ErrorCode.MessageError,
                        "The peer did not finish a frame or a capsule in time."
                    ),
                    closeInfo
                )
                .ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex
                    is QuicException
                        or ObjectDisposedException
                        or InvalidOperationException
                        or AuthenticationException
            )
        {
            if (closeInfo is not null && Terminate(closeInfo, exception: null))
            {
                await CloseOwnedConnectionAsync().ConfigureAwait(false);
                return;
            }

            if (
                Terminate(
                    closeInfo: null,
                    new WebTransportException(
                        WebTransportError.SessionReset,
                        "The session ended abruptly.",
                        ex
                    )
                )
            )
            {
                await CloseOwnedConnectionAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            deadline?.Dispose();
            _connection.Budget.Release(chargedCapacity);
            _connectReader.Release();
        }
    }

    // When it runs out the CONNECT stream is aborted with H3_MESSAGE_ERROR: the pending read throws and the session ends
    private ReadDeadline StartPartialReadDeadline() =>
        new(
            _connection.Limits.CapsuleReadTimeout,
            _connection.Limits.TimeProvider,
            () => _connectStream.Abort(QuicAbortDirection.Both, Http3ErrorCode.MessageError)
        );

    // The peer broke the rules on the CONNECT stream: H3_FRAME_UNEXPECTED (RFC 9114 section 4.4) and
    // H3_FRAME_ERROR (RFC 9114 section 7.1) are connection errors; other errors abort the CONNECT stream.
    // Terminate the session before closing the connection so Closed records ProtocolError rather than racing
    // with OnConnectionClosed (SessionReset).
    private async Task FailConnectStreamAsync(
        Http3ProtocolException exception,
        WebTransportCloseInfo? closeInfo
    )
    {
        var isConnectionError =
            exception.ErrorCode is Http3ErrorCode.FrameUnexpected or Http3ErrorCode.FrameError;
        if (!isConnectionError)
        {
            _connectStream.Abort(QuicAbortDirection.Both, exception.ErrorCode);
        }

        // A peer that closed the session and then broke the rules still closed it
        Terminate(
            closeInfo,
            closeInfo is null
                ? new WebTransportException(
                    WebTransportError.ProtocolError,
                    exception.Message,
                    exception
                )
                : null
        );

        if (isConnectionError)
        {
            _connection.CloseOnProtocolError(exception);
        }

        await CloseOwnedConnectionAsync().ConfigureAwait(false);
    }

    // The peer closed the session: this side ends its sending direction of CONNECT and stops its receiving direction within
    // CloseCapsuleTimeout, counted from when it learned of the close, then closes the connection of a session that owns it (OT-SES-240)
    private async Task CompleteAfterPeerCloseAsync()
    {
        await CompleteConnectStreamAsync().ConfigureAwait(false);
        await CloseOwnedConnectionAsync().ConfigureAwait(false);
    }

    // The write lock is part of the bound: a write that stalls on the peer's credit (a DrainAsync) is ended by the reset that follows
    // the bound, which also fails that write
    private async Task CompleteConnectStreamAsync()
    {
        using CancellationTokenSource timeout = new(
            CloseCapsuleTimeout,
            _connection.Limits.TimeProvider
        );
        try
        {
            await _connectStreamWriteLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                _connectStream.CompleteWrites();
                await _connectStream.WritesClosed.WaitAsync(timeout.Token).ConfigureAwait(false);
                await _connectStream.ReadsClosed.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            finally
            {
                _connectStreamWriteLock.Release();
            }
        }
        catch (Exception ex)
            when (ex
                    is QuicException
                        or OperationCanceledException
                        or ObjectDisposedException
                        or AuthenticationException
            )
        {
            WebTransportDiagnostics.Dropped("complete-connect-stream");
        }
        finally
        {
            AbortUnfinishedConnect();
        }
    }

    internal void OnConnectionClosed(Exception exception)
    {
        Terminate(
            closeInfo: null,
            new WebTransportException(
                WebTransportError.SessionReset,
                "The connection of the session was closed.",
                exception
            )
        );
    }

    internal void OnDrain() => _draining.TrySetResult();

    // A datagram of the QUIC connection or of a DATAGRAM capsule. Datagrams are unreliable (RFC 9297, section 3.5), so one
    // that is too long for a path, or does not fit the queue or the budget of the connection, is dropped: the oldest ones of
    // this session go first to make room.
    internal void OnDatagram(ReadOnlyMemory<byte> payload)
    {
        if (
            payload.Length > Http3Connection.MaxDatagramLength
            || payload.Length + DatagramEntryOverhead > _datagramQueueMaxBytes
        )
            return;

        // A queued datagram holds its entry in the channel and its array header too, which a datagram of one byte would not pay
        var charge = payload.Length + DatagramEntryOverhead;

        lock (_datagramLock)
        {
            if (_datagramBytesReleased)
                return;

            while (
                _datagramQueueBytes + charge > _datagramQueueMaxBytes
                || !_connection.Budget.TryReserveDroppable(charge)
            )
            {
                if (!_datagrams.Reader.TryRead(out var oldest))
                {
                    WebTransportDiagnostics.Refused("datagram-budget");
                    return;
                }

                UncountDatagram(oldest.Length);
            }

            if (_datagrams.Writer.TryWrite(payload))
            {
                _datagramQueueBytes += charge;
            }
            else
            {
                _connection.Budget.Release(charge);
            }
        }
    }

    // A datagram left the queue: its bytes go back to the budget of the connection (unless the session ended and already gave
    // its queue back)
    private void UncountDatagram(int length)
    {
        lock (_datagramLock)
        {
            if (_datagramBytesReleased)
                return;

            _datagramQueueBytes -= length + DatagramEntryOverhead;
            _connection.Budget.Release(length + DatagramEntryOverhead);
        }
    }

    internal void OnIncomingStream(QuicStream stream)
    {
#pragma warning disable CA2000 // Dispose objects before losing scope: AcceptStreamAsync returns it, or it is disposed below
        var webTransportStream = new WebTransportStream(this, stream, isOutbound: false);
#pragma warning restore CA2000
        long refusal;
        lock (_lock)
        {
            if (_isTerminated)
            {
                refusal = Http3ErrorCode.WebTransportSessionGone;
            }
            else if (_inboundStreamCount >= _connection.Limits.MaxStreamsPerSession)
            {
                WebTransportDiagnostics.Refused("streams-per-session");
                refusal = Http3ErrorCode.ExcessiveLoad;
            }
            else
            {
                _streams.Add(webTransportStream);
                _inboundStreamCount++;
                refusal = 0;
            }
        }

        if (refusal == 0 && !_incomingStreams.Writer.TryWrite(webTransportStream))
        {
            refusal = Http3ErrorCode.WebTransportSessionGone;
        }

        if (refusal != 0)
        {
            webTransportStream.AbortWithHttp3Error(refusal);
            _connection.Observe(webTransportStream.DisposeAsync().AsTask());
        }
    }

    private bool TryAddStream(WebTransportStream stream)
    {
        lock (_lock)
        {
            if (_isTerminated)
                return false;

            _streams.Add(stream);
            return true;
        }
    }

    internal void RemoveStream(WebTransportStream stream)
    {
        lock (_lock)
        {
            if (_streams.Remove(stream) && !stream.IsOutbound)
            {
                _inboundStreamCount--;
            }
        }
    }

    // Ends the session once: its streams are reset, its queues are completed. Returns false when it already ended.
    internal bool Terminate(
        WebTransportCloseInfo? closeInfo,
        WebTransportException? exception,
        bool closeRequested = false
    )
    {
        WebTransportStream[] streams;
        lock (_lock)
        {
            if (_isTerminated)
                return false;

            _isTerminated = true;

            // The same step as _isTerminated: a DisposeAsync that sees the session ended also sees that this side ends it
            if (closeRequested)
                _closeRequested = true;
            streams = [.. _streams];
            _streams.Clear();
            _inboundStreamCount = 0;
        }

        _closeException =
            exception
            ?? new WebTransportException(WebTransportError.SessionClosed, "The session is closed.");
        foreach (var stream in streams)
        {
            if (!stream.IsCompleted)
            {
                stream.AbortWithHttp3Error(Http3ErrorCode.WebTransportSessionGone);
            }
        }

        _incomingStreams.Writer.TryComplete();
        _datagrams.Writer.TryComplete();
        ReleaseDatagramBudget();
        _connection.UnregisterSession(this);
        if (closeInfo is not null)
        {
            _closed.TrySetResult(closeInfo);
        }
        else
        {
            // Closed is a task the application may never look at: its failure is reported to whoever awaits it, and is not
            // left to the finalizer (finding F14)
            _closed.TrySetException(_closeException);
            _ = _closed.Task.Exception;
        }

        return true;
    }

    // The session ended: what it queued is no longer held for the peer, the budget of the connection is free for the others
    private void ReleaseDatagramBudget()
    {
        lock (_datagramLock)
        {
            if (_datagramBytesReleased)
                return;

            _datagramBytesReleased = true;
            _connection.Budget.Release(_datagramQueueBytes);
            _datagramQueueBytes = 0;
        }
    }

    private void ThrowIfClosed()
    {
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
        if (_closeException is { } exception)
            throw exception;
    }

    private WebTransportException GetClosedException() =>
        _closeException
        ?? new WebTransportException(WebTransportError.SessionClosed, "The session is closed.");
}

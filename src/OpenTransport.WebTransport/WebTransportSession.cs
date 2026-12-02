// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportSession.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Buffers;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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
    private const int MaxCapsuleSize = 64 * 1024;
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);
    private static readonly SslApplicationProtocol Http3Protocol = SslApplicationProtocol.Http3;

    private readonly Http3Connection _connection;
    private readonly QuicStream _connectStream;
    private readonly Http3FrameReader _connectReader;
    private readonly bool _ownsConnection;
    private readonly Channel<WebTransportStream> _incomingStreams;
    private readonly Channel<ReadOnlyMemory<byte>> _datagrams;
    private readonly int _datagramQueueMaxBytes;
    private long _datagramQueueBytes; // guarded by _datagramLock
    private readonly Lock _datagramLock = new();
    private readonly TaskCompletionSource<WebTransportCloseInfo> _closed = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly TaskCompletionSource _draining = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly Lock _lock = new();
    private readonly HashSet<WebTransportStream> _streams = [];
    private readonly SemaphoreSlim _connectStreamWriteLock = new(1, 1);
    private WebTransportException? _closeException;
    private bool _isEstablished;
    private bool _isTerminated;
    private int _disposed;

    internal WebTransportSession(
        Http3Connection connection,
        QuicStream connectStream,
        Http3FrameReader connectReader,
        int datagramQueueCapacity,
        int datagramQueueMaxBytes,
        int pendingStreamCapacity,
        bool ownsConnection
    )
    {
        _connection = connection;
        _connectStream = connectStream;
        _connectReader = connectReader;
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
            dropped => _datagramQueueBytes -= dropped.Length
        );
        _ = _closed.Task.Exception;
    }

    /// <summary>Gets the identifier of the session: the identifier of its CONNECT stream.</summary>
    public long SessionId => _connectStream.Id;

    /// <summary>Gets the application protocol the server picked from the protocols the client offered (<c>wt-protocol</c>), if any.</summary>
    public string? Protocol { get; private set; }

    /// <summary>Gets the headers of the response to the CONNECT request, without the pseudo-headers.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ResponseHeaders { get; private set; } = [];

    /// <summary>Gets the address of the peer.</summary>
    public IPEndPoint? RemoteEndPoint => _connection.Quic.RemoteEndPoint;

    /// <summary>Gets the certificate of the server, for a client session.</summary>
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

    /// <summary>Opens a WebTransport session to a server.</summary>
    /// <param name="uri">The <c>https</c> URL of the session.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The token to cancel the operation.</param>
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

        options ??= new WebTransportClientOptions();

        // Everything is checked before the handshake: a refused option costs no connection
        var certificateHashes = ValidateOptions(options);
        var fields = BuildRequestFields(uri, options);

        // The host of the URL is already in ASCII (punycode) when the URL comes from a URL parser; IPv6 hosts lose their brackets
        var host = uri.Host.Trim('[', ']');

        var quicOptions = new QuicClientConnectionOptions
        {
            RemoteEndPoint = new DnsEndPoint(host, uri.Port),
            DatagramReceiveEnabled = true,
            DatagramMaxReceiveLength = Http3Connection.MaxDatagramLength + 8,
            MaxInboundBidirectionalStreams = options.MaxIncomingStreams,

            // The control stream and the QPACK streams of the server
            MaxInboundUnidirectionalStreams = Math.Min(
                ushort.MaxValue,
                options.MaxIncomingStreams + 3
            ),
            IdleTimeout = options.IdleTimeout,
            DefaultCloseErrorCode = Http3ErrorCode.NoError,
            DefaultStreamErrorCode = Http3ErrorCode.WebTransportSessionGone,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [Http3Protocol],
                TargetHost = host,
                RemoteCertificateValidationCallback =
                    certificateHashes.Length > 0
                        ? (_, certificate, _, _) =>
                            IsCertificateHashAllowed(certificate, certificateHashes)
                        : options.RemoteCertificateValidationCallback,
            },
        };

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
        var connection = new Http3Connection(quic, onRequest: null, maxSessions: 1);
        WebTransportSession? session = null;
        try
        {
            await connection.StartAsync(cancellationToken).ConfigureAwait(false);

            // The client waits for the SETTINGS of the server before sending a WebTransport request
            var settings = await connection
                .PeerSettings.WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!settings.SupportsWebTransport)
                throw new WebTransportException(
                    WebTransportError.NotSupported,
                    "The server does not support WebTransport over HTTP/3."
                );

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
                options.ReceivedDatagramQueueCapacity,
                options.ReceivedDatagramQueueMaxBytes,
                options.MaxPendingIncomingStreams,
                ownsConnection: true
            );
            connection.RegisterSession(session);

            await Http3Connection
                .WriteHeadersAsync(stream, fields, completeWrites: false, cancellationToken)
                .ConfigureAwait(false);

            List<QPackField> response;
            int status;
            while (true)
            {
                response = await Http3Connection
                    .ReadHeadersAsync(reader, firstFrameType: null, cancellationToken)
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

                // Interim responses are skipped
                if (status is >= 200 or 101)
                    break;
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
            var protocolValue = headers.FirstOrDefault(header => header.Key == "wt-protocol").Value;
            session.Protocol = protocolValue is null
                ? null
                : StructuredFieldStrings.ParseItem(protocolValue);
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

            await connection.CloseAsync(Http3ErrorCode.NoError).ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw ex switch
            {
                WebTransportException or OperationCanceledException => ex,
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
                _ => ex,
            };
        }
    }

    // The limits of a request the client will send: a peer of this library accepts at most MaxFieldSectionSize of fields
    private const int MaxProtocols = 32;
    private const int MaxProtocolLength = 256;
    private const int Sha256Length = 32;

    // Throws ArgumentException (or a subclass) for an option that cannot work; returns the certificate hashes, copied
    private static byte[][] ValidateOptions(WebTransportClientOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxIncomingStreams, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            options.MaxIncomingStreams,
            ushort.MaxValue - 3
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxPendingIncomingStreams, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ReceivedDatagramQueueCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ReceivedDatagramQueueMaxBytes, 1);
        Http3Connection.ThrowIfInvalidIdleTimeout(options.IdleTimeout);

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

        return hashes;
    }

    private static List<QPackField> BuildRequestFields(Uri uri, WebTransportClientOptions options)
    {
        var fields = new List<QPackField>
        {
            new(":method", "CONNECT"),
            new(":protocol", "webtransport"),
            new(":scheme", "https"),
            new(":authority", uri.Authority),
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

        if (fields.Sum(field => field.Size) > Http3Connection.MaxFieldSectionSize)
            throw new ArgumentException(
                $"The request fields are larger than {Http3Connection.MaxFieldSectionSize} bytes.",
                nameof(options)
            );

        return fields;
    }

    // The serverCertificateHashes rules of the WebTransport specification: the SHA-256 hash of the certificate is in the
    // list, the certificate is valid now, and its validity period is at most 14 days.
    private static bool IsCertificateHashAllowed(X509Certificate? certificate, byte[][] hashes)
    {
        if (certificate is not X509Certificate2 certificate2)
            return false;

        var now = DateTime.UtcNow;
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

        _ = ReadConnectStreamAsync();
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
        catch (QuicException ex)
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
            lock (_datagramLock)
            {
                _datagramQueueBytes -= datagram.Length;
            }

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
        catch (QuicException ex)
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
            await stream.DisposeAsync().ConfigureAwait(false);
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
                completeWrites: false,
                cancellationToken
            )
            .ConfigureAwait(false);
    }

    /// <summary>Closes the session with an application error code and a reason (CLOSE_WEBTRANSPORT_SESSION capsule). Its streams are aborted.</summary>
    /// <param name="errorCode">The application error code.</param>
    /// <param name="reason">The reason, at most 1024 bytes in UTF-8.</param>
    /// <param name="cancellationToken">The token to stop waiting for the peer to receive the capsule.</param>
    public async ValueTask CloseAsync(
        uint errorCode = 0,
        string reason = "",
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(reason);
        var capsule = Capsule.EncodeClose(errorCode, reason);
        if (!Terminate(new WebTransportCloseInfo(errorCode, reason), exception: null))
            return;

        try
        {
            await WriteCapsuleAsync(capsule, completeWrites: true, cancellationToken)
                .ConfigureAwait(false);
            await _connectStream
                .WritesClosed.WaitAsync(CloseTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex
                    is QuicException
                        or TimeoutException
                        or ObjectDisposedException
                        or InvalidOperationException
            ) { }

        await CloseOwnedConnectionAsync().ConfigureAwait(false);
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
        }

        await _connectStream.DisposeAsync().ConfigureAwait(false);
        if (_ownsConnection)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }

        _connectStreamWriteLock.Dispose();
    }

    private async Task WriteCapsuleAsync(
        byte[] capsule,
        bool completeWrites,
        CancellationToken cancellationToken
    )
    {
        var frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule);
        await _connectStreamWriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _connectStream
                .WriteAsync(frame, completeWrites, cancellationToken)
                .ConfigureAwait(false);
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
        try
        {
            var capsuleBuffer = new List<byte>();
            var capsules = new List<Capsule>();
            var chunk = new byte[16 * 1024];
            while (true)
            {
                var header = await _connectReader
                    .ReadFrameHeaderAsync(CancellationToken.None)
                    .ConfigureAwait(false);
                if (header is null)
                    break;

                var (type, length) = header.Value;
                if (type == Http3FrameType.Data)
                {
                    if (closeInfo is not null && length > 0)
                        throw new Http3ProtocolException(
                            Http3ErrorCode.MessageError,
                            "Data follows the CLOSE_WEBTRANSPORT_SESSION capsule."
                        );

                    // The capsules are parsed after each chunk: a capsule larger than MaxCapsuleSize is rejected once its
                    // header is read, so the buffer stays bounded whatever the length of the DATA frame
                    var remaining = length;
                    while (remaining > 0)
                    {
                        var read = await _connectReader
                            .ReadPayloadChunkAsync(
                                chunk.AsMemory(0, (int)Math.Min(chunk.Length, remaining)),
                                CancellationToken.None
                            )
                            .ConfigureAwait(false);
                        remaining -= read;
                        capsuleBuffer.AddRange(chunk.AsSpan(0, read));

                        var consumed = Capsule.ReadCapsules(
                            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(capsuleBuffer),
                            capsules,
                            MaxCapsuleSize
                        );
                        capsuleBuffer.RemoveRange(0, consumed);

                        // CLOSE_WEBTRANSPORT_SESSION is the last capsule of the stream: nothing may follow it, not even the start of
                        // another capsule (draft-ietf-webtrans-http3, session termination)
                        if (closeInfo is not null && capsuleBuffer.Count > 0)
                            throw new Http3ProtocolException(
                                Http3ErrorCode.MessageError,
                                "Data follows the CLOSE_WEBTRANSPORT_SESSION capsule."
                            );

                        foreach (var capsule in capsules)
                        {
                            if (closeInfo is not null)
                                throw new Http3ProtocolException(
                                    Http3ErrorCode.MessageError,
                                    "A capsule follows the CLOSE_WEBTRANSPORT_SESSION capsule."
                                );

                            switch (capsule.Type)
                            {
                                case Capsule.CloseWebTransportSession:
                                    var (errorCode, reason) = Capsule.DecodeClose(
                                        capsule.Value.Span
                                    );
                                    closeInfo = new WebTransportCloseInfo(errorCode, reason);
                                    break;

                                case Capsule.DrainWebTransportSession:
                                    OnDrain();
                                    break;

                                case Capsule.Datagram:
                                    OnDatagram(capsule.Value);
                                    break;
                            }
                        }

                        capsules.Clear();

                        // The session ends when CLOSE is received, whether or not the peer ends the stream
                        if (closeInfo is not null && !closeHandled)
                        {
                            closeHandled = true;
                            if (Terminate(closeInfo, exception: null))
                            {
                                await CompleteConnectStreamAsync().ConfigureAwait(false);
                                await CloseOwnedConnectionAsync().ConfigureAwait(false);
                            }
                        }
                    }
                }
                else if (type == Http3FrameType.Headers)
                {
                    // Trailers
                    await _connectReader
                        .SkipAsync(length, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                else if (
                    type
                        is Http3FrameType.Settings
                            or Http3FrameType.GoAway
                            or Http3FrameType.MaxPushId
                            or Http3FrameType.CancelPush
                            or Http3FrameType.PushPromise
                    || Http3FrameType.IsReservedHttp2Type(type)
                )
                {
                    throw new Http3ProtocolException(
                        Http3ErrorCode.FrameUnexpected,
                        $"Unexpected frame 0x{type:X} on the CONNECT stream."
                    );
                }
                else
                {
                    await _connectReader
                        .SkipAsync(length, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }

            // A stream that ends inside a capsule is malformed (RFC 9297, section 3.3)
            if (capsuleBuffer.Count != 0)
                throw new Http3ProtocolException(
                    Http3ErrorCode.MessageError,
                    "The CONNECT stream ends inside a capsule."
                );

            // The end of the CONNECT stream closes the session; without a capsule, the error code is 0
            if (Terminate(closeInfo ?? new WebTransportCloseInfo(0, ""), exception: null))
            {
                // The endpoint that receives the capsule closes its side of the CONNECT stream
                await CompleteConnectStreamAsync().ConfigureAwait(false);
                await CloseOwnedConnectionAsync().ConfigureAwait(false);
            }
        }
        catch (Http3ProtocolException ex)
        {
            _connectStream.Abort(QuicAbortDirection.Both, ex.ErrorCode);
            // A peer that closed the session and then broke the rules still closed it
            Terminate(
                closeInfo,
                closeInfo is null
                    ? new WebTransportException(WebTransportError.ProtocolError, ex.Message, ex)
                    : null
            );
            await CloseOwnedConnectionAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is QuicException or ObjectDisposedException or InvalidOperationException)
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
    }

    private async Task CompleteConnectStreamAsync()
    {
        await _connectStreamWriteLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _connectStream.CompleteWrites();
            await _connectStream.WritesClosed.WaitAsync(CloseTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
            when (ex is QuicException or TimeoutException or ObjectDisposedException) { }
        finally
        {
            _connectStreamWriteLock.Release();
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
    // that is too long for a path, or does not fit the queue, is dropped: the oldest ones go first to make room.
    internal void OnDatagram(ReadOnlyMemory<byte> payload)
    {
        if (
            payload.Length > Http3Connection.MaxDatagramLength
            || payload.Length > _datagramQueueMaxBytes
        )
            return;

        lock (_datagramLock)
        {
            while (
                _datagramQueueBytes + payload.Length > _datagramQueueMaxBytes
                && _datagrams.Reader.TryRead(out var oldest)
            )
            {
                _datagramQueueBytes -= oldest.Length;
            }

            if (_datagrams.Writer.TryWrite(payload))
            {
                _datagramQueueBytes += payload.Length;
            }
        }
    }

    internal void OnIncomingStream(QuicStream stream)
    {
#pragma warning disable CA2000 // Dispose objects before losing scope: AcceptStreamAsync returns it, or it is disposed below
        var webTransportStream = new WebTransportStream(this, stream, isOutbound: false);
#pragma warning restore CA2000
        if (
            !TryAddStream(webTransportStream)
            || !_incomingStreams.Writer.TryWrite(webTransportStream)
        )
        {
            webTransportStream.AbortSessionGone();
            _ = webTransportStream.DisposeAsync().AsTask();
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
            _streams.Remove(stream);
        }
    }

    // Ends the session once: its streams are reset, its queues are completed. Returns false when it already ended.
    internal bool Terminate(WebTransportCloseInfo? closeInfo, WebTransportException? exception)
    {
        WebTransportStream[] streams;
        lock (_lock)
        {
            if (_isTerminated)
                return false;

            _isTerminated = true;
            streams = [.. _streams];
            _streams.Clear();
        }

        _closeException =
            exception
            ?? new WebTransportException(WebTransportError.SessionClosed, "The session is closed.");
        foreach (var stream in streams)
        {
            if (!stream.IsCompleted)
            {
                stream.AbortSessionGone();
            }
        }

        _incomingStreams.Writer.TryComplete();
        _datagrams.Writer.TryComplete();
        _connection.UnregisterSession(this);
        if (closeInfo is not null)
        {
            _closed.TrySetResult(closeInfo);
        }
        else
        {
            _closed.TrySetException(_closeException);
        }

        return true;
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

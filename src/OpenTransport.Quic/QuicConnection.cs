using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;
using OpenTransport.Quic.Interop;

namespace OpenTransport.Quic;

/// <summary>
/// A QUIC connection. It opens and accepts <see cref="QuicStream"/>s and, as an addition to
/// System.Net.Quic, sends and receives RFC 9221 datagrams (see the datagram members).
/// </summary>
public sealed partial class QuicConnection : IAsyncDisposable
{
    private readonly MsQuicSafeHandle _handle;
    private readonly TaskCompletionSource _connectedTcs = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly TaskCompletionSource _shutdownCompleteTcs = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly Channel<QuicStream> _acceptQueue = Channel.CreateUnbounded<QuicStream>(
        new UnboundedChannelOptions { SingleWriter = true }
    );

    private MsQuicSafeHandle? _configuration;
    private RemoteCertificateValidationCallback? _validationCallback;
    private string _targetHost = string.Empty;
    private long _defaultStreamErrorCode;
    private long _defaultCloseErrorCode;
    private int _disposed;
    private int _shutdownStarted;
    private IPEndPoint? _remoteEndPoint;
    private IPEndPoint? _localEndPoint;
    private SslApplicationProtocol _negotiatedApplicationProtocol;
    private X509Certificate2? _remoteCertificate;

    /// <summary>Creates the connection object of an outbound connection.</summary>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The context handle is owned by the safe handle, which the connection disposes."
    )]
    private unsafe QuicConnection()
    {
        GCHandle context = GCHandle.Alloc(this);
        try
        {
            MsQuicApi api = MsQuicApi.Instance;
            nint handle;
            MsQuicApi.ThrowIfFailed(
                api.Table->ConnectionOpen(
                    api.Registration,
                    (delegate* unmanaged[Cdecl]<nint, void*, void*, int>)&NativeCallback,
                    MsQuicSafeHandle.ContextPointer(context),
                    &handle
                ),
                "ConnectionOpen"
            );
            _handle = new MsQuicSafeHandle(
                handle,
                api.Table->ConnectionClose,
                MsQuicHandleType.Connection,
                context
            );
        }
        catch
        {
            context.Free();
            throw;
        }
    }

    /// <summary>Wraps a connection msquic handed to a listener.</summary>
    internal unsafe QuicConnection(nint handle, QuicNewConnectionInfo* info)
    {
        GCHandle context = GCHandle.Alloc(this);
        MsQuicApi api = MsQuicApi.Instance;
        _handle = new MsQuicSafeHandle(
            handle,
            api.Table->ConnectionClose,
            MsQuicHandleType.Connection,
            context
        );
        api.Table->SetCallbackHandler(
            handle,
            (delegate* unmanaged[Cdecl]<nint, void*, void*, int>)&NativeCallback,
            MsQuicSafeHandle.ContextPointer(context)
        );
        _remoteEndPoint = MsQuicApi.ToIPEndPoint(info->RemoteAddress);
        _localEndPoint = MsQuicApi.ToIPEndPoint(info->LocalAddress);
    }

    /// <summary>Whether msquic can be loaded on this machine.</summary>
    public static bool IsSupported
    {
        get
        {
            try
            {
                return MsQuicApi.Instance.Registration != 0;
            }
            catch (PlatformNotSupportedException)
            {
                return false;
            }
        }
    }

    /// <summary>The local end point.</summary>
    public IPEndPoint LocalEndPoint =>
        _localEndPoint ?? throw new InvalidOperationException("The connection is not established.");

    /// <summary>The remote end point.</summary>
    public IPEndPoint RemoteEndPoint =>
        _remoteEndPoint
        ?? throw new InvalidOperationException("The connection is not established.");

    /// <summary>The name of the server the client connected to, used for the SNI extension.</summary>
    public string TargetHostName => _targetHost;

    /// <summary>The certificate the peer sent: always set on an outbound connection.</summary>
    public X509Certificate? RemoteCertificate => _remoteCertificate;

    /// <summary>The negotiated application protocol.</summary>
    public SslApplicationProtocol NegotiatedApplicationProtocol => _negotiatedApplicationProtocol;

    /// <summary>Connects to a server.</summary>
    /// <param name="options">The connection options.</param>
    /// <param name="cancellationToken">Cancels the attempt.</param>
    /// <returns>The established connection.</returns>
    public static ValueTask<QuicConnection> ConnectAsync(
        QuicClientConnectionOptions options,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("msquic could not be loaded.");
        }

        options.Validate(nameof(options));
        return StartConnectAsync(options, cancellationToken);

        [SuppressMessage(
            "Reliability",
            "CA2000:Dispose objects before losing scope",
            Justification = "Ownership of the connection passes to the caller; it is disposed here when connecting fails."
        )]
        static async ValueTask<QuicConnection> StartConnectAsync(
            QuicClientConnectionOptions options,
            CancellationToken cancellationToken
        )
        {
            var connection = new QuicConnection();
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken
            );
            if (
                options.HandshakeTimeout != Timeout.InfiniteTimeSpan
                && options.HandshakeTimeout != TimeSpan.Zero
            )
            {
                linked.CancelAfter(options.HandshakeTimeout);
            }

            try
            {
                await connection.FinishConnectAsync(options, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                throw new QuicException(
                    QuicError.ConnectionTimeout,
                    null,
                    "The connection attempt timed out."
                );
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            return connection;
        }
    }

    /// <summary>Opens a stream to the peer.</summary>
    /// <param name="type">The stream direction.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The stream.</returns>
    public async ValueTask<QuicStream> OpenOutboundStreamAsync(
        QuicStreamType type,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var stream = new QuicStream(_handle.DangerousGetHandle(), type, _defaultStreamErrorCode);
        try
        {
            await stream.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return stream;
    }

    /// <summary>Waits for the peer to open a stream.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The stream.</returns>
    public async ValueTask<QuicStream> AcceptInboundStreamAsync(
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        try
        {
            return await _acceptQueue.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }

    /// <summary>Closes the connection and waits until msquic finished shutting it down.</summary>
    /// <param name="errorCode">The application error code sent to the peer.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>A task that completes when the connection is closed.</returns>
    public ValueTask CloseAsync(long errorCode, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentOutOfRangeException.ThrowIfNegative(errorCode);
        if (Interlocked.Exchange(ref _shutdownStarted, 1) == 0)
        {
            ShutdownNative(MsQuicConstants.CONNECTION_SHUTDOWN_FLAG_NONE, (ulong)errorCode);
        }

        return new ValueTask(_shutdownCompleteTcs.Task.WaitAsync(cancellationToken));
    }

    /// <summary>Closes the connection with the default close error code and releases all native handles.</summary>
    /// <returns>A task that completes when the handles are closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _shutdownStarted, 1) == 0)
        {
            ShutdownNative(
                _connectedTcs.Task.IsCompletedSuccessfully
                    ? MsQuicConstants.CONNECTION_SHUTDOWN_FLAG_NONE
                    : MsQuicConstants.CONNECTION_SHUTDOWN_FLAG_SILENT,
                (ulong)_defaultCloseErrorCode
            );
        }

        // SHUTDOWN_COMPLETE is the last event msquic raises: afterwards the handle can be closed.
        await _shutdownCompleteTcs.Task.ConfigureAwait(false);
        _handle.Dispose();
        _configuration?.Dispose();
        _remoteCertificate?.Dispose();
        while (_acceptQueue.Reader.TryRead(out QuicStream? stream))
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override string ToString() => $"QuicConnection {_localEndPoint} -> {_remoteEndPoint}";

    private async ValueTask FinishConnectAsync(
        QuicClientConnectionOptions options,
        CancellationToken cancellationToken
    )
    {
        _defaultStreamErrorCode = options.DefaultStreamErrorCode;
        _defaultCloseErrorCode = options.DefaultCloseErrorCode;
        SslClientAuthenticationOptions authentication = options.ClientAuthenticationOptions;
        _validationCallback = authentication.RemoteCertificateValidationCallback;

        IPEndPoint remote;
        string? host = null;
        if (options.RemoteEndPoint is IPEndPoint ipEndPoint)
        {
            remote = ipEndPoint;
        }
        else if (options.RemoteEndPoint is DnsEndPoint dnsEndPoint)
        {
            host = dnsEndPoint.Host;
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, cancellationToken)
                .ConfigureAwait(false);
            if (addresses.Length == 0)
            {
                throw new System.Net.Sockets.SocketException(
                    (int)System.Net.Sockets.SocketError.HostNotFound
                );
            }

            remote = new IPEndPoint(addresses[0], dnsEndPoint.Port);
        }
        else
        {
            throw new ArgumentException(
                "RemoteEndPoint must be an IPEndPoint or a DnsEndPoint.",
                nameof(options)
            );
        }

        _targetHost = authentication.TargetHost ?? host ?? remote.Address.ToString();
        StartConnect(options, remote);
        await _connectedTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private unsafe void StartConnect(QuicClientConnectionOptions options, IPEndPoint remote)
    {
        // RFC 6066 forbids IP literals in the SNI extension.
        string? serverName = IPAddress.TryParse(_targetHost, out _) ? null : _targetHost;
        QuicAddr remoteAddress = MsQuicApi.ToQuicAddr(remote);
        MsQuicApi api = MsQuicApi.Instance;
        MsQuicApi.ThrowIfFailed(
            api.Table->SetParam(
                _handle.DangerousGetHandle(),
                MsQuicConstants.PARAM_CONN_REMOTE_ADDRESS,
                QuicAddr.SIZE,
                &remoteAddress
            ),
            "SetParam(REMOTE_ADDRESS)"
        );

        _configuration = MsQuicConfiguration.CreateClient(options);
        byte[] serverNameBytes = serverName is null
            ? []
            : Encoding.UTF8.GetBytes(serverName + "\0");
        fixed (byte* serverNamePointer = serverNameBytes)
        {
            MsQuicApi.ThrowIfFailed(
                api.Table->ConnectionStart(
                    _handle.DangerousGetHandle(),
                    _configuration.DangerousGetHandle(),
                    (ushort)remoteAddress.Family,
                    serverName is null ? null : serverNamePointer,
                    (ushort)remote.Port
                ),
                "ConnectionStart"
            );
        }
    }

    /// <summary>Completes the server side handshake by giving msquic the connection's configuration.</summary>
    internal ValueTask FinishHandshakeAsync(
        QuicServerConnectionOptions options,
        string targetHost,
        CancellationToken cancellationToken
    )
    {
        _defaultStreamErrorCode = options.DefaultStreamErrorCode;
        _defaultCloseErrorCode = options.DefaultCloseErrorCode;
        _targetHost = targetHost;
        SetServerConfiguration(options);
        return new ValueTask(_connectedTcs.Task.WaitAsync(cancellationToken));
    }

    private unsafe void SetServerConfiguration(QuicServerConnectionOptions options)
    {
        _configuration = MsQuicConfiguration.CreateServer(options);
        MsQuicApi.ThrowIfFailed(
            MsQuicApi.Instance.Table->ConnectionSetConfiguration(
                _handle.DangerousGetHandle(),
                _configuration.DangerousGetHandle()
            ),
            "ConnectionSetConfiguration"
        );
    }

    private unsafe void ShutdownNative(uint flags, ulong errorCode) =>
        MsQuicApi.Instance.Table->ConnectionShutdown(
            _handle.DangerousGetHandle(),
            flags,
            errorCode
        );

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An exception must not cross into native code: it is recorded on the connection and surfaced to its users."
    )]
    private static unsafe int NativeCallback(nint connection, void* context, void* connectionEvent)
    {
        var instance = (QuicConnection)GCHandle.FromIntPtr((nint)context).Target!;
        try
        {
            return instance.HandleConnectionEvent(connectionEvent);
        }
        catch (Exception ex)
        {
            instance.Fault(ex);
            return MsQuicStatus.INTERNAL_ERROR;
        }
    }

    private unsafe int HandleConnectionEvent(void* connectionEvent)
    {
        var type = (ConnectionEventType)(*(int*)connectionEvent);
        void* payload = (byte*)connectionEvent + EventLayout.PAYLOAD_OFFSET;
        switch (type)
        {
            case ConnectionEventType.Connected:
                HandleConnected((ConnectedData*)payload);
                break;
            case ConnectionEventType.ShutdownInitiatedByTransport:
                var byTransport = (ShutdownByTransportData*)payload;
                HandleShutdownInitiated(
                    QuicStatusMapper.CreateException(
                        byTransport->Status,
                        "The connection was closed by the transport"
                    )
                );
                break;
            case ConnectionEventType.ShutdownInitiatedByPeer:
                long errorCode = (long)((ShutdownByPeerData*)payload)->ErrorCode;
                HandleShutdownInitiated(
                    new QuicException(
                        QuicError.ConnectionAborted,
                        errorCode,
                        "The connection was closed by the peer."
                    )
                );
                break;
            case ConnectionEventType.ShutdownComplete:
                HandleShutdownComplete();
                break;
            case ConnectionEventType.PeerStreamStarted:
                HandlePeerStreamStarted((PeerStreamStartedData*)payload);
                break;
            case ConnectionEventType.PeerCertificateReceived:
                return HandlePeerCertificateReceived((PeerCertificateReceivedData*)payload);
            case ConnectionEventType.DatagramStateChanged:
                HandleDatagramStateChanged((DatagramStateChangedData*)payload);
                break;
            case ConnectionEventType.DatagramReceived:
                HandleDatagramReceived((DatagramReceivedData*)payload);
                break;
            case ConnectionEventType.DatagramSendStateChanged:
                HandleDatagramSendStateChanged((DatagramSendStateChangedData*)payload);
                break;
            default:
                break;
        }

        return MsQuicStatus.SUCCESS;
    }

    private unsafe void HandleConnected(ConnectedData* data)
    {
        _negotiatedApplicationProtocol = new SslApplicationProtocol(
            new ReadOnlySpan<byte>(data->NegotiatedAlpn, data->NegotiatedAlpnLength).ToArray()
        );
        _localEndPoint ??= GetAddressParameter(MsQuicConstants.PARAM_CONN_LOCAL_ADDRESS);
        _remoteEndPoint ??= GetAddressParameter(MsQuicConstants.PARAM_CONN_REMOTE_ADDRESS);
        _connectedTcs.TrySetResult();
    }

    private unsafe IPEndPoint GetAddressParameter(uint parameter)
    {
        QuicAddr address = default;
        uint length = QuicAddr.SIZE;
        MsQuicApi.ThrowIfFailed(
            MsQuicApi.Instance.Table->GetParam(
                _handle.DangerousGetHandle(),
                parameter,
                &length,
                &address
            ),
            "GetParam(address)"
        );
        return MsQuicApi.ToIPEndPoint(&address);
    }

    private void HandleShutdownInitiated(Exception exception)
    {
        _connectedTcs.TrySetException(exception);
        _acceptQueue.Writer.TryComplete(exception);
    }

    private void HandleShutdownComplete()
    {
        var aborted = new QuicException(
            QuicError.OperationAborted,
            null,
            "The connection was closed."
        );
        _connectedTcs.TrySetException(aborted);
        _acceptQueue.Writer.TryComplete(aborted);
        _shutdownCompleteTcs.TrySetResult();
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership passes to the accept queue; a stream nobody can accept is disposed below."
    )]
    private unsafe void HandlePeerStreamStarted(PeerStreamStartedData* data)
    {
        var stream = new QuicStream(data->Stream, data->Flags, _defaultStreamErrorCode);
        if (!_acceptQueue.Writer.TryWrite(stream))
        {
            // The connection is already closing and nobody will accept the stream: release it.
            _ = stream.DisposeAsync().AsTask();
        }
    }

    private unsafe int HandlePeerCertificateReceived(PeerCertificateReceivedData* data)
    {
        // With USE_PORTABLE_CERTIFICATES the certificate is a QUIC_BUFFER holding its DER encoding,
        // valid only inside this callback, so it is copied before validation moves to the thread pool.
        byte[]? certificateData = null;
        if (data->Certificate != null)
        {
            var buffer = (QuicBuffer*)data->Certificate;
            certificateData = new ReadOnlySpan<byte>(buffer->Buffer, (int)buffer->Length).ToArray();
        }

        _ = ValidateRemoteCertificateAsync(certificateData, data->DeferredStatus);
        return MsQuicStatus.PENDING;
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The validation callback is user code: whatever it throws rejects the certificate and is reported through the connect call."
    )]
    private async Task ValidateRemoteCertificateAsync(byte[]? certificateData, int deferredStatus)
    {
        // Do not run user code on the msquic worker thread.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        bool accepted = false;
        try
        {
            X509Certificate2? certificate = certificateData is null
                ? null
                : X509CertificateLoader.LoadCertificate(certificateData);
            SslPolicyErrors errors =
                certificate is null ? SslPolicyErrors.RemoteCertificateNotAvailable
                : deferredStatus != 0 ? SslPolicyErrors.RemoteCertificateChainErrors
                : SslPolicyErrors.None;
            accepted = _validationCallback!(this, certificate, null, errors);
            if (accepted)
            {
                _remoteCertificate = certificate;
            }
            else
            {
                certificate?.Dispose();
                _connectedTcs.TrySetException(
                    new AuthenticationException(
                        "The remote certificate was rejected by the validation callback."
                    )
                );
            }
        }
        catch (Exception ex)
        {
            _connectedTcs.TrySetException(
                new AuthenticationException("The remote certificate validation failed.", ex)
            );
        }

        bool handleReferenced = false;
        try
        {
            _handle.DangerousAddRef(ref handleReferenced);
            CompleteCertificateValidation(accepted);
        }
        catch (ObjectDisposedException)
        {
            // The connection was disposed while validation ran: nothing is left to complete.
        }
        finally
        {
            if (handleReferenced)
            {
                _handle.DangerousRelease();
            }
        }
    }

    private unsafe void CompleteCertificateValidation(bool accepted)
    {
        int status = MsQuicApi.Instance.Table->ConnectionCertificateValidationComplete(
            _handle.DangerousGetHandle(),
            accepted ? (byte)1 : (byte)0,
            accepted ? MsQuicConstants.TLS_ALERT_SUCCESS : MsQuicConstants.TLS_ALERT_BAD_CERTIFICATE
        );
        if (MsQuicStatus.Failed(status))
        {
            _connectedTcs.TrySetException(
                QuicStatusMapper.CreateException(status, "ConnectionCertificateValidationComplete")
            );
        }
    }

    /// <summary>Records an exception thrown inside a callback and closes the connection.</summary>
    private void Fault(Exception exception)
    {
        var fault = new QuicException(
            QuicError.CallbackError,
            null,
            "A callback failed.",
            exception
        );
        _connectedTcs.TrySetException(fault);
        _acceptQueue.Writer.TryComplete(fault);
        if (Interlocked.Exchange(ref _shutdownStarted, 1) == 0)
        {
            ShutdownNative(
                MsQuicConstants.CONNECTION_SHUTDOWN_FLAG_NONE,
                (ulong)_defaultCloseErrorCode
            );
        }
    }
}

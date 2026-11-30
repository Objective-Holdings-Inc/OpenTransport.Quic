using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;
using System.Threading.Channels;
using OpenTransport.Quic.Interop;

namespace OpenTransport.Quic;

/// <summary>Accepts inbound QUIC connections. Sketch of System.Net.Quic's <c>QuicListener</c>.</summary>
public sealed class QuicListener : IAsyncDisposable
{
    private readonly MsQuicSafeHandle _handle;
    private readonly Func<
        QuicConnection,
        SslClientHelloInfo,
        CancellationToken,
        ValueTask<QuicServerConnectionOptions>
    > _connectionOptionsCallback;

    // Holds either an accepted QuicConnection or the Exception that ended a handshake.
    private readonly Channel<object> _acceptQueue = Channel.CreateUnbounded<object>();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly TaskCompletionSource _stopCompleteTcs = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private int _pendingConnectionsCapacity;
    private int _disposed;

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The context handle is owned by the safe handle, which the listener disposes."
    )]
    private unsafe QuicListener(QuicListenerOptions options)
    {
        _connectionOptionsCallback = options.ConnectionOptionsCallback;
        _pendingConnectionsCapacity = options.ListenBacklog;

        GCHandle context = GCHandle.Alloc(this);
        MsQuicApi api = MsQuicApi.Instance;
        nint handle;
        try
        {
            MsQuicApi.ThrowIfFailed(
                api.Table->ListenerOpen(
                    api.Registration,
                    (delegate* unmanaged[Cdecl]<nint, void*, void*, int>)&NativeCallback,
                    MsQuicSafeHandle.ContextPointer(context),
                    &handle
                ),
                "ListenerOpen"
            );
        }
        catch
        {
            context.Free();
            throw;
        }

        _handle = new MsQuicSafeHandle(
            handle,
            api.Table->ListenerClose,
            MsQuicHandleType.Listener,
            context
        );
        try
        {
            using var alpn = new NativeAlpnBuffers(options.ApplicationProtocols);
            QuicAddr address = MsQuicApi.ToQuicAddr(options.ListenEndPoint);
            MsQuicApi.ThrowIfFailed(
                api.Table->ListenerStart(handle, alpn.Buffers, alpn.Count, &address),
                "ListenerStart"
            );

            QuicAddr bound = default;
            uint length = QuicAddr.SIZE;
            MsQuicApi.ThrowIfFailed(
                api.Table->GetParam(
                    handle,
                    MsQuicConstants.PARAM_LISTENER_LOCAL_ADDRESS,
                    &length,
                    &bound
                ),
                "GetParam(LOCAL_ADDRESS)"
            );
            LocalEndPoint = MsQuicApi.ToIPEndPoint(&bound);
        }
        catch
        {
            _handle.Dispose();
            throw;
        }
    }

    /// <summary>Whether msquic can be loaded on this machine.</summary>
    public static bool IsSupported => QuicConnection.IsSupported;

    /// <summary>The address the listener is bound to, with the actual port when 0 was requested.</summary>
    public IPEndPoint LocalEndPoint { get; }

    /// <summary>Starts listening.</summary>
    /// <param name="options">The listener options.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    /// <returns>The listener.</returns>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the listener passes to the caller."
    )]
    public static ValueTask<QuicListener> ListenAsync(
        QuicListenerOptions options,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("msquic could not be loaded.");
        }

        options.Validate(nameof(options));
        return ValueTask.FromResult(new QuicListener(options));
    }

    /// <summary>
    /// Waits for the next connection whose handshake completed. A handshake that failed surfaces here as the
    /// exception it failed with, like in System.Net.Quic.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The connection.</returns>
    public async ValueTask<QuicConnection> AcceptConnectionAsync(
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        object item = await _acceptQueue.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        Interlocked.Increment(ref _pendingConnectionsCapacity);
        return item is QuicConnection connection ? connection : throw (Exception)item;
    }

    /// <summary>Stops listening, drops connections that were never accepted and closes the native handle.</summary>
    /// <returns>A task that completes when the listener is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        StopNative();
        await _stopCompleteTcs.Task.ConfigureAwait(false);
        await _disposeCts.CancelAsync().ConfigureAwait(false);
        _handle.Dispose();
        _acceptQueue.Writer.TryComplete();
        while (_acceptQueue.Reader.TryRead(out object? item))
        {
            if (item is QuicConnection connection)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }

        _disposeCts.Dispose();
    }

    private unsafe void StopNative() =>
        MsQuicApi.Instance.Table->ListenerStop(_handle.DangerousGetHandle());

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "The options callback is user code: any failure rejects this connection and is handed to whoever accepts next."
    )]
    private async void StartConnectionHandshake(
        QuicConnection connection,
        SslClientHelloInfo clientHello
    )
    {
        // Do not run the user's options callback on the msquic worker thread.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(
                _disposeCts.Token
            );
            linked.CancelAfter(QuicDefaults.HandshakeTimeout);
            QuicServerConnectionOptions options = await _connectionOptionsCallback(
                    connection,
                    clientHello,
                    linked.Token
                )
                .ConfigureAwait(false);
            options.Validate(nameof(options));
            linked.CancelAfter(options.HandshakeTimeout);
            await connection
                .FinishHandshakeAsync(options, clientHello.ServerName, linked.Token)
                .ConfigureAwait(false);
            if (!_acceptQueue.Writer.TryWrite(connection))
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            // The listener is being disposed: the connection is never handed out.
            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException ex)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            _acceptQueue.Writer.TryWrite(
                new QuicException(QuicError.ConnectionTimeout, null, "The handshake timed out.", ex)
            );
        }
        catch (Exception ex)
        {
            // The handshake failed: the connection is useless, hand the failure to whoever accepts next.
            await connection.DisposeAsync().ConfigureAwait(false);
            _acceptQueue.Writer.TryWrite(
                ex is QuicException or AuthenticationException
                    ? ex
                    : new QuicException(
                        QuicError.CallbackError,
                        null,
                        "Accepting the connection failed.",
                        ex
                    )
            );
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An exception must not cross into native code: it fails the next accept instead."
    )]
    private static unsafe int NativeCallback(nint listener, void* context, void* listenerEvent)
    {
        var instance = (QuicListener)GCHandle.FromIntPtr((nint)context).Target!;
        try
        {
            return instance.HandleListenerEvent(listenerEvent);
        }
        catch (Exception ex)
        {
            // An exception must not cross into native code: fail the next accept with it and refuse this connection.
            instance._acceptQueue.Writer.TryWrite(ex);
            return MsQuicStatus.INTERNAL_ERROR;
        }
    }

    private unsafe int HandleListenerEvent(void* listenerEvent)
    {
        var type = (ListenerEventType)(*(int*)listenerEvent);
        void* payload = (byte*)listenerEvent + EventLayout.PAYLOAD_OFFSET;
        switch (type)
        {
            case ListenerEventType.NewConnection:
                return HandleNewConnection((ListenerNewConnectionData*)payload);
            case ListenerEventType.StopComplete:
                _stopCompleteTcs.TrySetResult();
                break;
            default:
                break;
        }

        return MsQuicStatus.SUCCESS;
    }

    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The connection is owned by the handshake task, which disposes it when the handshake fails."
    )]
    [SuppressMessage(
        "Security",
        "CA5398:Avoid hardcoded SslProtocols values",
        Justification = "QUIC mandates TLS 1.3 (RFC 9001), so the client hello always reports it."
    )]
    private unsafe int HandleNewConnection(ListenerNewConnectionData* data)
    {
        if (Interlocked.Decrement(ref _pendingConnectionsCapacity) < 0)
        {
            Interlocked.Increment(ref _pendingConnectionsCapacity);
            return MsQuicStatus.CONNECTION_REFUSED;
        }

        QuicNewConnectionInfo* info = data->Info;
        string serverName =
            info->ServerName == null
                ? string.Empty
                : Encoding.UTF8.GetString(info->ServerName, info->ServerNameLength);
        var connection = new QuicConnection(data->Connection, info);
        StartConnectionHandshake(
            connection,
            new SslClientHelloInfo(serverName, SslProtocols.Tls13)
        );
        return MsQuicStatus.SUCCESS;
    }
}

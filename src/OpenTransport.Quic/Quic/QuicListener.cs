// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Quic;
using static OpenTransport.Quic.MsQuicHelpers;
using static Microsoft.Quic.MsQuic;

using NEW_CONNECTION_DATA = Microsoft.Quic.QUIC_LISTENER_EVENT._Anonymous_e__Union._NEW_CONNECTION_e__Struct;
using STOP_COMPLETE_DATA = Microsoft.Quic.QUIC_LISTENER_EVENT._Anonymous_e__Union._STOP_COMPLETE_e__Struct;

namespace OpenTransport.Quic;

/// <summary>
/// Represents a listener that listens for incoming QUIC connections, see <see href="https://www.rfc-editor.org/rfc/rfc9000.html#name-connections">RFC 9000: Connections</see> for more details.
/// <see cref="QuicListener" /> allows accepting multiple <see cref="QuicConnection" />.
/// </summary>
/// <remarks>
/// Unlike the connection and stream, <see cref="QuicListener" /> lifetime is not linked to any of the accepted connections.
/// It can be safely disposed while keeping the accepted connection alive. The <see cref="DisposeAsync"/> will only stop listening for any other inbound connections.
/// </remarks>
public sealed partial class QuicListener : IAsyncDisposable
{
    /// <summary>
    /// Returns <c>true</c> if QUIC is supported on the current machine and can be used; otherwise, <c>false</c>.
    /// </summary>
    /// <remarks>
    /// The current implementation depends on <see href="https://github.com/microsoft/msquic">MsQuic</see> native library, this property checks its presence (Linux machines).
    /// It also checks whether TLS 1.3, requirement for QUIC protocol, is available and enabled (Windows machines).
    /// </remarks>
    [SupportedOSPlatformGuard("windows")]
    [SupportedOSPlatformGuard("linux")]
    [SupportedOSPlatformGuard("osx")]
    public static bool IsSupported => MsQuicApi.IsQuicSupported;

    private static volatile bool s_sendBufferingEnabled = true;

    /// <summary>
    /// Server-wide default for <see cref="QuicConnectionOptions.SendBufferingEnabled"/> when that property is
    /// <see langword="null"/> (and for WebTransport listener options that leave their override unset).
    /// Initially <see langword="true"/>, matching msquic's default for <c>QUIC_SETTINGS.SendBufferingEnabled</c>.
    /// </summary>
    public static bool SendBufferingEnabled
    {
        get => s_sendBufferingEnabled;
        set => s_sendBufferingEnabled = value;
    }

    /// <summary>
    /// Creates a new <see cref="QuicListener"/> and starts listening for new connections.
    /// </summary>
    /// <param name="options">Options for the listener.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the asynchronous operation.</param>
    /// <returns>An asynchronous task that completes with the started listener.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1062:Validate arguments of public methods", Justification = "options is declared non-nullable; passing null is a caller contract violation, as in System.Net.Quic.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The listener is returned to the caller, who disposes it; a constructor that fails produces no instance.")]
    public static ValueTask<QuicListener> ListenAsync(QuicListenerOptions options, CancellationToken cancellationToken = default)
    {
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException(SR.Format(SR.SystemNetQuic_PlatformNotSupported, MsQuicApi.NotSupportedReason ?? "General loading failure."));
        }

        // Validate and fill in defaults for the options.
        options.Validate(nameof(options));

        QuicListener listener = new QuicListener(options);

        if (NetEventSource.Log.IsEnabled())
        {
            NetEventSource.Info(listener, $"{listener} Listener listens on {listener.LocalEndPoint}");
        }

        return ValueTask.FromResult(listener);
    }

    /// <summary>
    /// Handle to MsQuic listener object.
    /// </summary>
    private readonly MsQuicContextSafeHandle _handle;

    /// <summary>
    /// Set to true once disposed. Prevents double and/or concurrent disposal.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Completed when SHUTDOWN_COMPLETE arrives.
    /// </summary>
    private readonly ValueTaskSource _shutdownTcs = new ValueTaskSource();

    /// <summary>
    /// Used to stop pending connections when <see cref="DisposeAsync"/> is requested.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "A CancellationTokenSource without timer or linked tokens holds no unmanaged resource; it is only cancelled.")]
    private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();

    /// <summary>
    /// Selects connection options for incoming connections.
    /// </summary>
    private readonly Func<QuicConnection, SslClientHelloInfo, CancellationToken, ValueTask<QuicServerConnectionOptions>> _connectionOptionsCallback;

    /// <summary>
    /// Incoming connections waiting to be accepted via AcceptAsync. The item will either be fully connected <see cref="QuicConnection"/> or <see cref="Exception"/> if the handshake failed.
    /// </summary>
    private readonly Channel<object> _acceptQueue;
    /// <summary>
    /// Allowed number of pending incoming connections.
    /// Actual value correspond to <c><see cref="QuicListenerOptions.ListenBacklog"/> - # <see cref="StartConnectionHandshake"/> in progress - <see cref="_acceptQueue"/>.Count</c> and is always <c>>= 0</c>.
    /// Starts as <see cref="QuicListenerOptions.ListenBacklog"/>, decrements with each NEW_CONNECTION, increments with <see cref="AcceptConnectionAsync" />.
    /// </summary>
    private int _pendingConnectionsCapacity;
    private readonly int _listenBacklog;

    /// <summary>OpenTransport: the places of the accept backlog that are taken now (handshakes in progress and results not yet accepted), for the tests of the WebTransport layer.</summary>
    internal int PendingConnections => _listenBacklog - Volatile.Read(ref _pendingConnectionsCapacity);

    // LIFT+: see StartOnMacOS. The cap bounds the ports tried for a port-0 listener when others hold them for IPv6.
    private const int MaxPortReservations = 32;
    private static readonly Lock s_macOSStartLock = new();

    /// <summary>
    /// The actual listening endpoint.
    /// </summary>
    public IPEndPoint LocalEndPoint { get; }

    /// <inheritdoc />
    public override string ToString() => _handle.ToString();

    /// <summary>
    /// Initializes and starts a new instance of a <see cref="QuicListener" />.
    /// </summary>
    /// <param name="options">Options to start the listener.</param>
    private unsafe QuicListener(QuicListenerOptions options)
    {
        GCHandle context = GCHandle.Alloc(this, GCHandleType.Weak);
        try
        {
            QUIC_HANDLE* handle;
            ThrowHelper.ThrowIfMsQuicError(MsQuicApi.Api.ListenerOpen(
                MsQuicApi.Api.Registration,
                &NativeCallback,
                (void*)GCHandle.ToIntPtr(context),
                &handle),
                "ListenerOpen failed");
            _handle = new MsQuicContextSafeHandle(handle, context, SafeHandleType.Listener);
        }
        catch
        {
            context.Free();
            throw;
        }

        // Save the connection options before starting the listener
        _connectionOptionsCallback = options.ConnectionOptionsCallback;
        _acceptQueue = Channel.CreateUnbounded<object>();
        _listenBacklog = options.ListenBacklog;
        _pendingConnectionsCapacity = options.ListenBacklog;

        // Start the listener, from now on MsQuic events will come.
        using MsQuicBuffers alpnBuffers = new MsQuicBuffers();
        alpnBuffers.Initialize(options.ApplicationProtocols, applicationProtocol => applicationProtocol.Protocol);
        // LIFT+: macOS lets the dual-mode socket of msquic bind a port that an IPv4 socket holds, see StartOnMacOS
        ThrowHelper.ThrowIfMsQuicError(
            OperatingSystem.IsMacOS()
                ? StartOnMacOS(options.ListenEndPoint, alpnBuffers)
                : Start(options.ListenEndPoint, alpnBuffers),
            "ListenerStart failed");

        // Get the actual listening endpoint.
        QuicAddr address = GetMsQuicParameter<QuicAddr>(_handle, QUIC_PARAM_LISTENER_LOCAL_ADDRESS);
        LocalEndPoint = MsQuicHelpers.QuicAddrToIPEndPoint(&address, options.ListenEndPoint.AddressFamily);
    }

    private unsafe int Start(IPEndPoint endPoint, MsQuicBuffers alpnBuffers)
    {
        QuicAddr address = endPoint.ToQuicAddr();
        if (endPoint.Address.Equals(IPAddress.IPv6Any))
        {
            // For IPv6Any, MsQuic would listen only for IPv6 connections. This would make it impossible
            // to connect the listener by using the IPv4 address (which could have been e.g. resolved by DNS).
            // Using the Unspecified family makes MsQuic handle connections from all IP addresses.
            address.Family = QUIC_ADDRESS_FAMILY_UNSPEC;
        }

        return MsQuicApi.Api.ListenerStart(
            _handle,
            alpnBuffers.Buffers,
            (uint)alpnBuffers.Count,
            &address);
    }

    // LIFT+: msquic listens on a dual-mode wildcard socket, and macOS lets such a socket bind a port that IPv4 sockets (of any
    // process) already hold; what is then sent to 127.0.0.1 and that port goes to the IPv4 socket, and the listener receives
    // nothing. So the port is bound for IPv4 first. One start runs at a time: the sockets bound here would otherwise fail the
    // start of another listener, and msquic itself fails one of two first binds of a port that run together.
    // See docs/listeners-and-ports.md.
    private int StartOnMacOS(IPEndPoint endPoint, MsQuicBuffers alpnBuffers)
    {
        lock (s_macOSStartLock)
        {
            if (endPoint.Port == 0)
            {
                return StartOnPortOfIPv4Socket(endPoint.Address, alpnBuffers);
            }

            // Checked for every address: also a listener on an IPv6 address, which receives no IPv4, makes msquic bind the
            // dual-mode socket of the port, which a later listener on an IPv4 address shares
            using Socket? reservation = TryBind(IPAddress.Any, endPoint.Port);
            if (reservation is null)
            {
                // The port is held for IPv4. msquic's own socket, which listeners share and which lives as long as a connection
                // accepted on it, holds it for IPv6 too: then msquic decides. An IPv6 bind that succeeds means an IPv4 socket
                // that is not msquic's. The probe is closed before msquic binds.
                using Socket? probe = TryBind(IPAddress.IPv6Any, endPoint.Port);
                if (probe is not null)
                {
                    return QUIC_STATUS_ADDRESS_IN_USE;
                }
            }

            return Start(endPoint, alpnBuffers);
        }
    }

    // A port-0 bind of an IPv4 socket is never given a port that an IPv4 or dual-mode socket holds, so the port is taken from
    // one, which stays open until msquic has bound it. A socket that holds the port for IPv6 only (IPv6-only, or bound or
    // connected to an IPv6 address) can still be on it: msquic then reports it in use, and the next port is tried. A rejected
    // socket stays open as well, so every pass tries a new port.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Every socket goes into reservations, which the finally block disposes.")]
    private int StartOnPortOfIPv4Socket(IPAddress address, MsQuicBuffers alpnBuffers)
    {
        List<Socket> reservations = [];
        try
        {
            int status = QUIC_STATUS_ADDRESS_IN_USE;
            while (status == QUIC_STATUS_ADDRESS_IN_USE && reservations.Count < MaxPortReservations)
            {
                Socket? reservation = TryBind(IPAddress.Any, port: 0);
                if (reservation is null)
                {
                    break;
                }

                reservations.Add(reservation);
                status = Start(new IPEndPoint(address, ((IPEndPoint)reservation.LocalEndPoint!).Port), alpnBuffers);
            }

            return status;
        }
        finally
        {
            foreach (Socket reservation in reservations)
            {
                reservation.Dispose();
            }
        }
    }

    // A bound UDP socket, or null when the port is in use. An IPv6 socket is IPv6-only. Every other failure of the socket
    // calls is reported as ListenerStart reports a failure of its own.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The socket is returned to the caller, which disposes it; a failure disposes it here.")]
    private static Socket? TryBind(IPAddress address, int port)
    {
        Socket? socket = null;
        try
        {
            socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                socket.DualMode = false;
            }

            socket.Bind(new IPEndPoint(address, port));
            return socket;
        }
        catch (SocketException ex)
        {
            socket?.Dispose();
            if (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                return null;
            }

            throw new QuicException(QuicError.InternalError, null, SR.Format(SR.net_quic_internal_error, "ListenerStart failed: " + ex.Message), ex);
        }
    }

    /// <summary>
    /// Accepts an inbound <see cref="QuicConnection" />.
    /// </summary>
    /// <remarks>
    /// Propagates exceptions from <see cref="QuicListenerOptions.ConnectionOptionsCallback"/>, including validation errors from misconfigured <see cref="QuicServerConnectionOptions"/>, e.g. <see cref="ArgumentException"/>.
    /// Also propagates exceptions from failed connection handshake, e.g. <see cref="AuthenticationException"/>, <see cref="QuicException"/>.
    /// </remarks>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the asynchronous operation.</param>
    /// <returns>A task that will contain a fully connected <see cref="QuicConnection" /> which successfully finished the handshake and is ready to be used.</returns>
    public async ValueTask<QuicConnection> AcceptConnectionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        GCHandle keepObject = GCHandle.Alloc(this);
        try
        {
            object item = await _acceptQueue.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _pendingConnectionsCapacity);

            if (item is QuicConnection connection)
            {
                return connection;
            }
            ExceptionDispatchInfo.Throw((Exception)item);
            throw null; // Never reached.
        }
        catch (ChannelClosedException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(ex.InnerException);
            throw;
        }
        finally
        {
            keepObject.Free();
        }
    }

    /// <summary>
    /// Kicks off the handshake process. It doesn't propagate the result outside directly but rather stores it in <c>_acceptQueue</c> for <see cref="AcceptConnectionAsync" />.
    /// </summary>
    /// <remarks>
    /// The method is <c>async void</c> on purpose so it starts an operation but doesn't wait for the result from the caller's perspective.
    /// It does await <see cref="QuicConnection.FinishHandshakeAsync"/> but that never gets propagated to the caller for which the method ends with the first asynchronously processed <c>await</c>.
    /// Once the asynchronous processing finishes, the result is stored in <c>_acceptQueue</c>.
    /// </remarks>
    /// <param name="connection">The new connection.</param>
    /// <param name="clientHello">The TLS ClientHello data.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed handshake is passed to the accept queue as the exception; it must not escape the background task.")]
    private async void StartConnectionHandshake(QuicConnection connection, SslClientHelloInfo clientHello)
    {
        // Yield to the threadpool immediately. This makes sure the connection options callback
        // provided by the user is not invoked from the MsQuic thread and cannot delay acks
        // or other operations on other connections.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);

        bool wrapException = false;
        CancellationToken cancellationToken = default;

        // In certain cases MsQuic will not impose the handshake idle timeout on their side, see
        // https://github.com/microsoft/msquic/discussions/2705.
        // This will be assigned to before the linked CTS is cancelled
        TimeSpan handshakeTimeout = QuicDefaults.HandshakeTimeout;

        // OpenTransport: the linked source lives until the outcome is settled, so the token the options callback received is
        // cancelled when a failed handshake shuts the connection down (in the catch blocks below); upstream disposes it when the
        // try block is left, before that. See docs/design/accepted-differences.md.
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token, connection.ConnectionShutdownToken);
        try
        {
            cancellationToken = linkedCts.Token;
            // Initial timeout for retrieving connection options.
            linkedCts.CancelAfter(handshakeTimeout);

            wrapException = true;
            QuicServerConnectionOptions options = await _connectionOptionsCallback(connection, clientHello, cancellationToken).ConfigureAwait(false);
            wrapException = false;

            options.Validate(nameof(options));

            // Update handshake timeout based on the returned value.
            handshakeTimeout = options.HandshakeTimeout;
            linkedCts.CancelAfter(handshakeTimeout);

            await connection.FinishHandshakeAsync(options, clientHello.ServerName, cancellationToken).ConfigureAwait(false);

            // OpenTransport: the token is never cancelled after a handshake that succeeded. The source is released before the
            // connection is visible to the accept loop: left to the end of the method, a peer that closes the connection right after
            // it was accepted could cancel the token first (the shutdown of the connection is linked to it), when this thread is
            // descheduled between queueing the connection and leaving the method. See docs/design/accepted-differences.md.
            linkedCts.Dispose();
            if (!_acceptQueue.Writer.TryWrite(connection))
            {
                // Channel has been closed, dispose the connection as it'll never be handed out.
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            // Handshake stopped by QuicListener.DisposeAsync:
            // 1. Dispose the connection and by that shut it down --> application error code doesn't matter here as this is a transport error.
            // 2. Connection won't be handed out since listener has stopped --> do not propagate anything.

            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(connection, $"{connection} Connection handshake stopped by listener");
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException oce) when (cancellationToken.IsCancellationRequested && !connection.ConnectionShutdownToken.IsCancellationRequested)
        {
            // Handshake cancelled by options.HandshakeTimeout, probably stalled:
            // 1. Connection must be killed so dispose it and by that shut it down --> application error code doesn't matter here as this is a transport error.
            // 2. Connection won't be handed out since it's useless --> propagate appropriate exception, listener will pass it to the caller.

            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Error(connection, $"{connection} Connection handshake timed out: {oce}");
            }

            // OpenTransport: the result is queued before the connection is disposed, see the generic catch block below.
            Exception ex = ExceptionDispatchInfo.SetCurrentStackTrace(new QuicException(QuicError.ConnectionTimeout, null, SR.Format(SR.net_quic_handshake_timeout, handshakeTimeout), oce));
            if (!_acceptQueue.Writer.TryWrite(ex))
            {
                // Channel has been closed, nothing is handed out.
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Handshake failed:
            // 1. Dispose the connection and by that shut it down --> application error code doesn't matter here as this is a transport error.
            // 2. Connection cannot be handed out since it's useless --> propagate the exception as-is, listener will pass it to the caller.

            if (wrapException && connection.ConnectionShutdownToken.IsCancellationRequested)
            {
                // The connection was closed while we were waiting for the connection options callback to complete
                // ex is going to be an OperationCanceledException, but we want to propagate the original exception.
                // Since the inner _connectedTcs is already transitioned to faulted state (because ConnectionShutdownToken
                // fired), the parameters to FinishHandshakeAsync are not going to be validated and it will return the
                // faulted task.
                ValueTask task = connection.FinishHandshakeAsync(null!, null!, default);
                Debug.Assert(task.IsCompleted);

                // Unwrap AggregateException and propagate it to the accept queue.
                if (task.AsTask().Exception?.InnerException is Exception handshakeException)
                {
                    ex = handshakeException;
                    wrapException = false;
                }
            }

            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Error(connection, $"{connection} Connection handshake failed: {ex}");
            }

            // OpenTransport: the place of the handshake in the accept backlog is given back when the accept loop reads this result,
            // so the result is queued before the connection is disposed. The disposal is a shutdown that waits for the peer (or for
            // msquic to give up on a peer that never answers, seconds), and a place held that long lets one host that refuses to
            // answer fill the backlog with handshakes that are already over. The token of the options callback is cancelled first,
            // so the registrations of a caller that counts handshakes run before the failure can be read, unless the shutdown of the
            // connection is already cancelling the token on the msquic thread (then they may still be running, and the caller
            // counts the handshake for a moment longer). A registration that throws is reported as the failure of the handshake:
            // an exception must not leave this async void method, and the result must be queued and the connection disposed.
            // See docs/design/accepted-differences.md.
            Exception failure = wrapException ?
                ExceptionDispatchInfo.SetCurrentStackTrace(new QuicException(QuicError.CallbackError, null, SR.net_quic_callback_error, ex)) :
                ex;
            try
            {
                await linkedCts.CancelAsync().ConfigureAwait(false);
            }
            catch (Exception cancelFailure)
            {
                failure = ExceptionDispatchInfo.SetCurrentStackTrace(new QuicException(QuicError.CallbackError, null, SR.net_quic_callback_error, cancelFailure));
            }

            if (!_acceptQueue.Writer.TryWrite(failure))
            {
                // Channel has been closed, nothing is handed out.
            }

            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The connection is owned by StartConnectionHandshake, which disposes it on failure and queues it on success.")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5398:Avoid hardcoded SslProtocols values", Justification = "QUIC requires TLS 1.3, the only protocol version msquic reports.")]
    private unsafe int HandleEventNewConnection(ref NEW_CONNECTION_DATA data)
    {
        // Check if there's capacity to have another connection waiting to be accepted.
        if (Interlocked.Decrement(ref _pendingConnectionsCapacity) < 0)
        {
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(this, $"{this} Refusing connection from {MsQuicHelpers.QuicAddrToIPEndPoint(data.Info->RemoteAddress)} due to backlog limit");
            }

            Interlocked.Increment(ref _pendingConnectionsCapacity);
            return QUIC_STATUS_CONNECTION_REFUSED;
        }

        QuicConnection connection = new QuicConnection(data.Connection, data.Info);

        if (NetEventSource.Log.IsEnabled())
        {
            NetEventSource.Info(this, $"{this} New inbound connection {connection}.");
        }

        SslClientHelloInfo clientHello = new SslClientHelloInfo(data.Info->ServerNameLength > 0 ? Encoding.UTF8.GetString((byte*)data.Info->ServerName, data.Info->ServerNameLength) : "", SslProtocols.Tls13);

        // Kicks off the rest of the handshake in the background, the process itself will enqueue the result in the accept queue.
        StartConnectionHandshake(connection, clientHello);

        return QUIC_STATUS_SUCCESS;

    }
    private int HandleEventStopComplete()
    {
        _shutdownTcs.TrySetResult();
        return QUIC_STATUS_SUCCESS;
    }

    private int HandleListenerEvent(ref QUIC_LISTENER_EVENT listenerEvent)
        => listenerEvent.Type switch
        {
            QUIC_LISTENER_EVENT_TYPE.NEW_CONNECTION => HandleEventNewConnection(ref listenerEvent.NEW_CONNECTION),
            QUIC_LISTENER_EVENT_TYPE.STOP_COMPLETE => HandleEventStopComplete(),
            _ => QUIC_STATUS_SUCCESS
        };

#pragma warning disable CS3016
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "An exception must not cross the native boundary; it is traced and answered with an internal-error status.")]
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
#pragma warning restore CS3016
    private static unsafe int NativeCallback(QUIC_HANDLE* listener, void* context, QUIC_LISTENER_EVENT* listenerEvent)
    {
        GCHandle stateHandle = GCHandle.FromIntPtr((IntPtr)context);

        // Check if the instance hasn't been collected.
        if (!stateHandle.IsAllocated || stateHandle.Target is not QuicListener instance)
        {
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Error(null, $"Received event {listenerEvent->Type} for [list][{(nint)listener:X11}] while listener is already disposed");
            }
            return QUIC_STATUS_INVALID_STATE;
        }

        try
        {
            // Process the event.
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Info(instance, $"{instance} Received event {listenerEvent->Type} {listenerEvent->ToString()}");
            }
            return instance.HandleListenerEvent(ref *listenerEvent);
        }
        catch (Exception ex)
        {
            if (NetEventSource.Log.IsEnabled())
            {
                NetEventSource.Error(instance, $"{instance} Exception while processing event {listenerEvent->Type}: {ex}");
            }
            return QUIC_STATUS_INTERNAL_ERROR;
        }
    }

    /// <summary>
    /// Stops listening for new connections and releases all resources associated with the listener.
    /// </summary>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, true))
        {
            return;
        }

        if (NetEventSource.Log.IsEnabled())
        {
            NetEventSource.Info(this, $"{this} Disposing.");
        }

        // Check if the listener has been shut down and if not, shut it down.
        if (_shutdownTcs.TryInitialize(out ValueTask valueTask, this))
        {
            MsQuicApi.Api.ListenerStop(_handle);
        }

        // Wait for STOP_COMPLETE, the last event, so that all resources can be safely released.
        await valueTask.ConfigureAwait(false);
        _handle.Dispose();

        // Flush the queue and dispose all remaining connections.
        await _disposeCts.CancelAsync().ConfigureAwait(false);
        _acceptQueue.Writer.TryComplete(ExceptionDispatchInfo.SetCurrentStackTrace(new ObjectDisposedException(GetType().FullName)));
        while (_acceptQueue.Reader.TryRead(out object? item))
        {
            if (item is QuicConnection connection)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}

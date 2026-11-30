using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using OpenTransport.Quic.Interop;

namespace OpenTransport.Quic;

/// <summary>
/// A QUIC stream. Sketch of System.Net.Quic's <c>QuicStream</c>: asynchronous reads and writes, completing
/// and aborting each direction. Synchronous I/O, timeouts, and receive flow control are not part of the spike.
/// </summary>
public sealed class QuicStream : Stream
{
    private readonly MsQuicSafeHandle _handle;
    private readonly bool _canRead;
    private readonly bool _canWrite;
    private readonly long _defaultErrorCode;
    private readonly Channel<byte[]> _receiveQueue = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );
    private readonly TaskCompletionSource _startTcs = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );
    private readonly TaskCompletionSource _shutdownCompleteTcs = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    private byte[]? _current;
    private int _currentOffset;
    private bool _readsFinished;
    private int _writesCompleted;
    private int _disposed;
    private long _id = -1;
    private long _peerReceiveAbortedCode = -1;

    /// <summary>Opens an outbound stream; <see cref="StartAsync"/> finishes it.</summary>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The context handle is owned by the safe handle, which the stream disposes."
    )]
    internal unsafe QuicStream(nint connection, QuicStreamType type, long defaultErrorCode)
    {
        Type = type;
        _canRead = type == QuicStreamType.Bidirectional;
        _canWrite = true;
        _defaultErrorCode = defaultErrorCode;

        GCHandle context = GCHandle.Alloc(this);
        try
        {
            MsQuicApi api = MsQuicApi.Instance;
            nint handle;
            MsQuicApi.ThrowIfFailed(
                api.Table->StreamOpen(
                    connection,
                    type == QuicStreamType.Unidirectional
                        ? MsQuicConstants.STREAM_OPEN_FLAG_UNIDIRECTIONAL
                        : MsQuicConstants.STREAM_OPEN_FLAG_NONE,
                    (delegate* unmanaged[Cdecl]<nint, void*, void*, int>)&NativeCallback,
                    MsQuicSafeHandle.ContextPointer(context),
                    &handle
                ),
                "StreamOpen"
            );
            _handle = new MsQuicSafeHandle(
                handle,
                api.Table->StreamClose,
                MsQuicHandleType.Stream,
                context
            );
        }
        catch
        {
            context.Free();
            throw;
        }
    }

    /// <summary>Wraps a stream the peer opened.</summary>
    internal unsafe QuicStream(nint handle, uint openFlags, long defaultErrorCode)
    {
        bool unidirectional = (openFlags & MsQuicConstants.STREAM_OPEN_FLAG_UNIDIRECTIONAL) != 0;
        Type = unidirectional ? QuicStreamType.Unidirectional : QuicStreamType.Bidirectional;
        _canRead = true;
        _canWrite = !unidirectional;
        _defaultErrorCode = defaultErrorCode;
        if (unidirectional)
        {
            Interlocked.Exchange(ref _writesCompleted, 1);
        }

        GCHandle context = GCHandle.Alloc(this);
        MsQuicApi api = MsQuicApi.Instance;
        _handle = new MsQuicSafeHandle(
            handle,
            api.Table->StreamClose,
            MsQuicHandleType.Stream,
            context
        );
        api.Table->SetCallbackHandler(
            handle,
            (delegate* unmanaged[Cdecl]<nint, void*, void*, int>)&NativeCallback,
            MsQuicSafeHandle.ContextPointer(context)
        );
        ulong id;
        uint idLength = sizeof(ulong);
        MsQuicApi.ThrowIfFailed(
            api.Table->GetParam(handle, MsQuicConstants.PARAM_STREAM_ID, &idLength, &id),
            "GetParam(STREAM_ID)"
        );
        _id = (long)id;
        _startTcs.TrySetResult();
    }

    /// <summary>The stream id, available once the stream has started.</summary>
    public long Id => Volatile.Read(ref _id);

    /// <summary>The stream direction.</summary>
    public QuicStreamType Type { get; }

    /// <inheritdoc />
    public override bool CanRead => Volatile.Read(ref _disposed) == 0 && _canRead;

    /// <inheritdoc />
    public override bool CanWrite => Volatile.Read(ref _disposed) == 0 && _canWrite;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    internal async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        StartNative();
        await _startTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private unsafe void StartNative() =>
        // IMMEDIATE makes the peer learn about the stream before any data is written.
        MsQuicApi.ThrowIfFailed(
            MsQuicApi.Instance.Table->StreamStart(
                _handle.DangerousGetHandle(),
                MsQuicConstants.STREAM_START_FLAG_IMMEDIATE
            ),
            "StreamStart"
        );

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_canRead)
        {
            throw new InvalidOperationException("The stream is not readable.");
        }

        if (buffer.IsEmpty || _readsFinished)
        {
            return 0;
        }

        if (_current is null || _currentOffset == _current.Length)
        {
            if (
                !await _receiveQueue.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)
            )
            {
                _readsFinished = true;
                return 0;
            }

            _receiveQueue.Reader.TryRead(out _current);
            _currentOffset = 0;
        }

        int count = Math.Min(buffer.Length, _current!.Length - _currentOffset);
        _current.AsMemory(_currentOffset, count).CopyTo(buffer);
        _currentOffset += count;
        return count;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) => ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    ) => WriteAsync(buffer, completeWrites: false, cancellationToken);

    /// <inheritdoc />
    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) =>
        WriteAsync(
                new ReadOnlyMemory<byte>(buffer, offset, count),
                completeWrites: false,
                cancellationToken
            )
            .AsTask();

    /// <summary>Writes data and optionally completes the write direction in the same call.</summary>
    /// <param name="buffer">The data.</param>
    /// <param name="completeWrites">Whether this is the last write.</param>
    /// <param name="cancellationToken">Cancels the write; the write direction is aborted if it was already queued.</param>
    /// <returns>A task that completes when msquic took the data.</returns>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "The send state is released by the SEND_COMPLETE event, which msquic always raises, or below when the call fails."
    )]
    public unsafe ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        bool completeWrites,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (!_canWrite)
        {
            throw new InvalidOperationException("The stream is not writable.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty && !completeWrites)
        {
            return ValueTask.CompletedTask;
        }

        // The pin and the QUIC_BUFFER must outlive the call until msquic reports SEND_COMPLETE, even if the
        // caller stops waiting, so the send state is released from that event and never from this method.
        var state = new SendState(buffer);
        GCHandle stateHandle = GCHandle.Alloc(state);
        int status = MsQuicApi.Instance.Table->StreamSend(
            _handle.DangerousGetHandle(),
            state.Buffer,
            1,
            completeWrites ? MsQuicConstants.SEND_FLAG_FIN : MsQuicConstants.SEND_FLAG_NONE,
            (void*)GCHandle.ToIntPtr(stateHandle)
        );
        if (MsQuicStatus.Failed(status))
        {
            state.Dispose();
            stateHandle.Free();
            throw QuicStatusMapper.CreateException(status, "StreamSend");
        }

        if (completeWrites)
        {
            Interlocked.Exchange(ref _writesCompleted, 1);
        }

        return WaitForSendAsync(state, cancellationToken);
    }

    private async ValueTask WaitForSendAsync(SendState state, CancellationToken cancellationToken)
    {
        try
        {
            await state.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Abort(QuicAbortDirection.Write, _defaultErrorCode);
            throw;
        }
    }

    /// <summary>Gracefully completes the write direction.</summary>
    public unsafe void CompleteWrites()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_canWrite && Interlocked.Exchange(ref _writesCompleted, 1) == 0)
        {
            MsQuicApi.ThrowIfFailed(
                MsQuicApi.Instance.Table->StreamShutdown(
                    _handle.DangerousGetHandle(),
                    MsQuicConstants.STREAM_SHUTDOWN_FLAG_GRACEFUL,
                    0
                ),
                "StreamShutdown"
            );
        }
    }

    /// <summary>Abruptly closes one or both directions.</summary>
    /// <param name="abortDirection">The directions to abort.</param>
    /// <param name="errorCode">The application error code sent to the peer.</param>
    public unsafe void Abort(QuicAbortDirection abortDirection, long errorCode)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentOutOfRangeException.ThrowIfNegative(errorCode);
        uint flags = 0;
        if (abortDirection.HasFlag(QuicAbortDirection.Write))
        {
            flags |= MsQuicConstants.STREAM_SHUTDOWN_FLAG_ABORT_SEND;
            Interlocked.Exchange(ref _writesCompleted, 1);
        }

        if (abortDirection.HasFlag(QuicAbortDirection.Read))
        {
            flags |= MsQuicConstants.STREAM_SHUTDOWN_FLAG_ABORT_RECEIVE;
        }

        if (flags != 0)
        {
            MsQuicApi.ThrowIfFailed(
                MsQuicApi.Instance.Table->StreamShutdown(
                    _handle.DangerousGetHandle(),
                    flags,
                    (ulong)errorCode
                ),
                "StreamShutdown"
            );
        }
    }

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Synchronous reads are not part of the datagram spike.");

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Synchronous writes are not part of the datagram spike.");

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Aborts the directions that were not finished normally, waits for msquic to finish the stream and closes it.</summary>
    /// <returns>A task that completes when the handle is closed.</returns>
    public override async ValueTask DisposeAsync()
    {
        await DisposeCoreAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCoreAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }

    private async ValueTask DisposeCoreAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        uint flags = 0;
        if (_canWrite && Interlocked.Exchange(ref _writesCompleted, 1) == 0)
        {
            flags |= MsQuicConstants.STREAM_SHUTDOWN_FLAG_ABORT_SEND;
        }

        if (_canRead && !_readsFinished && !_receiveQueue.Reader.Completion.IsCompleted)
        {
            flags |= MsQuicConstants.STREAM_SHUTDOWN_FLAG_ABORT_RECEIVE;
        }

        if (flags != 0)
        {
            ShutdownNative(flags, (ulong)_defaultErrorCode);
        }

        await _shutdownCompleteTcs.Task.ConfigureAwait(false);
        _handle.Dispose();
    }

    private unsafe void ShutdownNative(uint flags, ulong errorCode) =>
        MsQuicApi.Instance.Table->StreamShutdown(_handle.DangerousGetHandle(), flags, errorCode);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "An exception must not cross into native code: it fails every waiter of this stream instead."
    )]
    private static unsafe int NativeCallback(nint stream, void* context, void* streamEvent)
    {
        var instance = (QuicStream)GCHandle.FromIntPtr((nint)context).Target!;
        try
        {
            instance.HandleStreamEvent(streamEvent);
            return MsQuicStatus.SUCCESS;
        }
        catch (Exception ex)
        {
            // An exception must not cross into native code: fail every waiter of this stream instead.
            instance._receiveQueue.Writer.TryComplete(ex);
            instance._startTcs.TrySetException(ex);
            return MsQuicStatus.INTERNAL_ERROR;
        }
    }

    private unsafe void HandleStreamEvent(void* streamEvent)
    {
        var type = (StreamEventType)(*(int*)streamEvent);
        void* payload = (byte*)streamEvent + EventLayout.PAYLOAD_OFFSET;
        switch (type)
        {
            case StreamEventType.StartComplete:
                var start = (StreamStartCompleteData*)payload;
                if (MsQuicStatus.Failed(start->Status))
                {
                    _startTcs.TrySetException(
                        QuicStatusMapper.CreateException(start->Status, "Stream start")
                    );
                }
                else
                {
                    Volatile.Write(ref _id, (long)start->Id);
                    _startTcs.TrySetResult();
                }

                break;
            case StreamEventType.Receive:
                HandleReceive((StreamReceiveData*)payload);
                break;
            case StreamEventType.SendComplete:
                var sendComplete = (StreamSendCompleteData*)payload;
                CompleteSend(sendComplete->ClientContext, sendComplete->Canceled != 0);
                break;
            case StreamEventType.PeerSendShutdown:
                _receiveQueue.Writer.TryComplete();
                break;
            case StreamEventType.PeerSendAborted:
                long sendAbortCode = (long)((StreamPeerAbortedData*)payload)->ErrorCode;
                _receiveQueue.Writer.TryComplete(
                    new QuicException(
                        QuicError.StreamAborted,
                        sendAbortCode,
                        "The peer aborted the stream."
                    )
                );
                break;
            case StreamEventType.PeerReceiveAborted:
                Volatile.Write(
                    ref _peerReceiveAbortedCode,
                    (long)((StreamPeerAbortedData*)payload)->ErrorCode
                );
                break;
            case StreamEventType.ShutdownComplete:
                _receiveQueue.Writer.TryComplete();
                _startTcs.TrySetException(
                    new QuicException(QuicError.OperationAborted, null, "The stream was closed.")
                );
                _shutdownCompleteTcs.TrySetResult();
                break;
            default:
                break;
        }
    }

    private unsafe void HandleReceive(StreamReceiveData* data)
    {
        // msquic's buffers are only valid inside the callback: copy them out. Returning success consumes
        // everything, so there is no receive back pressure in the spike.
        for (uint i = 0; i < data->BufferCount; i++)
        {
            QuicBuffer buffer = data->Buffers[i];
            if (buffer.Length > 0)
            {
                _receiveQueue.Writer.TryWrite(
                    new ReadOnlySpan<byte>(buffer.Buffer, (int)buffer.Length).ToArray()
                );
            }
        }

        if ((data->Flags & MsQuicConstants.RECEIVE_FLAG_FIN) != 0)
        {
            _receiveQueue.Writer.TryComplete();
        }
    }

    private unsafe void CompleteSend(void* clientContext, bool canceled)
    {
        GCHandle stateHandle = GCHandle.FromIntPtr((nint)clientContext);
        var state = (SendState)stateHandle.Target!;
        stateHandle.Free();
        state.Dispose();
        if (canceled)
        {
            long code = Volatile.Read(ref _peerReceiveAbortedCode);
            state.Completion.TrySetException(
                code >= 0
                    ? new QuicException(
                        QuicError.StreamAborted,
                        code,
                        "The peer stopped reading the stream."
                    )
                    : new QuicException(QuicError.OperationAborted, null, "The write was canceled.")
            );
        }
        else
        {
            state.Completion.TrySetResult();
        }
    }

    /// <summary>The pinned user buffer and the QUIC_BUFFER describing it, alive until SEND_COMPLETE.</summary>
    private sealed unsafe class SendState : IDisposable
    {
        private readonly System.Buffers.MemoryHandle _pin;

        internal SendState(ReadOnlyMemory<byte> data)
        {
            _pin = data.Pin();
            Buffer = (QuicBuffer*)NativeMemory.Alloc((nuint)sizeof(QuicBuffer));
            *Buffer = new QuicBuffer { Length = (uint)data.Length, Buffer = (byte*)_pin.Pointer };
        }

        internal QuicBuffer* Buffer { get; private set; }

        internal TaskCompletionSource Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose()
        {
            if (Buffer != null)
            {
                NativeMemory.Free(Buffer);
                Buffer = null;
                _pin.Dispose();
            }
        }
    }
}

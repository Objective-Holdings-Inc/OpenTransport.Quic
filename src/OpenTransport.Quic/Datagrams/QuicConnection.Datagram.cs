// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Quic;
using static Microsoft.Quic.MsQuic;
using DATAGRAM_RECEIVED_DATA = Microsoft.Quic.QUIC_CONNECTION_EVENT._Anonymous_e__Union._DATAGRAM_RECEIVED_e__Struct;

namespace OpenTransport.Quic;

// QUIC datagrams (RFC 9221): the part of the surface System.Net.Quic does not have. See docs/design/datagram-api.md.
public sealed partial class QuicConnection
{
    /// <summary>
    /// How many received datagrams one connection holds for <see cref="ReceiveDatagramAsync"/>. A datagram that arrives while the queue
    /// is full is dropped and counted. The value is a first guess; slice D4 sets it from measurements.
    /// </summary>
    internal const int DatagramReceiveQueueCapacity = 128;

    internal const string DatagramMeterName = "OpenTransport.Quic";
    internal const string DatagramReceiveDroppedName =
        "opentransport.quic.datagram.receive_dropped";
    internal const string DatagramSendBlocksName = "opentransport.quic.datagram.send_blocks";

    // The lowest msquic that has both behaviours the datagram surface relies on: it reports the final state of a datagram that was in flight
    // when the connection ended (the native copy is freed then; 2.4.1 and later, earlier versions leak it), and it honours
    // QUIC_SEND_FLAG_CANCEL_ON_BLOCKED (2.5.0 and later, earlier versions queue the datagram without bound). See docs/design/accepted-differences.md.
    private static readonly Version s_minDatagramMsQuicVersion = new Version(2, 5, 0, 0);

    private static readonly Meter s_datagramMeter = new Meter(DatagramMeterName);

    private static readonly Counter<long> s_datagramReceiveDropped =
        s_datagramMeter.CreateCounter<long>(
            DatagramReceiveDroppedName,
            unit: "{datagram}",
            description: "Received datagrams dropped because the receive queue of the connection was full or the datagram was longer than DatagramMaxReceiveLength"
        );

    // Native copies of datagrams that msquic has not reported a final state for. Must be zero when no connection sends.
    private static long s_datagramSendBlocks;

    internal static readonly ObservableGauge<long> s_datagramSendBlocksGauge =
        s_datagramMeter.CreateObservableGauge<long>(
            DatagramSendBlocksName,
            observeValue: () => Volatile.Read(ref s_datagramSendBlocks),
            unit: "{block}",
            description: "Native copies of datagrams handed to msquic whose final send state has not been reported yet"
        );

    private bool _datagramReceiveEnabled;

    // QuicConnectionOptions.DatagramMaxReceiveLength; a longer received datagram is dropped and counted.
    private int _datagramMaxReceiveLength = ushort.MaxValue;

    // The length that is accepted whatever the path and the peer's own limit (RFC 9000 § 14: every path carries a 1200 byte UDP payload, which
    // leaves 1200 - (1 flags + 20 longest connection id + 4 packet number) - (1 frame type + 2 length) - 16 AEAD tag = 1156 bytes of datagram).
    // Read from msquic 2.6.4 datagram.c: before it reports a server's state, msquic accepts what the peer allows up to 1168 bytes, so
    // this length is accepted from a peer that allows it. DatagramCapabilityTests pins it: it sends a datagram of exactly the reported length right after accept.
    internal const int DatagramMinimumSendLength = 1156;

    // Set from DATAGRAM_STATE_CHANGED, and by InitializeDatagramState when the connection is established. Both are 0 before that.
    private int _datagramSendEnabled;
    private int _datagramMaxSendLength;

    // True once msquic has raised DATAGRAM_STATE_CHANGED. It does so for a client before CONNECTED, but for a server only when a path MTU
    // change follows the handshake (msquic processes the client's transport parameters before the listener claims the connection, and
    // an event is only raised for a claimed connection), which can be after the accept returns. Touched on the msquic thread of the connection only.
    private bool _datagramStateReported;

    // Guards _datagramReceiveQueue and _datagramReceiveClosed. Written by the msquic thread, read by ReceiveDatagramAsync.
    private readonly Queue<(byte[] Buffer, int Length)> _datagramReceiveQueue =
        new Queue<(byte[], int)>();
    private bool _datagramReceiveClosed;

    // Signals "something changed" to the single pending ReceiveDatagramAsync; the datagrams themselves are in _datagramReceiveQueue.
    private readonly ResettableValueTaskSource _datagramReceiveTcs = new ResettableValueTaskSource()
    {
        CancellationAction = target =>
        {
            if (target is QuicConnection connection)
            {
                // The OCE is propagated through the stored CancellationToken in ResettableValueTaskSource.
                connection._datagramReceiveTcs.TrySetResult();
            }
        },
    };

    /// <summary>
    /// Gets a value that indicates whether the peer accepts datagrams. It is <c>true</c> when the peer advertised the <c>max_datagram_frame_size</c>
    /// transport parameter (<see cref="QuicConnectionOptions.DatagramReceiveEnabled"/> on the peer) and the path can carry a datagram.
    /// </summary>
    /// <remarks>
    /// RFC 9221 leaves it to the application what to do when the peer does not accept datagrams: <see cref="QuicConnection"/> never fails the handshake over it.
    /// The value is known when <see cref="ConnectAsync(QuicClientConnectionOptions, CancellationToken)"/> or <see cref="QuicListener.AcceptConnectionAsync"/> completes,
    /// on the client and on the server: a datagram can be sent right away.
    /// </remarks>
    public bool DatagramSendEnabled => Volatile.Read(ref _datagramSendEnabled) != 0;

    /// <summary>
    /// Gets the length in bytes of the largest datagram <see cref="SendDatagram"/> accepts at the moment, or <c>0</c> when <see cref="DatagramSendEnabled"/> is <c>false</c>.
    /// </summary>
    /// <remarks>
    /// The value can change while the connection is open, for example when path MTU discovery finds a larger path MTU or the path changes. Read it right before sending.
    /// When the connect or accept completes the value is at least 1156 bytes whenever <see cref="DatagramSendEnabled"/> is <c>true</c>: on a client it is what the path allows,
    /// on a server it is 1156 bytes (the length every QUIC path carries, RFC 9000 section 14) until msquic reports the path MTU, which is usually within a round trip.
    /// A peer that advertises a smaller <c>max_datagram_frame_size</c> than that makes <see cref="SendDatagram"/> throw <see cref="ArgumentOutOfRangeException"/> for a longer datagram.
    /// </remarks>
    public int DatagramMaxSendLength => Volatile.Read(ref _datagramMaxSendLength);

    /// <summary>Whether an msquic of this version can carry datagrams, see <see cref="s_minDatagramMsQuicVersion"/>.</summary>
    internal static bool IsDatagramSupportedBy(Version? msQuicVersion) =>
        msQuicVersion is not null && msQuicVersion >= s_minDatagramMsQuicVersion;

    /// <summary>Throws <see cref="PlatformNotSupportedException"/> when the loaded msquic is older than the datagram minimum.</summary>
    internal static void ThrowIfDatagramsNotSupported()
    {
        if (!IsDatagramSupportedBy(MsQuicApi.Version))
        {
            throw new PlatformNotSupportedException(
                SR.Format(
                    SR.net_quic_datagram_msquic_version,
                    MsQuicApi.Version,
                    s_minDatagramMsQuicVersion
                )
            );
        }
    }

    /// <summary>
    /// Native copies of datagrams handed to msquic whose final send state has not been reported yet, in this process.
    /// </summary>
    internal static long DatagramSendBlocks => Volatile.Read(ref s_datagramSendBlocks);

    /// <summary>
    /// Sends a datagram to the peer. The datagram is copied before the method returns, so the caller may reuse or free <paramref name="datagram"/> right away.
    /// </summary>
    /// <remarks>
    /// The method returns when the datagram is queued. Datagrams are unreliable: a datagram can be lost or dropped, and the loss is not reported.
    /// There is no back-pressure: a caller that sends faster than the path carries queues datagrams without bound unless it passes <see cref="QuicDatagramSendOptions.DropIfBlocked"/>.
    /// </remarks>
    /// <param name="datagram">The payload, at most <see cref="DatagramMaxSendLength"/> bytes. It can be empty.</param>
    /// <param name="options">How to send the datagram.</param>
    /// <exception cref="ObjectDisposedException">The connection is disposed.</exception>
    /// <exception cref="PlatformNotSupportedException">The loaded msquic is older than 2.5.0.</exception>
    /// <exception cref="QuicException">The connection is closed or aborted. It is the exception that <see cref="OpenOutboundStreamAsync(QuicStreamType, CancellationToken)"/> throws.</exception>
    /// <exception cref="InvalidOperationException">The peer does not accept datagrams, see <see cref="DatagramSendEnabled"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="datagram"/> is longer than <see cref="DatagramMaxSendLength"/>, or <paramref name="options"/> contains a value that is not defined.</exception>
    public unsafe void SendDatagram(
        ReadOnlySpan<byte> datagram,
        QuicDatagramSendOptions options = QuicDatagramSendOptions.None
    )
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfDatagramsNotSupported();

        QUIC_SEND_FLAGS flags = ToDatagramSendFlags(options);

        Task closed = _connectionCloseTcs.Task;
        if (closed.IsFaulted)
        {
            ExceptionDispatchInfo.Throw(closed.Exception!.InnerException!);
        }

        if (!DatagramSendEnabled)
        {
            throw new InvalidOperationException(SR.net_quic_datagram_send_disabled);
        }

        int maxSendLength = DatagramMaxSendLength;
        if (datagram.Length > maxSendLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(datagram),
                datagram.Length,
                SR.Format(SR.net_quic_datagram_too_large, datagram.Length, maxSendLength)
            );
        }

        // msquic keeps pointers to the QUIC_BUFFER and the payload until it reports a final send state. The block is freed by that event
        // (HandleEventDatagramSendStateChanged), or right here when DatagramSend fails: msquic reports no state for a send it refused.
        QUIC_BUFFER* block = AllocateDatagramSendBlock(datagram);
        int status;
        try
        {
            status = MsQuicApi.Api.DatagramSend(_handle, block, 1, flags, block);
        }
        catch
        {
            FreeDatagramSendBlock(block);
            throw;
        }

        if (StatusFailed(status))
        {
            FreeDatagramSendBlock(block);

            // msquic refuses synchronously with INVALID_PARAMETER when the limit shrank since we read it, and with INVALID_STATE when
            // the peer does not accept datagrams or the connection is shut down.
            if (status == QUIC_STATUS_INVALID_PARAMETER)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(datagram),
                    datagram.Length,
                    SR.Format(
                        SR.net_quic_datagram_too_large,
                        datagram.Length,
                        DatagramMaxSendLength
                    )
                );
            }

            if (status == QUIC_STATUS_INVALID_STATE)
            {
                if (closed.IsFaulted)
                {
                    ExceptionDispatchInfo.Throw(closed.Exception!.InnerException!);
                }

                throw new InvalidOperationException(SR.net_quic_datagram_send_disabled);
            }

            throw ThrowHelper.GetExceptionForMsQuicStatus(status);
        }
    }

    /// <summary>
    /// Receives the next datagram. Completes when a datagram is available.
    /// </summary>
    /// <remarks>
    /// Received datagrams wait in a queue of at most 128 datagrams per connection. A datagram that arrives while the queue is full is dropped,
    /// which RFC 9221 permits, and counted by the <c>opentransport.quic.datagram.receive_dropped</c> counter of the <c>OpenTransport.Quic</c> meter.
    /// One call can be pending at a time. A buffer of 65535 bytes is always large enough.
    /// The peer chooses the length of its datagrams: a datagram longer than a smaller <paramref name="buffer"/> stays at the head of the queue and every call with that buffer throws.
    /// Set <see cref="QuicConnectionOptions.DatagramMaxReceiveLength"/> to the length of the buffer to drop such datagrams on arrival instead.
    /// </remarks>
    /// <param name="buffer">The buffer the datagram is copied to.</param>
    /// <param name="cancellationToken">A cancellation token that can be used to cancel the asynchronous operation. A canceled call consumes no datagram.</param>
    /// <returns>An asynchronous task that completes with the length of the datagram in bytes. It can be 0.</returns>
    /// <exception cref="ObjectDisposedException">The connection is disposed.</exception>
    /// <exception cref="InvalidOperationException"><see cref="QuicConnectionOptions.DatagramReceiveEnabled"/> was not set, or another call is pending.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is shorter than the next datagram. The datagram stays in the queue.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="QuicException">The connection was closed or aborted. The datagrams still queued are discarded.</exception>
    // The state machine of a call that waits is pooled, not allocated per datagram (issue OpenTransport.Quic-archive#13)
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ReceiveDatagramAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_datagramReceiveEnabled)
        {
            throw new InvalidOperationException(SR.net_quic_datagram_receive_disabled);
        }

        // A token that is canceled before the call cancels it, also when a datagram is queued: ResettableValueTaskSource registers the token only
        // while it is idle, so without this check the call would return the datagram. It must happen before the value task is requested, since
        // the task source is versioned and each instance must be awaited.
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            // Concurrent call, this one lost the race.
            if (!_datagramReceiveTcs.TryGetValueTask(out ValueTask wait, this, cancellationToken))
            {
                throw new InvalidOperationException(
                    SR.Format(SR.net_io_invalidnestedcall, "receive")
                );
            }

            // Unblock the await right away when a datagram is already queued.
            bool queued;
            lock (_datagramReceiveQueue)
            {
                queued = _datagramReceiveQueue.Count > 0;
            }

            if (queued)
            {
                _datagramReceiveTcs.TrySetResult();
            }

            // Pends until a datagram arrives, the token is canceled (OCE) or the connection is closed (QuicException). The datagram is taken
            // only after this returns, so a canceled call has consumed nothing.
            await wait.ConfigureAwait(false);

            lock (_datagramReceiveQueue)
            {
                if (_datagramReceiveQueue.TryPeek(out (byte[] Buffer, int Length) next))
                {
                    if (next.Length > buffer.Length)
                    {
                        throw new ArgumentException(
                            SR.Format(SR.net_quic_datagram_buffer_too_small, next.Length),
                            nameof(buffer)
                        );
                    }

                    _datagramReceiveQueue.Dequeue();
                    next.Buffer.AsSpan(0, next.Length).CopyTo(buffer.Span);
                    ArrayPool<byte>.Shared.Return(next.Buffer);
                    return next.Length;
                }
            }

            // The queue was empty: a stale wake-up. Wait again.
        }
    }

    /// <summary>
    /// Maps the options to the msquic send flags: <c>QUIC_SEND_FLAG_DGRAM_PRIORITY</c> (0x8) and <c>QUIC_SEND_FLAG_CANCEL_ON_BLOCKED</c> (0x80).
    /// </summary>
    internal static QUIC_SEND_FLAGS ToDatagramSendFlags(QuicDatagramSendOptions options)
    {
        if (
            (options & ~(QuicDatagramSendOptions.Priority | QuicDatagramSendOptions.DropIfBlocked))
            != 0
        )
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options,
                SR.net_quic_datagram_options
            );
        }

        QUIC_SEND_FLAGS flags = QUIC_SEND_FLAGS.NONE;
        if ((options & QuicDatagramSendOptions.Priority) != 0)
        {
            flags |= QUIC_SEND_FLAGS.DGRAM_PRIORITY;
        }

        if ((options & QuicDatagramSendOptions.DropIfBlocked) != 0)
        {
            flags |= QUIC_SEND_FLAGS.CANCEL_ON_BLOCKED;
        }

        return flags;
    }

    /// <summary>
    /// DATAGRAM_STATE_CHANGED: msquic raises it when the peer's transport parameters become known and whenever the limit changes afterwards.
    /// </summary>
    internal int HandleEventDatagramStateChanged(bool sendEnabled, ushort maxSendLength)
    {
        _datagramStateReported = true;

        // Disabled means 0, whatever length msquic reports. The length is written first: a reader checks the flag, then the length.
        Volatile.Write(ref _datagramMaxSendLength, sendEnabled ? maxSendLength : 0);
        Volatile.Write(ref _datagramSendEnabled, sendEnabled ? 1 : 0);

        if (NetEventSource.Log.IsEnabled())
        {
            NetEventSource.Info(
                this,
                $"{this} Datagram send enabled = {sendEnabled}, max send length = {maxSendLength}."
            );
        }

        return QUIC_STATUS_SUCCESS;
    }

    /// <summary>
    /// CONNECTED, on the msquic thread, before the connect or accept completes: fixes the capability for a connection msquic has not reported
    /// it for. msquic exposes the peer's answer as <c>QUIC_PARAM_CONN_DATAGRAM_SEND_ENABLED</c> only (there is no parameter for the length), so
    /// an enabled connection starts at <see cref="DatagramMinimumSendLength"/>, which the next DATAGRAM_STATE_CHANGED raises to what the path allows.
    /// A connection msquic already reported keeps what it reported.
    /// </summary>
    internal void InitializeDatagramState()
    {
        if (_datagramStateReported || !IsDatagramSupportedBy(MsQuicApi.Version))
        {
            return;
        }

        bool sendEnabled =
            MsQuicHelpers.GetMsQuicParameter<byte>(_handle, QUIC_PARAM_CONN_DATAGRAM_SEND_ENABLED)
            != 0;
        Volatile.Write(ref _datagramMaxSendLength, sendEnabled ? DatagramMinimumSendLength : 0);
        Volatile.Write(ref _datagramSendEnabled, sendEnabled ? 1 : 0);

        if (NetEventSource.Log.IsEnabled())
        {
            NetEventSource.Info(
                this,
                $"{this} Datagram send enabled = {sendEnabled} (queried), max send length = {DatagramMaxSendLength}."
            );
        }
    }

    /// <summary>
    /// DATAGRAM_RECEIVED, on an msquic thread. The msquic buffer is valid only until this returns, so the datagram is copied to a pooled array.
    /// </summary>
    private unsafe int HandleEventDatagramReceived(ref DATAGRAM_RECEIVED_DATA data)
    {
        int length = (int)data.Buffer->Length;

        lock (_datagramReceiveQueue)
        {
            if (_datagramReceiveClosed)
            {
                return QUIC_STATUS_SUCCESS;
            }

            if (length > _datagramMaxReceiveLength)
            {
                // Longer than the application asked to keep (the peer picks the length, msquic has no receive limit). Dropped like a full queue.
                s_datagramReceiveDropped.Add(1);
                if (NetEventSource.Log.IsEnabled())
                {
                    NetEventSource.Info(
                        this,
                        $"{this} Datagram of {length} bytes is longer than {_datagramMaxReceiveLength} bytes, dropped."
                    );
                }

                return QUIC_STATUS_SUCCESS;
            }

            if (_datagramReceiveQueue.Count >= DatagramReceiveQueueCapacity)
            {
                // The newest datagram is dropped. It is a policy, not a failure: RFC 9221 lets a receiver drop datagrams, and the counter makes it visible.
                s_datagramReceiveDropped.Add(1);
                if (NetEventSource.Log.IsEnabled())
                {
                    NetEventSource.Info(
                        this,
                        $"{this} Datagram receive queue is full, dropped a datagram of {length} bytes."
                    );
                }

                return QUIC_STATUS_SUCCESS;
            }

            byte[] copy = ArrayPool<byte>.Shared.Rent(length);
            new ReadOnlySpan<byte>(data.Buffer->Buffer, length).CopyTo(copy);
            _datagramReceiveQueue.Enqueue((copy, length));
        }

        // Wakes the pending ReceiveDatagramAsync; its continuation runs on the thread pool, never on this msquic thread.
        _datagramReceiveTcs.TrySetResult();
        return QUIC_STATUS_SUCCESS;
    }

    /// <summary>
    /// Called when the connection is shut down: discards the queued datagrams and fails the pending and every later <see cref="ReceiveDatagramAsync"/>.
    /// </summary>
    private void CompleteDatagramReceive(Exception exception)
    {
        lock (_datagramReceiveQueue)
        {
            _datagramReceiveClosed = true;
            while (_datagramReceiveQueue.TryDequeue(out (byte[] Buffer, int Length) discarded))
            {
                ArrayPool<byte>.Shared.Return(discarded.Buffer);
            }
        }

        _datagramReceiveTcs.TrySetException(exception);
    }

    /// <summary>
    /// DATAGRAM_SEND_STATE_CHANGED: frees the native copy once msquic reports the final state, exactly once per datagram. It uses only the send context, so it
    /// is static and also runs when the managed connection is already gone. msquic reports every final state before SHUTDOWN_COMPLETE, also for datagrams
    /// that were still queued when the connection was shut down (CANCELED).
    /// </summary>
    internal static unsafe int HandleEventDatagramSendStateChanged(
        void* clientContext,
        QUIC_DATAGRAM_SEND_STATE state
    )
    {
        // QUIC_DATAGRAM_SEND_STATE_IS_FINAL in msquic.h: LOST_DISCARDED and every state after it.
        if (state >= QUIC_DATAGRAM_SEND_STATE.LOST_DISCARDED)
        {
            FreeDatagramSendBlock((QUIC_BUFFER*)clientContext);
        }

        return QUIC_STATUS_SUCCESS;
    }

    /// <summary>
    /// Allocates one native block holding the <c>QUIC_BUFFER</c> header followed by a copy of the payload, which is what msquic keeps pointers to.
    /// </summary>
    internal static unsafe QUIC_BUFFER* AllocateDatagramSendBlock(ReadOnlySpan<byte> datagram)
    {
        QUIC_BUFFER* block = (QUIC_BUFFER*)
            System.Runtime.InteropServices.NativeMemory.Alloc(
                (nuint)(sizeof(QUIC_BUFFER) + datagram.Length)
            );
        block->Length = (uint)datagram.Length;
        block->Buffer = (byte*)(block + 1);
        datagram.CopyTo(new Span<byte>(block->Buffer, datagram.Length));
        Interlocked.Increment(ref s_datagramSendBlocks);
        return block;
    }

    private static unsafe void FreeDatagramSendBlock(QUIC_BUFFER* block)
    {
        System.Runtime.InteropServices.NativeMemory.Free(block);
        Interlocked.Decrement(ref s_datagramSendBlocks);
    }
}

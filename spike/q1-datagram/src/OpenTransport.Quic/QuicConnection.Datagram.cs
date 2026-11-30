using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using OpenTransport.Quic.Interop;

namespace OpenTransport.Quic;

// RFC 9221 datagrams: the part of the surface System.Net.Quic does not have.
public sealed partial class QuicConnection
{
    private static long s_outstandingDatagramSends;

    // msquic assumes "enabled, unlimited" until the peer's transport parameters arrive, then raises
    // DATAGRAM_STATE_CHANGED with the real values; both are known by the time a connection is handed out.
    private int _datagramSendEnabled = 1;
    private int _datagramMaxSendLength = ushort.MaxValue;

    /// <summary>
    /// Raised for each received datagram. The span is only valid during the call and the handler runs on an
    /// msquic worker thread. Datagrams arrive only if <see cref="QuicConnectionOptions.DatagramReceiveEnabled"/> was set.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1003:Use generic event handler instances",
        Justification = "The payload is a ReadOnlySpan<byte>, which cannot be a generic type argument; a span avoids copying every datagram (dotnet/runtime#53533)."
    )]
    public event QuicDatagramReceivedHandler? DatagramReceived;

    /// <summary>
    /// Whether the peer accepts datagrams. <see langword="false"/> when the peer did not set
    /// <see cref="QuicConnectionOptions.DatagramReceiveEnabled"/>; <see cref="SendDatagram"/> then throws.
    /// </summary>
    public bool DatagramSendEnabled => Volatile.Read(ref _datagramSendEnabled) != 0;

    /// <summary>
    /// The largest datagram that can be sent now, or 0 when sending is not enabled. It can change during the
    /// connection (it rises when path MTU discovery finds a larger MTU) so read it right before sending.
    /// </summary>
    public int DatagramMaxSendLength => Volatile.Read(ref _datagramMaxSendLength);

    /// <summary>Datagram sends handed to msquic whose final state has not been reported yet, process wide.</summary>
    internal static long OutstandingDatagramSends =>
        Interlocked.Read(ref s_outstandingDatagramSends);

    /// <summary>Queues a datagram. The buffer is copied, so the caller may reuse it as soon as the call returns.</summary>
    /// <param name="buffer">The payload; at most <see cref="DatagramMaxSendLength"/> bytes.</param>
    /// <param name="options">Optional priority and progress notification.</param>
    /// <exception cref="InvalidOperationException">The peer did not enable datagrams.</exception>
    /// <exception cref="ArgumentException">The payload exceeds <see cref="DatagramMaxSendLength"/>.</exception>
    /// <exception cref="QuicException">The connection is closed.</exception>
    public unsafe void SendDatagram(
        ReadOnlyMemory<byte> buffer,
        QuicDatagramSendOptions? options = null
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // msquic keeps pointers to the QUIC_BUFFER and the payload until the final send state is reported, so
        // both live in one native block that is freed when that state arrives (or when the call fails).
        byte* block = (byte*)NativeMemory.Alloc((nuint)(sizeof(DatagramSendBlock) + buffer.Length));
        var send = (DatagramSendBlock*)block;
        send->Buffer.Length = (uint)buffer.Length;
        send->Buffer.Buffer = block + sizeof(DatagramSendBlock);
        send->CallbackState = 0;
        buffer.Span.CopyTo(new Span<byte>(send->Buffer.Buffer, buffer.Length));
        if (options?.StateChanged is { } handler)
        {
            send->CallbackState = GCHandle.ToIntPtr(
                GCHandle.Alloc(new DatagramSendCallbackState(handler))
            );
        }

        Interlocked.Increment(ref s_outstandingDatagramSends);
        int status = MsQuicApi.Instance.Table->DatagramSend(
            _handle.DangerousGetHandle(),
            &send->Buffer,
            1,
            options?.Priority == true
                ? MsQuicConstants.SEND_FLAG_DGRAM_PRIORITY
                : MsQuicConstants.SEND_FLAG_NONE,
            send
        );
        if (MsQuicStatus.Failed(status))
        {
            // On a synchronous failure msquic never reports a state for this send.
            ReleaseDatagramSend(send);
            throw status switch
            {
                MsQuicStatus.INVALID_STATE when !DatagramSendEnabled =>
                    new InvalidOperationException("The peer did not enable datagrams."),
                MsQuicStatus.INVALID_STATE => new QuicException(
                    QuicError.OperationAborted,
                    null,
                    "The connection is closed."
                ),
                MsQuicStatus.INVALID_PARAMETER => new ArgumentException(
                    $"The datagram is longer than the maximum of {DatagramMaxSendLength} bytes.",
                    nameof(buffer)
                ),
                _ => QuicStatusMapper.CreateException(status, "DatagramSend"),
            };
        }
    }

    private unsafe void HandleDatagramStateChanged(DatagramStateChangedData* data)
    {
        Volatile.Write(ref _datagramMaxSendLength, data->MaxSendLength);
        Volatile.Write(ref _datagramSendEnabled, data->SendEnabled != 0 ? 1 : 0);
    }

    private unsafe void HandleDatagramReceived(DatagramReceivedData* data)
    {
        // The buffer points into msquic's receive buffer and is only valid inside this callback.
        QuicDatagramReceivedHandler? handler = DatagramReceived;
        handler?.Invoke(
            this,
            new ReadOnlySpan<byte>(data->Buffer->Buffer, (int)data->Buffer->Length)
        );
    }

    private static unsafe void HandleDatagramSendStateChanged(DatagramSendStateChangedData* data)
    {
        var send = (DatagramSendBlock*)data->ClientContext;
        var state = (NativeDatagramSendState)data->State;
        bool isFinal = state >= NativeDatagramSendState.LostDiscarded;
        try
        {
            if (send->CallbackState != 0)
            {
                var callback = (DatagramSendCallbackState)
                    GCHandle.FromIntPtr(send->CallbackState).Target!;
                callback.Handler(ToPublicState(state), isFinal);
            }
        }
        finally
        {
            if (isFinal)
            {
                ReleaseDatagramSend(send);
            }
        }
    }

    private static unsafe void ReleaseDatagramSend(DatagramSendBlock* send)
    {
        if (send->CallbackState != 0)
        {
            GCHandle.FromIntPtr(send->CallbackState).Free();
        }

        NativeMemory.Free(send);
        Interlocked.Decrement(ref s_outstandingDatagramSends);
    }

    private static QuicDatagramSendState ToPublicState(NativeDatagramSendState state) =>
        state switch
        {
            NativeDatagramSendState.Unknown => QuicDatagramSendState.Unknown,
            NativeDatagramSendState.Sent => QuicDatagramSendState.Sent,
            NativeDatagramSendState.LostSuspect => QuicDatagramSendState.LostSuspect,
            NativeDatagramSendState.LostDiscarded => QuicDatagramSendState.Lost,
            NativeDatagramSendState.Acknowledged => QuicDatagramSendState.Acknowledged,
            NativeDatagramSendState.AcknowledgedSpurious =>
                QuicDatagramSendState.AcknowledgedSpurious,
            NativeDatagramSendState.Canceled => QuicDatagramSendState.Canceled,
            _ => throw new InvalidOperationException(
                $"Unknown msquic datagram send state {(int)state}."
            ),
        };

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DatagramSendBlock
    {
        internal QuicBuffer Buffer;
        internal nint CallbackState;
    }

    private sealed class DatagramSendCallbackState(QuicDatagramSendStateChangedHandler handler)
    {
        internal QuicDatagramSendStateChangedHandler Handler { get; } = handler;
    }
}

namespace OpenTransport.Quic;

/// <summary>Called for each datagram that arrives on a connection.</summary>
/// <param name="sender">The connection.</param>
/// <param name="datagram">The payload. Valid only during the call: copy it to keep it.</param>
/// <remarks>
/// Runs synchronously on an msquic worker thread, so it must be quick and must not block. An
/// exception thrown by the handler closes the connection with <see cref="QuicError.CallbackError"/>.
/// </remarks>
public delegate void QuicDatagramReceivedHandler(
    QuicConnection sender,
    ReadOnlySpan<byte> datagram
);

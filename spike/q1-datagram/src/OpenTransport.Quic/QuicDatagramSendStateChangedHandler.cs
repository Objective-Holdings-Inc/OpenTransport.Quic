namespace OpenTransport.Quic;

/// <summary>Called when the transport reports progress of a sent datagram.</summary>
/// <param name="state">The new state.</param>
/// <param name="isFinal"><see langword="true"/> when no further call follows for this datagram.</param>
/// <remarks>Runs on an msquic worker thread, so it must be quick and must not block.</remarks>
public delegate void QuicDatagramSendStateChangedHandler(QuicDatagramSendState state, bool isFinal);

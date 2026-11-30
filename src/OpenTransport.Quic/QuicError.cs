namespace OpenTransport.Quic;

/// <summary>Reason of a <see cref="QuicException"/>. Values match System.Net.Quic.</summary>
public enum QuicError
{
    /// <summary>Success.</summary>
    Success,

    /// <summary>An internal error, for example an unexpected msquic status.</summary>
    InternalError,

    /// <summary>The connection was closed by the peer or the transport.</summary>
    ConnectionAborted,

    /// <summary>The stream was aborted by the peer.</summary>
    StreamAborted,

    /// <summary>The connection attempt timed out.</summary>
    ConnectionTimeout = 6,

    /// <summary>The server refused the connection.</summary>
    ConnectionRefused = 8,

    /// <summary>Version negotiation failed.</summary>
    VersionNegotiationError,

    /// <summary>The connection was closed because it was idle.</summary>
    ConnectionIdle,

    /// <summary>The operation was aborted locally, for example by disposing the object.</summary>
    OperationAborted = 12,

    /// <summary>The ALPN is already in use by another listener.</summary>
    AlpnInUse,

    /// <summary>A QUIC transport error.</summary>
    TransportError,

    /// <summary>A user callback failed.</summary>
    CallbackError,
}

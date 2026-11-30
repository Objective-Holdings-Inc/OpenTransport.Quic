namespace OpenTransport.Quic;

/// <summary>The progress of a datagram that was handed to <see cref="QuicConnection.SendDatagram"/>.</summary>
/// <remarks>
/// <see cref="Lost"/>, <see cref="Acknowledged"/>, <see cref="AcknowledgedSpurious"/> and
/// <see cref="Canceled"/> are final: the transport no longer tracks the datagram afterwards.
/// A datagram that was acknowledged may still have been dropped by the peer application.
/// </remarks>
public enum QuicDatagramSendState
{
    /// <summary>Not yet sent.</summary>
    Unknown,

    /// <summary>Sent and waiting for an acknowledgment.</summary>
    Sent,

    /// <summary>Suspected lost but still tracked, it may yet be acknowledged.</summary>
    LostSuspect,

    /// <summary>Lost and no longer tracked. Final.</summary>
    Lost,

    /// <summary>Acknowledged by the peer transport. Final.</summary>
    Acknowledged,

    /// <summary>Acknowledged after it was suspected lost. Final.</summary>
    AcknowledgedSpurious,

    /// <summary>Canceled before it was sent, for example because the connection closed or the maximum size shrank. Final.</summary>
    Canceled,
}

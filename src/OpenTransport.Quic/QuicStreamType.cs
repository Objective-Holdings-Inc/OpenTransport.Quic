namespace OpenTransport.Quic;

/// <summary>The direction of a stream.</summary>
public enum QuicStreamType
{
    /// <summary>The stream can only be written by its initiator.</summary>
    Unidirectional,

    /// <summary>Both sides can write.</summary>
    Bidirectional,
}

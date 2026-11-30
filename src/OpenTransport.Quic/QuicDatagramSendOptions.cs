namespace OpenTransport.Quic;

/// <summary>Per-datagram options for <see cref="QuicConnection.SendDatagram"/>.</summary>
public sealed class QuicDatagramSendOptions
{
    /// <summary>Marks the datagram as higher priority than other queued datagrams.</summary>
    public bool Priority { get; set; }

    /// <summary>Receives the progress of this datagram until a final state.</summary>
    public QuicDatagramSendStateChangedHandler? StateChanged { get; set; }
}

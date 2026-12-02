// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportListenerOptions.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace OpenTransport.WebTransport;

/// <summary>The options of a <see cref="WebTransportListener"/>.</summary>
public sealed class WebTransportListenerOptions
{
    /// <summary>Gets or sets the address to listen on. Port 0 picks a free port.</summary>
    public IPEndPoint ListenEndPoint { get; set; } = new(IPAddress.IPv6Any, 0);

    /// <summary>Gets or sets the certificate of the server, with its private key. On Linux and macOS, the private key must be exportable.</summary>
    public X509Certificate2? ServerCertificate { get; set; }

    /// <summary>Gets or sets the time without activity after which a connection is closed. <see cref="TimeSpan.Zero"/> keeps the default of the QUIC layer.</summary>
    public TimeSpan IdleTimeout { get; set; }

    /// <summary>Gets or sets the number of received datagrams kept per session until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them. The default is 1024.</summary>
    public int ReceivedDatagramQueueCapacity { get; set; } = 1024;

    /// <summary>Gets or sets the number of payload bytes the received datagrams of a session may hold until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them; when a datagram does not fit, the oldest datagrams are dropped. The default is 1 MiB (1,048,576 bytes). A session holds at most this many bytes and at most <see cref="ReceivedDatagramQueueCapacity"/> datagrams, whichever limit is reached first (1,024 datagrams of 1,500 bytes would be 1.5 MB, so for full-size datagrams the byte limit decides); a datagram longer than 1,500 bytes is never queued. A peer cannot make a session hold more, whatever it sends on the QUIC connection or in capsules on the CONNECT stream. Must be at least 1.</summary>
    public int ReceivedDatagramQueueMaxBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the number of streams a client can open at the same time, of each type. The default is 100. Values below 1 (including 0, which would leave the peer unable to open a stream) are refused with an <see cref="ArgumentOutOfRangeException"/> before anything is sent or bound; the largest value is 65,532.</summary>
    public int MaxIncomingStreams { get; set; } = 100;

    /// <summary>Gets or sets the number of session requests the listener holds until <see cref="WebTransportListener.AcceptAsync"/> reads them; a request that finds the queue full is answered with 503. The default is 128.</summary>
    public int MaxPendingRequests { get; set; } = 128;

    /// <summary>Gets or sets the number of streams a peer opened that a session holds until <see cref="WebTransportSession.AcceptStreamAsync"/> returns them; a stream that finds the queue full is reset. The default is 100.</summary>
    public int MaxPendingIncomingStreams { get; set; } = 100;
}

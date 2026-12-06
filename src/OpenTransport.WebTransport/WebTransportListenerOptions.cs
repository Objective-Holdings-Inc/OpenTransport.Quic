// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportListenerOptions.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Net;
using System.Security.Cryptography.X509Certificates;
using OpenTransport.WebTransport.Http3;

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

    /// <summary>
    /// Gets or sets the interval at which keep-alive packets (QUIC PING) are sent on the connection.
    /// <see cref="TimeSpan.Zero"/> keeps the default of the QUIC layer.
    /// The default <see cref="Timeout.InfiniteTimeSpan"/> means never sending keep-alive packets; this library does not
    /// turn keep-alive on (the session layer sets the interval).
    /// </summary>
    public TimeSpan KeepAliveInterval { get; set; } = Timeout.InfiniteTimeSpan;

    /// <summary>Gets or sets the number of received datagrams kept per session until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them. The default is 1024.</summary>
    public int ReceivedDatagramQueueCapacity { get; set; } = 1024;

    /// <summary>Gets or sets the number of payload bytes the received datagrams of a session may hold until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them; when a datagram does not fit, the oldest datagrams are dropped. The default is 1 MiB (1,048,576 bytes). Each queued datagram counts its payload and 48 bytes for its entry. A session holds at most this many bytes and at most <see cref="ReceivedDatagramQueueCapacity"/> datagrams, whichever limit is reached first (1,024 datagrams of 1,500 bytes would be 1.5 MB, so for full-size datagrams the byte limit decides); a datagram longer than 1,500 bytes is never queued. A peer cannot make a session hold more, whatever it sends on the QUIC connection or in capsules on the CONNECT stream. Must be at least 49 (a datagram of one byte and its entry).</summary>
    public int ReceivedDatagramQueueMaxBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the number of streams a client can open at the same time, of each type. The default is 100. Values below 1 (including 0, which would leave the peer unable to open a stream) are refused with an <see cref="ArgumentOutOfRangeException"/> before anything is sent or bound; the largest value is 65,532.</summary>
    public int MaxIncomingStreams { get; set; } = 100;

    /// <summary>Gets or sets the number of session requests the listener holds until <see cref="WebTransportListener.AcceptAsync"/> reads them; a request that finds the queue full is answered with 503. The default is 128.</summary>
    public int MaxPendingRequests { get; set; } = 128;

    /// <summary>Gets or sets the number of streams a peer opened that a session holds until <see cref="WebTransportSession.AcceptStreamAsync"/> returns them; a stream that finds the queue full is reset. The default is 100.</summary>
    public int MaxPendingIncomingStreams { get; set; } = 100;

    /// <summary>Gets or sets the number of QUIC connections the listener serves at the same time; a connection that finds the limit reached is refused when its ClientHello arrives, before the TLS handshake goes on (the peer sees the TLS alert user_canceled), or closed with H3_EXCESSIVE_LOAD when the limit was reached during its handshake. Handshakes in progress do not count. The default is 256. Must be at least 1.</summary>
    public int MaxConnections { get; set; } = Http3Limits.DefaultMaxConnections;

    /// <summary>Gets or sets the number of sessions one connection can have open, which is also the value the listener advertises in the session-limit settings of the drafts a peer announced (for example <c>SETTINGS_WEBTRANSPORT_MAX_SESSIONS</c>); a CONNECT request beyond it is answered with 503. A connection whose peer announced <see cref="WebTransportDraft.Draft13"/> is held to one session, including the sessions it opens on other lines, because flow control is not implemented; with that line in <see cref="Drafts"/> the session-limit settings the listener sends say 1. The default is 100. From 1 to <see cref="MaxIncomingStreams"/>, because each session is a request stream.</summary>
    public int MaxSessionsPerConnection { get; set; } = 100;

    /// <summary>Gets or sets the number of requests of one connection that wait in the queue of <see cref="MaxPendingRequests"/> for <see cref="WebTransportListener.AcceptAsync"/>; a request beyond it is answered with 503, so a few connections cannot take every slot of the queue. The default is 16. Must be at least 1.</summary>
    public int MaxPendingRequestsPerConnection { get; set; } =
        Http3Limits.DefaultMaxPendingRequestsPerConnection;

    /// <summary>Gets or sets the number of streams a peer can have open in one session (accepted or still waiting for <see cref="WebTransportSession.AcceptStreamAsync"/>); a stream beyond it is reset with H3_EXCESSIVE_LOAD. The default is 100. Must be at least 1.</summary>
    public int MaxStreamsPerSession { get; set; } = Http3Limits.DefaultMaxStreamsPerSession;

    /// <summary>Gets or sets the number of bytes one connection can hold for its peer at the same time: the buffers of its frames, the field sections of requests nobody accepted, the queued datagrams of all its sessions and the capsules being assembled. What does not fit is refused: a datagram is dropped, a request is answered with 503, a frame closes the connection with H3_EXCESSIVE_LOAD. The default is 8 MiB; at least 256 KiB. What the QUIC layer holds for a connection (its receive windows, <see cref="ConnectionReceiveWindow"/> and <see cref="StreamReceiveWindow"/>) is not counted in it.</summary>
    public int MaxConnectionMemory { get; set; } = Http3Limits.DefaultMaxConnectionMemory;

    /// <summary>Gets or sets the time a peer has to open its control stream and send its SETTINGS, from the start of the connection; a peer that does not is closed with H3_MISSING_SETTINGS. A request is held until the SETTINGS arrive. It is also the time the listener waits for the stream credit it needs to open its own control stream: a peer that grants none is closed with H3_STREAM_CREATION_ERROR. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan SettingsTimeout { get; set; } = Http3Limits.DefaultSettingsTimeout;

    /// <summary>Gets or sets the time a peer has to send the first bytes of a stream that say what it is: the stream type, the session identifier of a WebTransport stream, the HEADERS frame of a request. A stream that takes longer is reset (H3_REQUEST_INCOMPLETE on a bidirectional stream, H3_STREAM_CREATION_ERROR on a unidirectional one). The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan StreamPrefaceTimeout { get; set; } = Http3Limits.DefaultStreamPrefaceTimeout;

    /// <summary>Gets or sets how long a WebTransport stream may wait for its session when the session is not known yet (its CONNECT request is not processed). A stream that waits longer is reset with WT_BUFFERED_STREAM_REJECTED. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan BufferedStreamTimeout { get; set; } = Http3Limits.DefaultBufferedStreamTimeout;

    /// <summary>Gets or sets the time a peer has to finish a frame or a capsule on the CONNECT stream of a session once its first byte arrived; a session whose peer does not is ended with H3_MESSAGE_ERROR. An idle stream is not affected. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan CapsuleReadTimeout { get; set; } = Http3Limits.DefaultCapsuleReadTimeout;

    /// <summary>Gets or sets the time a connection may have no session, no request waiting and no WebTransport stream waiting for its session before the listener closes it with H3_NO_ERROR. Without it one host could hold every place of <see cref="MaxConnections"/> with connections that send nothing but QUIC PINGs, which the idle timeout of QUIC does not end. The default is 30 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan NoSessionTimeout { get; set; } = Http3Limits.DefaultNoSessionTimeout;

    /// <summary>Gets or sets the number of connections one remote host may have at the same time, counting the connections whose QUIC handshake is in progress. A host is an IPv4 address (also when it arrives mapped into IPv6), or the /64 prefix of an IPv6 address with its scope, because one host commonly owns a whole /64; a connection beyond it is refused when its ClientHello arrives, before the TLS handshake goes on (the peer sees the TLS alert user_canceled). 0, the default, is no limit, because many clients can share an address (NAT, a proxy): set it from what the deployment knows. It is a lever against one host that takes every place of <see cref="MaxConnections"/> or of the 512 places of the QUIC accept backlog (a handshake holds a place until it ends, at most <see cref="HandshakeTimeout"/>), and a lever against the clients that share its address or its /64. Must not be negative.</summary>
    public int MaxConnectionsPerAddress { get; set; }

    /// <summary>Gets or sets the time a QUIC handshake may take, from the ClientHello of the peer. Each handshake in progress holds one of the 512 places of the QUIC accept backlog, and a connection that finds no place is refused, so a peer that starts handshakes and never finishes them holds a place for this long; 512 such handshakes in this time lock the other clients out (see <see cref="MaxConnectionsPerAddress"/>). It runs on the system clock, not on <see cref="TimeProvider"/>. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan HandshakeTimeout { get; set; } = Http3Limits.DefaultHandshakeTimeout;

    /// <summary>
    /// Gets or sets the WebTransport drafts the listener speaks, in its order of preference. The default is <see cref="WebTransportDraft.Draft13"/>,
    /// <see cref="WebTransportDraft.Draft07"/> and <see cref="WebTransportDraft.Draft02"/>, the lines a capture of a real client covers.
    /// <see cref="WebTransportDraft.Draft04"/> and <see cref="WebTransportDraft.Draft06"/> are opt-in (their settings <c>0x2b603743</c> and
    /// <c>0x3c48d522</c> are in no capture of any client, and no captured browser speaks them; open point Q2-Q25).
    /// <see cref="WebTransportDraft.Draft15"/> and <see cref="WebTransportDraft.Draft17"/> are opt-in too:
    /// this library does not hold its sends and stream opens to the limits a peer announces (open point Q2-Q20) and sends no
    /// <c>reset_stream_at</c> transport parameter (Q2-Q21), so a session of those lines can end with a flow-control error.
    /// Without such a line the listener sends one SETTINGS frame at once, the union of the settings of its lines. With one, it
    /// answers each peer after the peer's SETTINGS, with the settings of the lines that peer announced (a peer such as Safari refuses
    /// the flow-control settings), which deviates from RFC 9114 section 7.2.4.2 for at most <see cref="SettingsTimeout"/> (open point
    /// Q2-Q25). The listener speaks the first of its lines whose request the peer sent: the draft-02 header and the CONNECT token
    /// decide. A peer that announces none of them gets a 400 for its CONNECT. The list is copied when the listener starts; it is not
    /// empty and has no draft twice. Safari 27.2 needs <see cref="WebTransportDraft.Draft07"/> in the list to connect.
    /// </summary>
    public IReadOnlyList<WebTransportDraft> Drafts { get; set; } =
        WebTransportDraftProfiles.DefaultDrafts;

    /// <summary>Gets or sets the QUIC receive window of the connection: the number of bytes the peer may send on all streams together that the application has not read yet. Received bytes wait in this window until a stream is read, outside <see cref="MaxConnectionMemory"/>. The default is 16 MiB (16,777,216 bytes); a power of two.</summary>
    public int ConnectionReceiveWindow { get; set; } = Http3Limits.DefaultConnectionReceiveWindow;

    /// <summary>Gets or sets the QUIC receive window of each stream: the number of bytes the peer may send on one stream that the application has not read yet. A connection holds at most the smaller of <see cref="ConnectionReceiveWindow"/> and the number of streams times this window (at the defaults, with 100 streams of each type and the three streams of HTTP/3: 203 x 64 KiB, about 12.7 MiB). The default is 64 KiB (65,536 bytes); a power of two.</summary>
    public int StreamReceiveWindow { get; set; } = Http3Limits.DefaultStreamReceiveWindow;

    /// <summary>Gets or sets the time source of the deadlines and of the validity check of certificates. The default is <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}

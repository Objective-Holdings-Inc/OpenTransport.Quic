// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportClientOptions.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport;

/// <summary>The options of <see cref="WebTransportSession.ConnectAsync"/>.</summary>
public sealed class WebTransportClientOptions
{
    /// <summary>Gets the headers added to the CONNECT request, such as <c>origin</c>. Names are lowercase.</summary>
    public IList<KeyValuePair<string, string>> Headers { get; } = [];

    /// <summary>Gets the application protocols the client offers, sent in the <c>wt-available-protocols</c> header. The server picks one in <see cref="WebTransportSession.Protocol"/>.</summary>
    public IList<string> Protocols { get; } = [];

    /// <summary>
    /// Gets the SHA-256 hashes of the certificates the client accepts. When the list is not empty, the certificate of the
    /// server is accepted when its hash is in the list, instead of being validated against the trusted roots, as the
    /// <c>serverCertificateHashes</c> option of the browsers does.
    /// </summary>
    public IList<byte[]> ServerCertificateHashes { get; } = [];

    /// <summary>
    /// Gets the certificates the client offers to a server that asks for a client certificate (mutual TLS, see
    /// <see cref="WebTransportListenerOptions.ClientCertificateRequired"/>). The first is sent; each must be an
    /// <see cref="X509Certificate2"/> with its private key, or <see cref="WebTransportSession.ConnectAsync"/> throws an
    /// <see cref="ArgumentException"/> before anything is sent. The collection is read once, when <see cref="WebTransportSession.ConnectAsync"/> starts. The
    /// default is empty: the client sends no certificate, and a server that requires one refuses the connection.
    /// </summary>
    public X509CertificateCollection ClientCertificates { get; } = new();

    /// <summary>Gets or sets the callback that validates the certificate of the server, when <see cref="ServerCertificateHashes"/> is empty.</summary>
    public RemoteCertificateValidationCallback? RemoteCertificateValidationCallback { get; set; }

    /// <summary>
    /// Gets or sets whether msquic copies stream send data into its own buffers (OT-SES-945 send buffering).
    /// When <see langword="true"/> (the default), a write is taken once the local QUIC stack accepts its bytes into the send buffer.
    /// When <see langword="false"/>, a write is taken only when the peer has acknowledged those bytes.
    /// </summary>
    public bool SendBufferingEnabled { get; set; } = true;

    /// <summary>Gets or sets the time without activity after which the connection is closed. <see cref="TimeSpan.Zero"/> keeps the default of the QUIC layer.</summary>
    public TimeSpan IdleTimeout { get; set; }

    /// <summary>
    /// Gets or sets the interval at which keep-alive packets (QUIC PING) are sent on the connection.
    /// <see cref="TimeSpan.Zero"/> keeps the default of the QUIC layer.
    /// The default <see cref="Timeout.InfiniteTimeSpan"/> means never sending keep-alive packets; this library does not
    /// turn keep-alive on (the session layer sets the interval).
    /// </summary>
    public TimeSpan KeepAliveInterval { get; set; } = Timeout.InfiniteTimeSpan;

    /// <summary>Gets or sets the number of received datagrams kept until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them; the oldest are dropped. The default is 1024.</summary>
    public int ReceivedDatagramQueueCapacity { get; set; } = 1024;

    /// <summary>Gets or sets the number of payload bytes the received datagrams of a session may hold until <see cref="WebTransportSession.ReceiveDatagramAsync"/> reads them; when a datagram does not fit, the oldest datagrams are dropped. The default is 1 MiB (1,048,576 bytes). Each queued datagram counts its payload and 48 bytes for its entry. A session holds at most this many bytes and at most <see cref="ReceivedDatagramQueueCapacity"/> datagrams, whichever limit is reached first (1,024 datagrams of 1,500 bytes would be 1.5 MB, so for full-size datagrams the byte limit decides); a datagram longer than 1,500 bytes is never queued. A peer cannot make a session hold more, whatever it sends on the QUIC connection or in capsules on the CONNECT stream. Must be at least 49 (a datagram of one byte and its entry).</summary>
    public int ReceivedDatagramQueueMaxBytes { get; set; } = 1024 * 1024;

    /// <summary>Gets or sets the number of streams the server can open at the same time, of each type. The default is 100. Values below 1 (including 0, which would leave the peer unable to open a stream) are refused with an <see cref="ArgumentOutOfRangeException"/> before anything is sent or bound; the largest value is 65,532.</summary>
    public int MaxIncomingStreams { get; set; } = 100;

    /// <summary>Gets or sets the number of streams the server opened that the session holds until <see cref="WebTransportSession.AcceptStreamAsync"/> returns them; a stream that finds the queue full is reset. The default is 100.</summary>
    public int MaxPendingIncomingStreams { get; set; } = 100;

    /// <summary>Gets or sets the number of streams the server can have open in the session (accepted or still waiting for <see cref="WebTransportSession.AcceptStreamAsync"/>); a stream beyond it is reset with H3_EXCESSIVE_LOAD. The default is 100. Must be at least 1.</summary>
    public int MaxStreamsPerSession { get; set; } = Http3Limits.DefaultMaxStreamsPerSession;

    /// <summary>Gets or sets the number of bytes the connection can hold for the server at the same time: the buffers of its frames, the queued datagrams and the capsules being assembled. What does not fit is refused: a datagram is dropped, a frame closes the connection with H3_EXCESSIVE_LOAD. The default is 8 MiB; at least 256 KiB. What the QUIC layer holds for a connection (its receive windows, <see cref="ConnectionReceiveWindow"/> and <see cref="StreamReceiveWindow"/>) is not counted in it.</summary>
    public int MaxConnectionMemory { get; set; } = Http3Limits.DefaultMaxConnectionMemory;

    /// <summary>Gets or sets the time the server has to open its control stream and send its SETTINGS, from the start of the connection; a server that does not fails <see cref="WebTransportSession.ConnectAsync"/> and the connection is closed with H3_MISSING_SETTINGS. It is also the time the client waits for the stream credit it needs to open its own control stream (H3_STREAM_CREATION_ERROR). The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan SettingsTimeout { get; set; } = Http3Limits.DefaultSettingsTimeout;

    /// <summary>Gets or sets the time the server has to finish a frame once its first byte arrived: the HEADERS frame of the response and the stream type or session identifier of a WebTransport stream. The wait for the first byte of the response is bounded by the token of <see cref="WebTransportSession.ConnectAsync"/> only, because the server application decides how long it takes to answer. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan StreamPrefaceTimeout { get; set; } = Http3Limits.DefaultStreamPrefaceTimeout;

    /// <summary>Gets or sets how long a WebTransport stream may wait for its session when the session is not known yet. A stream that waits longer is reset with WT_BUFFERED_STREAM_REJECTED. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan BufferedStreamTimeout { get; set; } = Http3Limits.DefaultBufferedStreamTimeout;

    /// <summary>Gets or sets the time the server has to finish a frame or a capsule on the CONNECT stream once its first byte arrived; a session whose server does not is ended with H3_MESSAGE_ERROR. An idle stream is not affected. The default is 10 seconds; greater than zero and at most one hour.</summary>
    public TimeSpan CapsuleReadTimeout { get; set; } = Http3Limits.DefaultCapsuleReadTimeout;

    /// <summary>
    /// Gets or sets the WebTransport drafts the client speaks, in its order of preference. The default is <see cref="WebTransportDraft.Draft13"/>,
    /// <see cref="WebTransportDraft.Draft07"/> and <see cref="WebTransportDraft.Draft02"/>, the lines a capture of a real client covers.
    /// <see cref="WebTransportDraft.Draft04"/> and <see cref="WebTransportDraft.Draft06"/> are opt-in (their settings <c>0x2b603743</c> and
    /// <c>0x3c48d522</c> are in no capture of any client, and no captured browser speaks them; open point Q2-Q25).
    /// <see cref="WebTransportDraft.Draft15"/> and <see cref="WebTransportDraft.Draft17"/> are opt-in too:
    /// this library does not hold its sends and stream opens to the limits a server announces (open point Q2-Q20) and sends no
    /// <c>reset_stream_at</c> transport parameter (Q2-Q21), so a session of those lines can end with a flow-control error. The client
    /// sends the settings of every draft in the list, reads the SETTINGS of the server, and speaks the first draft of the list that the
    /// server announced, with the request of that draft; the lines from draft 07 on also need the server to enable extended CONNECT.
    /// When the server announces none of them, <see cref="WebTransportSession.ConnectAsync"/> fails with
    /// <see cref="WebTransportError.NotSupported"/>. The list is copied when the connection starts; it is not empty and has no draft twice.
    /// </summary>
    public IReadOnlyList<WebTransportDraft> Drafts { get; set; } =
        WebTransportDraftProfiles.DefaultDrafts;

    /// <summary>Gets or sets the QUIC receive window of the connection: the number of bytes the peer may send on all streams together that the application has not read yet. Received bytes wait in this window until a stream is read, outside <see cref="MaxConnectionMemory"/>. The default is 16 MiB (16,777,216 bytes); a power of two.</summary>
    public int ConnectionReceiveWindow { get; set; } = Http3Limits.DefaultConnectionReceiveWindow;

    /// <summary>Gets or sets the QUIC receive window of each stream: the number of bytes the peer may send on one stream that the application has not read yet. A connection holds at most the smaller of <see cref="ConnectionReceiveWindow"/> and the number of streams times this window (at the defaults, with 100 streams of each type and the three streams of HTTP/3: 203 x 64 KiB, about 12.7 MiB). The default is 64 KiB (65,536 bytes); a power of two.</summary>
    public int StreamReceiveWindow { get; set; } = Http3Limits.DefaultStreamReceiveWindow;

    /// <summary>Gets or sets the time source of the deadlines and of the validity check of the certificate hashes. The default is <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;
}

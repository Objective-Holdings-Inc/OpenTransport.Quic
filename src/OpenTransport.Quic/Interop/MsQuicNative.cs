using System.Runtime.InteropServices;

namespace OpenTransport.Quic.Interop;

// Hand-written definitions of the parts of msquic.h (v2.6.4) and msquic_posix.h this library uses.
// Layouts follow the C declarations field by field; the layout tests pin sizes and offsets.
// The status values are the Linux ones (errno based); other platforms need their own table.

/// <summary>Status codes returned by msquic on Linux.</summary>
internal static class MsQuicStatus
{
    internal const int SUCCESS = 0;
    internal const int PENDING = -2;
    internal const int INVALID_STATE = 1;
    internal const int INVALID_PARAMETER = 22;
    internal const int BUFFER_TOO_SMALL = 75;
    internal const int ABORTED = 125;
    internal const int CONNECTION_TIMEOUT = 110;
    internal const int CONNECTION_IDLE = 62;
    internal const int CONNECTION_REFUSED = 111;
    internal const int USER_CANCELED = 130;
    internal const int ALPN_NEG_FAILURE = 92;
    internal const int INTERNAL_ERROR = 5;
    internal const int TLS_ALERT_BASE = 0xBEBC300;

    /// <summary>The msquic failure test on POSIX: a positive value is an error.</summary>
    internal static bool Failed(int status) => status > 0;
}

internal static class MsQuicConstants
{
    internal const int API_VERSION = 2;

    internal const int ADDRESS_FAMILY_INET = 2;
    internal const int ADDRESS_FAMILY_INET6 = 10;

    // QUIC_PARAM_* values
    internal const uint PARAM_GLOBAL_PERF_COUNTERS = 0x01000003;
    internal const uint PARAM_GLOBAL_LIBRARY_VERSION = 0x01000004;
    internal const uint PARAM_GLOBAL_TLS_PROVIDER = 0x0100000A;
    internal const uint PARAM_LISTENER_LOCAL_ADDRESS = 0x04000000;
    internal const uint PARAM_CONN_LOCAL_ADDRESS = 0x05000001;
    internal const uint PARAM_CONN_REMOTE_ADDRESS = 0x05000002;
    internal const uint PARAM_CONN_DATAGRAM_RECEIVE_ENABLED = 0x0500000D;
    internal const uint PARAM_CONN_DATAGRAM_SEND_ENABLED = 0x0500000E;
    internal const uint PARAM_STREAM_ID = 0x08000000;

    // QUIC_PERFORMANCE_COUNTERS indexes
    internal const int PERF_COUNTER_CONN_ACTIVE = 4;
    internal const int PERF_COUNTER_STRM_ACTIVE = 8;
    internal const int PERF_COUNTER_MAX = 33;

    // QUIC_CREDENTIAL_TYPE
    internal const int CREDENTIAL_TYPE_NONE = 0;
    internal const int CREDENTIAL_TYPE_CERTIFICATE_PKCS12 = 6;

    // QUIC_CREDENTIAL_FLAGS
    internal const uint CREDENTIAL_FLAG_CLIENT = 0x00000001;
    internal const uint CREDENTIAL_FLAG_INDICATE_CERTIFICATE_RECEIVED = 0x00000010;
    internal const uint CREDENTIAL_FLAG_DEFER_CERTIFICATE_VALIDATION = 0x00000020;
    internal const uint CREDENTIAL_FLAG_USE_PORTABLE_CERTIFICATES = 0x00004000;

    // QUIC_TLS_ALERT_CODES
    internal const uint TLS_ALERT_SUCCESS = 0xFFFF;
    internal const uint TLS_ALERT_BAD_CERTIFICATE = 42;

    // QUIC_CONNECTION_SHUTDOWN_FLAGS
    internal const uint CONNECTION_SHUTDOWN_FLAG_NONE = 0;
    internal const uint CONNECTION_SHUTDOWN_FLAG_SILENT = 1;

    // QUIC_STREAM_OPEN_FLAGS
    internal const uint STREAM_OPEN_FLAG_NONE = 0;
    internal const uint STREAM_OPEN_FLAG_UNIDIRECTIONAL = 1;

    // QUIC_STREAM_START_FLAGS
    internal const uint STREAM_START_FLAG_IMMEDIATE = 1;

    // QUIC_STREAM_SHUTDOWN_FLAGS
    internal const uint STREAM_SHUTDOWN_FLAG_GRACEFUL = 1;
    internal const uint STREAM_SHUTDOWN_FLAG_ABORT_SEND = 2;
    internal const uint STREAM_SHUTDOWN_FLAG_ABORT_RECEIVE = 4;
    internal const uint STREAM_SHUTDOWN_FLAG_ABORT = 6;

    // QUIC_RECEIVE_FLAGS
    internal const uint RECEIVE_FLAG_0_RTT = 1;
    internal const uint RECEIVE_FLAG_FIN = 2;

    // QUIC_SEND_FLAGS
    internal const uint SEND_FLAG_NONE = 0;
    internal const uint SEND_FLAG_FIN = 4;
    internal const uint SEND_FLAG_DGRAM_PRIORITY = 8;
}

/// <summary>QUIC_LISTENER_EVENT_TYPE.</summary>
internal enum ListenerEventType
{
    NewConnection = 0,
    StopComplete = 1,
    DosModeChanged = 2,
}

/// <summary>QUIC_CONNECTION_EVENT_TYPE.</summary>
internal enum ConnectionEventType
{
    Connected = 0,
    ShutdownInitiatedByTransport = 1,
    ShutdownInitiatedByPeer = 2,
    ShutdownComplete = 3,
    LocalAddressChanged = 4,
    PeerAddressChanged = 5,
    PeerStreamStarted = 6,
    StreamsAvailable = 7,
    PeerNeedsStreams = 8,
    IdealProcessorChanged = 9,
    DatagramStateChanged = 10,
    DatagramReceived = 11,
    DatagramSendStateChanged = 12,
    Resumed = 13,
    ResumptionTicketReceived = 14,
    PeerCertificateReceived = 15,
}

/// <summary>QUIC_STREAM_EVENT_TYPE.</summary>
internal enum StreamEventType
{
    StartComplete = 0,
    Receive = 1,
    SendComplete = 2,
    PeerSendShutdown = 3,
    PeerSendAborted = 4,
    PeerReceiveAborted = 5,
    SendShutdownComplete = 6,
    ShutdownComplete = 7,
    IdealSendBufferSize = 8,
    PeerAccepted = 9,
    CancelOnLoss = 10,
}

/// <summary>QUIC_DATAGRAM_SEND_STATE. Values from <see cref="LostDiscarded"/> up are final.</summary>
internal enum NativeDatagramSendState
{
    Unknown = 0,
    Sent = 1,
    LostSuspect = 2,
    LostDiscarded = 3,
    Acknowledged = 4,
    AcknowledgedSpurious = 5,
    Canceled = 6,
}

/// <summary>QUIC_BUFFER.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct QuicBuffer
{
    internal uint Length;
    internal byte* Buffer;
}

/// <summary>QUIC_ADDR on POSIX: the largest member is sockaddr_in6, 28 bytes.</summary>
[StructLayout(LayoutKind.Sequential, Size = SIZE)]
internal struct QuicAddr
{
    internal const int SIZE = 28;

    internal ushort Family;
}

/// <summary>QUIC_REGISTRATION_CONFIG.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct QuicRegistrationConfig
{
    internal byte* AppName;
    internal int ExecutionProfile;
}

/// <summary>QUIC_CERTIFICATE_PKCS12.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct QuicCertificatePkcs12
{
    internal byte* Asn1Blob;
    internal uint Asn1BlobLength;
    internal byte* PrivateKeyPassword;
}

/// <summary>QUIC_CREDENTIAL_CONFIG. The union is only ever used for the PKCS#12 member here.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct QuicCredentialConfig
{
    internal int Type;
    internal uint Flags;
    internal void* CertificateUnion;
    internal byte* Principal;
    internal void* Reserved;
    internal void* AsyncHandler;
    internal uint AllowedCipherSuites;
    internal byte* CaCertificateFile;
}

/// <summary>QUIC_SETTINGS. The C bit fields are folded into <see cref="BoolFlags"/> (LSB first).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct QuicSettings
{
    // Bit positions in IsSetFlags (declaration order in msquic.h).
    internal const ulong IS_SET_HANDSHAKE_IDLE_TIMEOUT_MS = 1UL << 1;
    internal const ulong IS_SET_IDLE_TIMEOUT_MS = 1UL << 2;
    internal const ulong IS_SET_CONN_FLOW_CONTROL_WINDOW = 1UL << 8;
    internal const ulong IS_SET_KEEP_ALIVE_INTERVAL_MS = 1UL << 16;
    internal const ulong IS_SET_PEER_BIDI_STREAM_COUNT = 1UL << 18;
    internal const ulong IS_SET_PEER_UNIDI_STREAM_COUNT = 1UL << 19;
    internal const ulong IS_SET_DATAGRAM_RECEIVE_ENABLED = 1UL << 27;

    // Bit positions in BoolFlags.
    internal const byte BOOL_DATAGRAM_RECEIVE_ENABLED = 1 << 3;

    internal ulong IsSetFlags;
    internal ulong MaxBytesPerKey;
    internal ulong HandshakeIdleTimeoutMs;
    internal ulong IdleTimeoutMs;
    internal ulong MtuDiscoverySearchCompleteTimeoutUs;
    internal uint TlsClientMaxSendBuffer;
    internal uint TlsServerMaxSendBuffer;
    internal uint StreamRecvWindowDefault;
    internal uint StreamRecvBufferDefault;
    internal uint ConnFlowControlWindow;
    internal uint MaxWorkerQueueDelayUs;
    internal uint MaxStatelessOperations;
    internal uint InitialWindowPackets;
    internal uint SendIdleTimeoutMs;
    internal uint InitialRttMs;
    internal uint MaxAckDelayMs;
    internal uint DisconnectTimeoutMs;
    internal uint KeepAliveIntervalMs;
    internal ushort CongestionControlAlgorithm;
    internal ushort PeerBidiStreamCount;
    internal ushort PeerUnidiStreamCount;
    internal ushort MaxBindingStatelessOperations;
    internal ushort StatelessOperationExpirationMs;
    internal ushort MinimumMtu;
    internal ushort MaximumMtu;
    internal byte BoolFlags;
    internal byte MaxOperationsPerDrain;
    internal byte MtuDiscoveryMissingProbeCount;
    internal uint DestCidUpdateIdleTimeoutMs;
    internal ulong Flags;
    internal uint StreamRecvWindowBidiLocalDefault;
    internal uint StreamRecvWindowBidiRemoteDefault;
    internal uint StreamRecvWindowUnidiDefault;
}

/// <summary>Event payloads. Each follows the 8-byte aligned event header (type plus padding).</summary>
internal static class EventLayout
{
    /// <summary>Offset of the union that follows the enum <c>Type</c> in every msquic event.</summary>
    internal const int PAYLOAD_OFFSET = 8;
}

/// <summary>QUIC_NEW_CONNECTION_INFO.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct QuicNewConnectionInfo
{
    internal uint QuicVersion;
    internal QuicAddr* LocalAddress;
    internal QuicAddr* RemoteAddress;
    internal uint CryptoBufferLength;
    internal ushort ClientAlpnListLength;
    internal ushort ServerNameLength;
    internal byte NegotiatedAlpnLength;
    internal byte* CryptoBuffer;
    internal byte* ClientAlpnList;
    internal byte* NegotiatedAlpn;
    internal byte* ServerName;
}

/// <summary>QUIC_LISTENER_EVENT NEW_CONNECTION payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ListenerNewConnectionData
{
    internal QuicNewConnectionInfo* Info;
    internal nint Connection;
}

/// <summary>QUIC_CONNECTION_EVENT CONNECTED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ConnectedData
{
    internal byte SessionResumed;
    internal byte NegotiatedAlpnLength;
    internal byte* NegotiatedAlpn;
}

/// <summary>QUIC_CONNECTION_EVENT SHUTDOWN_INITIATED_BY_TRANSPORT payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ShutdownByTransportData
{
    internal int Status;
    internal ulong ErrorCode;
}

/// <summary>QUIC_CONNECTION_EVENT SHUTDOWN_INITIATED_BY_PEER payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ShutdownByPeerData
{
    internal ulong ErrorCode;
}

/// <summary>QUIC_CONNECTION_EVENT PEER_STREAM_STARTED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PeerStreamStartedData
{
    internal nint Stream;
    internal uint Flags;
}

/// <summary>QUIC_CONNECTION_EVENT DATAGRAM_STATE_CHANGED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DatagramStateChangedData
{
    internal byte SendEnabled;
    internal ushort MaxSendLength;
}

/// <summary>QUIC_CONNECTION_EVENT DATAGRAM_RECEIVED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DatagramReceivedData
{
    internal QuicBuffer* Buffer;
    internal uint Flags;
}

/// <summary>QUIC_CONNECTION_EVENT DATAGRAM_SEND_STATE_CHANGED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DatagramSendStateChangedData
{
    internal void* ClientContext;
    internal int State;
}

/// <summary>QUIC_CONNECTION_EVENT PEER_CERTIFICATE_RECEIVED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PeerCertificateReceivedData
{
    internal void* Certificate;
    internal uint DeferredErrorFlags;
    internal int DeferredStatus;
    internal void* Chain;
}

/// <summary>QUIC_STREAM_EVENT START_COMPLETE payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct StreamStartCompleteData
{
    internal int Status;
    internal ulong Id;
    internal byte Flags;
}

/// <summary>QUIC_STREAM_EVENT RECEIVE payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct StreamReceiveData
{
    internal ulong AbsoluteOffset;
    internal ulong TotalBufferLength;
    internal QuicBuffer* Buffers;
    internal uint BufferCount;
    internal uint Flags;
}

/// <summary>QUIC_STREAM_EVENT SEND_COMPLETE payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct StreamSendCompleteData
{
    internal byte Canceled;
    internal void* ClientContext;
}

/// <summary>QUIC_STREAM_EVENT PEER_SEND_ABORTED / PEER_RECEIVE_ABORTED payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct StreamPeerAbortedData
{
    internal ulong ErrorCode;
}

/// <summary>QUIC_STREAM_EVENT SHUTDOWN_COMPLETE payload.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct StreamShutdownCompleteData
{
    internal byte ConnectionShutdown;
    internal byte Flags;
    internal ulong ConnectionErrorCode;
    internal int ConnectionCloseStatus;
}

/// <summary>
/// QUIC_API_TABLE (version 2) up to the last non-preview member this library needs. Every member
/// is a pointer, so the field order alone defines the layout. Handles are <see cref="nint"/>.
/// Callback handlers are passed as <c>void*</c> to keep the signatures short.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct QuicApiTable
{
    internal delegate* unmanaged[Cdecl]<nint, void*, void> SetContext;
    internal delegate* unmanaged[Cdecl]<nint, void*> GetContext;
    internal delegate* unmanaged[Cdecl]<nint, void*, void*, void> SetCallbackHandler;
    internal delegate* unmanaged[Cdecl]<nint, uint, uint, void*, int> SetParam;
    internal delegate* unmanaged[Cdecl]<nint, uint, uint*, void*, int> GetParam;
    internal delegate* unmanaged[Cdecl]<QuicRegistrationConfig*, nint*, int> RegistrationOpen;
    internal delegate* unmanaged[Cdecl]<nint, void> RegistrationClose;
    internal delegate* unmanaged[Cdecl]<nint, uint, ulong, void> RegistrationShutdown;
    internal delegate* unmanaged[Cdecl]<
        nint,
        QuicBuffer*,
        uint,
        QuicSettings*,
        uint,
        void*,
        nint*,
        int> ConfigurationOpen;
    internal delegate* unmanaged[Cdecl]<nint, void> ConfigurationClose;
    internal delegate* unmanaged[Cdecl]<
        nint,
        QuicCredentialConfig*,
        int> ConfigurationLoadCredential;
    internal delegate* unmanaged[Cdecl]<nint, void*, void*, nint*, int> ListenerOpen;
    internal delegate* unmanaged[Cdecl]<nint, void> ListenerClose;
    internal delegate* unmanaged[Cdecl]<nint, QuicBuffer*, uint, QuicAddr*, int> ListenerStart;
    internal delegate* unmanaged[Cdecl]<nint, void> ListenerStop;
    internal delegate* unmanaged[Cdecl]<nint, void*, void*, nint*, int> ConnectionOpen;
    internal delegate* unmanaged[Cdecl]<nint, void> ConnectionClose;
    internal delegate* unmanaged[Cdecl]<nint, uint, ulong, void> ConnectionShutdown;
    internal delegate* unmanaged[Cdecl]<nint, nint, ushort, byte*, ushort, int> ConnectionStart;
    internal delegate* unmanaged[Cdecl]<nint, nint, int> ConnectionSetConfiguration;
    internal delegate* unmanaged[Cdecl]<
        nint,
        uint,
        ushort,
        byte*,
        int> ConnectionSendResumptionTicket;
    internal delegate* unmanaged[Cdecl]<nint, uint, void*, void*, nint*, int> StreamOpen;
    internal delegate* unmanaged[Cdecl]<nint, void> StreamClose;
    internal delegate* unmanaged[Cdecl]<nint, uint, int> StreamStart;
    internal delegate* unmanaged[Cdecl]<nint, uint, ulong, int> StreamShutdown;
    internal delegate* unmanaged[Cdecl]<nint, QuicBuffer*, uint, uint, void*, int> StreamSend;
    internal delegate* unmanaged[Cdecl]<nint, ulong, void> StreamReceiveComplete;
    internal delegate* unmanaged[Cdecl]<nint, byte, int> StreamReceiveSetEnabled;
    internal delegate* unmanaged[Cdecl]<nint, QuicBuffer*, uint, uint, void*, int> DatagramSend;
    internal delegate* unmanaged[Cdecl]<
        nint,
        byte,
        int> ConnectionResumptionTicketValidationComplete;
    internal delegate* unmanaged[Cdecl]<
        nint,
        byte,
        uint,
        int> ConnectionCertificateValidationComplete;
}

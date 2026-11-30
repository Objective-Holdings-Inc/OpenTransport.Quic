namespace OpenTransport.Quic;

internal static class QuicDefaults
{
    internal const int DEFAULT_LISTEN_BACKLOG = 512;
    internal const int DEFAULT_SERVER_MAX_INBOUND_BIDIRECTIONAL_STREAMS = 100;
    internal const int DEFAULT_SERVER_MAX_INBOUND_UNIDIRECTIONAL_STREAMS = 10;
    internal const long MAX_ERROR_CODE_VALUE = (1L << 62) - 1;

    internal static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
}

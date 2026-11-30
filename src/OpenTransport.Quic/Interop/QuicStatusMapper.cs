using System.Globalization;
using System.Security.Authentication;

namespace OpenTransport.Quic.Interop;

/// <summary>Maps msquic statuses to the exceptions System.Net.Quic throws for them.</summary>
internal static class QuicStatusMapper
{
    private const int PROTOCOL_ERROR = 71;
    private const int TLS_ERROR = 126;
    private const int TLS_ALERT_RANGE = 256;

    internal static Exception CreateException(int status, string operation)
    {
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"{operation} failed with msquic status {status}."
        );
        Exception exception = status switch
        {
            MsQuicStatus.CONNECTION_REFUSED => new QuicException(
                QuicError.ConnectionRefused,
                null,
                message
            ),
            MsQuicStatus.CONNECTION_TIMEOUT => new QuicException(
                QuicError.ConnectionTimeout,
                null,
                message
            ),
            MsQuicStatus.CONNECTION_IDLE => new QuicException(
                QuicError.ConnectionIdle,
                null,
                message
            ),
            PROTOCOL_ERROR => new QuicException(QuicError.TransportError, null, message),
            MsQuicStatus.ALPN_NEG_FAILURE or MsQuicStatus.USER_CANCELED or TLS_ERROR =>
                new AuthenticationException(message),
            >= MsQuicStatus.TLS_ALERT_BASE and < MsQuicStatus.TLS_ALERT_BASE + TLS_ALERT_RANGE =>
                new AuthenticationException(message),
            _ => new QuicException(QuicError.InternalError, null, message),
        };
        exception.HResult = status;
        return exception;
    }
}

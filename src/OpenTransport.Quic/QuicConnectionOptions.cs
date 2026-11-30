using System.Net;
using System.Net.Security;

namespace OpenTransport.Quic;

/// <summary>Options shared by client and server connections. Members mirror System.Net.Quic.</summary>
public abstract class QuicConnectionOptions
{
    internal QuicConnectionOptions() { }

    /// <summary>The number of bidirectional streams the peer may open.</summary>
    public int MaxInboundBidirectionalStreams { get; set; }

    /// <summary>The number of unidirectional streams the peer may open.</summary>
    public int MaxInboundUnidirectionalStreams { get; set; }

    /// <summary>The idle timeout; <see cref="TimeSpan.Zero"/> keeps the msquic default.</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.Zero;

    /// <summary>The error code used when a stream is closed without one. Must be set (QUIC has no negative codes).</summary>
    public long DefaultStreamErrorCode { get; set; } = -1;

    /// <summary>The error code used when a connection is closed without one. Must be set.</summary>
    public long DefaultCloseErrorCode { get; set; } = -1;

    /// <summary>The handshake timeout.</summary>
    public TimeSpan HandshakeTimeout { get; set; } = QuicDefaults.HandshakeTimeout;

    /// <summary>
    /// Whether this side accepts incoming datagrams (RFC 9221 <c>max_datagram_frame_size</c>). When
    /// <see langword="false"/> the peer sees <see cref="QuicConnection.DatagramSendEnabled"/> as
    /// <see langword="false"/> and cannot send. Datagram addition, not in System.Net.Quic.
    /// </summary>
    public bool DatagramReceiveEnabled { get; set; }

    internal virtual void Validate(string argumentName)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(MaxInboundBidirectionalStreams, argumentName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            MaxInboundBidirectionalStreams,
            ushort.MaxValue,
            argumentName
        );
        ArgumentOutOfRangeException.ThrowIfNegative(MaxInboundUnidirectionalStreams, argumentName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            MaxInboundUnidirectionalStreams,
            ushort.MaxValue,
            argumentName
        );
        ValidateErrorCode(DefaultCloseErrorCode, argumentName);
        ValidateErrorCode(DefaultStreamErrorCode, argumentName);
    }

    private static void ValidateErrorCode(long errorCode, string argumentName)
    {
        if (errorCode is < 0 or > QuicDefaults.MAX_ERROR_CODE_VALUE)
        {
            throw new ArgumentOutOfRangeException(
                argumentName,
                errorCode,
                "The default error codes must be set to a value from 0 to 2^62-1."
            );
        }
    }
}

/// <summary>Options for an outbound connection.</summary>
public sealed class QuicClientConnectionOptions : QuicConnectionOptions
{
    /// <summary>Authentication options; <see cref="SslClientAuthenticationOptions.RemoteCertificateValidationCallback"/> decides about the server certificate.</summary>
    public SslClientAuthenticationOptions ClientAuthenticationOptions { get; set; } = null!;

    /// <summary>The server to connect to.</summary>
    public EndPoint RemoteEndPoint { get; set; } = null!;

    internal override void Validate(string argumentName)
    {
        base.Validate(argumentName);
        ArgumentNullException.ThrowIfNull(ClientAuthenticationOptions, argumentName);
        ArgumentNullException.ThrowIfNull(RemoteEndPoint, argumentName);
        if (ClientAuthenticationOptions.RemoteCertificateValidationCallback is null)
        {
            // msquic does not validate the server certificate (validation is deferred to the caller), and the
            // default system trust validation is not part of the datagram spike: fail closed.
            throw new NotSupportedException("RemoteCertificateValidationCallback must be set.");
        }
    }
}

/// <summary>Options for an inbound connection.</summary>
public sealed class QuicServerConnectionOptions : QuicConnectionOptions
{
    /// <summary>Initializes a new instance with the System.Net.Quic server defaults.</summary>
    public QuicServerConnectionOptions()
    {
        MaxInboundBidirectionalStreams =
            QuicDefaults.DEFAULT_SERVER_MAX_INBOUND_BIDIRECTIONAL_STREAMS;
        MaxInboundUnidirectionalStreams =
            QuicDefaults.DEFAULT_SERVER_MAX_INBOUND_UNIDIRECTIONAL_STREAMS;
    }

    /// <summary>Authentication options; the server certificate comes from here.</summary>
    public SslServerAuthenticationOptions ServerAuthenticationOptions { get; set; } = null!;

    internal override void Validate(string argumentName)
    {
        base.Validate(argumentName);
        ArgumentNullException.ThrowIfNull(ServerAuthenticationOptions, argumentName);
    }
}

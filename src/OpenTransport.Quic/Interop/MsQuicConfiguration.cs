using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace OpenTransport.Quic.Interop;

/// <summary>Builds msquic configuration handles (settings, ALPN and credentials) from managed options.</summary>
internal static unsafe class MsQuicConfiguration
{
    /// <summary>
    /// Creates the configuration of an outbound connection. The server certificate is not validated by
    /// msquic: validation is deferred and the certificate is handed to the validation callback
    /// (QUIC_CREDENTIAL_FLAG_DEFER_CERTIFICATE_VALIDATION with INDICATE_CERTIFICATE_RECEIVED), so the
    /// caller decides, for example by pinning a thumbprint.
    /// </summary>
    internal static MsQuicSafeHandle CreateClient(QuicClientConnectionOptions options)
    {
        List<SslApplicationProtocol>? protocols = options
            .ClientAuthenticationOptions
            .ApplicationProtocols;
        if (protocols is null || protocols.Count == 0)
        {
            throw new ArgumentException("ApplicationProtocols must not be empty.", nameof(options));
        }

        MsQuicSafeHandle configuration = Open(options, protocols);
        try
        {
            var credential = new QuicCredentialConfig
            {
                Type = MsQuicConstants.CREDENTIAL_TYPE_NONE,
                Flags =
                    MsQuicConstants.CREDENTIAL_FLAG_CLIENT
                    | MsQuicConstants.CREDENTIAL_FLAG_DEFER_CERTIFICATE_VALIDATION
                    | MsQuicConstants.CREDENTIAL_FLAG_INDICATE_CERTIFICATE_RECEIVED
                    | MsQuicConstants.CREDENTIAL_FLAG_USE_PORTABLE_CERTIFICATES,
            };
            MsQuicApi.ThrowIfFailed(
                MsQuicApi.Instance.Table->ConfigurationLoadCredential(
                    configuration.DangerousGetHandle(),
                    &credential
                ),
                "ConfigurationLoadCredential"
            );
            return configuration;
        }
        catch
        {
            configuration.Dispose();
            throw;
        }
    }

    /// <summary>Creates the configuration of an inbound connection. The server certificate is passed as PKCS#12 without a password.</summary>
    internal static MsQuicSafeHandle CreateServer(QuicServerConnectionOptions options)
    {
        SslServerAuthenticationOptions authentication = options.ServerAuthenticationOptions;
        List<SslApplicationProtocol>? protocols = authentication.ApplicationProtocols;
        if (protocols is null || protocols.Count == 0)
        {
            throw new ArgumentException("ApplicationProtocols must not be empty.", nameof(options));
        }

        X509Certificate certificate =
            authentication.ServerCertificate
            ?? throw new ArgumentException("ServerCertificate must be set.", nameof(options));
        if (authentication.ClientCertificateRequired)
        {
            throw new NotSupportedException(
                "Client certificates are not part of the datagram spike."
            );
        }

        byte[] pkcs12 = certificate.Export(X509ContentType.Pkcs12);
        MsQuicSafeHandle configuration = Open(options, protocols);
        try
        {
            fixed (byte* blob = pkcs12)
            {
                var pkcs12Credential = new QuicCertificatePkcs12
                {
                    Asn1Blob = blob,
                    Asn1BlobLength = (uint)pkcs12.Length,
                    PrivateKeyPassword = null,
                };
                var credential = new QuicCredentialConfig
                {
                    Type = MsQuicConstants.CREDENTIAL_TYPE_CERTIFICATE_PKCS12,
                    Flags = MsQuicConstants.CREDENTIAL_FLAG_USE_PORTABLE_CERTIFICATES,
                    CertificateUnion = &pkcs12Credential,
                };
                MsQuicApi.ThrowIfFailed(
                    MsQuicApi.Instance.Table->ConfigurationLoadCredential(
                        configuration.DangerousGetHandle(),
                        &credential
                    ),
                    "ConfigurationLoadCredential"
                );
            }

            return configuration;
        }
        catch
        {
            configuration.Dispose();
            throw;
        }
    }

    private static MsQuicSafeHandle Open(
        QuicConnectionOptions options,
        List<SslApplicationProtocol> protocols
    )
    {
        var settings = new QuicSettings
        {
            IsSetFlags =
                QuicSettings.IS_SET_PEER_BIDI_STREAM_COUNT
                | QuicSettings.IS_SET_PEER_UNIDI_STREAM_COUNT
                | QuicSettings.IS_SET_HANDSHAKE_IDLE_TIMEOUT_MS,
            PeerBidiStreamCount = (ushort)options.MaxInboundBidirectionalStreams,
            PeerUnidiStreamCount = (ushort)options.MaxInboundUnidirectionalStreams,
            HandshakeIdleTimeoutMs = (ulong)options.HandshakeTimeout.TotalMilliseconds,
        };
        if (options.IdleTimeout != TimeSpan.Zero)
        {
            settings.IsSetFlags |= QuicSettings.IS_SET_IDLE_TIMEOUT_MS;
            settings.IdleTimeoutMs = (ulong)options.IdleTimeout.TotalMilliseconds;
        }

        if (options.DatagramReceiveEnabled)
        {
            settings.IsSetFlags |= QuicSettings.IS_SET_DATAGRAM_RECEIVE_ENABLED;
            settings.BoolFlags |= QuicSettings.BOOL_DATAGRAM_RECEIVE_ENABLED;
        }

        using var alpn = new NativeAlpnBuffers(protocols);
        MsQuicApi api = MsQuicApi.Instance;
        nint handle;
        MsQuicApi.ThrowIfFailed(
            api.Table->ConfigurationOpen(
                api.Registration,
                alpn.Buffers,
                alpn.Count,
                &settings,
                (uint)sizeof(QuicSettings),
                null,
                &handle
            ),
            "ConfigurationOpen"
        );
        return new MsQuicSafeHandle(
            handle,
            api.Table->ConfigurationClose,
            MsQuicHandleType.Configuration,
            default
        );
    }
}

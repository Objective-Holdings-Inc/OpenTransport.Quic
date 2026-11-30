using System;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OpenTransport.Quic.Tests;

/// <summary>Creates the self-signed ECDSA P-256 certificate loopback tests serve, and the pinning validation for it.</summary>
internal static class LoopbackCertificate
{
    /// <summary>Creates a certificate for <c>localhost</c> and 127.0.0.1, valid around now, with its private key.</summary>
    internal static X509Certificate2 Create()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        var alternativeNames = new SubjectAlternativeNameBuilder();
        alternativeNames.AddDnsName("localhost");
        alternativeNames.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(alternativeNames.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true)
        );
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true)
        );

        using X509Certificate2 created = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(1)
        );

        // The library hands the server credential to msquic as a PKCS#12 blob it exports from this certificate on
        // every platform except Windows. On macOS a key loaded without Exportable is a non-exportable keychain item,
        // so the export (and therefore the whole server handshake) fails.
        return X509CertificateLoader.LoadPkcs12(
            created.Export(X509ContentType.Pkcs12),
            null,
            X509KeyStorageFlags.Exportable
        );
    }

    /// <summary>The SHA-256 thumbprint of the certificate's DER encoding.</summary>
    internal static byte[] Thumbprint(X509Certificate certificate) =>
        SHA256.HashData(certificate.GetRawCertData());

    /// <summary>A validation callback that accepts exactly the certificate with the given SHA-256 thumbprint.</summary>
    internal static RemoteCertificateValidationCallback PinnedTo(byte[] sha256Thumbprint) =>
        (_, certificate, _, _) =>
            certificate is not null
            && CryptographicOperations.FixedTimeEquals(Thumbprint(certificate), sha256Thumbprint);
}

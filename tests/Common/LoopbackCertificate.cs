// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Creates the self-signed ECDSA P-256 certificate loopback tests and tools serve, and the pinning validation for it.
/// A certificate is made for every run and never read from a file or a certificate store, so checkouts that run at once share
/// nothing. On Linux its key stays in memory (observed). On Windows the PKCS#12 import below writes the key to a temporary key
/// container of the user, deleted when the certificate is disposed, and on macOS to a temporary keychain; <c>EphemeralKeySet</c>
/// would keep it in memory on Windows, but Schannel does not take an ephemeral key as a server credential, and macOS refuses
/// the flag, so it is not used [from third-party text, not observed here: issue OpenTransport.Quic-archive#34, other-OS column].
/// </summary>
internal static class LoopbackCertificate
{
    private static readonly TimeSpan s_defaultValidity = TimeSpan.FromDays(1);

    /// <summary>The name of the certificate <see cref="Create()"/> makes: the loopback address the first-party listeners bind.</summary>
    internal static string LoopbackName { get; } = IPAddress.Loopback.ToString();

    /// <summary>
    /// Creates a certificate for the loopback address the first-party listeners bind, valid for one day, with its private
    /// key.
    /// </summary>
    internal static X509Certificate2 Create() => Create([LoopbackName], s_defaultValidity);

    /// <summary>The object identifier of the extended key usage "TLS server authentication" (RFC 5280 section 4.2.1.12).</summary>
    internal const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";

    /// <summary>The object identifier of the extended key usage "TLS client authentication" (RFC 5280 section 4.2.1.12).</summary>
    internal const string ClientAuthenticationOid = "1.3.6.1.5.5.7.3.2";

    /// <summary>
    /// Creates a certificate a client presents (mutual TLS): the extended key usage is client authentication, not server
    /// authentication, and its name is not the loopback address.
    /// </summary>
    internal static X509Certificate2 CreateClient() =>
        Create(["client.test"], s_defaultValidity, ClientAuthenticationOid);

    /// <summary>
    /// Creates a certificate for exactly the names the caller will connect as, with its private key. Each name is an IP
    /// address or a DNS name; the first is the subject. The certificate is valid from one hour ago until
    /// <paramref name="validity"/> from now (a browser pinning it by hash accepts at most 14 days in all).
    /// </summary>
    internal static X509Certificate2 Create(
        IReadOnlyList<string> names,
        TimeSpan validity,
        string extendedKeyUsage = ServerAuthenticationOid
    )
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            throw new ArgumentException("At least one name is needed.", nameof(names));
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(validity, TimeSpan.Zero);

        var alternativeNames = new SubjectAlternativeNameBuilder();
        foreach (string name in names)
        {
            if (string.IsNullOrEmpty(name))
            {
                throw new ArgumentException("A name must not be empty.", nameof(names));
            }

            if (IPAddress.TryParse(name, out IPAddress? address))
            {
                alternativeNames.AddIpAddress(address);
            }
            else
            {
                alternativeNames.AddDnsName(name);
            }
        }

        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(names[0]);

        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject.Build(), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(alternativeNames.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true)
        );
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid(extendedKeyUsage)], true)
        );

        // RFC 5280 section 4.1.2.2: a positive serial number of at most 20 bytes. Sixteen random bytes whose first byte is not
        // zero and has its high bit clear are 16 bytes in DER whatever the draw; the serial number CertificateRequest draws
        // (8 random bytes) loses its first byte in DER when that byte is zero, about one certificate in 128
        Span<byte> serialNumber = stackalloc byte[16];
        RandomNumberGenerator.Fill(serialNumber);
        serialNumber[0] = (byte)RandomNumberGenerator.GetInt32(1, 128);
        using X509Certificate2 signed = request.Create(
            request.SubjectName,
            X509SignatureGenerator.CreateForECDsa(key),
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow + validity,
            serialNumber
        );
        using X509Certificate2 created = signed.CopyWithPrivateKey(key);

        // The library hands the server credential to msquic as a PKCS#12 blob it exports from this certificate on
        // every platform except Windows. On macOS a key loaded without Exportable is a non-exportable keychain item,
        // so the export (and therefore the whole server handshake) fails.
        return X509CertificateLoader.LoadPkcs12(
            created.Export(X509ContentType.Pkcs12),
            null,
            X509KeyStorageFlags.Exportable
        );
    }

    /// <summary>
    /// Creates a certificate authority, with its private key: self-signed, or issued by <paramref name="issuer"/> (an intermediate).
    /// It is valid from one hour ago for one day and can sign certificates, nothing else.
    /// </summary>
    internal static X509Certificate2 CreateAuthority(string name, X509Certificate2? issuer = null)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest request = new($"CN={name}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true)
        );
        DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddHours(-1);

        // An intermediate is valid for less than its issuer (a certificate is not valid after the one that issued it): the
        // issuer's NotAfter is truncated to the second, so it ends a minute before it
        DateTimeOffset notAfter = issuer is null
            ? DateTimeOffset.UtcNow.AddDays(1)
            : issuer.NotAfter.AddMinutes(-1);
        if (issuer is null)
        {
            using X509Certificate2 selfSigned = request.CreateSelfSigned(notBefore, notAfter);
            return X509CertificateLoader.LoadPkcs12(
                selfSigned.Export(X509ContentType.Pkcs12),
                null,
                X509KeyStorageFlags.Exportable
            );
        }

        using X509Certificate2 signed = request.Create(
            issuer,
            notBefore,
            notAfter,
            RandomSerialNumber()
        );
        using X509Certificate2 withKey = signed.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pkcs12),
            null,
            X509KeyStorageFlags.Exportable
        );
    }

    /// <summary>
    /// Creates a certificate for client authentication issued by <paramref name="authority"/>, with its private key. With
    /// <paramref name="caIssuersUrl"/> it carries an Authority Information Access extension that names where its issuer can be
    /// downloaded (RFC 5280 section 4.2.2.1).
    /// </summary>
    internal static X509Certificate2 CreateClientIssuedBy(
        X509Certificate2 authority,
        string? caIssuersUrl = null
    )
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest request = new("CN=client.test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true)
        );
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid(ClientAuthenticationOid)], true)
        );
        if (caIssuersUrl is not null)
        {
            AsnWriter writer = new(AsnEncodingRules.DER);
            using (writer.PushSequence())
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier("1.3.6.1.5.5.7.48.2");
                writer.WriteCharacterString(
                    UniversalTagNumber.IA5String,
                    caIssuersUrl,
                    new Asn1Tag(TagClass.ContextSpecific, 6)
                );
            }

            request.CertificateExtensions.Add(
                new X509Extension(new Oid("1.3.6.1.5.5.7.1.1"), writer.Encode(), false)
            );
        }

        using X509Certificate2 signed = request.Create(
            authority,
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddHours(12),
            RandomSerialNumber()
        );
        using X509Certificate2 withKey = signed.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(
            withKey.Export(X509ContentType.Pkcs12),
            null,
            X509KeyStorageFlags.Exportable
        );
    }

    // RFC 5280 section 4.1.2.2: sixteen random bytes whose first byte is not zero and has its high bit clear
    private static byte[] RandomSerialNumber()
    {
        byte[] serialNumber = RandomNumberGenerator.GetBytes(16);
        serialNumber[0] = (byte)RandomNumberGenerator.GetInt32(1, 128);
        return serialNumber;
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

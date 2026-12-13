// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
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

    /// <summary>
    /// Creates a certificate for exactly the names the caller will connect as, with its private key. Each name is an IP
    /// address or a DNS name; the first is the subject. The certificate is valid from one hour ago until
    /// <paramref name="validity"/> from now (a browser pinning it by hash accepts at most 14 days in all).
    /// </summary>
    internal static X509Certificate2 Create(IReadOnlyList<string> names, TimeSpan validity)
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
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true)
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

    /// <summary>The SHA-256 thumbprint of the certificate's DER encoding.</summary>
    internal static byte[] Thumbprint(X509Certificate certificate) =>
        SHA256.HashData(certificate.GetRawCertData());

    /// <summary>A validation callback that accepts exactly the certificate with the given SHA-256 thumbprint.</summary>
    internal static RemoteCertificateValidationCallback PinnedTo(byte[] sha256Thumbprint) =>
        (_, certificate, _, _) =>
            certificate is not null
            && CryptographicOperations.FixedTimeEquals(Thumbprint(certificate), sha256Thumbprint);
}

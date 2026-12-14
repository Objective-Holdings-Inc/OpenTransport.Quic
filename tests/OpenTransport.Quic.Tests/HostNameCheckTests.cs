// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using TUnit.Core.Enums;

namespace OpenTransport.Quic.Tests;

/// <summary>What the check did with a host name.</summary>
public enum Verdict
{
    Accepted,
    Rejected,

    /// <summary>The target host name cannot be converted to ASCII; the same code runs upstream.</summary>
    Throws,
}

/// <summary>One certificate, the host name a client asks for, and the result of the framework on Linux and ours.</summary>
public sealed record NameCase(
    string Name,
    Func<X509Certificate2> Certificate,
    string Host,
    Verdict Upstream,
    Verdict Ours
)
{
    public override string ToString() => Name;
}

/// <summary>
/// The host-name check of the non-Windows systems (<c>CertificateValidation.Unix.cs</c>, a managed check on
/// <c>X509Certificate2.MatchesHostname</c>) against the check the framework's System.Net.Quic runs on Linux (OpenSSL
/// <c>X509_check_host</c> with partial wildcards off, <c>X509_check_ip</c>). The upstream column is the recorded result of
/// that call sequence on Linux (security review D1, finding M1); the live 44-name comparison against the framework
/// library is <c>tests/OpenTransport.Quic.HostNameTests</c>. Where this library intentionally gives another answer, the
/// case name says so and docs/design/accepted-differences.md has the reason.
/// </summary>
[NotInParallel]
public sealed class HostNameCheckTests
{
    public static IEnumerable<Func<NameCase>> Cases() =>
        [
            // A wildcard over a single label is refused (M1): four names the old check accepted.
            () =>
                Same("SAN *.com, host example.com", San("*.com"), "example.com", Verdict.Rejected),
            () => Same("SAN *.b, host a.b", San("*.b"), "a.b", Verdict.Rejected),
            () =>
                Same(
                    "SAN *.localhost, host a.localhost",
                    San("*.localhost"),
                    "a.localhost",
                    Verdict.Rejected
                ),
            () =>
                Same(
                    "SAN *.example, host with an IDN label",
                    San("*.example"),
                    "bücher.example",
                    Verdict.Rejected
                ),
            // The wildcard rules that stay as they were.
            () =>
                Same(
                    "SAN *.example.com, host two labels deep",
                    San("*.example.com"),
                    "a.b.example.com",
                    Verdict.Rejected
                ),
            () =>
                Same(
                    "SAN *.example.com, apex",
                    San("*.example.com"),
                    "example.com",
                    Verdict.Rejected
                ),
            () =>
                Same(
                    "SAN *.example.com, one label",
                    San("*.example.com"),
                    "a.example.com",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "SAN a*.example.com, partial wildcard",
                    San("a*.example.com"),
                    "ab.example.com",
                    Verdict.Rejected
                ),
            () => Same("SAN *, bare wildcard", San("*"), "localhost", Verdict.Rejected),
            // Names.
            () => Same("case is ignored", San("example.com"), "EXAMPLE.com", Verdict.Accepted),
            () =>
                Same(
                    "IDN host against an A-label SAN",
                    San("xn--bcher-kva.example"),
                    "bücher.example",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "underscore in a label",
                    San("a_b.example.com"),
                    "a_b.example.com",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "host with a leading dot cannot be converted",
                    San("example.com"),
                    ".example.com",
                    Verdict.Throws
                ),
            () =>
                Same(
                    "common name only",
                    CommonName("example.com"),
                    "example.com",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "common name is used when the SAN holds only IP addresses",
                    CommonNameAndSan(
                        "example.com",
                        b => b.AddIpAddress(IPAddress.Parse("10.0.0.1"))
                    ),
                    "example.com",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "common name is not used when the SAN holds a dNSName",
                    CommonNameAndSan("example.com", b => b.AddDnsName("other.example")),
                    "example.com",
                    Verdict.Rejected
                ),
            // IP addresses.
            () =>
                Same(
                    "IPv4 SAN",
                    San(b => b.AddIpAddress(IPAddress.Loopback)),
                    "127.0.0.1",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "IPv4 short form 127.1",
                    San(b => b.AddIpAddress(IPAddress.Loopback)),
                    "127.1",
                    Verdict.Accepted
                ),
            () =>
                Same(
                    "IPv4 address held in a dNSName",
                    San("127.0.0.1"),
                    "127.0.0.1",
                    Verdict.Rejected
                ),
            () =>
                Same(
                    "IPv6 SAN",
                    San(b => b.AddIpAddress(IPAddress.IPv6Loopback)),
                    "::1",
                    Verdict.Accepted
                ),
            // Intentional differences (docs/design/accepted-differences.md).
            () =>
                new NameCase(
                    "SAN with a trailing dot, intentionally looser: example.com. names the same host as example.com",
                    San("example.com."),
                    "example.com",
                    Verdict.Rejected,
                    Verdict.Accepted
                ),
            () =>
                new NameCase(
                    "common name wildcard, intentionally stricter: MatchesHostname takes no wildcard from the common name",
                    CommonName("*.example.com"),
                    "a.example.com",
                    Verdict.Accepted,
                    Verdict.Rejected
                ),
            () =>
                new NameCase(
                    "two common names, intentionally stricter: only the first is considered",
                    CommonName("a.example, CN=b.example"),
                    "b.example",
                    Verdict.Accepted,
                    Verdict.Rejected
                ),
            () =>
                new NameCase(
                    "IP address as common name next to another IP SAN, intentionally stricter: no common name fallback for IP hosts",
                    CommonNameAndSan("127.0.0.1", b => b.AddIpAddress(IPAddress.Parse("10.0.0.1"))),
                    "127.0.0.1",
                    Verdict.Accepted,
                    Verdict.Rejected
                ),
            () =>
                new NameCase(
                    "scoped IPv6 target, intentionally stricter: the scope id is part of the address",
                    San(b => b.AddIpAddress(IPAddress.Parse("fe80::1"))),
                    "fe80::1%2",
                    Verdict.Accepted,
                    Verdict.Rejected
                ),
        ];

    [Test]
    [ExcludeOn(OS.Windows)]
    [MethodDataSource(nameof(Cases))]
    public async Task NameCheckGivesTheRecordedResult(NameCase nameCase)
    {
        ArgumentNullException.ThrowIfNull(nameCase);
        using X509Certificate2 certificate = nameCase.Certificate();

        await Assert.That(Check(certificate, nameCase.Host)).IsEqualTo(nameCase.Ours);
    }

    /// <summary>The only name this library accepts and the framework on Linux refuses is the trailing dot in a certificate.</summary>
    [Test]
    [ExcludeOn(OS.Windows)]
    public async Task OnlyTheTrailingDotCertificateIsLooserThanTheFramework()
    {
        NameCase[] looser = Cases()
            .Select(make => make())
            .Where(c => c.Ours == Verdict.Accepted && c.Upstream != Verdict.Accepted)
            .ToArray();

        await Assert.That(looser.Length).IsEqualTo(1);
        await Assert.That(looser[0].Name).StartsWith("SAN with a trailing dot");
    }

    private static Verdict Check(X509Certificate2 certificate, string host)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        try
        {
            // The connection passes the normalized TargetHost; the check itself converts a DNS name to ASCII.
            string? normalized = TargetHostNameHelper.NormalizeHostName(host);
            SslPolicyErrors errors =
                System.Net.Security.CertificateValidation.BuildChainAndVerifyProperties(
                    chain,
                    certificate,
                    checkCertName: true,
                    isServer: false,
                    normalized,
                    Span<byte>.Empty
                );
            return (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0
                ? Verdict.Accepted
                : Verdict.Rejected;
        }
        catch (ArgumentException)
        {
            return Verdict.Throws;
        }
    }

    private static NameCase Same(
        string name,
        Func<X509Certificate2> certificate,
        string host,
        Verdict both
    ) => new(name, certificate, host, both, both);

    private static Func<X509Certificate2> San(string dnsName) =>
        () => Create("CN=unrelated.example.invalid", b => b.AddDnsName(dnsName));

    private static Func<X509Certificate2> San(Action<SubjectAlternativeNameBuilder> names) =>
        () => Create("CN=unrelated.example.invalid", names);

    private static Func<X509Certificate2> CommonName(string commonNames) =>
        () => Create($"CN={commonNames}", null);

    private static Func<X509Certificate2> CommonNameAndSan(
        string commonName,
        Action<SubjectAlternativeNameBuilder> names
    ) => () => Create($"CN={commonName}", names);

    private static X509Certificate2 Create(
        string subject,
        Action<SubjectAlternativeNameBuilder>? names
    )
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        if (names is not null)
        {
            var builder = new SubjectAlternativeNameBuilder();
            names(builder);
            request.CertificateExtensions.Add(builder.Build());
        }

        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddHours(1)
        );
    }
}

// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OpenTransport.Quic.HostNameTests;

/// <summary>One certificate and the host name a client asks for.</summary>
/// <param name="Name">Short description shown in results.</param>
/// <param name="SubjectCommonName">The certificate's CN; always present.</param>
/// <param name="DnsNames">The dNSName entries of the subject alternative name extension (A-labels).</param>
/// <param name="IpAddresses">The iPAddress entries of the subject alternative name extension.</param>
/// <param name="TargetHost">The <c>TargetHost</c> the client sets; the name the certificate is checked against.</param>
/// <param name="StricterOn">
/// The platform on which OpenTransport.Quic intentionally rejects a name the framework's System.Net.Quic accepts, or
/// <see langword="null"/> when both agree everywhere. See docs/design/accepted-differences.md.
/// </param>
public sealed record HostNameCase(
    string Name,
    string SubjectCommonName,
    IReadOnlyList<string> DnsNames,
    IReadOnlyList<string> IpAddresses,
    string TargetHost,
    OSPlatform? StricterOn = null
)
{
    /// <summary>True when this run is on the platform where the case is an intentional difference.</summary>
    public bool IsIntentionallyStricterHere =>
        StricterOn is { } platform && RuntimeInformation.IsOSPlatform(platform);

    public override string ToString() => Name;
}

public static class HostNameCases
{
    /// <summary>The names the rewrite of the Linux host-name check has to agree on with OpenSSL's check.</summary>
    public static IEnumerable<Func<HostNameCase>> All()
    {
        yield return () => Dns("exact match", "host.example.test", "host.example.test");
        yield return () => Dns("case-insensitive match", "Host.Example.Test", "HOST.example.TEST");
        yield return () => Dns("different name", "host.example.test", "other.example.test");
        yield return () => Dns("suffix of the name", "host.example.test", "xhost.example.test");
        yield return () =>
            Dns("trailing dot on the target", "host.example.test", "host.example.test.");
        yield return () =>
            Dns(
                "second dNSName matches",
                ["a.example.test", "host.example.test"],
                "host.example.test"
            );

        yield return () => Dns("wildcard, one label", "*.example.test", "host.example.test");
        yield return () => Dns("wildcard, no label", "*.example.test", "example.test");
        yield return () => Dns("wildcard, two labels", "*.example.test", "a.b.example.test");
        yield return () =>
            Dns("wildcard, partial label prefix", "w*.example.test", "www.example.test");
        yield return () =>
            Dns("wildcard, partial label suffix", "*w.example.test", "www.example.test");
        yield return () =>
            Dns("wildcard, partial label middle", "w*w.example.test", "www.example.test");
        yield return () =>
            Dns("wildcard, not the left-most label", "host.*.test", "host.example.test");
        yield return () => Dns("wildcard, two wildcards", "*.*.test", "host.example.test");
        // OpenSSL (Linux) takes a wildcard only in front of two labels; ours does the same. The framework on macOS has no
        // such rule (CertificateValidation.OSX.cs), so there ours is stricter.
        yield return () =>
            new HostNameCase(
                "wildcard, top-level domain (macOS: intentionally stricter)",
                "unrelated.example.invalid",
                ["*.test"],
                [],
                "example.test",
                OSPlatform.OSX
            );
        yield return () => Dns("wildcard alone", "*", "host");
        yield return () => Dns("wildcard against an IP address", "*.0.0.1", "127.0.0.1");
        yield return () => Dns("wildcard, empty label", "*.example.test", ".example.test");

        yield return () =>
            new HostNameCase("CN only, matches", "host.example.test", [], [], "host.example.test");
        yield return () =>
            new HostNameCase(
                "CN only, different",
                "host.example.test",
                [],
                [],
                "other.example.test"
            );
        yield return () =>
            new HostNameCase(
                "CN only, wildcard (Linux: intentionally stricter)",
                "*.example.test",
                [],
                [],
                "host.example.test",
                OSPlatform.Linux
            );
        yield return () =>
            new HostNameCase(
                "CN matches, SAN does not",
                "host.example.test",
                ["other.example.test"],
                [],
                "host.example.test"
            );
        yield return () =>
            new HostNameCase(
                "CN differs, SAN matches",
                "other.example.test",
                ["host.example.test"],
                [],
                "host.example.test"
            );
        yield return () =>
            new HostNameCase("CN only, IP address as CN", "127.0.0.1", [], [], "127.0.0.1");

        yield return () => Ip("IPv4 SAN, matches", "127.0.0.1", "127.0.0.1");
        yield return () => Ip("IPv4 SAN, different", "127.0.0.1", "127.0.0.2");
        yield return () => Ip("IPv6 SAN, matches", "::1", "::1");
        yield return () => Ip("IPv6 SAN, different", "::1", "::2");
        yield return () =>
            Ip("IPv6 SAN, long form", "2001:db8::1", "2001:0db8:0000:0000:0000:0000:0000:0001");
        yield return () => Ip("IPv6 SAN, bracketed target", "::1", "[::1]");
        yield return () => Ip("IPv4 SAN, v4-mapped IPv6 target", "127.0.0.1", "::ffff:127.0.0.1");
        yield return () => Ip("IPv4 SAN, leading zeros in target", "127.0.0.1", "127.000.000.001");
        yield return () =>
            new HostNameCase(
                "IP address only in a dNSName",
                "127.0.0.1",
                ["127.0.0.1"],
                [],
                "127.0.0.1"
            );
        yield return () =>
            new HostNameCase(
                "dNSName for an IP SAN request",
                "127.0.0.1",
                ["localhost"],
                ["127.0.0.1"],
                "localhost"
            );
        yield return () =>
            new HostNameCase(
                "IP SAN for a name request",
                "localhost",
                [],
                ["127.0.0.1"],
                "localhost"
            );

        yield return () =>
            Dns(
                "IDN, U-label target against A-label SAN",
                "xn--bcher-kva.example",
                "bücher.example"
            );
        yield return () =>
            Dns("IDN, A-label target", "xn--bcher-kva.example", "xn--bcher-kva.example");
        yield return () =>
            Dns("IDN, upper-case U-label target", "xn--bcher-kva.example", "BÜCHER.example");
        yield return () =>
            Dns(
                "IDN, wildcard over an A-label",
                "*.xn--bcher-kva.example",
                "www.xn--bcher-kva.example"
            );
        yield return () =>
            Dns(
                "IDN, wildcard against a U-label parent",
                "*.xn--bcher-kva.example",
                "www.bücher.example"
            );
        yield return () =>
            Dns("IDN, different U-label", "xn--bcher-kva.example", "buecher.example");
        yield return () =>
            Dns("IDN, full-width dots in the target", "host.example.test", "host。example。test");
        yield return () => Dns("invalid label, underscore", "a_b.example.test", "a_b.example.test");
        yield return () => Dns("empty target host", "host.example.test", "");
    }

    private static HostNameCase Dns(string name, string dnsName, string targetHost) =>
        Dns(name, [dnsName], targetHost);

    private static HostNameCase Dns(string name, string[] dnsNames, string targetHost) =>
        new(name, "unrelated.example.invalid", dnsNames, [], targetHost);

    private static HostNameCase Ip(string name, string ipAddress, string targetHost) =>
        new(name, "unrelated.example.invalid", [], [ipAddress], targetHost);
}

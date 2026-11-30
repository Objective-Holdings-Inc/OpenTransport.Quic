# Accepted differences from System.Net.Quic

Where this library knowingly behaves differently from the framework's `System.Net.Quic`
(`runtime@v11.0.0`), and why. A difference is listed here, in the test that pins it, and nowhere
else; a difference that is not listed is a defect. Source: security review D1
([2026-12-01-d1-security.md](../reviews/2026-12-01-d1-security.md)).

## Host-name check (Linux and macOS)

The framework's Linux build checks the certificate name with OpenSSL (`X509_check_host` with
partial wildcards off, `X509_check_ip`). Its macOS build calls `X509Certificate2.MatchesHostname`.
One assembly serves every OS here, so both use the macOS shape, `CertificateValidation.Unix.cs`,
with one rule added so that it is never looser than OpenSSL: a wildcard certificate name matches
only when at least two labels follow the `*` (`*.example.com` yes, `*.com`, `*.localhost` and
`*.example` no). `MatchesHostname` accepts a wildcard in front of any name, so a certificate for
`*.corp` would otherwise authenticate every host under `corp`. Windows uses Schannel's own policy
check and is not part of this.

The rule is applied to the result of `MatchesHostname`, not as a second matcher: an exact name
match is accepted as before, and a match that came from a wildcard is accepted only when the host
name minus its first label still has two labels. Both the SAN `dNSName` entries and the common name
fallback go through `MatchesHostname`, so the rule covers both.

Pinned by `tests/OpenTransport.Quic.Tests/HostNameCheckTests.cs` (the recorded OpenSSL results for
25 names) and, against the live framework library, by `tests/OpenTransport.Quic.HostNameTests`
(44 names; it fails when this library accepts a name the framework refuses).

| Name | Framework (Linux) | This library | Why |
| --- | --- | --- | --- |
| certificate name `example.com.` (trailing dot) for host `example.com` | refuses | accepts | Intentionally looser. The trailing dot is the root label of the same DNS name, so the identity is the same; `MatchesHostname` ignores it. Not a bypass: the chain still has to validate and the name is the one the client asked for |
| certificate with only a CN `*.example.com`, host `a.example.com` | accepts | refuses | Intentionally stricter. `MatchesHostname` takes no wildcard from the common name (RFC 9525 does not use the common name as an identity at all) |
| certificate with two CNs, host is the second | accepts | refuses | Intentionally stricter. `MatchesHostname` does not match the second common name (observed; which common name it reads was not traced) |
| IP SAN `10.0.0.1`, CN `127.0.0.1`, host `127.0.0.1` | accepts | refuses | Intentionally stricter. A common name that is an IP address is not matched once the certificate has an IP SAN entry (observed) |
| IP SAN `fe80::1`, host `fe80::1%2` | accepts | refuses | Intentionally stricter. The scope id makes the target another address than the certificate's (observed) |
| `*.com`, `*.b`, `*.localhost`, `*.example` (any wildcard over one label), on macOS only | accepts | refuses | Intentionally stricter than the framework on macOS, equal to it on Linux. The framework's macOS check has no two-label rule [unverified on macOS: read from `CertificateValidation.OSX.cs`, not run] |

The CN-only wildcard row is the only one of the stricter rows in the 44-name live table, and it
differs on Linux only (the framework's macOS check refuses it as well). The wildcard-over-one-label
row is in the live table as `wildcard, top-level domain` and differs on macOS only. Every
other row is pinned in `HostNameCheckTests` by its name, which says "intentionally looser" or
"intentionally stricter".

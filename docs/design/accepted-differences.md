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

## Datagrams below msquic 2.5.0

Not a difference from `System.Net.Quic` (it has no datagrams), but a limit on this library's one
addition: with msquic older than 2.5.0 the datagram surface throws `PlatformNotSupportedException`
instead of leaking native memory (before 2.4.1) or ignoring `DropIfBlocked` (before 2.5.0).
Streams are unaffected and the library-wide minimum stays 2.2.2. See
[datagram-api.md § 3.4](datagram-api.md#34-msquic-version-floor).

## Received datagram buffers return to the pool uncleared

A received datagram is copied into an `ArrayPool<byte>.Shared` array, and the array goes back to
the pool uncleared when the datagram is consumed or discarded, so plaintext a peer sent can be
handed to the next renter in the process. `System.Net.Quic` does the same on its stream receive
path (`MultiArrayBuffer`). Accepted: it stays within one process, the pool is the framework's own,
and clearing every datagram would cost a pass over the buffer on the hot path for no boundary that
exists today. Revisit if the process hosts code that must not see another component's plaintext.

## Native memory and key material this library cannot clear

- The exported PKCS#12 of the server certificate and its private key is held in a managed array
  for the call that loads it into msquic and is zeroed right after (`MsQuicConfiguration.cs`). Not
  clearable from managed code: the key msquic parses into its native TLS configuration, which lives
  as long as the configuration, and copies the garbage collector left behind if it moved the array
  before it was pinned. On macOS a server key must be exportable, which is a platform requirement
  of the export, not a choice made here.
- Trace output (`Private.InternalDiagnostics.OpenTransport.Quic`) includes native pointer values,
  such as the address of a send context, as the framework's trace output does for handles. It never
  contains payloads, certificates or secrets.

## TLS secret logging

`OpenTransport.Quic.EnableSslKeyLogging` is off by default in every configuration, where upstream turns
its `System.Net.EnableSslKeyLogging` on in a Debug build. Decision (owner thread, 2026-12-01): the switch has
our own name, like the other two switches, so enabling key logging for `SslStream` in the same process never
enables it for this library by accident; the opt-in is our switch together with `SSLKEYLOGFILE`.

## Datagram receive limit

`QuicConnectionOptions.DatagramMaxReceiveLength` is a surface addition beyond the datagram
proposals of dotnet/runtime#53533 and #123418. It exists because the peer chooses the length of
its datagrams and msquic has no receive limit (security review D1, finding m3). The default
(65535) changes nothing. See [datagram-api.md § 3.2](datagram-api.md#32-receive-semantics).

## The options callback token after a failed handshake

`QuicListener` hands `QuicListenerOptions.ConnectionOptionsCallback` a token linked to the listener's
disposal, the handshake timeout and the shutdown of the connection. The framework disposes that linked
source as soon as the handshake code leaves its `try` block, before the failure is handled and the
connection is disposed, so when the peer ends a handshake (it refuses the certificate, sends a
transport error) the token is never cancelled. Here the source lives until the outcome is settled, so
the token is cancelled when a handshake fails, also after the callback returned, and is still never
cancelled after a handshake that succeeded. A caller can count the handshakes in progress with it: the
WebTransport listener does, to hold each remote address to its limit while handshakes are in progress
(issue OpenTransport.Quic-archive#3, [webtransport-lift.md § 4.4](webtransport-lift.md#44-issue-opentransportquic-archive3-handshakes-that-never-finish)).
A registration on the token can now run on the msquic thread that completes the shutdown, as it already
could for a shutdown during the callback. Pinned by
`tests/OpenTransport.Quic.Tests/ConnectionOptionsCallbackTokenTests.cs`.

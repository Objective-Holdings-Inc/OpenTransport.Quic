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

## Name of a client certificate (server side)

Upstream's `QuicConnection` validates the certificate of the peer against the name of the connection on both ends. On a server
that name is the one the client asked for (its SNI), so a client certificate was compared with the name of the server and every one
of them, on Linux and macOS, reported `SslPolicyErrors.RemoteCertificateNameMismatch` (on Windows, Schannel's policy for client
authentication does not report it). With `ClientCertificateRequired` and no validation callback, the validation of the platform could
therefore not accept a client certificate of a trusted CA, and a callback had to ignore the error. This library compares a name only
on a client (`QuicConnection.SslConnectionOptions.cs`, marked `LIFT+`): the chain, the trust and the purpose (client authentication)
of a client certificate are checked as before, and the name of the server is not asked of it, as `SslStream` does. Nothing is looser
for a client validating a server. Pinned by `tests/OpenTransport.Quic.Tests/ClientCertificateValidationTests.cs` (a certificate of a
trusted CA is accepted with the null callback, one of another CA is refused) and, through the WebTransport layer, by
`CertificateOptionTests` (issues #44 and #45). The ported upstream tests check the name on the client only and are not affected.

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

## Send buffering (OT-SES-945)

`System.Net.Quic` and Kestrel expose no switch for msquic `QUIC_SETTINGS.SendBufferingEnabled`.
This library adds `QuicConnectionOptions.SendBufferingEnabled` (`bool?`, null inherits
`QuicListener.SendBufferingEnabled`, initially true), plus matching WebTransport listener
(`bool?`) and client (`bool`, default true) options, and always sets the msquic `IsSet` flag so the
configuration cache never merges endpoints that disagree. With buffering off, `QuicStream.WriteAsync`
still completes only on `QUIC_STREAM_EVENT_SEND_COMPLETE`; the managed path copies into a native
buffer before `StreamSend`, and that native buffer is held until the event (the caller's
`ReadOnlyMemory` is not pinned across the wait). MsQuic does not report "taken" separately from
`SEND_COMPLETE`, and does not expose a Kestrel-style host switch. Pinned by
`tests/OpenTransport.Quic.Tests/SendBufferingTests.cs`.

## The options callback token after a failed handshake

`QuicListener` hands `QuicListenerOptions.ConnectionOptionsCallback` a token linked to the listener's
disposal, the handshake timeout and the shutdown of the connection. The framework disposes that linked
source as soon as the handshake code leaves its `try` block, before the failure is handled and the
connection is disposed, so when the peer ends a handshake (it refuses the certificate, sends a
transport error) the token is never cancelled. Here the source lives until the outcome is settled, so
the token is cancelled when a handshake fails, also after the callback returned, and is still never
cancelled after a handshake that succeeded (the source is released when the handshake succeeds, before
the connection is queued, so a peer that closes the connection right after it was accepted cannot cancel it). A caller can count the handshakes in progress with it: the
WebTransport listener does, to hold each remote address to its limit while handshakes are in progress
(issue OpenTransport.Quic-archive#3, [webtransport-lift.md § 4.4](webtransport-lift.md#44-issue-opentransportquic-archive3-handshakes-that-never-finish)).
A registration on the token can now run on the msquic thread that completes the shutdown, as it already
could for a shutdown during the callback, or on the thread of the handshake timeout: a caller that counts
handshakes with it can still count a failed handshake for a moment after the failure was queued and read.
Pinned by
`tests/OpenTransport.Quic.Tests/ConnectionOptionsCallbackTokenTests.cs`.

## A failed handshake gives its place in the accept backlog back before its connection is disposed

Upstream disposes the connection of a failed handshake and only then queues the failure for
`AcceptConnectionAsync`, and the place of the handshake in the accept backlog (`ListenBacklog`) is
given back when the accept loop reads the queue. The disposal is a normal shutdown that waits for
SHUTDOWN_COMPLETE, and for a peer that never answers the close that takes seconds (about 4 s measured
for a peer that echoes the Retry and then stays silent), so one host could keep every place of the
backlog taken by handshakes that were already refused or failed (issue OpenTransport.Quic-archive#1). Here the token of the
options callback is cancelled and the failure is queued first, and the connection is disposed after
that; a place is held until the result is read, not until msquic has finished with the connection.
msquic still holds the closing connection for those seconds, so the memory of a connection that is
closing is not bounded by the backlog but by the rate at which a host can start handshakes (each is
refused in the options callback, or fails, after its Retry round trip). Pinned by
`tests/OpenTransport.WebTransport.Tests/HandshakeAdmissionTests.cs`
(`ASustainedFloodFromOneAddressKeepsTheBacklogFree`).

## Retry for every connection by default

`System.Net.Quic` leaves the Retry memory limit of msquic alone, so msquic sends a Retry packet only while the handshakes in progress
hold more memory than that limit. This library sets the limit to 0 when it opens msquic, so every connection is answered with a Retry
packet, unless the AppContext switch `OpenTransport.Quic.AlwaysRetry` is set to `false`; the surface is unchanged (the switch adds no
member). The parameter belongs to the msquic module of the process, so in a process that also uses `System.Net.Quic` through the same
module (Linux) the behaviour of that listener changes too. Owner decision (2026-12-07, issue OpenTransport.Quic-archive#1): "Option 1:
Retry + cap". A listener of the WebTransport layer with `MaxHandshakesPerAddress` above 0 does not start when the switch is `false` (the cap would count addresses nobody validated): that deployment sets the cap to 0. The cost, the process-wide effect, and where it must be turned off are in
[webtransport-lift.md § 4.4](webtransport-lift.md#44-issue-opentransportquic-archive3-handshakes-that-never-finish). Pinned by
`tests/OpenTransport.Quic.AlwaysRetryTests` (the default) and `tests/OpenTransport.Quic.RetryOptOutTests` (the opt-out).

## Pooled async builder on `ReceiveDatagramAsync`

`QuicConnection.ReceiveDatagramAsync` is declared with a pooled async method builder (`AsyncMethodBuilder`), so a receive allocates
a few bytes and not a state machine and a task. The attribute is not something a caller can write, and `SurfaceParityTests` ignores
it on every method for that reason; it therefore also hides any future use of it on another method. The cost for a caller is the
`ValueTask` contract made strict: awaiting the same `ValueTask` twice, or using it after it was awaited, corrupts the pooled state
and does not merely return a stale result. Use each `ValueTask` once, as the `ValueTask` documentation says. Pinned by
`tests/OpenTransport.Quic.AllocationTests` (`QuicDatagramRoundTrip`).

## A listener on macOS binds its port for IPv4 first

`System.Net.Quic` passes the port to msquic, whose dual-mode wildcard socket macOS lets bind a port that an IPv4 socket already
holds; the listener then receives nothing sent to `127.0.0.1`. This library binds the port for IPv4 first: a port-0 listener gets a
port no IPv4 socket holds, and a listener on an explicit port that an IPv4 socket holds reports address-in-use. The surface is
unchanged, and other systems behave as before. A port shared with a `System.Net.Quic` listener of the same process behaves as
without this: measured on macOS 27.3, it is shared when both use one msquic library and refused (address-in-use, by msquic) when
each loads its own. See [listeners-and-ports.md](../listeners-and-ports.md#macos-a-port-an-ipv4-socket-holds).
`tests/OpenTransport.Quic.Tests/ListenerPortTests.cs` guards this only when run on macOS by hand: CI has no macOS job.

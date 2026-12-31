# OpenTransport.Quic

A QUIC library for .NET whose public surface is identical to `System.Net.Quic`, plus
**RFC 9221 datagrams**. It runs on [msquic](https://github.com/microsoft/msquic) through our own
binding on Windows, Linux and macOS. The package ships the native library where one is needed:
Microsoft's signed `msquic.dll` on Windows (unmodified, so Native AOT and self-contained apps
work without a shared framework) and a statically linked OpenSSL build of msquic on macOS (no
Homebrew install). Linux uses the system `libmsquic`.

Status: **pre-release**. The source is available under the [Objective Holdings Source-Available License 1.0](LICENSE.md) (see [License](#license)); no package is published yet. Packages are published by the release process in [docs/release.md of OpenTransport.NET](https://github.com/Objective-Holdings-Inc/OpenTransport.NET/blob/main/docs/release.md).

## Why

.NET's `System.Net.Quic` does not expose datagrams ([dotnet/runtime#53533](https://github.com/dotnet/runtime/issues/53533),
milestone .NET 12), and its public types expose no msquic handle, so datagrams cannot be added
from outside. This library lifts the `System.Net.Quic` managed layer (MIT, with attribution) onto
our own msquic binding and adds datagrams. When .NET ships native datagrams, switching is a
namespace change, and anything built on top (such as WebTransport) is correct on either.

## Layout

| Path | What |
| --- | --- |
| `src/OpenTransport.Quic` | the managed library (namespace `OpenTransport.Quic`) |
| `src/OpenTransport.Quic.Native` | the msquic libraries shipped as `runtimes/<rid>/native` (pins: `eng/msquic.json`; staged by `Scripts/FetchNative.cs`) |
| `tests/` | TUnit tests, ported from and compared with the `System.Net.Quic` functional tests |
| `docs/design/` | design notes and the upstream-monitor design |
| `docs/design/accepted-differences.md` | where this library knowingly differs from `System.Net.Quic`, and why |
| `DESIGN-LOCK.md` | decisions that change only with the owner's say-so |

## Requirements

Streams work with msquic 2.2.2 or later, as in `System.Net.Quic`. **Datagrams need msquic 2.5.0 or
later**: older versions leak the native memory of datagrams still in flight when a connection ends
(before 2.4.1) and ignore `QuicDatagramSendOptions.DropIfBlocked` (before 2.5.0). With an older
msquic, `SendDatagram` and a connection with `DatagramReceiveEnabled = true` throw
`PlatformNotSupportedException`; streams are not affected. The macOS and Windows packages ship an
msquic that meets the minimum; on Linux it is whatever `libmsquic.so.2` the system provides.

**Send buffering (OT-SES-945):** msquic can copy stream sends into its own buffers
(`QUIC_SETTINGS.SendBufferingEnabled`, on by default) or hold send buffers until the peer
acknowledges. This library exposes that as `QuicConnectionOptions.SendBufferingEnabled` (`bool?`;
null inherits `QuicListener.SendBufferingEnabled`, initially true), and the same setting on
`WebTransportListenerOptions` (`bool?`) and `WebTransportClientOptions` (`bool`, default true). With
buffering on, a write is taken when msquic accepts it into the send buffer; with buffering off, only
when the peer has acknowledged. A session close is bounded by OT-SES-240 whatever the setting: a capsule that is only in the
send buffer is reset at the bound. Kestrel has no switch for this. See
[accepted-differences.md](docs/design/accepted-differences.md).

## Retry on every connection (default)

A server of this library answers the first Initial packet of **every** connection with a Retry packet, so a handshake exists only
for a peer that receives at its address (RFC 9000 section 8.1). It is the AppContext switch `OpenTransport.Quic.AlwaysRetry`, **on by
default**; set it to `false` in the runtime configuration to opt out (the library then leaves msquic's own limit untouched). Know
before you ship:

- every new connection pays **one extra round trip**, and a returning client pays it every time (msquic does not issue NEW_TOKEN);
  this surface enables no 0-RTT, which a Retry would discard;
- **upgrading turns it on**: a deployment of several instances without a balancer that pins a client to one instance, or with
  clients that ignore a Retry, stalls its clients with nothing in a counter or a log; check this before you upgrade;
- the setting is **process-wide**: it belongs to the msquic module, so it also covers other users of the module in the same process,
  such as System.Net.Quic (a Kestrel HTTP/3 listener) on Linux (on Windows only where the module is shared, unverified);
- the token of a Retry is protected with a per-process key: **several instances or a load balancer** that can send the echo to another
  instance than the first Initial packet drop the client until its timeout, so such deployments need the opt-out, and a NAT mapping
  that changes between the Retry and the echo stalls the client too;
- the WebTransport option `MaxHandshakesPerAddress` (default 16) relies on it: a listener with the cap above 0 does not start when
  the switch is `false`, so a deployment that opts out sets the cap to 0; it is also 0 behind a proxy or load balancer that rewrites
  the source address, behind NAT64 or a carrier-grade NAT;
- it is not a rate limit: msquic answers a Retry with a stateless operation that it caps, about 1000 a second for each binding, and a
  spoofed flood of that size blocks new connections; 1000 simultaneous real clients on one listener did not all finish within the
  10 s handshake timeout in the test;
- the statements about msquic's limits, token key and NEW_TOKEN come from msquic's main sources and are not checked against the pinned
  2.6.4, and browsers' handling of a Retry on this surface was not captured.

The reasons, the numbers and the tests are in [docs/design/webtransport-lift.md](docs/design/webtransport-lift.md) section 4.4.

## Build

```text
dotnet tool restore
dotnet csharpier check .
dotnet build
dotnet test --max-parallel-test-modules 1
```

The test projects run one process at a time: on Linux, test processes that run together can be handed the same UDP port, see
[docs/listeners-and-ports.md](docs/listeners-and-ports.md).

The native libraries are not built or committed. To pack `OpenTransport.Quic.Native`, stage them first:

```text
dotnet Scripts/FetchNative.cs                       # Windows: Microsoft's msquic.dll, verified against eng/msquic.json
dotnet Scripts/FetchNative.cs --osx-dylib <path>    # macOS: our own build, verified against the pin
dotnet pack -c Release                               # fails when the Windows files are not staged
```

Lifted code keeps its upstream headers and is listed in `THIRD-PARTY-NOTICES.md`; it stays under its own licence, not the one below.

## License

`OpenTransport.Quic` is **source-available** under the
[Objective Holdings Source-Available License 1.0](LICENSE.md) (`LicenseRef-Objective-Holdings-SAL-1.0`). It is not open
source.

- **Free to use** as a dependency of your own product or service, for individuals and for organizations whose group
  (the organization plus every company it controls, is controlled by, or shares control with), in its last completed
  fiscal year, had gross revenue of US$30 million or less **and** raised US$30 million or less in equity or debt
  financing.
- **Commercial license required** if either figure is above US$30 million. You have 90 days after the end of the fiscal
  year in which you crossed it. Contact `licensing@git.objective.holdings`.
- **No forks, ports or competing libraries**, for anyone, except a temporary fork used only to send us a pull request.
- **Contributions welcome** under our [Contributor License Agreement](CLA.md). See [CONTRIBUTING.md](CONTRIBUTING.md).

This summary is not the license. [LICENSE.md](LICENSE.md) is the binding text.

Versions published before 2026-12-29 (up to commit `472860a4275670de2fdef648b785a4e29d248f76`) were released under the MIT License and remain
under it, for those versions only.

### The specification is free to implement

The OpenTransport **specification** is licensed separately, in the `OpenTransport` repository, under the
[Objective Holdings Specification License 1.0](https://github.com/Objective-Holdings-Inc/OpenTransport/blob/main/SPEC-LICENSE.md)
(`LicenseRef-Objective-Holdings-Spec-1.0`). Anyone may build their own implementation, in any language and under
any license, for free, with no revenue or funding test. That license gives **no right to our code**: this
repository and the other implementations stay under the source-available license above, so write your
implementation from the specification, not from our code.

# OpenTransport.Quic

A QUIC library for .NET whose public surface is identical to `System.Net.Quic`, plus
**RFC 9221 datagrams**. It runs on [msquic](https://github.com/microsoft/msquic) through our own
binding on Windows, Linux and macOS. The package ships Microsoft's signed msquic for Windows x64 and arm64 (byte for byte,
under the file name `opentransport-msquic.dll`, so Native AOT and self-contained apps work without a shared framework). On
macOS it ships msquic built from the pinned source, with OpenSSL linked statically (no Homebrew msquic); a checkout of
the source builds it with a script (see [The macOS library](#the-macos-library)). Linux uses the system `libmsquic`.

Status: **pre-release**. The source is public under the MIT license; no package is published yet. Packages are published by the release process in [docs/release.md of OpenTransport.NET](https://github.com/Objective-Holdings-Inc/OpenTransport.NET/blob/main/docs/release.md).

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
| `src/OpenTransport.Quic.Native` | the msquic libraries shipped as `runtimes/<rid>/native` (pins: `eng/msquic.json`; staged by `Scripts/FetchNative.cs` for Windows, built by `Scripts/BuildMsQuic.cs` for macOS) |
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

### Security minimum for msquic

msquic before **2.6.5**, or before **2.5.14** on the 2.5 line, has CVE-2026-135352 (critical, use-after-free before
authentication), CVE-2026-139922 (high, use-after-free before authentication) and CVE-2026-145708 (medium, out-of-bounds
write). The library does not check for this: it loads any msquic from 2.2.2.

**Linux** uses the system `libmsquic`, so keeping it current is the host's job. With the packages.microsoft.com repository
configured:

```sh
sudo apt-get update && sudo apt-get install --only-upgrade libmsquic    # Debian, Ubuntu
sudo dnf upgrade libmsquic                                              # Fedora, RHEL
apt-cache policy libmsquic        # or: rpm -q libmsquic
```

Restart the processes that use QUIC afterwards. A distribution's own package can carry backported fixes under an older
version number; its security advisory says which.

**macOS** and **Windows x64 and arm64** load the msquic of this package (a checkout of the source on macOS: the one it
built), which is 2.6.5.

### When Windows loads the shared framework's msquic instead

With no packaged file to load, the library loads `msquic.dll` from the .NET shared framework directory (in a
self-contained app, the copy of the runtime pack; a self-contained single-file app has no copy to fall back to, because
.NET leaves `msquic.dll` out of the bundle):

- an x86 process (the package has no win-x86 asset);
- a deployment that leaves out `opentransport-msquic.dll`, for example a `PackageReference` with `ExcludeAssets="native"`
  or a copy step that takes only some of the publish folder.

Microsoft's .NET advisories for CVE-2026-135352 and CVE-2026-139922
([dotnet/announcements#535](https://github.com/dotnet/announcements/issues/535),
[#536](https://github.com/dotnet/announcements/issues/536)) list the Windows runtime 11.0.0 (and 10.0.0 to 10.0.15) as
affected and name 11.0.1 (and 10.0.16) as the patched version. The `msquic.dll` of 11.0.1 is file version
`2.5.12.163782066` (11.0.0: `2.5.12.161031966`): a number below the 2.5.14 of msquic's own advisories, so it does not
show by itself that the fix is in, and this project has not tested it. No .NET advisory names CVE-2026-145708. A
self-contained app carries its runtime, so it gets a new one only by being rebuilt. The AppContext switch
`OpenTransport.Quic.AppLocalMsQuic` set to `true` turns this fallback off.

A single-file app that extracts its native libraries reuses files already in the extraction directory without checking
their contents (.NET host behaviour). A privileged service needs an extraction directory that others cannot write to
(`DOTNET_BUNDLE_EXTRACT_BASE_DIR`).

### Using `System.Net.Quic` in the same Windows process

This library loads `opentransport-msquic.dll`; `System.Net.Quic` (Kestrel HTTP/3, `HttpClient` HTTP/3) loads
`msquic.dll`. The process therefore holds two msquic modules, each with its own version and settings, and
`System.Net.Quic` uses the shared framework's copy (or the runtime pack's in a self-contained app; a self-contained single-file app has neither, and reports that QUIC is
not supported). This package puts no
`msquic.dll` in the application directory, so with `System.Net.Quic.AppLocalMsQuic` set, and in a Native AOT app, where
that directory is the only place `System.Net.Quic` looks (a single-file app looks beside the executable too and gets no
file there), it reports that QUIC is not supported unless the app supplies
the file.

To run `System.Net.Quic` on the msquic of this package (2.6.5) too, copy it in the application project under the name
`System.Net.Quic` asks for, and set its switch:

```xml
<ItemGroup>
  <!-- A direct reference, for the package's path. Use the version that OpenTransport.Quic depends on. -->
  <PackageReference Include="OpenTransport.Quic.Native" Version="..." GeneratePathProperty="true" />
  <RuntimeHostConfigurationOption Include="System.Net.Quic.AppLocalMsQuic" Value="true" Trim="false" />
</ItemGroup>
<PropertyGroup>
  <!-- win-arm64 for an Arm64 app. -->
  <AppLocalMsQuicFile>$(PkgOpenTransport_Quic_Native)/runtimes/win-x64/native/opentransport-msquic.dll</AppLocalMsQuicFile>
</PropertyGroup>
<Target Name="CopyAppLocalMsQuicToOutput" AfterTargets="Build">
  <Copy SourceFiles="$(AppLocalMsQuicFile)" DestinationFiles="$(OutDir)msquic.dll" />
</Target>
<Target Name="CopyAppLocalMsQuicToPublish" AfterTargets="Publish">
  <Copy SourceFiles="$(AppLocalMsQuicFile)" DestinationFiles="$(PublishDir)msquic.dll" />
</Target>
```

The two libraries still hold two modules, now of the same version: a setting of one, such as the Retry below, does not
reach the other. The copy is made after the SDK's file resolution, so it also holds for a publish from Linux. In a
single-file publish the copy lands beside the executable, not inside the bundle, so ship it with the executable; this
was run on Windows for self-contained single-file without `IncludeNativeLibrariesForSelfExtract`, not with it.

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
  such as System.Net.Quic (a Kestrel HTTP/3 listener) on Linux (on Windows the two load separate modules, unverified);
- the token of a Retry is protected with a per-process key: **several instances or a load balancer** that can send the echo to another
  instance than the first Initial packet drop the client until its timeout, so such deployments need the opt-out, and a NAT mapping
  that changes between the Retry and the echo stalls the client too;
- the WebTransport option `MaxHandshakesPerAddress` (default 16) relies on it: a listener with the cap above 0 does not start when
  the switch is `false`, so a deployment that opts out sets the cap to 0; it is also 0 behind a balancer that spreads one client over
  several instances or source ports, behind NAT64 or a carrier-grade NAT. **Behind a reverse proxy** every client arrives from the
  proxy's address, so at the default of 16 the 17th concurrent handshake of all clients together is refused: on a listener that
  receives nothing but the proxy's traffic (internal address or firewall; direct clients belong on another listener at the default),
  set `MaxHandshakesPerAddress` above the handshakes the proxy has in progress at once (for example 128, or 0) and leave
  `MaxConnectionsPerAddress` at 0 (its default: it counts the connections and the handshakes in progress of the proxy's address together, so any value below `MaxConnections` plus the handshakes the proxy has in progress at once limits all its clients together); the limit applies to every address, so on a listener
  that is also reachable directly 512 divided by it hosts fill the 512 places of the accept backlog (at 128, four hosts; at 0, one host)
  ([docs/design/webtransport-lift.md](docs/design/webtransport-lift.md) section 4.4, "Behind a reverse proxy");
- it is not a rate limit: msquic answers a Retry with a stateless operation that it caps, about 1000 a second for each binding, and a
  spoofed flood of that size blocks new connections; 1000 simultaneous real clients on one listener did not all finish within the
  10 s handshake timeout in the test;
- the statements about msquic's limits, token key and NEW_TOKEN come from msquic's main sources and are not checked against the pinned
  2.6.5, and browsers' handling of a Retry on this surface was not captured.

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

No native library is committed to this repository. To pack `OpenTransport.Quic.Native`, stage them first:

```text
dotnet Scripts/FetchNative.cs                       # Windows: Microsoft's msquic, verified against eng/msquic.json
dotnet Scripts/BuildMsQuic.cs                       # macOS (arm64): build libmsquic from the pinned source
dotnet pack -c Release                              # fails when the Windows files are not staged
```

### The macOS library

The published `OpenTransport.Quic.Native` package carries `libmsquic.dylib` for macOS arm64: the release pack builds it
on a Mac (arm64) and packs with `-p:RequireMacOsAsset=true`. It is not uploaded on its own. A checkout of the source
builds it itself, with `dotnet Scripts/BuildMsQuic.cs`, which needs macOS on arm64, the Xcode command line tools, git,
CMake on `PATH` and network access to github.com. The
script clones msquic at the tag of `eng/msquic.json`, refuses any other msquic or quictls commit, builds with fixed
flags, checks the result and stages it under `artifacts/native/osx-arm64/` with a record that the pack checks again. A
build of the solution then copies it next to the consumers, and `dotnet pack -c Release -p:RequireMacOsAsset=true`
fails without it. Two builds with the same toolchain gave the same file byte for byte; `eng/msquic.json` names that
toolchain and hash ([docs/design/native-build-and-packaging.md](docs/design/native-build-and-packaging.md) section 4).

Licence: MIT. Lifted code keeps its upstream headers and is listed in `THIRD-PARTY-NOTICES.md`.

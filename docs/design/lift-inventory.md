# Lift inventory and target surface

Pins and evidence key: [README.md](README.md). Paths are relative to
`src/libraries/System.Net.Quic/` unless they start with `Common/` (=
`src/libraries/Common/src/`). Sizes are bytes at `runtime@v11.0.0`.

## 1. Verdict legend

| Verdict | Meaning |
| --- | --- |
| LIFT | Copy as-is; change only the namespace `System.Net.Quic` to `OpenTransport.Quic` and keep the upstream header |
| LIFT+ | Copy, then make the listed changes (each change is a commit of its own so a later re-sync can replay it) |
| REWRITE | Same role, new code on public API (the upstream file depends on a runtime-private native shim) |
| DROP | Not needed outside dotnet/runtime's build |

Internal namespaces (`Microsoft.Quic`, `System.Net`) stay as upstream has them: they hold
`internal` types only, so they cannot collide with the framework's types, and keeping them makes a
three-way diff against upstream trivial.

## 2. Project and build files

| File | Size | Role | Verdict |
| --- | ---: | --- | --- |
| `Directory.Build.props` | 291 | Strong-name key, `SupportedOSPlatforms` | DROP (our root `Directory.Build.props`; keep `SupportedOSPlatforms=windows;linux;macos` as `[SupportedOSPlatform]` attributes) |
| `readme.md` | 6528 | Area notes | DROP (link from our docs) |
| `System.Net.Quic.slnx` | 39327 | Area solution | DROP |
| `ref/System.Net.Quic.csproj` | 901 | Reference assembly project | DROP (we ship one implementation assembly; the surface is pinned by `PublicAPI.*.txt`) |
| `ref/System.Net.Quic.cs` | 11419 | Public surface | Used as the oracle for the surface-parity guard test, not compiled |
| `src/System.Net.Quic.csproj` | 17782 | Per-OS TFMs, shared-source links, msquic bin-placing | REWRITE as `src/OpenTransport.Quic/OpenTransport.Quic.csproj` (one TFM, see § 5) |
| `src/ExcludeApiList.PNSE.txt` | 87 | Platform-not-supported build | DROP |
| `src/Resources/Strings.resx` | 11927 | Exception messages | LIFT (generate `SR` with the Arcade-free resx source generator; keep the resource names) |

## 3. Managed sources (`src/System/Net/Quic/`)

| File | Size | Role | Verdict and changes |
| --- | ---: | --- | --- |
| `QuicAbortDirection.cs` | 738 | Public enum | LIFT |
| `QuicStreamType.cs` | 627 | Public enum | LIFT |
| `QuicError.cs` | 1888 | Public enum | LIFT |
| `QuicException.cs` | 4006 | Public exception | LIFT |
| `QuicDefaults.cs` | 2138 | Default limits | LIFT |
| `QuicConnectionOptions.cs` | 11499 | Public options (base, client, server, window sizes, capacity args) | LIFT+: add the datagram members of [datagram-api.md](datagram-api.md) |
| `QuicListenerOptions.cs` | 2300 | Public options | LIFT |
| `QuicConnection.cs` | 40872 | Connection, event dispatch | LIFT+: handle `DATAGRAM_STATE_CHANGED` / `DATAGRAM_RECEIVED` / `DATAGRAM_SEND_STATE_CHANGED` in `HandleConnectionEvent` (they fall to `_ => QUIC_STATUS_SUCCESS` today [verified: `QuicConnection.cs`@v11.0.0 L767-779]) |
| `QuicConnection.SslConnectionOptions.cs` | 11862 | Remote certificate validation | LIFT+: calls the REWRITE `CertificateValidation` on Unix (§ 4) |
| `QuicConnection.Unsupported.cs` | 412 | PNSE stub | DROP |
| `QuicListener.cs` | 20620 | Listener | LIFT+: a failed handshake queues its result before its connection is disposed, so its place in the accept backlog is not held for the shutdown ([accepted-differences.md](accepted-differences.md)); `PendingConnections` for the tests |
| `QuicListener.Unsupported.cs` | 410 | PNSE stub | DROP |
| `QuicStream.cs` | 36253 | Stream state machine | LIFT |
| `QuicStream.Stream.cs` | 8298 | `Stream` overrides | LIFT |
| `LocalAppContextSwitches.cs` | 906 | `System.Net.Quic.DisableConfigurationCache`, `System.Net.Quic.AppLocalMsQuic` | LIFT+: switch names (open decision 4); the added switch `OpenTransport.Quic.AlwaysRetry` (on by default, `false` is the opt-out; [webtransport-lift.md](webtransport-lift.md) section 4.4) |
| `NetEventSource.Quic.cs` | 595 | `EventSource` `Private.InternalDiagnostics.System.Net.Quic` | LIFT+: rename to `Private.InternalDiagnostics.OpenTransport.Quic`; a second source with the framework's name in one process would share its GUID [unverified: whether `EventSource` throws or silently merges] |
| `NetEventSource.Quic.Counters.cs` | 13270 | Meter `Private.InternalDiagnostics.System.Net.Quic.MsQuic` | LIFT+: rename the meter the same way |
| `Internal/MsQuicApi.cs` | 11526 | Loads msquic, opens the API table, version gates | LIFT+: native load path per RID (§ 2 of [native-build-and-packaging.md](native-build-and-packaging.md)); registration `AppName` `"OpenTransport.Quic"`; with the `AlwaysRetry` switch on (the default), `AllocateMsQuicApi` sets the global parameter `QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT` to 0 right after opening the API table, and `EveryConnectionIsRetried` reads it back for the WebTransport listener |
| `Internal/MsQuicApi.NativeMethods.cs` | 12000 | SafeHandle-taking wrappers over the API table, including an unused `DatagramSend` wrapper [verified: L379] | LIFT |
| `Internal/MsQuicBuffers.cs` | 3916 | Copies managed buffers into native `QUIC_BUFFER`s | LIFT, then cherry-pick runtime#135591 (send buffer leak, main only) |
| `Internal/MsQuicConfiguration.cs` | 16091 | `QUIC_SETTINGS` + credential load | LIFT+: `DatagramReceiveEnabled` setting; cherry-pick runtime#136645 and #134585 |
| `Internal/MsQuicConfiguration.Cache.cs` | 5048 | Configuration cache | LIFT (cache key compares `QUIC_SETTINGS` flags, so the datagram bit is part of the key [verified: `QUIC_SETTINGS.IEquattable.cs` L45]) |
| `Internal/MsQuicExtensions.cs` | 7643 | Event `ToString` for tracing (already formats datagram events) | LIFT |
| `Internal/MsQuicHelpers.cs` | 3145 | Endpoint conversion, Get/SetParam | LIFT+: endpoint conversion on public API (§ 4) |
| `Internal/MsQuicSafeHandle.cs` | 5930 | Handle ownership | LIFT, then cherry-pick runtime#138291 (main only) |
| `Internal/MsQuicTlsSecret.cs` | 4573 | `SSLKEYLOGFILE` support | LIFT |
| `Internal/ReceiveBuffers.cs` | 2392 | Stream receive buffering | LIFT |
| `Internal/ResettableValueTaskSource.cs` | 15636 | Reusable `IValueTaskSource` | LIFT |
| `Internal/ValueTaskSource.cs` | 7562 | One-shot `IValueTaskSource` | LIFT |
| `Internal/ThrowHelper.cs` | 11509 | msquic status to exception mapping | LIFT |
| `Interop/msquic.cs` | 14600 | Hand-written binding helpers | LIFT |
| `Interop/msquic_extensions.cs` | 1106 | Binding helpers | LIFT |
| `Interop/msquic_generated.cs` | 103297 | ClangSharp output of `msquic.h` | LIFT+: add the members missing against `msquic@v2.6.4` that we use (`QUIC_SEND_FLAGS.CANCEL_ON_BLOCKED = 0x80` is absent at runtime@v11.0.0 [verified: diff with `src/cs/lib/msquic_generated.cs`@msquic v2.6.4]) |
| `Interop/msquic_generated_{linux,macos,windows}.cs` | 6300 / 6298 / 7641 | Per-OS `QUIC_ADDR` etc. | LIFT |
| `Interop/QUIC_SETTINGS.IEquattable.cs` | 4412 | Settings equality | LIFT |

The `Interop/` files are Microsoft-authored and come from microsoft/msquic `src/cs/lib`; the
runtime copies differ from `msquic@v2.6.4` by 518 lines in `msquic_generated.cs` (renamed
execution-config types and newer flags) [verified: diff]. We lift the runtime copies because the
managed layer is written against them, and record both origins in `THIRD-PARTY-NOTICES.md`.

Pick the lift base as `runtime@v11.0.0` plus these main-only fixes, each as its own
cherry-pick commit: #135591 (send buffer leak), #136645 (retain certificate handles), #138291
(context ownership), #134585 / release backport `2b94cbc64c` (no implicit AIA fetch on
Schannel) [verified: `gh api repos/dotnet/runtime/commits/<sha>` file lists].

## 4. Shared sources from `Common/` and their dependencies

`src/System.Net.Quic.csproj`@v11.0.0 links 60 shared files [verified]. Grouped:

| Shared file(s) | Size | Used by | Verdict | Public replacement and divergence |
| --- | ---: | --- | --- | --- |
| `DisableRuntimeMarshalling.cs` | 273 | assembly attribute | LIFT | none |
| `System/LocalAppContextSwitches.Common.cs`, `System/Net/LocalAppContextSwitches.Net.cs` | 3439, 984 | switches incl. `System.Net.EnableSslKeyLogging` | LIFT+ | `LocalAppContextSwitches.Net.cs`: drop the `#if DEBUG` default, so `OpenTransport.Quic.EnableSslKeyLogging` is off in every configuration (security review D1, m1). The switch is renamed `OpenTransport.Quic.EnableSslKeyLogging` (it no longer also governs `SslStream`); the opt-in is the switch plus `SSLKEYLOGFILE` |
| `System/Net/Logging/NetEventSource.Common.cs` | 10638 | tracing | LIFT | none |
| `System/Net/SafeHandleCache.cs`, `Microsoft/Win32/SafeHandles/SafeHandleCache.cs` | 6689, 2394 | configuration cache | LIFT | none |
| `System/Net/ArrayBuffer.cs`, `MultiArrayBuffer.cs` | 6794, 15827 | receive buffers | LIFT | none |
| `System/Net/StreamBuffer.cs` | 11452 | linked but no reference in Quic `src` | DROP if the build proves it unused [unverified until built] | none |
| `System/Net/IPAddressParserStatics.cs`, `IPv4AddressHelper.Common.cs`, `IPv6AddressHelper.Common.cs` | 386, 13606, 18900 | linked; no direct reference in Quic `src` | DROP if unused [unverified until built] | none |
| `System/HexConverter.cs` | 28323 | `SslKeyLogger` | LIFT | none |
| `System/Net/Security/SslKeyLogger.cs`, `TlsAlertMessage.cs`, `TargetHostNameHelper.cs` | 4670, 1904, 1365 | key log, alert names, SNI normalisation | LIFT | none |
| `System/Net/IPEndPointExtensions.cs`, `SocketAddressPal.{Unix,Windows}.cs`, `Interop/Unix/System.Native/Interop.SocketAddress.cs`, `Interop/Unix/Interop.Errors.cs` | 4297, 6084 / 2864, 2538, 11477 | `QUIC_ADDR` to `IPEndPoint` in `MsQuicHelpers` | REWRITE | `SocketAddressPal.Unix` P/Invokes the runtime-private `libSystem.Native` [verified: L26, L66, L81]. Replace with public `IPEndPoint.Serialize()` / `IPEndPoint.Create(SocketAddress)` and `SocketAddress.Buffer`, or read the generated per-OS `QuicAddr` fields directly. Divergence: none expected (same sockaddr bytes); a unit test round-trips IPv4, IPv6 and v4-mapped addresses against `System.Net.Quic` |
| `System/Net/Security/CertificateValidation.Unix.cs` plus 10 `Interop/Unix/System.Security.Cryptography.Native/*` files and 6 Unix SafeHandles | 2918 + about 54 000 | Linux host-name check (`X509UpRef`, `CheckX509Hostname`, `CheckX509IpAddress`) | REWRITE | These call the runtime-private `libSystem.Security.Cryptography.Native.OpenSsl` shim [verified: `CertificateValidation.Unix.cs` L37-L49]. Use the macOS variant, which already uses public `X509Certificate2.MatchesHostname` after `IdnMapping.GetAscii` [verified: `CertificateValidation.OSX.cs`]. Divergence: Linux name matching moves from OpenSSL `X509_check_host`/`X509_check_ip` to the managed matcher; edge cases (CN fallback, wildcard rules, IP SAN forms) may differ from `System.Net.Quic` on Linux; identical on macOS. Chain building stays `X509Chain.Build`, so `SslPolicyErrors` semantics and the `RemoteCertificateValidationCallback` contract are unchanged |
| `System/Net/Security/CertificateValidation.OSX.cs` | 1683 | macOS host-name check | LIFT (becomes the Unix implementation) | none on macOS |
| `System/Net/Security/CertificateValidation.Windows.cs` plus `Interop/Windows/Crypt32/*` (14 files), `SafeCrypt32Handle`, `SafeCertContextHandle`, `Interop/Windows/SChannel/Interop.SECURITY_STATUS.cs`, `Interop/Windows/Interop.Libraries.cs` | 4429 + about 20 000 | Windows SSL chain policy name check; ephemeral-key detection | LIFT | `crypt32.dll` is a public Win32 API, not a runtime shim, so copying the P/Invoke declarations is legal and keeps behaviour identical |
| `Interop/{Linux,OSX,FreeBSD,Unix}/Interop.Libraries.cs`, `Interop/Unix/System.Net.Security.Native/Interop.Initialization.cs` | small | library names and shim init | DROP / REWRITE to a single `libmsquic` name constant | the shim init is only needed by the Unix crypto shim we no longer call |

Dependencies on other assemblies that remain are all public API [verified against
`System.Net.Security/ref/System.Net.Security.cs`@v11.0.0]: `SslClientAuthenticationOptions`,
`SslServerAuthenticationOptions`, `SslStreamCertificateContext.Create` /
`TargetCertificate` / `IntermediateCertificates`, `SslApplicationProtocol(byte[])`,
`SslClientHelloInfo(string, SslProtocols)`, `CipherSuitesPolicy.AllowedCipherSuites`,
`TlsCipherSuite`, `RemoteCertificateValidationCallback`, `X509Chain`, `X509ChainPolicy`,
`X509CertificateLoader`, `Microsoft.Win32.Registry` (Windows TLS 1.3 check). No
`InternalsVisibleTo` exists between `System.Net.Security` and `System.Net.Quic` [verified: grep].

Behaviour that can still diverge from `System.Net.Quic`:

1. Linux host-name matching (above).
2. Native library version: we may load a different msquic build than the framework
   (`MicrosoftNativeQuicMsQuicSchannelVersion` is 2.5.10 at runtime@v11.0.0 [verified:
   `eng/Versions.props` L167]; Linux has 2.6.4 on this host [verified: `apt-cache policy
   libmsquic`]).
3. `SslApplicationProtocol` is built with the public `byte[]` constructor, which copies; upstream
   does the same (it uses the public constructor at `QuicConnection.cs` L628), so no divergence.
4. Exceptions are our types: code that catches `System.Net.Quic.QuicException` does not catch
   `OpenTransport.Quic.QuicException`. This is intended (a WebTransport layer binds to one or the
   other), but it means ASP.NET Core's Kestrel transport cannot consume this library.

## 5. Assembly shape

- One implementation assembly `OpenTransport.Quic.dll`, `net11.0`, no per-OS TFMs. Upstream's
  `#if TARGET_WINDOWS` blocks (registry TLS 1.3 check, Schannel ephemeral-key check) become
  `OperatingSystem.IsWindows()` branches so one binary runs everywhere; the analyzer's platform
  guards keep those calls checked. Recommendation, not verified by a build.
- `[assembly: SupportedOSPlatform("windows")]`, `("linux")`, `("macos")` as upstream.
- `IsSupported` keeps upstream's semantics: `false` when msquic cannot be loaded or is older than
  2.2.2 [verified: `MsQuicApi.cs` L23].
- `<IsAotCompatible>true</IsAotCompatible>` (turns on the trim, AOT and single-file analyzers)
  and `<IsTrimmable>true</IsTrimmable>`; warnings are errors through the root
  `Directory.Build.props`.
- No setup or dependency-injection surface in this assembly: `System.Net.Quic` has none, and D1
  forbids additions other than datagrams. Extension-method setup (`IServiceCollection` /
  hosting builders) belongs to the consuming layer's own assembly (for example the WebTransport
  package), which can register `QuicListenerOptions` factories without touching this surface.

## 5a. Native AOT and trimming audit

`System.Net.Quic` ships inside the AOT-compatible shared framework, so most of it is already AOT
clean. Scan of `src/`@v11.0.0 for `DllImport`, `LibraryImport`, `Marshal.*`,
`GetDelegateForFunctionPointer`, reflection, `DynamicDependency`, suppressions and
`Assembly.Location` [verified: grep], and of the shared sources we keep:

| Construct | Where | AOT / trim status | What we do |
| --- | --- | --- | --- |
| msquic calls | `MsQuicApi.cs` loads the library with `NativeLibrary.TryLoad`, takes `MsQuicOpenVersion` / `MsQuicClose` with `NativeLibrary.GetExport`, and calls everything else through the `QUIC_API_TABLE` of `delegate* unmanaged[Cdecl]` function pointers | Safe: no P/Invoke stubs, no marshalling (`DisableRuntimeMarshalling` is applied) | LIFT. No `DllImport` exists in Quic `src` (hence upstream's `NoWarn SYSLIB1054`) |
| Native to managed callbacks | `[UnmanagedCallersOnly]` `NativeCallback` in `QuicConnection`, `QuicListener`, `QuicStream`; state through `GCHandle` | Safe: no delegate marshalling | LIFT; datagram events use the same entry point |
| `[DynamicDependency(PublicConstructors, typeof(MsQuicSafeHandle))]` and `MsQuicContextSafeHandle` | `MsQuicApi.cs` L33-L36, an old ILLink workaround (mono/linker#1660) | Trim-safe (it keeps code, never removes it) | LIFT; drop only if the trim analyzer and the AOT smoke test stay clean without it |
| `typeof(MsQuicApi).Assembly.Location` with `IL3000` suppressed | `MsQuicApi.cs` L75-L99, Windows path only | Empty under single-file and Native AOT; upstream then falls back to `AppContext.BaseDirectory` | REWRITE as part of the loader change ([native-build-and-packaging.md](native-build-and-packaging.md) § 5); no suppression needed if we start from `AppContext.BaseDirectory` |
| `EventSource` (`NetEventSource`), `WriteEvent(object[])` with `IL2026` suppressed upstream | `Common/System/Net/Logging/NetEventSource.Common.cs` L186 | `EventSourceSupport` is off by default under Native AOT, so the tracing is trimmed; the suppression carries upstream's justification | LIFT with the justification text kept; the AOT smoke test runs with the default (off) |
| `Meter` counters | `NetEventSource.Quic.Counters.cs` | Safe | LIFT (renamed meter) |
| Windows Crypt32 interop | `Common/Interop/Windows/Crypt32/*` | Already `[LibraryImport]` source-generated [verified: e.g. `Interop.CertDuplicateCertificateContext.cs` L13] | LIFT |
| Unix crypto and `System.Native` interop | `Common/Interop/Unix/**` | `[LibraryImport]`, but into runtime-private shims | Not an AOT issue; dropped for the public-API reason in § 4 |
| Resource strings | `Strings.resx` via `SR` | Safe (`UseSystemResourceKeys` may trim messages, as for the framework) | LIFT |
| Generic value-task sources | `ResettableValueTaskSource`, `ValueTaskSource` over `int`, `QuicStream`, `QuicConnection` | Safe: closed generic instantiations, no generic virtual methods over user types | LIFT |

Nothing in the upstream lift needs a reflection-to-source-generator conversion. The only
reflection in the prior art is `wegylexy@main`'s `MethodInfo.Invoke` into
`System.Net.Quic` ([datagram-api.md](datagram-api.md) § 1.4), which we do not take. The guard is
the Native AOT smoke test (slice A1 in [slice-plan.md](slice-plan.md)) plus the analyzers above,
with no new suppressions allowed without review.

## 6. Target public surface (namespace `OpenTransport.Quic`)

Reproduced exactly from `ref/System.Net.Quic.cs`@v11.0.0 (identical @main). Attributes
(`[Flags]`, `[CLSCompliant(false)]` on `NegotiatedCipherSuite`, the three
`[SupportedOSPlatformGuard]` on each `IsSupported`) are part of the surface.

| Type | Members |
| --- | --- |
| `enum QuicAbortDirection` `[Flags]` | `Read = 1`, `Write = 2`, `Both = 3` |
| `sealed class QuicClientConnectionOptions : QuicConnectionOptions` | ctor; `ClientAuthenticationOptions`; `LocalEndPoint` (`IPEndPoint?`); `RemoteEndPoint` (`EndPoint`) |
| `sealed class QuicConnection : IAsyncDisposable` | internal ctor; `static IsSupported`; `LocalEndPoint`; `NegotiatedApplicationProtocol`; `NegotiatedCipherSuite`; `SslProtocol`; `RemoteCertificate`; `RemoteEndPoint`; `TargetHostName`; `AcceptInboundStreamAsync(CancellationToken)`; `CloseAsync(long, CancellationToken)`; `static ConnectAsync(QuicClientConnectionOptions, CancellationToken)`; `DisposeAsync()`; `OpenOutboundStreamAsync(QuicStreamType, CancellationToken)`; `ToString()` |
| `abstract class QuicConnectionOptions` | internal ctor; `DefaultCloseErrorCode`; `DefaultStreamErrorCode`; `HandshakeTimeout`; `IdleTimeout`; `InitialReceiveWindowSizes`; `KeepAliveInterval`; `MaxInboundBidirectionalStreams`; `MaxInboundUnidirectionalStreams`; `StreamCapacityCallback` (`Action<QuicConnection, QuicStreamCapacityChangedArgs>?`) |
| `enum QuicError` | `Success 0`, `InternalError 1`, `ConnectionAborted 2`, `StreamAborted 3`, `ConnectionTimeout 6`, `ConnectionRefused 8`, `VersionNegotiationError 9`, `ConnectionIdle 10`, `OperationAborted 12`, `AlpnInUse 13`, `TransportError 14`, `CallbackError 15` |
| `sealed class QuicException : IOException` | ctor `(QuicError, long?, string)`; `ApplicationErrorCode`; `QuicError`; `TransportErrorCode` |
| `sealed class QuicListener : IAsyncDisposable` | internal ctor; `static IsSupported`; `LocalEndPoint`; `AcceptConnectionAsync(CancellationToken)`; `DisposeAsync()`; `static ListenAsync(QuicListenerOptions, CancellationToken)`; `ToString()` |
| `sealed class QuicListenerOptions` | ctor; `ApplicationProtocols` (`List<SslApplicationProtocol>`); `ConnectionOptionsCallback` (`Func<QuicConnection, SslClientHelloInfo, CancellationToken, ValueTask<QuicServerConnectionOptions>>`); `ListenBacklog`; `ListenEndPoint` |
| `sealed class QuicReceiveWindowSizes` | ctor; `Connection`; `LocallyInitiatedBidirectionalStream`; `RemotelyInitiatedBidirectionalStream`; `UnidirectionalStream` |
| `sealed class QuicServerConnectionOptions : QuicConnectionOptions` | ctor; `ServerAuthenticationOptions` |
| `sealed class QuicStream : Stream` | internal ctor; `const byte DefaultPriority = 127`; `CanRead`; `CanSeek`; `CanTimeout`; `CanWrite`; `Id`; `Length`; `Position`; `Priority` (`byte`, new in .NET 11, runtime#127275); `ReadsClosed`; `ReadTimeout`; `Type`; `WritesClosed`; `WriteTimeout`; `Abort(QuicAbortDirection, long)`; `BeginRead`; `BeginWrite`; `CompleteWrites()`; `Dispose(bool)`; `DisposeAsync()`; `EndRead`; `EndWrite`; `Flush()`; `FlushAsync(CancellationToken)`; `Read(byte[], int, int)`; `Read(Span<byte>)`; `ReadAsync(byte[], int, int, CancellationToken)`; `ReadAsync(Memory<byte>, CancellationToken)`; `ReadByte()`; `Seek`; `SetLength`; `ToString()`; `Write(byte[], int, int)`; `Write(ReadOnlySpan<byte>)`; `WriteAsync(byte[], int, int, CancellationToken)`; `WriteAsync(ReadOnlyMemory<byte>, bool completeWrites, CancellationToken)`; `WriteAsync(ReadOnlyMemory<byte>, CancellationToken)`; `WriteByte(byte)` |
| `readonly struct QuicStreamCapacityChangedArgs` | `BidirectionalIncrement { get; init; }`; `UnidirectionalIncrement { get; init; }` |
| `enum QuicStreamType` | `Unidirectional = 0`, `Bidirectional = 1` |

Handle exposure: none. `QuicConnection.ToString()`, `QuicListener.ToString()` and
`QuicStream.ToString()` return `_handle.ToString()`, a formatted string such as `[conn][0x...]`
used for tracing; no member returns `IntPtr`, `SafeHandle` or `nint` [verified: ref file and
`QuicConnection.cs` L312]. This confirms the brief's belief.

Intentional additions (the only ones): the datagram members in
[datagram-api.md](datagram-api.md) § 3. Everything else is held identical by the surface-parity
guard (`SurfaceParityTests.PublicSurfaceMatchesSystemNetQuicExceptDatagrams`, D1 in
`DESIGN-LOCK.md`), which compares our public API (reflection over our own assembly at test time is
not a product hack) with `System.Net.Quic`'s after removing the datagram allow-list.

Internals shared with the layers above and the tests (`InternalsVisibleTo`, no public surface): `OpenTransport.Quic` shows its internals to `OpenTransport.WebTransport` (`MsQuicApi.EveryConnectionIsRetried`, `QuicListener.PendingConnections`) and to the test projects `OpenTransport.Quic.Tests`, `OpenTransport.Quic.AlwaysRetryTests` and `OpenTransport.Quic.RetryOptOutTests`; `OpenTransport.WebTransport` shows its internals to its tests, `OpenTransport.Quic.AllocationTests`, `OpenTransport.Quic.AlwaysRetryTests` and `OpenTransport.Quic.RetryOptOutTests` (`WebTransportListener.BacklogPlacesInUse` is read by the flood tests).

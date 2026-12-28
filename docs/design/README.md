# Design: lifting System.Net.Quic and adding datagrams (Q2)

Status: proposal for review. Nothing here is built. Decisions that need the owner are listed in
[Open decisions](#open-decisions); everything else is a recommendation that implementation slices
may refine.

## Documents

| File | Covers |
| --- | --- |
| [lift-inventory.md](lift-inventory.md) | Every `System.Net.Quic` source file, its verdict, its internal dependencies and their public replacements; the exact public surface to reproduce |
| [datagram-api.md](datagram-api.md) | The datagram API we add, alternatives, and the migration to a future .NET API |
| [datagram-upstream-comparison.md](datagram-upstream-comparison.md) | Our datagram shapes against dotnet/runtime#53533 and #123418; a draft for a possible upstream comment, never posted without the owner |
| [native-build-and-packaging.md](native-build-and-packaging.md) | How msquic is obtained per RID, the macOS build from source, NuGet layout, pinning and supply chain |
| [engine-seam.md](engine-seam.md) | The managed seam that would let another QUIC engine replace msquic (step 4 contingency) |
| [test-strategy.md](test-strategy.md) | Upstream tests to port, conformance, analyzers, benchmarks |
| [benchmarks.md](benchmarks.md) | Benchmark harness (QUIC and WebTransport layers), deterministic allocation gates, the A/B method for later timing gates, first results |
| [aot.md](aot.md) | The Native AOT gate (`Scripts/AotCheck.cs`), what is verified per platform, the reflection search |
| [accepted-differences.md](accepted-differences.md) | Where the library knowingly differs from `System.Net.Quic` (host-name check, datagram floor, uncleared pool buffers, key logging) |
| [slice-plan.md](slice-plan.md) | Ordered slices with effort and acceptance tests; risk table |
| [upstream-monitor.md](upstream-monitor.md) | The scheduled upstream monitor: watched items, state file, workflow YAML |
| [webtransport-lift.md](webtransport-lift.md) | The lift of the HTTP/3 + WebTransport layer onto this library (spike Q2-0): adapter gaps, security read of the parsers, capture replay, AOT |
| [open-points.md](open-points.md) | Questions the work packages raised, each with a recommended default |

## Pins

Every statement about upstream code is pinned to one of these refs.

| Name used in these docs | Repository | Ref | Commit |
| --- | --- | --- | --- |
| `runtime@v11.0.0` | dotnet/runtime | tag `v11.0.0` (newest 11.0 tag on 2026-11-30) | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` |
| `runtime@main` | dotnet/runtime | `main` on 2026-11-30 | `ceb3701649a02e56925cfa95bd72958206111649` |
| `msquic@v2.6.4` | microsoft/msquic | tag `v2.6.4` (released 2026-11-10) | `4504c53564948c8075d6854a08c77e574c5cd3f9` |
| `wes@quic-datagrams` | wes-sleeman/runtime | branch `quic-datagrams` | `26033370472d9251019ee9fb76588f0cf2b65ab3` |
| `wegylexy@main` | wegylexy/quic-with-datagram | `main` | `f64d1d7f3f` (last push 2023-07-24) |

## Evidence key

- `[verified: <source>@<ref>]` means I read the cited file, issue or command output myself on
  2026-11-30.
- `[unverified]` means I believe it but did not read a primary source; it must be checked before
  anyone relies on it.

## Summary of verdicts

- The public surface is small: 13 public types in `ref/System.Net.Quic.cs`, and the file is
  identical on `runtime@v11.0.0` and `runtime@main`
  [verified: `ref/System.Net.Quic.cs`@v11.0.0 diffed with @main]. No public member exposes an
  msquic handle [verified: same file; the only native-looking members are `ToString()` overrides].
  So a decorator over `System.Net.Quic` cannot add datagrams without reflection, and the lift is
  the only legal route.
- The managed implementation is 37 source files (407 KB, 103 KB of which is the generated
  msquic binding) plus about 60 linked shared-source files. Of the 37: 25 lift as-is (namespace
  change only), 10 lift with listed changes, 2 are dropped. See [lift-inventory.md](lift-inventory.md).
- Every cross-assembly dependency is on **public** API except two groups of shared-source helpers
  that P/Invoke into runtime-private native shims (`libSystem.Native` for socket addresses,
  `libSystem.Security.Cryptography.Native.OpenSsl` for Linux host-name checks). Those are
  rewritten on public API
  (`X509Certificate2.MatchesHostname`, `IPEndPoint.Serialize()` / `SocketAddress`). There is no
  `InternalsVisibleTo` involved [verified: grep of `System.Net.Quic` and `System.Net.Security`
  src@v11.0.0].
- Both community datagram patches have defects we must not copy: `wes@quic-datagrams` leaks the
  native send copy, does not compile against its own ref file, and maps `CancelOnBlocked = 64` to
  msquic's `PRIORITY_WORK`; `wegylexy@main` validates certificates by reflecting into
  `System.Net.Quic` internals. See [datagram-api.md](datagram-api.md).
- Native libraries: Windows reuses the Schannel msquic (Microsoft's signed NuGet package, shipped as
  `opentransport-msquic.dll`; the copy .NET ships when there is no packaged file); Linux uses the distribution / packages.microsoft.com `libmsquic.so.2`,
  exactly like `System.Net.Quic`; macOS uses our own `libmsquic.dylib`, built from `msquic@v2.6.5`
  with quictls statically linked, in our package (the release pack builds it on a Mac arm64 and packs with
  `-p:RequireMacOsAsset=true`; a source checkout runs `Scripts/BuildMsQuic.cs`). msquic CI builds macOS but does not run its tests there
  [verified: `.github/workflows/test.yml`@msquic v2.6.4].

- Native AOT and trimming: the lifted layer already reaches msquic only through
  `NativeLibrary.GetExport`, function pointers and `[UnmanagedCallersOnly]` callbacks, with no
  `DllImport` and no reflection, so nothing needs a source-generator conversion; the AOT smoke test
  (slice A1) is the guard. Setup extension methods live in consuming assemblies, not here (D1).
  See [lift-inventory.md](lift-inventory.md) § 5a.

## Open decisions

These need the owner or the orchestrator; each document repeats the context.

1. **Receive model for datagrams**: pull `ReceiveDatagramAsync` with a bounded queue
   (recommended, no user code on the msquic thread) or a synchronous callback on the options. [datagram-api.md](datagram-api.md) § 4.
2. **Windows msquic source**: decided, see "Decisions taken" below (changed 2026-12-01: Microsoft's signed
   package, repackaged unmodified in `OpenTransport.Quic.Native`).
   [native-build-and-packaging.md](native-build-and-packaging.md) § 2a.
3. **Linux msquic source**: depend on the system package (recommended, matches `System.Net.Quic`)
   or bundle our own build (needed only if the OpenSSL 4 gap, runtime#137461, bites before
   msquic ships a fix).
4. **AppContext switch names**: copy `System.Net.Quic.*` names (one switch steers both libraries)
   or use `OpenTransport.Quic.*` (recommended; independent).
5. **Test framework**: the repo contract keeps TUnit; porting upstream xunit tests to TUnit costs
   about 1.5 agent-days more than keeping xunit for the ported suite.
   [test-strategy.md](test-strategy.md) § 1.
6. **`.editorconfig`**: replace ours with dotnet/runtime's (211 lines) or merge the naming and
   analyzer sections only. Recommended: copy it whole, with attribution, so lifted files need no
   style edits.
7. **macOS signing**: whether the `osx-*` dylib is codesigned with a Developer ID by us (needs an
   Apple account and a secret) or left ad-hoc signed for apps to sign at their own build.

## Decisions taken (owner thread, 2026-11-30)

Reversible; each can be reopened by the owner.

1. Datagram receive: pull with a bounded queue.
2. Windows msquic: Microsoft's signed `Microsoft.Native.Quic.MsQuic.Schannel` 2.6.5, repackaged unmodified in
   `OpenTransport.Quic.Native` (changed 2026-12-01, owner thread; first taken as the shared-framework
   copy). The framework copy remains the loader's fallback. See [native-build-and-packaging.md](native-build-and-packaging.md) § 2a.
3. Linux msquic: the system package, as `System.Net.Quic` does.
4. AppContext switches: our own `OpenTransport.Quic.*` names.
5. Tests: keep xunit for the ported upstream functional suite (a separate project, so a
   contribution stays easy) and TUnit for our own tests.
6. `.editorconfig`: copy dotnet/runtime's whole file with attribution.
7. macOS signing: ad-hoc for now (owner ruling: `codesign -s -`), done by `Scripts/BuildMsQuic.cs`; a Developer ID and
   notarisation would be a change to it. See `../macos-signing.md`.

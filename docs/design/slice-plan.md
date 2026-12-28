# Slice plan and risks

Effort is in agent-days of implementation and test work at the routing in `AGENTS.md`
(implementation on the mid-tier model), excluding review rounds. Each slice is one PR with the
acceptance test that proves it; a slice merges only with that test passing in CI on the listed
platforms. The Q1 spike (datagrams over a minimal msquic binding, separate worktree) runs in
parallel and feeds D1; nothing here repeats it.

## 1. Slices, in order

| # | Slice | Effort | Depends on | Acceptance test |
| --- | --- | ---: | --- | --- |
| S0 | Solution, `src/OpenTransport.Quic` and test projects, `IsAotCompatible`, PublicApiAnalyzers with empty `PublicAPI.*.txt`, dotnet/runtime `.editorconfig` (decision 6), `THIRD-PARTY-NOTICES.md` from the skeleton | 0.5 | none | `dotnet build -c Release` with warnings as errors and `dotnet test` reporting at least one test, on ubuntu, windows and macos runners |
| L1 | Lift from `runtime@v11.0.0`: the 35 kept sources and the kept shared sources with headers; namespace; `SR`; renamed `EventSource` and meter; loader per [native-build-and-packaging.md](native-build-and-packaging.md) § 5 for Linux and Windows; REWRITE of Unix host-name check and socket-address conversion | 2.0 | S0 | `SurfaceParityTests.PublicSurfaceMatchesSystemNetQuicExceptDatagrams` (no datagram members yet, so an exact match), `LicenseTests.LiftedFilesAreListedInThirdPartyNotices`, `ArchitectureTests.NoReflectionIntoSystemNetQuic`, and a loopback connect plus bidirectional stream echo on Linux and Windows |
| L2 | Cherry-pick runtime#135591, #136645, #138291, #134585 (one commit each, upstream SHA in the message) | 0.25 | L1 | The upstream tests those PRs added or changed pass (ported with them) |
| T1 | Port the upstream functional suite and add the differential baseline project ([test-strategy.md](test-strategy.md) § 1-2) | 3.0 (+1.5 if TUnit, decision 5) | L1 | At least 125 tests discovered in each project; on Linux and Windows every test has the same outcome in both projects |
| A1 | Native AOT: `tests/AotSmoke` console app (`PublishAot=true`, `TrimmerSingleWarn=false`) that starts a `QuicListener`, connects, echoes on a stream and (after D1) round-trips one datagram, then exits 0; plus a single-file (non-AOT) variant on linux-x64 | 1.0 | L1 (datagram step after D1) | `dotnet publish -c Release -r <rid>` with zero IL2xxx/IL3xxx warnings and the binary exits 0 on linux-x64, win-x64 and osx-arm64 |
| N1 | macOS native build job (GitHub macOS runner, or the Mac host while runners are not set up) running `Scripts/BuildMsQuic.cs` ([native-build-and-packaging.md](native-build-and-packaging.md) § 4); `eng/msquic.json` pin file; SBOM and provenance | 1.5 | S0 | `NativeAssetTests.MacOsAssetIsSelfContained`; the build fails when a pinned commit is changed by hand |
| N2 | `OpenTransport.Quic.Native` package with `runtimes/osx-*/native`; macOS loader; ported suite on osx-arm64 | 1.0 | N1, T1 | Ported suite passes on osx-arm64 on a runner where `brew list libmsquic` fails; a loader test proves a decoy `libmsquic.dylib` in `/usr/local/lib` is not loaded |
| D1 | Datagram core: option, settings bit, events 10-12, `SendDatagram`, `ReceiveDatagramAsync`, state properties ([datagram-api.md](datagram-api.md) § 3) | 1.5 | L1, Q1 result | `DatagramTests.DatagramRoundTrip` on Linux, Windows and macOS; `SurfaceParityTests` with the datagram allow-list |
| D2 | Datagram errors and lifetime: synchronous failure, MaxSendLength shrink, shutdown cancel, receive queue overflow, short buffer, concurrent receive, cancellation, outstanding-block gauge | 1.0 | D1 | The datagram rows of [test-strategy.md](test-strategy.md) § 3, including the gauge returning to zero after dispose |
| D3 | Datagram docs: XML docs, `PublicAPI.Unshipped.txt`, a written comparison with #53533's shapes kept in `docs/` (a draft for a possible upstream comment, never posted without the owner) | 0.5 | D2 | PublicApiAnalyzers clean; markdownlint clean |
| D4 | Benchmarks and soak ([test-strategy.md](test-strategy.md) § 6); set the receive-queue default from data | 1.5 | D2, T1 | Stream benchmarks within 5% of `System.Net.Quic` on Linux and Windows; datagram steady-state allocations zero; soak RSS within budget |
| B0 | Early benchmark: our lifted layer versus raw msquic (open-loop, constant arrival rate, the same harness and methodology as stage 0 of the proxy project): handshake rate, stream open and echo rate, CPU per request and per stream, allocations per operation, RSS per connection; profile first (allocations, GC, callback hops, async state machines, `ValueTask` pooling) to find where any gap comes from; report before and after the AOT-clean replacements | 1.5 | L1 (AOT-clean replacements land inside L1) | A published result file; the trigger below is evaluated and recorded |
| R1 | Internal rewrite of the hot paths, only if the B0 trigger fires (more than 1.5 times raw msquic CPU per request or stream at the benchmark scenarios); the public surface and the ported suite must not change | 3.0 (estimate) | B0 | `SurfaceParityTests` unchanged; B0 re-run is at or under the trigger |
| M1 | Upstream monitor workflow ([upstream-monitor.md](upstream-monitor.md)) | 0.5 | S0 | `workflow_dispatch` run creates the tracking issue and the state file; an immediate second run posts nothing; a hand-edited state file makes the next run report exactly that item |
| I1 | Nightly datagram interop against a pinned non-msquic peer | 1.0 | D1 | Nightly job green for three consecutive nights |

Total: 15.25 agent-days, 16.75 with the TUnit port. Critical path: S0, L1, T1, N1/N2 and D1/D2
(about 10 days); A1, M1 and D4 run alongside.

### A1 in detail (Native AOT, binding)

- Projects: `tests/AotSmoke/AotSmoke.csproj` with `<PublishAot>true</PublishAot>`,
  `<IsAotCompatible>` on the library, `<EventSourceSupport>` left at its AOT default (off), and
  `<InvariantGlobalization>false</InvariantGlobalization>` (the host-name check uses
  `IdnMapping`).
- The smoke app uses a test certificate created at run time and pins it by thumbprint in
  `RemoteCertificateValidationCallback`; it never disables validation.
- CI matrix: `linux-x64` (ubuntu runner with `libmsquic` from packages.microsoft.com), `win-x64`
  (Microsoft's packaged `opentransport-msquic.dll`, decision 2), `osx-arm64` (our native package). Each publishes, runs the
  binary and checks exit code 0 and the "datagram echoed" line.
- The macOS run also checks that the published folder contains `libmsquic.dylib` and that the
  executable starts with no `DYLD_*` variables set.

## 2. Risks

| Risk | Likelihood | Impact | Mitigation |
| --- | --- | --- | --- |
| msquic on macOS is unsupported and untested upstream (no macOS test job) | High | High | Our CI runs the full ported suite on osx-arm64 (N2); step 4 seam ([engine-seam.md](engine-seam.md)) if a darwin bug is not fixed upstream |
| Linux host-name matching differs from `System.Net.Quic` after the REWRITE | Medium | Medium | Differential name table on Linux (T1); any difference is fixed or reported, never special-cased |
| No `libmsquic` for OpenSSL 4 distributions (runtime#137461) | Medium | High on Ubuntu 26.10+ | Decision 3 option (b): bundle a Linux build; the monitor watches the issue |
| The .NET 12 datagram API differs from ours | High | Low | Migration plan in [datagram-api.md](datagram-api.md) § 7; the WebTransport layer touches our types in one adapter file |
| Windows: Microsoft's packaged msquic (pinned 2.6.5) moves only when we bump the pin | Low | Medium | The upstream monitor watches msquic releases; a bump changes `eng/msquic.json` and re-runs `Scripts/FetchNative.cs` |
| Two msquic copies in one process (the packaged `opentransport-msquic.dll` plus the framework's `msquic.dll`, when an app also uses `System.Net.Quic`) | Medium | Medium | Accepted for Windows (decision 2); described in [native-build-and-packaging.md](native-build-and-packaging.md) § 2a; test a process that uses both libraries |
| Apple signing and notarisation of the dylib | Medium | Medium | Decision 7; document re-signing for apps; ad-hoc signature verified in N1 |
| quictls fork stagnates | Medium | Low | Switch the macOS build to msquic's `openssl` provider (mainline 3.5+); a rebuild, not a port |
| Datagram receive queue drops under load | Medium | Medium | Counted by a meter instrument; default tuned in D4; no silent loss |
| A lifted file misses its attribution | Low | High | `LicenseTests` guard (D7) |
| Test port to TUnit changes test meaning | Medium | Medium | Differential baseline project runs the same ported source against `System.Net.Quic` |
| Kestrel cannot use this library (different `QuicException` and types) | Certain | Low | By design: our WebTransport layer has its own listener; documented in [lift-inventory.md](lift-inventory.md) § 4 |
| Mac host not available for N1 | Medium | Medium | Use a GitHub macOS runner (msquic's own darwin CI uses `macos-15`); the host is needed only for Safari captures |

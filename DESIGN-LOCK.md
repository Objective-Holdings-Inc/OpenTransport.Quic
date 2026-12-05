---
lockVersion: 3
date: 2026-11-30
owner: the repository owner
built: false
---

# OpenTransport.Quic design lock

Decisions here change only with the owner's say-so. A change needs `lockVersion + 1`, a new
change record with the owner's quoted instruction, and the guard tests kept. `built: false`
means no guard exists yet; each decision's guard is the test the implementation must create with
exactly that name.

## Locked decisions

### D1. One library, identical to System.Net.Quic except datagrams

- Decision: a single library presents `System.Net.Quic`'s surface (same type names, shape and semantics where legal, namespace `OpenTransport.Quic`) plus datagrams.
- Owner words: "Lift as much of the current System.Net.Quic surface/work as needed so OUR surface area is IDENTICAL to System.Net.Quic for everything except datagrams." (relayed by the Orchestrator, 2026-11-30)
- Date: 2026-11-30
- Ports: dotnet/runtime `src/libraries/System.Net.Quic` (MIT)
- Guard: `tests/OpenTransport.Quic.Tests/SurfaceParityTests.cs::PublicSurfaceMatchesSystemNetQuicExceptDatagrams`
- Status: LOCKED

### D2. Our own msquic binding on every OS

- Decision: the managed layer sits on our own msquic binding; no reflection or `UnsafeAccessor` into `System.Net.Quic` internals.
- Owner words: "a direct port (our own msquic binding + built native lib) wrapped on macOS ... all presented as ONE library" (relayed, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `tests/OpenTransport.Quic.Tests/ArchitectureTests.cs::NoReflectionIntoSystemNetQuic`
- Status: LOCKED

### D3. macOS ships its own msquic build

- Decision: macOS uses msquic built from source with OpenSSL and linked into the package as a native asset; no Homebrew requirement.
- Owner words: "build the raw library as an ingest-and-link artifact (vendored/built from source, linked into our package) so macOS needs no Homebrew install." (relayed, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `tests/OpenTransport.Quic.Tests/NativeAssetTests.cs::MacOsAssetIsSelfContained`
- Status: LOCKED

### D4. Datagrams are the only addition, and are convertible

- Decision: datagrams are added as a small, documented surface shaped like the dotnet/runtime proposals so a move to the native .NET API is a rename.
- Owner words: "when Microsoft finishes the native System.Net.Quic datagram work (dotnet/runtime#53533, milestone .NET 12) we can convert quickly to the native version." (relayed, 2026-11-30)
- Date: 2026-11-30
- Ports: dotnet/runtime#53533, #123418
- Guard: `tests/OpenTransport.Quic.Tests/DatagramTests.cs::DatagramRoundTrip`
- Status: LOCKED

### D5. Follow .NET's standards; monitor upstream; do not expect adoption

- Decision: follow dotnet/runtime API shapes, naming, analyzers, docs and test style; a scheduled monitor reports upstream changes in our own repository; we never assume the .NET team adopts our design.
- Owner words: "FOLLOW THEIR STANDARDS and code practices as closely as possible (without the noise of the .NET repo) ... MONITOR their work" (relayed, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `.github/workflows/upstream-monitor.yml::exists`
- Status: LOCKED

### D6. A different QUIC engine only if msquic falls short, behind the same surface

- Decision: another engine (quinn, ngtcp2, quiche) is considered only if msquic falls short on macOS; the surface that WebTransport consumes stays identical, with no special cases above it.
- Owner words: "in that case the output surface area that our WebTransport ingests must stay identical and it must just work with NO special hacks at the WebTransport level." (relayed, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `tests/OpenTransport.Quic.Tests/ArchitectureTests.cs::PublicSurfaceNamesNoEngine`
- Status: LOCKED

### D7. MIT, with attribution for lifted code

- Decision: MIT licence; every lifted file keeps its upstream header and has an entry in `THIRD-PARTY-NOTICES.md`.
- Owner words: "MIT licence" (relayed, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `tests/OpenTransport.Quic.Tests/LicenseTests.cs::LiftedFilesAreListedInThirdPartyNotices`
- Status: LOCKED

### D8. Fully Native AOT compatible, usable as a library

- Decision: every library is fully Native AOT and trimming compatible (AOT and trim analyzers on, an AOT publish test in CI, no reflection-only paths: source generators instead; native calls use source-generated `LibraryImport` or function pointers) and is usable as a library built into other projects with extension-method setup, like YARP.
- Owner words: "every Open* library must be FULLY NATIVE-AOT compatible (trimming/AOT analyzers on, AOT publish test in CI, no reflection-only paths: source generators instead) and must be usable as a LIBRARY built into other projects" (relayed by the Orchestrator, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `tests/AotSmoke::PublishAotAndRun`
- Status: LOCKED

### D9. Internals are replaceable; the public surface and behaviour are the contract

- Decision: the lifted managed layer comes first (correctness before speed). If it proves too slow, its internals may be rewritten or replaced freely, including the non-AOT constructs it inherits, provided the public surface stays identical to `System.Net.Quic` (except datagrams) and the conformance behaviour (the ported functional suite and the differential baseline) stays the same. An early open-loop benchmark of our layer against raw msquic decides; the trigger for the rewrite slice is more than 1.5 times raw msquic CPU per request or stream at the benchmark scenarios. Removing the non-AOT constructs is the first lever.
- Owner words: "If this becomes a problem, we'll rewrite and make it faster." and "Likely by getting rid of the non-aot stuff." (relayed by the Orchestrator, 2026-11-30)
- Date: 2026-11-30
- Ports: none
- Guard: `tests/OpenTransport.Quic.Tests/SurfaceParityTests.cs::PublicSurfaceMatchesSystemNetQuicExceptDatagrams`; `benchmarks/Quic.Benchmarks::LiftedLayerVersusRawMsQuic`
- Status: LOCKED

## Change records

### C1. Initial lock

- Date: 2026-11-30
- Owner instruction: "STEP 1 (the main QUIC deliverable): a wrapper library ... all presented as ONE library." (relayed by the Orchestrator, 2026-11-30)
- Evidence: none (pre-build)

### C2. Native AOT

- Date: 2026-11-30
- Owner instruction: "every Open* library must be FULLY NATIVE-AOT compatible ... and must be usable as a LIBRARY built into other projects, just like YARP" (relayed by the Orchestrator, 2026-11-30)
- Evidence: none (pre-build)

### C3. Internals replaceable

- Date: 2026-11-30
- Owner instruction: "If this becomes a problem, we'll rewrite and make it faster." and "Likely by getting rid of the non-aot stuff." (relayed by the Orchestrator, 2026-11-30)
- Evidence: none (pre-build)

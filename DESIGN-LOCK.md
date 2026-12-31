---
lockVersion: 4
date: 2026-12-06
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

### D7. Source-available licence, with attribution for lifted code

- Decision: the code of this repository is source-available under the Objective Holdings Source-Available License 1.0 (`LICENSE.md`); every lifted file keeps its upstream header and its upstream licence, and has an entry in `THIRD-PARTY-NOTICES.md`; every other C# source file (under `src`, `tests`, `bench` and `Scripts`) carries our header. Versions published before the effective date of the new licence stay under the MIT License (amended by C6).
- Owner words: "MIT licence" (relayed, 2026-11-30), replaced by the instruction recorded in C6
- Date: 2026-11-30, amended 2026-12-13
- Ports: none
- Guard: `tests/OpenTransport.Quic.Tests/LicenseTests.cs::LiftedFilesAreListedInThirdPartyNotices`; `tests/OpenTransport.Quic.Tests/LicenseTests.cs::EveryOtherSourceFileCarriesOurHeader`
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

### C4. Publication bump

- Date: 2026-12-06
- Owner instruction: owner decision, 2026-12-06: `lockVersion` moves once, at publication, with every change accepted since the last bump (lockVersion 3, 2026-11-30).
- Change: `lockVersion` 3 to 4. The text of D1 to D9 is unchanged. The one bump covers the owner decisions accepted since lockVersion 3, each recorded in its design note and listed here so that the one bump covers it; none changes a decision D1 to D9. (1) The Section F telemetry exception (owner decision, 2026-12-06, issue OpenTransport.Quic-archive#27; `AGENTS.md`, Section F item 6; OpenTransport.Quic-archive#38, 6baf6a5): the library stays on `System.Diagnostics.Metrics` and `EventSource` with no OpenTelemetry SDK package, and a host exports the meters through its own OpenTelemetry setup; it is a recorded deviation from the shared standards and leaves D5 as it is. (2) The accepted defaults of the WebTransport layer (owner decision, 2026-12-06, issues OpenTransport.Quic-archive#3 and OpenTransport.Quic-archive#4; `AGENTS.md`, "Accepted defaults", and `docs/design/webtransport-lift.md` section 4; first surface OpenTransport.Quic-archive#36, 5f49d08, recorded in OpenTransport.Quic-archive#38, 6baf6a5): the per-address handshake cap counts an IPv4 address or the IPv6 /64 and is off by default, `HandshakeTimeout` is 10 s, and the QUIC receive windows taken from the WebTransport options stay the QUIC ones (16 MiB and 64 KiB), revisited with the benchmark (issue OpenTransport.Quic-archive#22). (3) Windows ships Microsoft's signed msquic (owner thread, 2026-12-01, changing the decision of 2026-11-30; `docs/design/README.md` "Decisions taken" item 2 and `docs/design/native-build-and-packaging.md` section 2a; ed5f8da): `OpenTransport.Quic.Native` repackages `Microsoft.Native.Quic.MsQuic.Schannel` 2.6.4 unmodified for `win-x64` and `win-arm64`, and the shared-framework copy stays the loader's fallback; it governs which msquic library Windows carries, where D3 governs macOS. (4) The default WebTransport drafts and the one deviation from RFC 9114 section 7.2.4.2 (owner decision, adopted default, 2026-12-02; `docs/design/open-points.md` Q2-Q25 and Q2-Q27; dd91bfb): the deviation is accepted only for the opt-in lines 15 and 17, and the default `Drafts` of the client and the listener are `Draft13`, `Draft07` and `Draft02`, with `Draft04`, `Draft06`, `Draft15` and `Draft17` opt-in. (5) The key-logging switch name (owner thread decision, 2026-12-01; `docs/design/accepted-differences.md`, "TLS secret logging"; a07582f): the AppContext switch is `OpenTransport.Quic.EnableSslKeyLogging`, off by default in every configuration, so enabling key logging for `SslStream` never enables it for this library. Not covered: commits that are tools, tests, build work or packaging scripts and decide nothing, and work on decisions that are already locked (the lifted HTTP/3 and WebTransport layer, hardening, allocation work, the benchmark harness, the Safari datagram capture plan, the browser interop kit, the package gate, OpenTransport.Quic-archive#39).
- Evidence: none to run: no test pins `lockVersion`, and the guards of D1 to D9 are unchanged. Each cited commit carries its own tests.

### C5. Always Retry by default and the per-address handshake cap

- Date: 2026-12-07
- Owner instruction: owner decision (2026-12-07, issue OpenTransport.Quic-archive#1, four options put to the owner in the status of 2026-12-07): "Option 1: Retry + cap".
- Change: the AppContext switch `OpenTransport.Quic.AlwaysRetry` is on by default (every connection is answered with a Retry packet; `false` is the opt-out and leaves the msquic parameter untouched), and a new WebTransport option, `MaxHandshakesPerAddress`, is 16 by default (an IPv4 address or the IPv6 /64; 0 is no limit). The accepted default of C4 item 2 is not changed: `MaxConnectionsPerAddress` stays off by default; C5 adds the new option and the Retry default beside it. The text of D1 to D9 is unchanged and no guard of them changes: the surface that D1 holds identical to `System.Net.Quic` gets no member from the switch, and `MaxHandshakesPerAddress` is an option of the WebTransport layer, outside that surface. The Retry for every connection is a difference of behaviour from `System.Net.Quic` in the same process (the msquic parameter is process-wide), recorded in `docs/design/accepted-differences.md`. `lockVersion` is not bumped here: C4 records the owner's instruction that it moves once, at publication, with every change accepted since the last bump, and this change touches no decision D1 to D9; the next publication bump lists this record. A listener with the cap above 0 does not start when the switch is `false` or when another user of the msquic module has written the Retry memory limit again (the cap would count addresses nobody validated), so a deployment that opts out sets the cap to 0; this fail-closed rule is the one addition beyond the quoted option, made on the security review, and is open to the owner. If the owner reads the header ("A change needs `lockVersion + 1`") as requiring a bump for this record, the change is `lockVersion: 5` and its date, nothing else.
- Evidence: `docs/design/webtransport-lift.md` section 4.4; `HandshakeAdmissionTests` (the sustained flood measures the places of the accept backlog), `OpenTransport.Quic.AlwaysRetryTests` (`RetryEveryConnectionTests`, `RetryAdmissionTests`), `OpenTransport.Quic.RetryOptOutTests`.

### C6. The licence changes from MIT to the Objective Holdings Source-Available License

- Date: 2026-12-13
- Owner instruction: 2026-12-13: "Update all of our OSS licensing so that copy left (ie forking into new libraries or personal use is expressly forbidden and all use by any company over $30 million in gross revenue requires a license. Everyone else is free to use until that point. Contributions welcome." and "Push everything. The quitclaim can come later." (relayed by the Orchestrator, 2026-12-13). `lockVersion` stays 4 here: under C4 the next publication bump covers this record, as it covers every change accepted since lockVersion 4.
- Change: D7 amended (its title, decision text and guard). `LICENSE` (MIT) is replaced by `LICENSE.md`; `CLA.md` is added. The files that Objective Holdings Inc. wrote carry the SPDX header; lifted files keep their upstream header and licence. The placeholders of the licence text (contact domain, postal address, governing law, effective date) are open and marked in the files. The texts also hold what the owner answered in the licence review of the same day: the second test on capital raised over US$30,000,000 in a completed fiscal year (LICENSE.md Sections 1.6 and 1.8), the extra clauses of Section 3 and 4 that the owner kept, and the separate Objective Holdings Specification License 1.0 for the OpenTransport specification.
- Evidence: `LICENSE.md`, `CLA.md`; `tests/OpenTransport.Quic.Tests/LicenseTests.cs`.

### C7. Send buffering option (OT-SES-945)

- Date: 2026-12-30
- Owner instruction: "Buffering should be an option both default and per endpoint. It should be on by default." (relayed by the Orchestrator, 2026-12-30).
- Change: D1 / D4 surface allow-list expands beyond datagrams with `QuicConnectionOptions.SendBufferingEnabled` (`bool?`) and a server-wide static `QuicListener.SendBufferingEnabled` (initially true) every listener inherits unless it sets its own. Owner named the server-wide setting `SendBufferingEnabled` only ("Default is redundant"). Matching options on `WebTransportListenerOptions` (`bool?`, inheriting `QuicListener.SendBufferingEnabled`) and `WebTransportClientOptions` (`bool`, default true). Client options (`QuicClientConnectionOptions` and `WebTransportClientOptions`) default to `true` per endpoint with no process-wide client switch. Maps to msquic `QUIC_SETTINGS.SendBufferingEnabled` with its `IsSet` flag. Kestrel exposes no switch. `lockVersion` stays 4 here: under C4 the next publication bump covers this record.
- Evidence: `tests/OpenTransport.Quic.Tests/SendBufferingTests.cs`; `tests/OpenTransport.Quic.Tests/SurfaceParityTests.cs` (`s_surfaceAdditions`); `tests/OpenTransport.WebTransport.Tests/SendBufferingOptionTests.cs`; `docs/design/accepted-differences.md` ("Send buffering").

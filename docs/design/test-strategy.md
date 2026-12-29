# Test strategy

Pins and evidence key: [README.md](README.md).

## 1. Upstream tests and what we do with each

`src/libraries/System.Net.Quic/tests/FunctionalTests`@runtime v11.0.0 (counts are
`[Fact]`/`[Theory]`/`[ConditionalFact]`/`[ConditionalTheory]` attributes) [verified: grep]:

| File | Size | Tests | Verdict |
| --- | ---: | ---: | --- |
| `QuicConnectionTests.cs` | 42869 | 22 | Port |
| `QuicListenerTests.cs` | 29595 | 21 | Port |
| `QuicStreamTests.cs` | 70325 | 38 | Port |
| `MsQuicTests.cs` | 70473 | 34 | Port (certificate selection and validation, ALPN, SNI, client certificates, connection options); these cover the Linux host-name REWRITE |
| `MsQuicCipherSuitesPolicyTests.cs` | 4178 | 3 | Port |
| `QuicStreamConnectedStreamConformanceTests.cs` | 6553 | 0 own (inherits the shared `ConnectedStreamConformanceTests` suite) | Port, with `Common/tests/System/IO/StreamConformanceTests.cs` and `ConnectedStreams.cs` lifted as test-only sources |
| `MsQuicInteropTests.cs` | 3739 | 2 | Port (guards that `QUIC_SETTINGS` equality covers every field) |
| `MsQuicPlatformDetectionTests.cs` | 3083 | 4 | Re-derive for our loader (RID asset found, Homebrew copy ignored on macOS, version gate) |
| `MsQuicRemoteExecutorTests.cs` | 2331 | 1 | Re-derive as out-of-process tests (AppContext switches, `SSLKEYLOGFILE`) without the `RemoteExecutor` infrastructure |
| `QuicTestBase.cs`, `QuicTestCollection.cs` | 17272, 7800 | infrastructure | Port; the collection's "tests run serially" rule maps to TUnit `[NotInParallel]` |

Shared test infrastructure they need (all MIT, lifted as test-only files): `Configuration.Certificates*.cs`,
`CertificateAuthority.cs`, `RevocationResponder.cs`, `TaskTimeoutExtensions.cs`,
`Capability.Security.cs` [verified: test `csproj` `Compile` items].

About 125 upstream tests in total. They are written for xunit. The repository contract keeps
TUnit (open decision 5): porting is a mechanical attribute and assertion rewrite, estimated at
1.5 agent-days more than keeping xunit for this one suite. Either way, a run that reports zero
tests fails the gate (contract rule 4).

## 2. Differential conformance (same tests, both libraries)

The surface is identical, so one test source can compile against both:

- `tests/OpenTransport.Quic.Tests` compiles the ported suite with `global using OpenTransport.Quic;`.
- `tests/SystemNetQuic.Baseline.Tests` compiles the same files (linked, not copied) with
  `global using System.Net.Quic;`.
- Both run on Linux and Windows in CI. A test that passes on the baseline and fails on ours is a
  lift defect; one that fails on both is an upstream or environment issue and is reported, never
  skipped silently.
- On macOS the baseline cannot load msquic without Homebrew (runtime#114912), so only our project
  runs there, and the skip is a declared platform condition in the baseline project, not a test
  special case.

## 3. Our own tests

| Area | Tests (names are the guard names where `DESIGN-LOCK.md` defines one) |
| --- | --- |
| Surface | `SurfaceParityTests.PublicSurfaceMatchesSystemNetQuicExceptDatagrams`: compares every public type, member, signature, attribute and constant value of our assembly with `System.Net.Quic`'s, minus the datagram allow-list |
| Architecture | `ArchitectureTests.NoReflectionIntoSystemNetQuic` (no `System.Reflection` use against framework types in `src/`), `ArchitectureTests.PublicSurfaceNamesNoEngine` |
| Licences | `LicenseTests.LiftedFilesAreListedInThirdPartyNotices`: every file carrying the .NET Foundation or Microsoft header has a `THIRD-PARTY-NOTICES.md` entry with upstream path and commit; `LicenseTests.EveryOtherSourceFileCarriesOurHeader`: every other C# file under `src/`, `tests/`, `bench/` and `Scripts/` carries our header |
| Native asset | `NativeAssetTests.MacOsAssetIsSelfContained` (no `libssl`/`libcrypto` load command, two exports, single arch); loader tests per RID |
| Datagrams | `DatagramTests.DatagramRoundTrip`; peer without receive enabled gives `DatagramSendEnabled == false` and `InvalidOperationException`; payload of `DatagramMaxSendLength` succeeds and `+1` throws; `DropIfBlocked` and `Priority` map to the right msquic flags (unit test of the mapping); receive queue overflow drops the newest and increments the meter counter; short buffer throws and keeps the datagram; concurrent receive throws; cancellation consumes nothing; close fails pending receives; after N sends and dispose, the outstanding native datagram block gauge returns to zero |
| Host-name REWRITE | Linux cases from `MsQuicTests` plus a table of names (wildcards, IDN, trailing dot, IPv4/IPv6 SANs, CN-only certificates) run against `System.Net.Quic` on Linux and ours, results compared |
| AOT | `tests/AotSmoke` (slice A1 in [slice-plan.md](slice-plan.md)) |

Native memory and handle leaks are checked with the meter gauges above and, in the nightly job,
by repeating the datagram and stream suites in one process against a flat RSS budget [design;
the exact budget is set in slice D4].

## 4. Interop

- msquic to msquic is the default for every test above.
- Nightly: datagram round trip against one non-msquic peer (quiche's or aioquic's example
  server, pinned), so RFC 9221 framing is not only tested against ourselves.

## 5. Style and analyzers

- `Microsoft.CodeAnalysis.PublicApiAnalyzers` with `PublicAPI.Shipped.txt` /
  `PublicAPI.Unshipped.txt` (contract rule 6). The datagram members are the only lines that
  differ from a `System.Net.Quic`-derived baseline file kept beside them.
- `.editorconfig` from dotnet/runtime (open decision 6), `AnalysisLevel latest-all` and warnings
  as errors (root `Directory.Build.props`), `IsAotCompatible` analyzers.
- XML documentation lifted with the code; new members documented in the same style
  (`<summary>`, `<exception>` for every throw in [datagram-api.md](datagram-api.md) § 3).
- No new suppressions without a justification string and review; lifted suppressions keep
  upstream's justification.

## 6. Benchmarks (BenchmarkDotNet, one harness compiled for both libraries)

| Benchmark | Measures | Expectation |
| --- | --- | --- |
| Handshake rate | Loopback connections per second, client and server in one process and in two | Within 5% of `System.Net.Quic` on Linux and Windows (same msquic); a larger gap is a lift defect |
| Stream throughput | One bidirectional stream, 64 KB writes; 64 concurrent streams | Within 5% |
| Request/response latency | 64-byte ping-pong on one stream | Within 5% |
| Allocations | `MemoryDiagnoser` for the three above | Equal |
| Datagram rate | Datagrams per second at 64, 512 and 1200 bytes, sender-limited | Baseline numbers (no upstream comparison exists) |
| Datagram loss and drop | Offered load vs delivered, receive-queue drops, under a CPU-bound receiver | Baseline numbers; inputs for the 128-datagram queue default |
| Datagram allocations | Per send and per receive in steady state | Zero |

Benchmarks run on the shared hosts through their slot runner, one heavy job at a time, and only
when a slice that changes hot paths asks for them.

The harness for the QUIC and WebTransport layers, the deterministic allocation gates that run in the normal test run, and the first
results are in [benchmarks.md](benchmarks.md); the Native AOT gate is in [aot.md](aot.md).

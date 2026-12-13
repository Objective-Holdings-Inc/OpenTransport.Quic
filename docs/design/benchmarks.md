# Benchmarks and allocation gates

Status: harness and deterministic gates are built (work package Q2-3). Timing gates in CI are a design only (section 5): they need a
pinned runner that the owner has not set up. Results are in [bench/results](../../bench/results/).

A note on names. The slice plan ([slice-plan.md](slice-plan.md)) has a slice B0 (our layer against raw msquic, open loop, CPU per
request) and a slice R1 (a rewrite of the hot paths if B0 fires a trigger). This page uses B0 and R1 as the names of two *row sets* of
the harness, as the work package defined them: **B0 is the QUIC layer against `System.Net.Quic` of the SDK** (the comparison of slice D4,
"stream benchmarks within 5% of `System.Net.Quic`"), and **R1 is the WebTransport layer against the QUIC rows it is built on**.
Neither is the slice-plan B0 against raw msquic, which needs an open-loop driver and is not built here.

## 1. What exists

| Piece | Where | What it is |
| --- | --- | --- |
| Harness | `bench/OpenTransport.Quic.Benchmarks` | BenchmarkDotNet 0.15.8, `net11.0`, not packable. Rows of B0 and R1 (section 2). It is **not in the solution** (`OpenTransport.Quic.slnx`): `ci.yml` builds and tests the whole solution on ubuntu and windows, and a benchmark harness does not need to be built there. Build it by its project path. |
| Allocation gates | `tests/OpenTransport.Quic.AllocationTests` | A TUnit project **in the solution**, so the test step of `ci.yml` runs it on ubuntu and windows. 15 tests that fail when a steady-state path allocates more than its limit (section 3); the four transport round-trip gates run on linux-x64 only until the hosts measure them. |
| Shared loopback | `tests/Common/QuicLoopback.cs`, `WebTransportLoopback.cs` | One listener, one pinned self-signed certificate, connected pairs. The harness and the gates use the same files, so they measure the same setup. |
| Results | `bench/results/<date>-linux-x64.md` | Environment, command, commit, table, one file per run set. |

Run (on a shared host through its slot runner; one heavy job at a time, section 6):

```text
dotnet build bench/OpenTransport.Quic.Benchmarks -c Release
bench/OpenTransport.Quic.Benchmarks/bin/Release/net11.0/OpenTransport.Quic.Benchmarks --filter "*"
bench/OpenTransport.Quic.Benchmarks/bin/Release/net11.0/OpenTransport.Quic.Benchmarks --filter "*QuicBenchmarks*"   # B0 only
```

Run it from a scratch folder: BenchmarkDotNet writes `BenchmarkDotNet.Artifacts` into the working directory (git ignores that name).
The harness runs the rows in this process (`InProcessEmitToolchain`) with warm-up 3, 10 iterations and one launch, so the libraries of one comparison share
the process, the machine and the msquic library (2.6.4). The SDK's BenchmarkDotNet toolchain that builds a child project does not know `net11.0`
yet (it throws on the runtime moniker), which is the other reason for the in-process toolchain.

## 2. The rows

Every row runs on loopback `127.0.0.1`, with the same certificate pinned by thumbprint, the same options on both sides of a comparison (same stream
limit, same idle timeout and error codes, nothing else set) and the same stream work, written once against `Stream`
(`Echo.cs`): the server end of a stream writes back what it reads; the client end starts the read first and then writes, so a message larger than the
receive windows cannot deadlock. A stream carries one byte at setup (a stream is known to its peer only when its first byte arrives), then stays
open between invocations, so the rows measure the steady state of a stream and not its opening. Allocation columns count the harness too (a
`Task` per exchange, an array per round of 100): compare the rows of one comparison with each other, never with the gates of section 3.

### B0, the QUIC layer: `OpenTransport.Quic` against `System.Net.Quic`

Parameter `Library`: `SystemNetQuic`, `OpenTransportQuic` (datagrams not enabled, the options of the other library) and
`OpenTransportQuicDatagrams` (datagram receive enabled on both ends, to show what the feature costs on the same rows).

| Row | Measures | Why |
| --- | --- | --- |
| `Handshake` | Connect, accept, dispose both ends, on a warm listener | The cost of a connection; D4's 5% bound |
| `Echo1KiB`, `Echo64KiB`, `Echo1MiB` | One round trip on one open stream | Latency of the stream path for a small, a medium and a large message; the large one adds flow control and several packets |
| `Echo1KiBOn100Streams` | One round trip of 1 KiB on each of 100 open streams at the same time | Fan-out on one connection: queues, the accept path, the thread pool |
| `QuicDatagramBenchmarks.DatagramRoundTrip1200` | One datagram of 1,200 bytes to the peer and the echo back (ours only: `System.Net.Quic` has no datagrams) | The datagram path |
| `QuicDatagramBenchmarks.StreamRoundTrip1200` | One round trip of 1,200 bytes on a stream of the same connection | The comparison the datagram row needs |

Allocations per operation come from `MemoryDiagnoser`.

### R1, the WebTransport layer against the QUIC rows it is built on

Parameter `Layer`: `Quic` (this library, datagrams enabled) and `WebTransport` (one session of this library: its streams and datagrams). The
difference of a row is the cost of the HTTP/3 and WebTransport framing and of the session.

| Row | Measures | Why |
| --- | --- | --- |
| `ColdConnect` | A new connection accepted and closed. For `WebTransport`: connect, the SETTINGS exchange, the CONNECT request, the response, session accepted, both sessions disposed | Cost of a session on a new connection |
| `Echo1KiB`, `Echo64KiB` | One round trip on one open stream | The per-message cost of the framing |
| `Echo1KiBOn100Streams` | 100 streams of one session at the same time | Session fan-out |
| `DatagramRoundTrip1200` | One datagram of 1,200 bytes (QUIC datagram, or a WebTransport datagram with its session id) to the peer and back | The datagram path of the layer |
| `WebTransportDraftBenchmarks.ColdConnect` | Parameter `Drafts`: the default list (one static SETTINGS frame sent at once) against `Draft17` on both ends (the server answers after the SETTINGS of the peer: open points Q2-Q25 and Q2-Q27) | The per-draft overhead of the opt-in handshake |

**What is not measured: a session on a warm connection.** The client of this layer opens a new QUIC connection for every session
(`WebTransportSession.ConnectAsync` has no pooled-connection form), so the CONNECT request alone cannot be timed on a connection that is
already up. The cost of the HTTP/3 and WebTransport setup is `ColdConnect` of `WebTransport` minus `ColdConnect` of `Quic`. A pooled client
connection is open point Q2-Q28.

## 3. Deterministic allocation gates

A timing number depends on the machine; the number of bytes a path allocates depends on the code and little else, so it can gate a pull request. "Little else"
is what section 3.1 is about: the limits were measured on linux-x64, and each is marked with where it holds. The
project `tests/OpenTransport.Quic.AllocationTests` measures allocations per operation of the steady-state paths and fails when a path allocates more than its limit.

**How it measures.** A parser runs on one thread, so the bytes the calling thread allocated (`GC.GetAllocatedBytesForCurrentThread`) are exact: 200 warm-up
calls, then 1,000 measured. A path that crosses the native callbacks of msquic allocates on other threads too, so the whole process is counted
(`GC.GetTotalAllocatedBytes(precise: true)` after a full collection, before and after 1,000 round trips, after 200 warm-up round trips; the ClientHello gate counts whole connects, about 285 KB each, so it uses 20 warm-up and 100 measured connects for each of its two phases, and its noise was measured with those counts). That is only
sound in a process that runs nothing else, which is why the project is its own test host and every test is `NotInParallel`. Neither end of a
measured round trip takes a cancellation token (a token a caller registers allocates on every call, and that is the caller's choice, not the library's); the
echo peer therefore ends by the client completing its writes, and a failed test ends it by disposing the client stream first (`EchoPeer`). The two
`SendDatagram` gates count the calling thread only, which is complete for a send: the completion handler of msquic is static and frees native memory
(`HandleEventDatagramSendStateChanged`), and what the receiving end allocates belongs to the round-trip gates.

**What makes it deterministic.** (a) The libraries are built in Release whatever the configuration of the test project is (`SetConfiguration` on the
project references of `OpenTransport.WebTransport`, `OpenTransport.Quic` and `OpenTransport.Quic.Native`; it reaches only the project it is set on, so all three are named): in Debug the
state machine of every `async` method is a class and allocates on each call, so a Debug build measured 884 bytes for a parse that allocates nothing. A *solution* build in Debug ignores
`SetConfiguration` and builds the libraries in Debug; the gates then **skip with that reason** (`[OptimizedLibraries]` looks at the `DebuggableAttribute` of both assemblies) and do not fail
for a reason that is not a regression. CI builds Release, so there they run. (An earlier version of this page had the numbers of a hybrid build, `OpenTransport.WebTransport` in Release
beside `OpenTransport.Quic` in Debug, which a build of the project alone produced; the limits below are those of an all-Release build and replace them.) (b) The test project is optimized and has `TieredCompilation` off, so a count does not depend on when the tiering thread
promotes a method. (c) The transport counts agreed to within 5 percent in 8 runs, 4 of them pinned to one core (`taskset -c 0`), while the host's load average was 20 to 33 (other sessions' jobs); the parser counts are identical every time. The test project does not run in parallel with itself, but other test projects of the solution run in their own processes, which cannot change the count of this one.

**Policy for the limits.**

- A path that allocates nothing is held to **exactly 0 bytes**. These are listed as *exact* below.
- A parser path runs on one thread and repeats to the byte, so its limit is **the measured value plus 16 bytes** (an object header and one field, the smallest
  allocation): any added allocation fails, and the 16 bytes absorb a change of the runtime's object layout. These are *parser* limits.
- A transport path varies a little (2 to 3 percent) with the scheduling of the native threads, so its limit is the **largest value measured in at least eight runs, half of them on a
  single core, plus 10 percent, rounded up**. These are *bounded*.
- A *difference* gate (two process-wide measurements subtracted, such as the ClientHello gate) has a value near zero and noise larger than
  its value, so "plus 10 percent" does not apply. Its limit lies between the largest value measured plus the observed noise and the value
  of the code it guards against, both recorded in its row, from at least eight runs.
- A limit is raised only together with the change that causes the allocation, with the reason in the change. A limit is lowered when a change removes
  an allocation, in the same change, so that the gain cannot be lost again.
- A failing gate is a finding, not a reason to widen the limit: find the allocation first.

| Path | Measured | Limit | Kind |
| --- | ---: | ---: | --- |
| Variable-length integer write and read | 0 B | 0 | exact |
| DATA frame: header and payload read as buffer segments (`Http3FrameReader`) | 0 B | 0 | exact |
| Frame header read from the buffer and the payload skipped | 0 B | 0 | exact |
| Unknown capsule of 1,200 bytes skipped | 0 B | 0 | exact |
| QUIC `SendDatagram` of 1,200 bytes | 0 B | 0 | exact |
| WebTransport `SendDatagram` of 1,200 bytes | 0 B | 0 | exact |
| HEADERS frame: header and payload array of the captured Chrome request | 112 B | 128 | parser (the payload array) |
| SETTINGS parse of the captured Chrome payload | 536 B | 552 | parser (object, dictionary) |
| QPACK decode of the captured Chrome CONNECT field section | 640 B | 656 | parser (field list, strings); 1,376 B before issue OpenTransport.Quic-archive#16 |
| DATAGRAM capsule of 1,200 bytes parsed | 1,224 B | 1,240 | parser (the copy of the value) |
| CLOSE_WEBTRANSPORT_SESSION capsule decoded | 128 B | 144 | parser (reason string) |
| QUIC stream: write and read of 1 KiB, echoed, per round trip | 481 B | 515 | bounded, linux-x64 only (467 B in the first measurement; the path is unchanged) |
| QUIC datagram: send and receive of 1,200 bytes, echoed, per round trip | 12.6 B | 14 | bounded, linux-x64 only (6.7 to 12.6 B over 12 runs); 300 B before issue OpenTransport.Quic-archive#13 |
| WebTransport stream: write and read of 1 KiB, echoed, per round trip | 572 B | 630 | bounded, linux-x64 only; 1,020 B before issue OpenTransport.Quic-archive#14 |
| WebTransport datagram: send and receive of 1,200 bytes, echoed, per round trip | 2,842 B | 3,127 | bounded, linux-x64 only; 3,130 B before issue OpenTransport.Quic-archive#13 |
| WebTransport ClientHello with `MaxConnectionsPerAddress` above 0: a connect and its close with 250 connections of one IPv6 address held, minus the same with none | -1,030 to +118 B | 2,000 | difference, linux-x64 only; 8 runs on this code (-1,030 to +118 B, none pinned to one core), 6 runs with the walk over every connection that issue #21 removed (+18.7 to +20.5 KB); the connect itself is about 285 KB and the noise of the difference is up to about 1 KB, so the limit is set between the two (see the policy above) |

A round trip is two operations, one on each end, so the figures are per pair. Measured on linux-x64, msquic 2.6.4, in an all-Release build: the first rows on `main` at `dd91bfb` with the Q2-3 package, the QPACK and the three round-trip rows that changed, and the QUIC stream row, re-measured on the branch of PR OpenTransport.Quic-archive#36 (8 runs, 4 of them on one core; the largest value).
That the gate gates was shown by injecting `static byte[]? Sink; Sink = new byte[1];` into `Http3FrameReader.TryReadFrameHeader`: the test
failed with 32 B against a limit of 0 (a one-byte array is 24 B; the header of a frame sometimes straddles the end of the buffer, so the test calls
the method 1.33 times per operation on average, which is 32 B), and the change was removed. Run them with the test host of the project (through the runner of the host; a TUnit
host takes no `-m:` argument):

```text
dotnet build tests/OpenTransport.Quic.AllocationTests
tests/OpenTransport.Quic.AllocationTests/bin/Debug/net11.0/OpenTransport.Quic.AllocationTests --fail-on-unobserved-task-exceptions
```

Every test prints `ALLOCATION <path>: <bytes> B per operation (limit <limit>)`, which is how a limit is re-measured after a legitimate change.

### 3.1 Which platform a gate holds on

CI (`ci.yml`) builds and tests the solution on ubuntu and windows with `dotnet test --configuration Release --max-parallel-test-modules 1`, so this project runs on both. What was measured where:

| Gates | Where measured | Where they run |
| --- | --- | --- |
| The six exact 0 B gates and the five parser gates | linux-x64 | every platform: managed code, no I/O, sizes of objects on a 64-bit runtime |
| The four transport round-trip gates and the ClientHello gate | linux-x64 | linux-x64 only (`[LinuxX64Only]` skips them elsewhere, and the test report shows the reason); issue OpenTransport.Quic-archive#21 is the host task that measures Windows and macOS and gives them their own limits |

The `SendDatagram` gates need a connection, but what they count is managed code on the calling thread, which is why they are among the portable ones; a platform where they
fail has found a real allocation. The Windows and macOS measurement is the command list of issue OpenTransport.Quic-archive#21 (remove the attribute locally, run the test host five times, two of them on one core where the OS allows
it, record the largest value per path in `results/<host>/<date>.md`).

Debug and Release: the test project builds the library in Release by itself, so `dotnet test` in either configuration measures the same code; both were run (Debug and Release test hosts, twice each, 15 of 15).

## 4. Findings of the gates and the harness

None of these is a defect that makes the library wrong; each is a place where the code allocates or throws more than the design of the slice plan
or a reader would expect. Fixes were not made here, because none is clearly a bug with a small, safe change; they are issues, and open points Q2-Q28 to Q2-Q36 (finding 8 is resolved on `main`; findings 1, 3 and 5 by issues OpenTransport.Quic-archive#13, OpenTransport.Quic-archive#14 and OpenTransport.Quic-archive#16, finding 2 in part).

1. **Resolved by issue OpenTransport.Quic-archive#13:** the state machine of `ReceiveDatagramAsync` is pooled (`PoolingAsyncValueTaskMethodBuilder`), and a datagram round trip now allocates 6.7 to 12.6 B in 12 runs
   (gate 14 B); whether the few bytes left per receive are accepted is open point Q2-Q29. As found: **datagram receive allocated about 150 bytes per datagram** (`QuicConnection.ReceiveDatagramAsync`), although the slice D4 acceptance and
   [test-strategy.md](test-strategy.md) section 6 say "zero per send and per receive in steady state". Send is exactly 0. A datagram round trip (two receives) allocates 295 B in the
   gate. The receive path is an `async ValueTask<int>` whose state machine is boxed when it waits, and the wake-up from the msquic thread is dispatched through the thread pool
   (`RunContinuationsAsynchronously`), which allocates a work item; that is the likely cause and it was not profiled. Zero on the receive side needs a design decision: open point Q2-Q29.
2. **A WebTransport datagram receive copies the datagram into a new array** (`ReceiveDatagramAsync` returns `ReadOnlyMemory<byte>` that the caller owns): 1,224 bytes for
   a 1,200-byte datagram, most of the 2,842 B of a round trip in the table (3,130 B before issue OpenTransport.Quic-archive#13 pooled the QUIC receive under it). An overload that fills the caller's buffer, like the QUIC one, would remove it (Q2-Q30).
3. **Resolved by issue OpenTransport.Quic-archive#14:** the two wrappers use the pooled builder, and a stream round trip allocates at most 572 B against 481 B for the QUIC stream (gate 630 B). As found:
   **a WebTransport stream operation cost about 275 bytes more than the QUIC stream under it** (1,020 against 467 per round trip), from the two `async` wrappers of
   `WebTransportStream.ReadAsync` and `WriteAsync` that map `QuicException` (Q2-Q30).
4. **A session on a new connection appears to throw several exceptions when it is torn down (unmeasured by the recorded run).** While reading the BenchmarkDotNet log of an
   early run, the engine's own line "Exceptions: 25" showed for `ColdConnect` of the WebTransport layer and none for the QUIC layer. That figure is **not a recorded
   measurement**: the harness did not enable `ExceptionDiagnoser` until round 2 of the review, and the run that is recorded has no `Exceptions` column. A probe (a throwaway program that counted
   distinct exception objects per connect and dispose; it is not in the repository) saw about seven: two `ChannelClosedException` from `AcceptInboundStreamAsync`, `QuicException`
   ("Operation aborted", "Connection aborted by peer") from the pending reads and the datagram receive of the session, and one `OperationCanceledException`. If that is right, the reader loops end by
   exception; whether it matters (tens of microseconds each, against about 600 µs that a session adds to a connection) is not shown. The harness now has `ExceptionDiagnoser`; the next
   run that is quiet enough to publish records the column (Q2-Q31, issue 15, open until then).
5. **Resolved by issue OpenTransport.Quic-archive#16:** the decode writes into a span (the stack, or a pooled array that is cleared), 640 B for the captured request (gate 656 B). As found:
   **`Huffman.Decode` allocated three times per string** (a `List<byte>`, its array and the string), 1,376 bytes for the eight fields of the captured request (Q2-Q32).
6. **The QUIC stream rows allocate 12 to 29 percent *less* than `System.Net.Quic`** and are within its time (section 7), so the lift has not made the stream path worse.
7. **The QUIC handshake allocates 62% more than `System.Net.Quic`** (83 KB against 51 KB per connect, in the one recorded run, with datagrams enabled or not) and was slower in that run (+8.7% and +1.3%; section 7). Not explained; Q2-Q33.
8. **Found while running the suite, resolved on `main`:** `RequestGateTests.ARequestOfAPeerThatNeverSendsSettingsIsNeverHandedOver` failed in a Release build of
   the WebTransport suite (3 of 3 full runs, 10 s `TimeoutException` in `ManualTimeProvider.WaitUntilAsync`, on `main` at `dd91bfb` too) and passed alone and in Debug builds
   (480 of 480, twice). The root cause was in the test: it waited for two pending timers, which is a moment and not a state, so the product was fine. Fixed on `main` by
   pull request 19 (merged into this branch); the residual risk of the same kind in `DeadlineTests` is issue 20. Issue 18 and Q2-Q34 are closed. CI runs the suite with
   `dotnet test --configuration Release`, so that failure would have shown in CI (Q2-Q34, resolved).

## 5. The A/B method for timing gates in CI (design, not built)

A timing number is only comparable to a number measured on the same machine in the same minutes, so a timing gate never compares to a stored number
from another machine and never runs on a shared hosted runner. The method (plan section 6.3):

1. **One job, one pinned self-hosted runner, base and head back to back.** The job builds the base commit (the merge base) and the head into two folders,
   Release, and runs the same rows of both, interleaved: base, head, base, head, for as many repetitions as the time allows (at least 5 each, 10 iterations
   per repetition). The harness already takes a filter, so one repetition is one invocation with `--filter` and `--exporters json`.
2. **The comparison is on the repetitions, not on one run.** For each row: the mean of the repetition means of base and head with a 99% confidence interval each.
   The head fails a row when it is slower by more than the threshold (5% for the micro rows of B0 and R1, 10% for p99 of the load driver) **and** the
   intervals do not overlap. A row that is faster is reported and does not fail. A row with a spread above 5% of its mean is reported as noisy and does not decide.
3. **Allocation columns of the JSON are compared exactly** and need no quiet machine; they are the second form of the gate of section 3.
4. **History.** Each run appends its table to a per-runner file on a results branch, rendered as a chart; a baseline file changes only by a pull request that
   carries a label and the owner's approval. The history is for people to see a drift over weeks; the gate is the A/B of the same job.
5. **Where it runs.** `push` to `main` and `beta`, `workflow_dispatch` by maintainers, and pull requests from members only. A self-hosted runner
   never runs the code of a fork. Shared hosted runners run the deterministic gates only.
6. **Load tests with percentiles** (a later `OpenTransport.Load` driver, plan section 6.1) use an open-loop, constant-arrival-rate generator (no coordinated omission),
   record latency in an HdrHistogram and report p50, p99, p99.9 and max; the same A/B applies to the percentiles. That driver is not in this repository yet, and its
   rows are not part of this package.

The split, in one line: **the six exact allocation gates and the five parser gates run on every platform and the four bounded transport round-trip gates on linux-x64 only (section 3.1, Q2-Q35); timings gate only through the A/B on a pinned runner, and
until that runner exists they are reported, never enforced.**

## 6. A quiet host

Timing rows are only results when the host is quiet. The rule the work package used, and a harness operator should keep:

- start only when the host's one-minute load average is below 4 (below 2.5 for a result that is published) and no other heavy job runs (`ps` shows no
  test host, build, Flutter test or benchmark of another session);
- one heavy job at a time of your own, through the slot runner of the host; build and test nothing else while a benchmark runs;
- record the load average before and after, and the lowest idle CPU seen, in the results file; the load of the harness itself is 2 to 3 (QUIC uses several threads);
- a run during which another job started is repeated, not published. A run with a spread above 5 percent in rows that are known to be stable is noisy.

## 7. Targets and the first results

Targets that exist: stream rows within 5% of `System.Net.Quic`, handshake within 5% (test-strategy section 6 and slice D4), allocations equal, and datagram
allocations zero in steady state. Proposed here, with no earlier target: the WebTransport stream rows within 10% of the QUIC stream rows (the framing adds a header
once per stream, not per message), and a WebTransport session on a new connection within 2 times a QUIC connection.

The numbers of the one recorded run are in [bench/results/2026-12-02-linux-x64.md](../../bench/results/2026-12-02-linux-x64.md), taken on a host whose load was 1.9 at the start,
3.5 on average and 4.8 at the highest (the cause of the rise above the harness's own load is unknown), with no other heavy job at the start. Summary:

| Comparison | Result | Target |
| --- | --- | --- |
| B0 stream rows (1 KiB, 64 KiB, 1 MiB, 100 streams) against `System.Net.Quic` | 0.94 to 1.00 of its time; 12 to 29% fewer bytes allocated | within 5%: met in this run, with spreads of 1 to 5% |
| B0 handshake | 1.09 of its time without datagrams, 1.01 with them (a noisy pair); 62% more bytes allocated | within 5%: **not demonstrated** (Q2-Q33) |
| B0 datagram round trip of 1,200 bytes | 78 µs against 93 µs for a stream round trip of the same size; 401 B per round trip | baseline |
| R1 stream rows and 100 streams against the QUIC rows | 1.01 to 1.02; 560 to 690 B more per operation | within 10% (proposed): met |
| R1 cold session against a cold connection | 1.44 times; 207 KB more allocation | within 2 times (proposed): met |
| R1 datagram round trip against QUIC | 1.20; 2,848 B more | baseline |
| R1 `Draft17` opt-in against the default frame, cold session | 0.95 of its time, inside the 4% spread between classes of the same run | **no difference demonstrated** |
| Exceptions per cold session | not measured by the harness in the recorded run (finding 4) | none |
| Datagram allocations in steady state | send 0 B; receive a few bytes (6.7 to 12.6 B per round trip of two receives, issue OpenTransport.Quic-archive#13) | zero: met for send, nearly for receive (Q2-Q29) |

The timing numbers are a reading of one host on one day, not a gate; section 5 is how they become one.

## Always Retry by default (issue OpenTransport.Quic-archive#1)

The harness and the allocation gates connect with Always Retry on (the default of the library since 2026-12-07), so every connection
they set up pays the Retry round trip; the results recorded before that date were taken without it and do not include that round trip. The benchmark of issue OpenTransport.Quic-archive#15 has three measurements to add for it, none of which
has been run: the cost of the setup with the Retry (connection time with the switch on and off, on a loopback and on a link with delay);
a sustained flood from one host that echoes the Retry and stays silent, measured by the places of the accept backlog taken and the
memory of the closing connections, not by the handshakes the listener tracks; and a flood of spoofed Initial packets at the limit of the
stateless operations of msquic, with the rate at which a real client still connects. See
[webtransport-lift.md](webtransport-lift.md) section 4.4.

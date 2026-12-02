# Open points

Questions the work packages raised that the owner or the owner thread should settle. Each has a recommended default
that the next package applies unless told otherwise. No open point contradicts `DESIGN-LOCK.md`.

## WebTransport layer (Q2)

| # | Question | Recommended default | Raised by |
| --- | --- | --- | --- |
| Q2-Q1 | WebTransport datagram send: keep `SendDatagram(ReadOnlySpan<byte>)` (fire and forget, no outcome), or give it back an outcome (`Task` that completes when sent or lost) as upstream did? | Keep the synchronous form: it is what the QUIC layer offers (datagram-api.md section 5, S1) and what the W3C API reports (nothing per datagram). Add an outcome only together with QUIC-level outcome tracking (S2). | [webtransport-lift.md](webtransport-lift.md) section 2 |
| Q2-Q2 | Scope of the draft matrix package: per-peer draft detection, the draft-02 reply header, `webtransport-h3` (draft 15 and later), waiting for the peer SETTINGS before a request is processed (matrix section 6 rule 5), Safari 07 and 13. | One package, test per draft from the captures, starting from the expected gaps pinned in `CaptureReplayTests` (each cites its matrix cell and fails when the gap closes, so the marker is removed with the fix). | webtransport-lift.md sections 4 (F9) and 5 |
| Q2-Q3 | The W3C `waitUntilAvailable` option (default false: opening a stream fails when the peer allows no more) is not available because `QuicConnection.OpenOutboundStreamAsync` always waits. | Implement it in the hardening package with a stream-capacity tracker over `QuicConnectionOptions.StreamCapacityCallback` (the first invocation reports the initial capacity, even before the connection is handed out, so the tracker is created in the options callback), and make `false` the default as in the W3C API. | webtransport-lift.md section 2 |
| Q2-Q4 | `WebTransportStream.Type` and `Abort` name `QuicStreamType` and `QuicAbortDirection` (upstream named the MsQuic types). Should the WebTransport surface have its own enums so that a different QUIC engine or `System.Net.Quic` changes nothing for consumers (D6)? | Yes, two small enums in `OpenTransport.WebTransport`, mapped in `WebTransportStream` and `WebTransportSession`. | webtransport-lift.md section 2 |
| Q2-Q5 | Option types are mutable classes and their limits are not validated (negative or oversized values reach the QUIC layer). | Immutable options with validation in the constructor or `init` accessors, as the decision note's review bar asks; one package with the parser fuzzing. | finding F17 |
| Q2-Q6 | Continuous integration: the new test project and `tests/AotSmoke.WebTransport` are not in `.github/workflows` (the spike touches no workflow). | Add `dotnet test` for the WebTransport tests to the existing test job and a second publish step beside the QUIC `AotSmoke`; owner adds it (the workflow files are the owner's). | webtransport-lift.md section 6 |
| Q2-Q7 | The capture files the replay reads are copies in `tests/OpenTransport.WebTransport.Tests/Captures` (the spec repository is a different repository). | Keep copies, with their origin commit in `Captures/README.md`; refresh them when the spec repository captures a new client. A later package may replace the copy by a package or a submodule if the spec repository publishes one. | webtransport-lift.md section 5 |
| Q2-Q8 | Deadlines and caps for the open findings F10 to F12 (per-stream read deadline, skipped-byte cap, connection and session counts): what are the defaults? | Named options with these defaults, read through `TimeProvider`: first-varint and HEADERS deadline 10 s, buffered-stream age 10 s, skipped bytes before HEADERS 64 KiB, interim responses 8, 1 024 connections and 100 sessions per connection (lowered to 256 connections in Q2-1 round 2). | findings F10 to F12 **Decided in Q2-1:** implemented as options with these defaults (the skipped-byte cap is 64 KiB with the header of each frame counted, the interim cap 8, 256 connections, 100 sessions per connection), plus 16 waiting requests per connection, 100 streams per session and an 8 MiB budget per connection (the round 2 review found the first sizing, 1,024 connections and 16 MiB, too large for one host). `NoSessionTimeout` is 30 s and `MaxConnectionsPerAddress` is off. Confirm or change the numbers. |
| Q2-Q9 | Upstream fuzzes these parsers (`fuzz/Meziantou.Framework.WebTransport.Fuzz`, 7 targets: QPACK decoder, Huffman, capsules, SETTINGS, varint, structured fields, frame reader, built on its own `Meziantou.Framework.Fuzzing` and SharpFuzz; one regression input, the prefixed-integer overflow, is already among our `QPack_Invalid` vectors). It was read, not lifted: it needs that fuzzing framework. | In the hardening package, write our own targets for the same seven parsers (round trip and "refuses with `Http3ProtocolException` only" properties, which the upstream targets show), seeded from the test vectors and the captures. | decision note section 5 **Delivered in Q2-1:** nine targets in `ParserFuzzTests` (the seven above plus the frame readers and the authority validator), 2,000 mutations each from a fixed seed. |
| Q2-Q10 | The library never sends GOAWAY: `WebTransportListener` has no graceful shutdown, so a deployment cannot drain connections before it stops. | Add `WebTransportListener.DrainAsync(TimeSpan)`: send GOAWAY with the next request stream id on every connection, answer later requests with H3_REQUEST_REJECTED, wait for the sessions to end or the time to pass, then close. Needs the QUIC layer to flush the control stream before the close. | N4 (Q2-1) |
| Q2-Q11 | A CONNECT request that waits in the queue of the listener keeps its place and its bytes until the application takes it, even if the client reset its stream; nothing reads that stream before the accept. | Read the CONNECT stream of a queued request only for its end or reset, and free the slot then; in the Q2-2 package, with the draft negotiation. | F10, F12 (Q2-1) |
| Q2-Q12 | A peer whose SETTINGS do not enable WebTransport is answered 400 on that request and keeps its connection. H3_SETTINGS_ERROR would close it. | Keep the 400: such a peer is a plain HTTP/3 client, and other requests on the connection are answered 501 as before. | F9 (Q2-1) |
| Q2-Q13 | CI: run the WebTransport suite with TUnit's `--fail-on-unobserved-task-exceptions` (it passes with it). | Add the flag to the test step the owner adds for Q2-Q6. | N10 (Q2-1) |
| Q2-Q14 | The defaults of Q2-1 (see Q2-Q8) and the minimum budget of 256 KiB were chosen by the work package. | Keep them until the first measurement with real browsers (Q2-2). | Q2-1 |
| Q2-Q15 | The receive windows of QUIC (about 12.7 MiB per connection at the defaults) are outside the budget of this layer and cannot be set from `WebTransportListenerOptions`. | Expose stream and connection receive windows in the QUIC connection options and set smaller ones here (a WebTransport session needs little), then count them in the sizing table. | round 2 review (Q2-1) |
| Q2-Q16 | Deferred from the round 2 review: refuse `MaxConnections` before the TLS handshake (in the connection options callback), and refuse control characters other than NUL, CR and LF in request fields. | One issue each. | round 2 review N5, N6 |

## Work package Q2-1: hardening before internet exposure

Done in `wp/q2-1-hardening` (pull request 2; the status of each finding is in [webtransport-lift.md](webtransport-lift.md) sections 4 and 4.2). What follows is the scope the package was given.

Not part of the spike that preceded it. The ids Q2-Q1 to Q2-Q9 in the table above are questions; "Q2-1" here is the next work package of
the extraction plan, and the owner thread files its issues. The list and its order come from the round 1 Opus review
(`reviews/q2-0-opus.md` of the coordination board); the finding ids are those of
[webtransport-lift.md](webtransport-lift.md) section 4 and 4.1. Every item needs a failing-first test and the same review
loop as the generators.

Must fix before the library faces the internet, in this order:

| Order | Finding | What |
| --- | --- | --- |
| 1 | B1 | fixed in the spike (byte bound of the datagram queue, capsule length limit) |
| 2 | F10 | read deadlines through `TimeProvider`: first varint, HEADERS, the age of a buffered stream of an unknown session, the CONNECT stream before the session is accepted |
| 3 | N1 | no allocation at a claimed length for HEADERS and SETTINGS payloads: grow as bytes arrive, or a per-connection budget |
| 4 | F12 | `MaxConnections`, an enforced `MaxSessions` per connection, a cap of pending requests per connection (today two connections can take every global slot) |
| 5 | F18 | start the accept loop before the control stream is opened, and bound the wait for the control stream's credit |
| 6 | F9 | hold a request until the peer's SETTINGS arrive (with a deadline); refuse a peer without WebTransport and HTTP datagram settings |
| 7 | N2, N3 | fixed in the spike (CLOSE ends the session and data after it is H3_MESSAGE_ERROR; closing a critical stream is H3_CLOSED_CRITICAL_STREAM) |

Recommended in the same package: F14 and N10 (observe the fire-and-forget tasks, fault the connection on an unexpected
exception), F17 with the rest of N8 (immutable options, Q2-Q5), N4 (server GOAWAY identifier, MAX_PUSH_ID on a client), N5
(`:path`, `:authority`, `host`, repeated `origin` and `wt-available-protocols`), N6 (the chosen protocol is one of the offered
ones). N7, N8 (validation) and N9 are fixed in the spike.

Can wait: F8 (structured field parameters), F11 (the client's interim response cap; the server side is covered by the F10
deadline), F13 (a large unknown capsule closes the session), F15, F16 (`TimeProvider`, which F10 introduces anyway).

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
| Q2-Q8 | Deadlines and caps for the open findings F10 to F12 (per-stream read deadline, skipped-byte cap, connection and session counts): what are the defaults? | Named options with these defaults, read through `TimeProvider`: first-varint and HEADERS deadline 10 s, buffered-stream age 10 s, skipped bytes before HEADERS 64 KiB, interim responses 8, 1 024 connections and 100 sessions per connection. | findings F10 to F12 |
| Q2-Q9 | Upstream fuzzes these parsers (`fuzz/Meziantou.Framework.WebTransport.Fuzz`, 7 targets: QPACK decoder, Huffman, capsules, SETTINGS, varint, structured fields, frame reader, built on its own `Meziantou.Framework.Fuzzing` and SharpFuzz; one regression input, the prefixed-integer overflow, is already among our `QPack_Invalid` vectors). It was read, not lifted: it needs that fuzzing framework. | In the hardening package, write our own targets for the same seven parsers (round trip and "refuses with `Http3ProtocolException` only" properties, which the upstream targets show), seeded from the test vectors and the captures. | decision note section 5 |

## Work package Q2-1: hardening before internet exposure

Not part of this spike. The ids Q2-Q1 to Q2-Q9 in the table above are questions; "Q2-1" here is the next work package of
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

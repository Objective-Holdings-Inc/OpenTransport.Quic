# WebTransport lift (spike Q2-0)

Status: spike result. `src/OpenTransport.WebTransport` is the HTTP/3, QPACK, capsule and WebTransport layer of
`Meziantou.Framework.WebTransport` (MIT, commit `bfb923350dc1c0cebe1a622b899ac7c6458305a9`, 2026-12-01) retargeted
to this repository's `QuicConnection`, `QuicStream` and `QuicListener` and its datagram API. The decision to lift and
not to depend is in the owner thread's note `meziantou-webtransport-decision.md`; the licence entry is in
[THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md). Open questions are in [open-points.md](open-points.md) (Q2-Q1 and
following).

## 1. What was lifted

26 source files and 3 test files (3 661 lines with the header comments; the notices table lists each). The upstream
checkout was read and copied from only: it lives in the ignored `.scratch/upstream`, nothing in it was built or run.

| Group | Files | Treatment |
| --- | --- | --- |
| Parsers of network input | `Http3/VariableLengthInteger`, `Http3FrameReader`, `Http3FrameType`, `Http3ErrorCode`, `Http3SettingsIdentifier`, `Http3StreamType`, `Http3ProtocolException`, `Http3Settings`, `Capsule`, `StructuredFieldStrings`, `QPackField`, `QPackStaticTable`, `QPackDecoder`, `QPackEncoder`, `Huffman`, `Huffman.Table` | namespace, formatting; findings in section 4 |
| Connection | `Http3/Http3Connection` | retargeted; datagram members isolated here; headers no longer carry a length through the buffered-stream list |
| WebTransport | `WebTransportSession`, `WebTransportListener`, `WebTransportSessionRequest`, `WebTransportStream`, `WebTransportClientOptions`, `WebTransportListenerOptions`, `WebTransportException`, `WebTransportError`, `WebTransportCloseInfo` | retargeted; adapter gaps in section 2 |
| Tests | `Http3ProtocolTests`, `WebTransportSessionTests`, `LoopbackWebTransport` | ported from xunit to TUnit, loopback on `127.0.0.1` |

Not lifted: `Meziantou.Framework.MsQuic` (this repository's QUIC layer replaces it), the `Meziantou.NET.Sdk` setup, the
readme. Formatting: the new project is formatted with CSharpier like our own code (the lifted runtime trees keep their
upstream formatting only because they track a large upstream; this one is small and will diverge on purpose). The first
commit of every file is the upstream text plus the header, so `git log -p` shows each change.

Project settings: `net11.0`, `IsAotCompatible`, warnings as errors, `PublicAPI.*.txt`, `ImplicitUsings` on for this project
only (the lifted sources assume it).

## 2. Adapter gaps (QUIC surface differences) and what was done

`OpenTransport.Quic` is `System.Net.Quic`'s surface plus datagrams (D1), so the gaps are the places where the Meziantou
QUIC layer had more, or different, than that.

| Area | Meziantou | OpenTransport.Quic | What was done |
| --- | --- | --- | --- |
| Types | `MsQuicConnection/Stream/Listener/Exception`, `MsQuicStreamType`, `MsQuicAbortDirection` | `QuicConnection/QuicStream/QuicListener/QuicException`, `QuicStreamType`, `QuicAbortDirection` | renamed |
| Abort | `Abort(direction, long)` | `Abort(QuicAbortDirection, long)` | same shape; `WebTransportStream.Abort` takes the 32-bit WebTransport code and maps it |
| Error classification | `MsQuicException.Error` (`MsQuicError.StreamAborted`, `OperationAborted`, `StreamLimitReached`, `DatagramTooLarge`, `DatagramsNotEnabled`, `HostUnreachable`) and `ApplicationErrorCode` | `QuicException.QuicError` (`StreamAborted`, `OperationAborted`, `ConnectionAborted`, ...) and `ApplicationErrorCode` | `StreamAborted` and `OperationAborted` map one to one; `StreamLimitReached` does not exist (the stream open waits); datagram refusals are `InvalidOperationException` and `ArgumentOutOfRangeException` and are mapped to `WebTransportError.DatagramNotSent`; a name that does not resolve is a `SocketException` and a refused certificate an `AuthenticationException`, both now mapped to `WebTransportError.ConnectionFailed` |
| `OpenOutboundStreamAsync(type, waitUntilAvailable, ct)` | has the flag | always waits (as `System.Net.Quic`) | the `waitUntilAvailable` parameter is removed from `OpenBidirectionalStreamAsync` and `OpenUnidirectionalStreamAsync`; a non-waiting open needs a stream-capacity tracker over `StreamCapacityCallback` (open point Q2-Q3) |
| Datagram send | `Task SendDatagramAsync(ReadOnlyMemory<byte>, ct)`, completes when sent | `void SendDatagram(ReadOnlySpan<byte>, options)`, fire and forget (datagram-api.md section 5, S1) | `WebTransportSession.SendDatagram(ReadOnlySpan<byte>)`; the prefix is built in a pooled buffer; no outcome (open point Q2-Q1) |
| Datagram receive | `ValueTask<byte[]> ReceiveDatagramAsync(ct)` | `ValueTask<int> ReceiveDatagramAsync(Memory<byte>, ct)`, queue of 128, `DatagramMaxReceiveLength` | one 65 535 byte buffer per connection, a copy per datagram into the session's bounded queue (1 024 by default, oldest dropped) |
| Datagram capability | `EnableDatagrams`, `IsDatagramSendEnabled`, `MaxDatagramSendSize` | `DatagramReceiveEnabled`, `DatagramSendEnabled`, `DatagramMaxSendLength` | renamed; the lifted tests no longer poll `MaxDatagramSize` because the QUIC layer guarantees the capability when connect and accept return (datagram-api.md section 3.3) |
| Receive queue option | `ReceivedDatagramQueueCapacity` on the connection | fixed 128 in the QUIC layer | the option remains and now sizes the per-session queue only |
| Congestion control | `CongestionControlAlgorithm` | none (not in `System.Net.Quic`) | the option is removed from the client and listener options |
| Default error codes | `DefaultStreamErrorCode`, `DefaultCloseErrorCode` | same, required | same values (`WT_SESSION_GONE` and `H3_NO_ERROR`) |
| Idle timeout, stream limits, keep-alive | `IdleTimeout`, `MaxInbound*Streams`, `KeepAliveInterval` | same | copied onto the QUIC connection options; WebTransport keep-alive defaults to `Timeout.InfiniteTimeSpan` (never send; Q2-Q37) |
| Closed task | `connection.Closed` | none | `Http3Connection.Closed` completes when the inbound stream loop ends |
| Statistics | `GetStatistics()` | none | `WebTransportSession.GetConnectionStatistics` removed |
| Stream priority | `int Priority` 0 to 65 535 | `byte Priority` | `WebTransportStream.Priority` is a `byte` |
| `BytesRead`, `BytesWritten` | on the QUIC stream | none | counted in `WebTransportStream`; the stream header is not counted, so the header length no longer travels from the connection to the stream |
| Certificate pinning | `RemoteCertificateValidationCallback` in the client options | same callback in `SslClientAuthenticationOptions` | unchanged; the 14-day rule of the browsers stays in `WebTransportSession` |
| Listener connection options | callback `(hello, ct)` | callback `(connection, hello, ct)`, `ApplicationProtocols` in the options | adapted |

The datagram calls of the connection (`SendDatagram`, `DatagramMaxSendLength`, `ReceiveDatagramAsync`) are used in
`Http3Connection.cs` only, and the option that switches datagram receive on is set in two places
(`WebTransportListener.ListenAsync`, `WebTransportSession.ConnectAsync`): that is the whole migration diff to a future
`System.Net.Quic` datagram API (datagram-api.md section 7).

Public API that still names a QUIC type: `WebTransportStream.Type` (`QuicStreamType`) and `WebTransportStream.Abort`
(`QuicAbortDirection`), as upstream named the MsQuic types. Open point Q2-Q4.

## 3. Test results

Linux x64, msquic from the system package, `tests/OpenTransport.WebTransport.Tests` (TUnit; 86 test cases at the first head, 260 after Q2-1, 281 after its round 2).

| Run | Result |
| --- | --- |
| Ported loopback tests against our QUIC (11 session tests) and the ported protocol cases (varint, Huffman, QPACK, error-code mapping, structured fields, capsules, SETTINGS) | all pass, on the first run that could build |
| Capture replay (6 captured clients, plus 2 gap tests) | all pass (section 5) |
| Hardening tests before the fixes | 24 of 86 fail, exactly the hardening tests: 5 GOAWAY and duplicate QPACK stream cases time out at 10 s (no close), 13 malformed-field cases time out (the request reaches the application; the uppercase-name case already passed), the request and stream pending limits, the truncated capsule, the outgoing field checks and the encoder check fail |
| After the fixes | 86 of 86 pass in 3 s |
| Q2-1 (hardening) | 260 tests in the WebTransport suite (the 114 of the spike, 146 new: deadlines, claimed length, caps, control stream credit, request gate, GOAWAY and push frames, request validation, protocol selection, background tasks, structured fields and capsules, skipped frames, clock and counters, 9 fuzz tests of 2,000 mutations, 3 option tests); 260 of 260 pass, twice in a row, with `--fail-on-unobserved-task-exceptions`, in about 8 s. The functional suite of the QUIC layer is unchanged: 483 tests, 478 passed, 5 skipped. Of the 128 tests committed before their fix (the commit messages give the count per commit), 100 failed against the head they were written on; the rest are controls that keep valid input valid |
| Q2-2 (draft matrix) | 480 tests in the WebTransport suite (the 281 of Q2-1, adjusted where the SETTINGS content or order changed and one expected-gap test removed, and 199 new cases: `DraftMatrixTests` 16, `DraftProfileTests` 40, `DraftNegativeTests` 40, `DraftPairTests` 78 of which 49 are the pairs of one offered and one served line, `DraftDefaultTests` 6, `DraftKitTests` 19); 480 of 480 pass, twice in a row, with `--fail-on-unobserved-task-exceptions`, in about 30 s. Round 1 of the review (head `f9da601`) had 454. QUIC-layer source is unchanged, so the functional suite was not run. `tests/AotSmoke.WebTransport` and `tests/BrowserInterop.Server` publish with `PublishAot` with 0 warnings; the smoke program prints its three `OK:` lines. Headless Chrome 158 against the AOT kit on loopback: PASS, and FAIL (not a stuck title) for a malformed certificate hash ([runbook](../runbooks/browser-interop.md)) |

The loopback tests need no polling: `MaxDatagramSize` is positive on both sides when connect and accept return, which is the
guarantee of datagram-api.md section 3.3 (the upstream tests waited for it in a loop).

Two defects of the first version of the tests are worth keeping in mind for the next package: the QUIC stream type
`0x54` and the signal `0x41` are above 63 and need a two-byte variable-length integer (a raw client that writes them as one
byte is read as a different type), and a client that allows no unidirectional streams stalls the server (finding F18).

## 4. Security read of the lifted parsers

Method: read every lifted file that touches network input end to end against RFC 9114, 9204, 9297, 9000 section 16 and
RFC 9651, looking for claimed-length allocations, unbounded loops and queues, missing refusals, integer overflow and
off-by-one at buffer ends. Result: the primitives (varint, prefixed integer, Huffman, capsule framing, SETTINGS parse,
frame reader) are tight; the gaps are in the connection and listener state machines. Fixed items have a failing-first
test in `ListenerHardeningTests` or `Http3ProtocolTests`.

Checked and sound, no finding: varint decode (length from the first byte, bounds checked before every read, 62-bit
maximum); `Http3FrameReader.ReadPayloadAsync` (length checked against the caller's cap, 64 KiB, before the allocation; the
allocation was at the claimed length, before the bytes arrived: finding N1, fixed in Q2-1, the payload grows as bytes arrive);
`QPackDecoder.ReadPrefixedInteger` (shift and sum checked before the add); string literal lengths (checked against the
remaining input); static table indexes; dynamic table references of every kind (required insert count, indexed, name
reference, post-base) refused; `Huffman.Decode` (EOS, padding longer than 7 bits, padding that is not ones); a
capsule length cap (`MaxCapsuleSize`, 64 KiB) that bounds the parse buffer to one capsule plus one 16 KiB chunk, and
nothing more: what the session retains is bounded separately (the datagram queue, finding B1);
duplicate, reserved HTTP/2 and Boolean-valued SETTINGS; reserved HTTP/2 frame types; frames before SETTINGS and SETTINGS,
DATA, HEADERS and PUSH_PROMISE on the control stream; a second control stream; push streams; the datagram prefix
(`quarterStreamId * 4` cannot overflow, a bad prefix closes the connection with H3_DATAGRAM_ERROR); the session
identifier check (`id & 3 == 0`); the bounded buffer for streams of a session that is not known yet (32) and the bounded
set of closed session ids (1 024).

| # | Where | Scenario | Fix | State |
| --- | --- | --- | --- | --- |
| F1 | `WebTransportListener` (request queue) | `Channel.CreateUnbounded<WebTransportSessionRequest>`: a peer opens CONNECT requests (up to the stream limit per connection, any number of connections) while the application does not accept them, and the listener holds them for ever | bounded by `WebTransportListenerOptions.MaxPendingRequests` (128); a request that finds the queue full is answered 503 (the code path already existed for a disposed listener) | fixed |
| F2 | `WebTransportSession` (`_incomingStreams`) | `Channel.CreateUnbounded<WebTransportStream>`: a peer opens WebTransport streams the application does not accept | bounded by `MaxPendingIncomingStreams` (100) on both option types; a stream that finds the queue full is reset with WT_SESSION_GONE (the code path already existed for a closed session) | fixed |
| F3 | `Http3Connection.HandleInboundStreamAsync` | a second QPACK encoder or decoder stream is read and held (`keepStream`) instead of refused (RFC 9204 section 4.2: H3_STREAM_CREATION_ERROR); a peer pins one stream and one task per stream up to the unidirectional limit | duplicate refused, connection closed with H3_STREAM_CREATION_ERROR | fixed |
| F4 | `Http3Connection.ReadControlStreamAsync` | GOAWAY payload is read up to 8 bytes and ignored: an empty payload, trailing bytes, or an identifier that grows (RFC 9114 sections 5.2 and 7.2.6) are accepted | payload must be exactly one varint (H3_FRAME_ERROR), identifiers may not increase (H3_ID_ERROR) | fixed |
| F5 | `WebTransportListener.HandleRequestAsync`, `WebTransportSession.ConnectAsync` | field validation covers uppercase names and pseudo-header order only: names with spaces, colons or other non-token characters, values with NUL, CR or LF or with leading or trailing whitespace, and connection-specific fields (`connection`, `keep-alive`, `proxy-connection`, `transfer-encoding`, `upgrade`, `te` other than `trailers`) reach the application; the same text goes out unchecked in `AcceptAsync` and `RejectAsync` headers and in the client's `Headers` (RFC 9114 sections 4.2 and 10.3) | `Http3FieldValidation`: a malformed request is H3_MESSAGE_ERROR on its stream, a malformed response is a protocol error, outgoing fields throw `ArgumentException` before anything is sent | fixed |
| F6 | `WebTransportSession.ReadConnectStreamAsync` | the CONNECT stream ends inside a capsule: the partial capsule is dropped and the session closes as if cleanly (RFC 9297 section 3.3) | a stream that ends with buffered capsule bytes is H3_MESSAGE_ERROR and the session faults with `WebTransportError.ProtocolError` | fixed for "ends inside a capsule"; data after CLOSE is N2 (round 2, fixed) |
| F7 | `QPackEncoder.WriteString` | `Encoding.Latin1.GetBytes` replaces characters above U+00FF by `?` silently: a value is changed on the wire | refused with `ArgumentException` | fixed |
| F8 | `StructuredFieldStrings.SkipParameters` | parameters after a member are skipped up to the next comma without being parsed, so `"a";;;==` is accepted as `a` (RFC 9651 section 4.2) | strict parameter grammar (RFC 9651 section 4.2.3.2): a key of lowercase letters, digits and `_ - . *`, an optional bare item (integer, decimal, string, token, byte sequence, boolean, date, display string); a field that breaks it is parsed as absent: the list of protocols is empty, and a client refuses a response whose `wt-protocol` does not parse | fixed in Q2-1 (`F8F13Tests`, `ProtocolSelectionTests`) |
| F9 | `WebTransportListener.HandleRequestAsync` | the request is handed to the application before the peer's SETTINGS arrived (draft-matrix section 6, rule 5), and without checking that the peer's SETTINGS enable WebTransport | `Http3Connection` reads the HEADERS of a request and waits for the peer's SETTINGS before the listener sees it (the wait ends with the SETTINGS or the connection; the SETTINGS deadline closes a peer that never sends them with H3_MISSING_SETTINGS); a CONNECT of a peer whose SETTINGS say no HTTP datagrams or no WebTransport setting is answered 400. The draft-02 reply header and `webtransport-h3` were done in Q2-2 (section 5) | fixed in Q2-1 (`RequestGateTests`, `CaptureReplayTests.ARequestIsHeldUntilTheSettingsOfTheCapturedClientArrive` for the six captures) |
| F10 | `Http3Connection` (every inbound stream) | no deadline: a stream that sends part of its first varint, or a request stream that never finishes HEADERS, holds a task and a QUIC stream for the life of the connection; the buffered streams of an unknown session (32) have no age limit either | `ReadDeadline` on a `TimeProvider`: `StreamPrefaceTimeout` (stream type, session id, request HEADERS), `BufferedStreamTimeout` (a stream of an unknown session), `SettingsTimeout` (control stream and SETTINGS), `CapsuleReadTimeout` (a frame header or a capsule left half-read on a CONNECT stream; an idle stream has none); the answer is a stream reset with H3_REQUEST_INCOMPLETE, H3_STREAM_CREATION_ERROR or WT_BUFFERED_STREAM_REJECTED, H3_MISSING_SETTINGS on the connection, H3_MESSAGE_ERROR on the CONNECT stream | fixed in Q2-1 (`DeadlineTests`, `ReadDeadlineTests`); a CONNECT request that waits in the queue of the listener has no deadline of its own, see open point Q2-Q11 |
| F11 | `Http3Connection.ReadHeadersAsync`, `ReadControlStreamAsync`, `WebTransportSession.ReadConnectStreamAsync` | unknown frames are skipped without a cap on the number or total size (a peer sends 0-length frames or one 2^62 byte frame for ever, bounded only by its own bandwidth and by the idle timeout); `WebTransportSession.ConnectAsync` accepts any number of 1xx responses | unknown frames before a HEADERS frame may total `Http3Connection.MaxSkippedFrameBytes` (a field section, 64 KiB, each frame counting 8 bytes of header); control frames after SETTINGS on the peer control stream, and unknown frames, empty DATA frames, unknown capsules, or repeated DRAIN capsules on a CONNECT stream, are bounded by a `FrameRateBudget` token bucket (64 KiB burst, 2 KiB/s refill from `TimeProvider`, 8 bytes per header) and then are H3_EXCESSIVE_LOAD; HEADERS and other non-DATA known frames on an open CONNECT stream close the connection with H3_FRAME_UNEXPECTED (RFC 9114 section 4.4), truncated frames on a CONNECT stream close with H3_FRAME_ERROR (RFC 9114 section 7.1), and frame type 0x41 outside the start of a request stream closes with H3_FRAME_ERROR (H3_FRAME_UNEXPECTED on draft 17); a client skips at most 8 interim responses | fixed in Q2-1 and #65 (`SkippedFrameTests`) |
| F12 | `WebTransportListener` | no limit on the number of connections or sessions per listener (the QUIC `ListenBacklog` and stream limits bound each connection only) | `MaxConnections` (H3_EXCESSIVE_LOAD on the connection), `MaxSessionsPerConnection` (the value advertised, enforced: 503), `MaxPendingRequestsPerConnection` (503), `MaxStreamsPerSession` (H3_EXCESSIVE_LOAD on the stream), `MaxConnectionMemory` (the budget of N1: frames, waiting requests, datagrams, capsules; a datagram is dropped, a request is answered 503, a frame closes the connection with H3_EXCESSIVE_LOAD) | fixed in Q2-1 (`CapTests`, `ClaimedLengthTests`) |
| F13 | `Capsule.ReadCapsules` caller | an unknown capsule larger than 64 KiB closes the session (ExcessiveLoad) where RFC 9297 section 3.2 says to skip unknown capsules; safe but not interoperable with a peer that sends large grease capsules | `Capsule.ReadCapsules` reads only the header of a capsule whose type is not DATAGRAM, CLOSE or DRAIN and counts the bytes to skip, across chunks and DATA frames; nothing of it is buffered | fixed in Q2-1 (`F8F13Tests`) |
| F14 | `Http3Connection` fire-and-forget tasks (`_ = AcceptStreamsAsync()`, `_ = HandleInboundStreamAsync(...)`) | catch lists are specific, but an exception outside them (for example `InvalidOperationException` from a closed stream) becomes an unobserved task exception and the stream is leaked until the connection ends | `Http3Connection.Observe` observes every task nobody awaits (the end of a connection or a stream is counted as dropped, anything else is counted, kept as the close reason and answered with H3_INTERNAL_ERROR); the listener observes its accept loop and reports an unexpected end through `AcceptAsync`; `Closed` of a failed session is observed where it is faulted | fixed in Q2-1 (`BackgroundTaskTests`; the whole suite passes with `--fail-on-unobserved-task-exceptions`) |
| F15 | `WebTransportSession`, `WebTransportListener`, `Http3Connection` | best-effort close paths catch `QuicException`, `ObjectDisposedException`, `InvalidOperationException` and `TimeoutException` and drop them (`CloseAsync`, `CompleteConnectStreamAsync`, `RejectAsync`, `Http3Connection.CloseAsync`); each is a specific catch where the peer is gone, none hides a failure of the caller's request, but none logs | every catch that drops the end of a peer counts it on `opentransport.webtransport.dropped_exceptions` (tag `operation`); the catches stay specific | fixed in Q2-1 (`ClockAndCounterTests`, one site; the others are the same line) |
| F16 | `WebTransportSession.IsCertificateHashAllowed`, `CloseTimeout` | `DateTime.UtcNow` and `Task.WaitAsync(TimeSpan)` read the system clock directly | `TimeProvider` of the options: the validity of a pinned certificate, the CLOSE wait, every deadline | fixed in Q2-1 (`ClockAndCounterTests`, `DeadlineTests`) |
| F17 | `WebTransportListenerOptions`, `WebTransportClientOptions` | mutable option classes read after the call starts; negative or oversized limits reach the QUIC layer unvalidated | every option is copied into `Http3Limits` (and the datagram and stream sizes) when the listener starts or the client connects, validated there, and not read again | partly fixed in Q2-1 (`ClockAndCounterTests.AChangeToTheOptionsAfterListenAsyncIsIgnored`); the option classes stay mutable: open, Q2-Q5 |
| F18 | `Http3Connection.StartAsync` | the control stream is opened (and awaited) before the accept loop starts, so a peer that grants no unidirectional stream credit leaves the server connection without a reader: no request on it is processed until the idle timeout (found when the raw test client first allowed no streams: a test timed out) | the accept loop and the datagram loop start before the control stream is opened, and the wait for the credit has the `SettingsTimeout`: H3_STREAM_CREATION_ERROR on the connection (server), `ConnectAsync` fails (client) | fixed in Q2-1 (`ControlStreamTests`) |
| F19 | `WebTransportListener.AcceptConnectionsAsync` | found in Q2-1: `QuicListener.AcceptConnectionAsync` throws the failure of one handshake (a client that refuses the certificate, a transport error) and the accept loop ended with it, so the listener served nobody afterwards and the exception was unobserved | a failed handshake is counted as dropped and the loop serves the next connection | fixed in Q2-1 (`BackgroundTaskTests.AFailedHandshakeDoesNotEndTheAcceptLoopOfTheListener`) |

### 4.1 Round 2: the Opus review of the first head

The review of the first head (`7854bb5`) found one blocker and eleven smaller items. The ledger is
`reviews/q2-0-opus.md` of the coordination board and is also on the pull request. Each fixed item has a failing-first test in
`SessionHardeningTests`; commit `6626e2e` holds the tests and the fix commit follows it.

| # | Where | Scenario | Fix | State |
| --- | --- | --- | --- | --- |
| B1 | `WebTransportSession` datagram queue | DATAGRAM capsules of 65,536 bytes: the queue kept 1,024 entries, 64 MiB per session, 6.4 GiB per connection (the capsule cap bounds the parse buffer, not what the session retains) | the queue is bounded in bytes too (`ReceivedDatagramQueueMaxBytes`, default 1 MiB, oldest dropped first) and a payload longer than `Http3Connection.MaxDatagramLength` (1,500, the largest packet msquic sends) is dropped on the capsule path and dropped by the QUIC layer (`DatagramMaxReceiveLength`, counted on its `receive_dropped` meter) | fixed |
| N1 | `Http3FrameReader.ReadPayloadAsync` | HEADERS and SETTINGS payloads are allocated at the claimed length (up to 64 KiB) before a byte arrives: 5 bytes pin 80 KiB | grow as bytes arrive, or a per-connection budget, together with the read deadlines (F10) | fixed in Q2-1 (`ClaimedLengthTests`, `ParserFuzzTests`) |
| N2 | `WebTransportSession.ReadConnectStreamAsync` | data after a CLOSE capsule was accepted and the session stayed open until the stream ended | the session ends when CLOSE is received; any further capsule or byte resets the CONNECT stream with H3_MESSAGE_ERROR (and `Closed` still reports the close) | fixed |
| N3 | `Http3Connection.HandleInboundStreamAsync` | a FIN of a QPACK stream and a reset of a QPACK or the control stream were swallowed | H3_CLOSED_CRITICAL_STREAM closes the connection (not when the stream ends because this endpoint is shutting down) | fixed |
| N4 | `Http3Connection.ReadControlStreamAsync` | a server GOAWAY whose identifier is not a client bidirectional stream, and MAX_PUSH_ID received by a client, are accepted (client side only) | H3_ID_ERROR and H3_FRAME_UNEXPECTED | fixed in Q2-1 (`GoAwayAndPushTests`); the library never sends GOAWAY (no graceful shutdown call): open, Q2-Q10 |
| N5 | `WebTransportListener.HandleRequestAsync` | `:path` without a leading `/`, no `:authority` syntax or `host` comparison, a repeated `origin` or `wt-available-protocols` | refuse as malformed | fixed in Q2-1 (`RequestValidationTests`) |
| N6 | `WebTransportSessionRequest.AcceptAsync`, `WebTransportSession.ConnectAsync` | the chosen protocol is not checked against the offered ones, on either side | `ArgumentException` on the server, a protocol error on the client | fixed in Q2-1 (`ProtocolSelectionTests`) |
| N7 | `WebTransportSession.SendDatagram` | the pooled buffer that held the payload went back to the pool uncleared | returned with `clearArray: true` | fixed |
| N8 | `WebTransportSession.ConnectAsync`, `WebTransportListener.ListenAsync` | options were checked after the handshake or not at all: `MaxPendingIncomingStreams` of 0, certificate hashes of the wrong length, null or empty protocols, headers | validated before anything is sent: stream and queue limits in range (`MaxIncomingStreams` of 0 is refused by the client and the listener), `IdleTimeout` zero (the QUIC default), positive or `Timeout.InfiniteTimeSpan` and no other negative value, at most 32 protocols of 1 to 256 characters, 32-byte hashes, header names and values by the field rules, no `wt-available-protocols` header, request fields at most 64 KiB | fixed (immutability stays open: Q2-Q5) |
| N9 | `Capsule.DecodeClose` | an invalid UTF-8 reason closed with H3_GENERAL_PROTOCOL_ERROR (0x101) | H3_MESSAGE_ERROR (0x10E), as the other malformed capsules | fixed |
| N10 | `Http3Connection` fire-and-forget tasks, `WebTransportListener` 503 path | exceptions outside the catch lists go unobserved (no peer input reaches them) | observe the tasks and fault the connection | fixed in Q2-1 (`BackgroundTaskTests`) |
| N11 | this document | claimed that the capsule length cap bounds the buffer ("bounded") and that the claimed-length allocation is sound | the "checked and sound" paragraph above says what the cap does and does not bound | fixed |

### 4.2 Q2-1: hardening before internet exposure

Work package Q2-1 (branch `wp/q2-1-hardening`) fixes the findings above in the order of the review, each with a failing-first
test (the tests are committed before the fix, and the commit message says how many of them fail against that head). The
rules that came out of it:

**Limits.** Every deadline and cap is a named option with validation, copied into `Http3Limits` when the listener starts or the
client connects (so the options object is not read again, finding F17), and the defaults are the ones of open point Q2-Q8 where
it had one:

| Option | Default | What happens at the limit |
| --- | --- | --- |
| `StreamPrefaceTimeout` | 10 s | the stream type, the session id of a WebTransport stream, or the request HEADERS did not arrive: the stream is reset with H3_REQUEST_INCOMPLETE (bidirectional) or H3_STREAM_CREATION_ERROR (unidirectional); a client gives the rest of the response HEADERS this time once the first byte arrived |
| `BufferedStreamTimeout` | 10 s | a WebTransport stream of a session that is not known yet: reset with WT_BUFFERED_STREAM_REJECTED |
| `SettingsTimeout` | 10 s | the control stream and SETTINGS of the peer, from the start of the connection: H3_MISSING_SETTINGS on the connection; also the wait of this endpoint for the stream credit to open its own control stream: H3_STREAM_CREATION_ERROR (server), `ConnectAsync` fails (client) |
| `CapsuleReadTimeout` | 10 s | a frame header or a capsule left half-read on a CONNECT stream: the stream is aborted with H3_MESSAGE_ERROR and the session faults with `ProtocolError`; an idle stream has no deadline, a header that arrived whole arms none, and a capsule that is being skipped (unknown type, or a DATAGRAM above 1,500 bytes) has none either, because nothing of it is held beyond the charged reader; a header that arrives in pieces inside a pending capsule keeps the deadline of the capsule |
| `MaxConnections` | 256 | the connection is closed with H3_EXCESSIVE_LOAD |
| `MaxConnectionsPerAddress` | 0 (no limit) | the connection is closed with H3_EXCESSIVE_LOAD; off by default because clients share addresses, a lever against one host and against whoever shares its address |
| `MaxHandshakesPerAddress` | 16 (0 is no limit) | the ClientHello is refused before the TLS handshake goes on (the peer sees the TLS alert user_canceled) and counted in `opentransport.webtransport.refusals` with the reason `handshakes-per-address`; counts only the handshakes in progress of one host, not its connections; spoof-safe only against off-path spoofers and only with the `OpenTransport.Quic.AlwaysRetry` switch on (its default); one malicious client behind a shared address can hold the 16 places of that address, and behind a reverse proxy that is the only way to the listener it is sized above the proxy's concurrent handshakes or 0 (a balancer that spreads one client over instances or ports, NAT64 and similar translators need it at 0; section 4.4, "Behind a reverse proxy") |
| `NoSessionTimeout` | 30 s | a connection that has no session and no request waiting for this long is closed with H3_NO_ERROR (QUIC PINGs do not keep it alive); the decision is taken under the lock that reserves a request, so a request that arrives meanwhile is answered 503 and is not lost in the close |
| `MaxSessionsPerConnection` | 100 | the value of `SETTINGS_WEBTRANSPORT_MAX_SESSIONS`, enforced: the request is answered 503 |
| `MaxPendingRequestsPerConnection` | 16 | 503 (so a few connections cannot take every slot of `MaxPendingRequests`) |
| `MaxStreamsPerSession` | 100 | the stream is reset with H3_EXCESSIVE_LOAD |
| `MaxConnectionMemory` | 8 MiB (at least 256 KiB) | see below |
| `TimeProvider` | `TimeProvider.System` | every deadline, the validity window of a pinned certificate, the CLOSE wait |

**Budget.** `ByteBudget` counts what a connection holds for its peer, and what it counts is the memory, not the bytes that
arrived: the buffer of every frame reader (it starts at 512 bytes and doubles while the peer keeps it full, up to 16 KiB), the
payload of a frame while it arrives (it starts at 256 bytes and doubles up to the claimed length, which is capped by the field
section size, and by 4 KiB for SETTINGS), the decoded fields of a request from the moment its HEADERS frame is read until the
application has taken or refused it (2 bytes a character and 64 bytes a field, so a request held for the SETTINGS counts too, and
it is one of `MaxPendingRequestsPerConnection`), the datagrams queued by the sessions (the payload and 48 bytes for the entry, at
most half of the budget, so a flood of them is dropped and never keeps a frame from fitting), and the capacity of the buffer in
which the capsule of a CONNECT stream is assembled (an empty buffer gives its array back). A DATAGRAM capsule longer than a QUIC
datagram (1,500 bytes) is skipped by its length, like a capsule of a type nobody defines, so the largest capsule that is buffered is
a CLOSE of about 1 KiB. A reservation that does not fit is a refusal by kind: a datagram is dropped, a request is answered 503, a
frame that arrives on a request or control stream closes the connection with H3_EXCESSIVE_LOAD, and on a CONNECT stream it resets
only that stream (the session ends). The five bytes `01 80 01 00 00` on each of 100 streams hold 77 KB (they pinned 8 MiB), and the
datagram receive buffer of a connection is 1,508 bytes (it was 64 KiB). The two QPACK streams are read with a 256 byte buffer.

**How a deadline aborts.** The deadline is a timer on the `TimeProvider` whose callback aborts the stream with the code that names
the failure; the pending read then throws. It does not cancel the read: a cancelled QUIC read aborts the stream with the default
stream error code before another can be set, so the peer would see WT_SESSION_GONE instead of the named error. A deadline ends in
exactly one way (it expires and runs its callback, or its owner disposes it and it never runs), so a stream that was handed on is
never reset by a deadline that ran out a moment later (`ReadDeadlineTests`).

**Unexpected exceptions.** `Http3Connection.Observe` is the one place that observes a task nobody awaits: the end of a connection
or a stream is counted on `opentransport.webtransport.dropped_exceptions`, anything else on `unexpected_exceptions`, kept as
the close reason and answered with H3_INTERNAL_ERROR; a failure while the connection is already closing is only counted. The
whole WebTransport suite passes with TUnit's `--fail-on-unobserved-task-exceptions`.

**Deviations and what is left.**

- A CONNECT request that waits in the queue of the listener has no read deadline: nothing reads its stream before the application
  accepts it, and its place in the queue and its bytes are bounded by `MaxPendingRequestsPerConnection` and the budget (open point
  Q2-Q11 asks for the slot to be freed when the client resets the stream).
- A peer whose SETTINGS do not enable WebTransport gets a 400 and keeps its connection (H3_SETTINGS_ERROR would close it); open
  point Q2-Q12.
- The library never sends GOAWAY: it has no graceful shutdown call (open point Q2-Q10). What it receives is checked on both sides
  (N4).
- The option classes are still mutable (open point Q2-Q5).
- `CloseTimeout` (5 s) is not an option; it runs on the `TimeProvider` of the options. Its test (issue OpenTransport.Quic-archive#6,
  `DeadlineTests.ACloseThePeerCannotReceiveEndsAfterTheCloseTimeout`) holds the acknowledgement of the FIN back with a client whose
  request stream allows 128 bytes and which reads nothing more, so a CLOSE capsule with a reason of 1,024 bytes cannot arrive.
- `CloseAsync` of a session that owns its connection (a client session) closes the connection only after the peer has closed or
  reset the CONNECT stream, or after `CloseTimeout` in all (issue #39). An acknowledgement of the capsule says that the transport of
  the peer has it, not that the session of the peer has read it; a connection closed in between can reach the peer first, which then
  reports the connection error and not the code and the reason. The draft (draft-ietf-webtrans-http3-14, section 6, "Session
  Termination": "SHOULD wait until all CONNECT streams have been closed by the peer before sending the CONNECTION_CLOSE") asks for
  the wait. A cancelled call stops the wait and still closes the connection (issue #42): the session is terminated by then and
  owns the connection, and nothing else would close it before `DisposeAsync`. Test:
  `CloseOrderingTests.ACancelledCloseStillClosesTheConnectionTheSessionOwns`. A peer that closes the
  connection at once after its capsule is still not covered on the receiving side: the code and the reason are best effort then, as
  the draft says (a throwaway test peer that closed the connection once its FIN was acknowledged lost the capsule in 1 of 301 runs
  on a local host; that test is not kept). A reset of the CONNECT stream by the peer ends the wait like a close. Tests:
  `CloseOrderingTests`.
- **Disposing a session does not wait for the peer for ever (issue #59).** Disposing a QUIC stream that is not finished completes its
  write side gracefully (the data it still holds, then the end of the stream) and waits for the end of everything, and the peer
  decides whether that ever comes: a peer whose transport goes silent, or a browser that closed its session and keeps the CONNECT
  stream open (found by a live Chrome run: the host printed `closed none` and its process hung in `DisposeAsync`). The disposal of
  the CONNECT stream (`Http3Connection.DisposeStreamAsync`) is therefore waited for for `CloseTimeout` at most, the time `CloseAsync`
  already waits for the peer; after that the disposal goes on in the background, observed, and is counted
  (`dispose-stream-timeout`); what ends it is the acknowledgement of the peer or the end of the connection. The disposal of a
  `WebTransportStream` and of a stream `OpenStreamAsync` fails to register use the same bound. The write lock of the CONNECT stream
  is not disposed any more: disposing a `SemaphoreSlim` does not complete its waiters, so a writer that still queued for it (a
  `DrainAsync`, the end of the stream) waited for ever (a second defect, found by the test below); such a writer fails with
  `ObjectDisposedException` once the session is disposed, and with the close exception once it is closed. Considered and not done:
  aborting the stream with H3_NO_ERROR before disposing it, which might release it sooner for a peer whose transport still answers
  (not measured); the five tests pass in three runs without the abort, so no test shows a case that needs it, and the Chrome case
  itself was not reproduced here (a browser is not in the test lab); it is a candidate for when a repro exists. Tests:
  `ConnectStreamDisposalTests`: writers queued behind a write that cannot finish (the peer allows 16 KiB on the CONNECT stream and
  reads none of it: red on main through the write lock), a peer whose transport goes silent through `UdpRelay` (red without the
  bound), the application's disposal of a `WebTransportStream` of such a peer (red with `WebTransportStream` as on main), and two
  guards for the close of a peer (with and without the end of its stream), which pass on main too.

### 4.3 Q2-1 round 2: the Opus review of `7c88099`

The ledger is `reviews/q2-1-opus.md` of the coordination board. Each fixed item has its tests before its fix.

| # | Where | Scenario | Fix | State |
| --- | --- | --- | --- | --- |
| B1a | `WebTransportSession.ReadConnectStreamAsync` | one DATAGRAM capsule of 65,536 bytes per session grew the assembly list to 128 KiB, kept for the life of the session and charged only by its count: 12.5 MiB per connection that the budget did not see | a DATAGRAM capsule above 1,500 bytes is skipped by its length and never buffered, the largest buffered capsule is 2 KiB, the buffer is charged for its capacity and gives its array back when empty | fixed (`BudgetCompletenessTests`) |
| B1b | `Http3Connection.HandleInboundStreamAsync` | the decoded fields of a request held for the SETTINGS were not charged, and the held requests had no count cap: about 13 to 20 MiB per connection for up to 10 s | charged from the HEADERS frame on (2 bytes a character, 64 a field), counted in `MaxPendingRequestsPerConnection`, refused with 503 | fixed |
| B1c | listener, datagram queue, QPACK streams | `PendingBytes` counted characters, no limit on the number of protocols, no entry overhead per queued datagram, two 128 KiB copy buffers per connection | bytes as above, 32 protocols of at most 256 characters (more is malformed), 48 bytes per queued datagram, a 256 byte read buffer | fixed |
| B2 | `WebTransportListener.AcceptConnectionsAsync` | a handshake that failed with a `SocketException`, an `OperationCanceledException` or an `ObjectDisposedException` ended the loop | the loop ends only when the listener is disposed; every other exception is the outcome of one handshake: counted (tag: the type name), and the loop takes the next one at once (a pause after failures was tried and removed: each failed handshake holds a place of the 512 of the QUIC backlog until it is taken, so slowing the loop let 100 failures delay a good client by 8 s and 300 refuse it; the loop cannot spin, the accept waits while the queue is empty) | fixed (`AcceptLoopTests`, with a wire test of 300 failed handshakes; the ICMP unreachable that would produce the `SocketException` on the wire was not driven, the exception is injected at the accept) |
| N1 | listener | one host holding every place of `MaxConnections` with connections that send only PINGs | `NoSessionTimeout`, `MaxConnectionsPerAddress` | fixed (`ConnectionLockoutTests`) |
| N2 | `ReadConnectStreamAsync` | the deadline of a pending capsule was replaced, and left armed, by the one of a split frame header | the header reuses it | fixed (`DeadlineTests`) |
| N3 | `ServeConnectionAsync`, `AcceptStreamsAsync` | the place of a connection and `Closed` were not released on every path | `finally` in both | fixed (no peer input reaches it; not tested) |
| N4 | `HandleInboundStreamAsync` | the token and the deadline were taken outside the `try` | inside it | fixed (not tested: it needs a stream accepted during the dispose) |
| N5 | listener | `MaxConnections` is enforced after the TLS handshake | refuse in the connection options callback | fixed with issue OpenTransport.Quic-archive#3 (`HandshakeAdmissionTests`), section 4.4 |
| N6 | `Http3FieldValidation` | control characters other than NUL, CR and LF reach the application; `%00` in a host name | refuse them: a field value holds no control character but the tab (RFC 9110 section 5.5), a host no percent-encoded control byte; on requests, responses and the fields an application adds. The bytes 0x80 to 0x9F (C1 controls) are obs-text in RFC 9110 and are accepted; 0x9B is an escape (CSI) on a terminal that reads 8-bit controls, so a host that writes field values to a terminal or a log must escape them itself (the browser kit does: `LogText`) | fixed with issue OpenTransport.Quic-archive#6 (`RequestValidationTests`) |
| B3 | `AcceptConnectionsAsync` (round 2 verification) | the pause after 16 failed handshakes in a row let failures hold the places of the QUIC backlog: 100 failures delayed a good client by 8 s, 300 refused it | the pause and its constants are deleted | fixed (`AcceptLoopTests.AFloodOfFailedHandshakesDoesNotDelayTheNextGoodClient`, 300 handshakes on the wire) |
| NB1, NB3 | `OnNoSessionTimeout`, `ReceivedDatagramQueueMaxBytes` | a request that arrives while the no-session decision is taken is closed with H3_NO_ERROR; a limit of 48 or less queues nothing | the decision is taken under the lock a request reserves under (503 after it); the limit must be at least 49 | fixed (`LimitOptionTests`) |
| N7, N9 | this document | the F8 row, the budget claim | corrected above | fixed |

**Worst case at the defaults** (256 connections, 100 sessions each, `MaxConnectionMemory` 8 MiB):

| Holder, per connection | Bound | In the budget |
| --- | --- | --- |
| frame readers (control stream and up to 100 request or CONNECT streams) | 101 x 16 KiB = 1.6 MiB | yes |
| HEADERS payloads while they arrive | 100 x 64 KiB = 6.4 MiB (the budget refuses what does not fit) | yes |
| decoded fields of the requests held or queued | at most 16 requests, 16 x about 130 KiB = 2 MiB | yes |
| queued datagrams, entries included | at most half of the budget, 4 MiB | yes |
| capsule assembly buffers | at most 100 x about 20 KiB | yes |
| **Counted total** | **8 MiB** (the budget is a hard ceiling) | |
| QPACK stream read buffers | 2 x 256 bytes | no |
| idle session state | 100 x about 4 KiB = 0.4 MiB | no |
| the decoding of a HEADERS frame, before it is charged | transient, up to about 130 KiB for each decode in progress, and decodes run in parallel on the thread pool (up to 100 streams, bounded by the threads) | no |
| QUIC receive windows (`ConnectionReceiveWindow`, `StreamReceiveWindow`) | the smaller of the connection window (16 MiB) and (100 + 103 streams) x the stream window (64 KiB): about 12.7 MiB | no (msquic holds them) |
| **Realistic ceiling** | **about 21 MiB** (8 counted and 13 of QUIC) | |

Per listener: 256 connections x about 21 MiB is about 5.4 GiB at the very worst (2 GiB of it counted), the queue of requests is at
most 128 x about 130 KiB = 17 MiB, and the handshakes in flight are at most 512 (`ListenBacklog`) for `HandshakeTimeout` (10 s) each. Size a deployment
by multiplying `MaxConnections` by the ceiling of one connection, and lower `MaxConnections` or `MaxConnectionMemory` on a small host.
The windows of QUIC are set from `ConnectionReceiveWindow` and `StreamReceiveWindow` on both ends (issue OpenTransport.Quic-archive#4, open point Q2-Q15): a
listener that serves small messages can lower the ceiling of a connection to its budget plus the connection window.
Owner decision (2026-12-06, issue OpenTransport.Quic-archive#4): the defaults stay the QUIC ones, accepted for now and revisited with the benchmark (issue OpenTransport.Quic-archive#22).

### 4.4 Issue OpenTransport.Quic-archive#3: handshakes that never finish

Every QUIC handshake the listener has started holds one of the 512 places of the QUIC accept backlog (`ListenBacklog`, the
lifted `QuicListener` default, not an option of this layer) from the ClientHello until the accept loop has read its result (a
connection that is handed out, or the failure of a handshake that did not finish); a ClientHello that finds no place is refused by
the QUIC listener and its client is not served (in the 32-host test below its connect fails with a `WebTransportException`; in the
600-handshake flood from one host on main, before the cap, the good client had neither a session nor an answer within 10 s). A peer
that sends its ClientHello and then nothing holds its place for the whole handshake timeout, so 512 such handshakes in 10 s (about
51 a second) lock every other client out. msquic's own defence, a Retry packet once the handshakes use more than its memory limit
(the Retry memory limit, about 0.1 % of the host's memory; on the test host it started after about 33 handshakes), stops only peers
that do not own their address: a host that answers the Retry with its token is held like any other. Owner decision (2026-12-07, issue OpenTransport.Quic-archive#1): option 1, Retry plus the cap: every connection is answered with a Retry packet by
default (`OpenTransport.Quic.AlwaysRetry`), and `MaxHandshakesPerAddress` (default 16) holds one host to 16 places.

| Lever | What it does | Bound |
| --- | --- | --- |
| `OpenTransport.Quic.AlwaysRetry` (AppContext switch of the QUIC layer, **on by default**) | msquic answers the first Initial packet of every connection with a Retry packet, so a handshake exists only for a peer that received it (see "Always Retry" below) | an off-path peer that spoofs its address holds no place and cannot fill the places of the address it names (RFC 9000 section 8.1; tested with a peer that never answers the Retry, since the lab cannot spoof a source: `RetryAdmissionTests`); a peer that owns its address is held like any other; replayed tokens are not stopped (see below) |
| `MaxHandshakesPerAddress` | counts only the handshakes in progress of one host (the same host key as `MaxConnectionsPerAddress`: an IPv4 address, or the /64 of an IPv6 address); a ClientHello beyond the limit is refused in the connection options callback, before the TLS handshake goes on, and counted with the reason `handshakes-per-address`; the place of a refused or failed handshake in the backlog is given back when its result is queued, not when msquic has finished closing it ([accepted-differences.md](accepted-differences.md)) | one host holds at most this many places, 16 by default, 0 is no limit; spoof-safe only against off-path spoofers and only with `AlwaysRetry` on (see "The cap and address validation"); the listener does not start with the cap above 0 unless msquic answers every connection with a Retry packet (the switch set to false, or the limit written again by another user of the msquic module, stops it) |
| `MaxConnectionsPerAddress` | counts the handshakes in progress with the connections of their host (the host as above: one host commonly owns a whole /64, review of PR OpenTransport.Quic-archive#36; the prefix length is an owner question); a ClientHello beyond the limit is refused in the connection options callback (the peer sees the TLS alert user_canceled) | one address holds at most this many places; off by default (0), because clients share addresses |
| `MaxConnections` | a ClientHello that finds the limit reached is refused in the callback (finding N5); handshakes in progress do not count in it | a full listener does not pay for TLS handshakes it would refuse |
| `HandshakeTimeout` | the time a handshake may take from the ClientHello (system clock); the QUIC listener ends it then and its place is given back | a silent handshake holds a place at most this long; 10 s by default |
| `opentransport.webtransport.handshakes` | an observable up-down counter of the handshakes in progress (all listeners of the process): the handshakes the listener tracks, for a host to scrape; it is not the occupancy of the backlog (the places a refused handshake holds while its result is queued are not in it); observable because a handshake can end on the msquic thread, where no listener callback may run | |
| `opentransport.webtransport.refusals` | the refusals in the callback, with the reasons `connections`, `connections-per-address` and `handshakes-per-address` | |

What is not bounded, with the cap at its default of 16: a flood from 32 hosts that each own their address (512 divided by the
limit) still holds all 512 places for up to `HandshakeTimeout` each, and then a ClientHello that finds no place is refused by the QUIC
listener (it returns `QUIC_STATUS_CONNECTION_REFUSED`) and its client is not served (its connect fails in the test); the listener of
System.Net.Quic does the same. `HandshakeAdmissionTests` pins the arithmetic of the backlog on the wire, with exactly 16 silent handshakes from
each host (so the cap itself refuses nothing there; the sustained flood test and `RetryAdmissionTests` pin the refusals): 31 hosts
hold 496 places and the good client is served, 32 hosts hold 512 and it is not. The places are given back by msquic
only after the handshake timeout, or earlier: in a probe with a `HandshakeTimeout` of 10 minutes, the silent handshakes ended after
16 to 20 s, consistent with the default disconnect timeout of msquic (16 s) that the library does not change, but one handshake of
each flood of 20 outlived that and stayed until the handshake timeout, for a reason not found. So a `HandshakeTimeout` above 16 s
does not hold most places of a peer that never acknowledges anything for longer, and an attacker keeps the 512 places by sending
again; the probe is a measurement, not a test, and the 31 and 32-host tests send all floods within 12 s (checked in the test) so that
no place has ended yet. A host sees it as the gauge `opentransport.webtransport.handshakes` at 512 (the QUIC accept queue holds the
handshakes that finished too, so a slow accept loop reaches the same count). Keeping the handshakes in progress out of the accept
backlog (issue OpenTransport.Quic-archive#3, option 4) would differ from System.Net.Quic and stays open (design lock D1).

**The place of a refused handshake.** A handshake that is refused in the callback or fails is disposed, and disposing a connection is
a shutdown that waits for the peer; a peer that never answers the close keeps msquic's closing connection for seconds (about 4 s
measured). In the upstream listener the place in the backlog was given back only after that wait, so one host that echoed the Retry
could send handshakes at about 130 a second, never have more than 16 counted, and keep all 512 places taken by handshakes that were
already refused (found by the security review of this change; the old order measured a peak of 408 places taken by one host at a rate
of about 65 handshakes a second). The listener now cancels the token of the callback and queues the failure before it disposes the
connection ([accepted-differences.md](accepted-differences.md)). `HandshakeAdmissionTests.ASustainedFloodFromOneAddressKeepsTheBacklogFree`
measures the places of the backlog that are taken (`QuicListener.PendingConnections`, sampled every 2 ms) while 600 handshakes
from one host arrive and the good client connects after 100 refusals: the peak stays within the cap plus the window of the flood's
own unanswered handshakes (16 + 32), and it measured 408 with the old order. The flood goes on in windows of 32 handshakes: the next
window starts when the server has answered the previous one and the places of its refused handshakes are given back (within 2 s, where
the old order held them about 4 s), so what the test measures does not depend on how fast the host runs; a flood that does not wait
is the rate-dependent bound of the paragraph below, which the benchmark measures. msquic still holds the closing connections for those
seconds, so their memory is bounded by the rate at which one host can start handshakes (each needs a Retry round trip, and each is
refused), not by the backlog; the benchmark below must measure it.

A place is taken when msquic announces the connection and counted only when the options callback runs, a hop to the thread pool
later, so a host that echoes the Retry at the rate msquic allows holds its rate times that delay in places that no counter shows; the
16 + 32 of the sustained test was measured on an idle loopback host, and the benchmark must measure it under load. Each refusal also
leaves a native connection closing for seconds and a managed `QuicConnection` with its asynchronous state, and nothing bounds how
many are closing at once except the rate.

**The bound for IPv6.** The cap counts the /64 of an IPv6 address as one host. A subscriber that holds a /56 owns 256 /64s, so one
party with a /56 is 256 hosts to the cap, and 32 of those /64s hold all 512 places by themselves; a /48 owns 65,536. For IPv6 the
bound is therefore "16 places for each /64 the peer owns", which one subscriber can multiply by the size of its allocation, and not
"16 places for each party". The cap makes a flood cost an attacker the allocation of 32 /64s (and the echo of the Retry token from
each); it does not make the listener safe against a peer with a /56 (no per-subscriber prefix is knowable from the address).

**The cap is a shared-address lever, and a malicious client on a shared address can use it.** The cap counts the source address the
listener sees. One malicious subscriber behind a shared address (a NAT, a carrier-grade NAT, a shared IPv6 /64) can hold the 16
places of that public address by echoing the Retry and then staying silent, and every other client behind the same address is refused
until those handshakes end (at most `HandshakeTimeout`, and the peer starts new ones). Retry does not help here: the attacker owns
its address and echoes the token. The cap trades that exposure against the lock-out of the whole listener by one host, and every
internet-facing listener receives traffic from carrier-grade NATs. A handshake is not "milliseconds": after the Retry it takes two to
three round trips, which on a mobile link with loss is seconds, so honest clients behind one address are refused when 16 of them
start within that time.

**Behind a reverse proxy (issue #51).** A reverse proxy that rewrites the source address, or terminates QUIC and opens its own
connection to the listener, makes every client arrive from one address. The listener has no way to learn the address of the client
behind it (this library reads no forwarded address, and the cap is decided when the ClientHello arrives, before any HTTP header could
carry one; an address a peer supplies is one the peer chose, so it could not be counted), so the per-address options see the proxy as one host, and at the default of 16 the 17th
handshake in progress of all clients together is refused with the TLS alert user_canceled, which a proxy reports to its client as a
failed upstream. Owner decision of 2026-12-07 stays: the default is 16 for a listener that faces the internet, and no new option
is added, because the existing ones already express the setting:

| Option | Behind one trusted proxy | Why |
| --- | --- | --- |
| `MaxHandshakesPerAddress` | above the handshakes the proxy has in progress at once, for example 128, or 0 | the limit applies to every address the listener sees, not to the proxy alone: at 128, four hosts (four IPv6 /64s) that echo the Retry and go silent hold all 512 places, and at 0 one host does, so the setting is only for a listener that receives nothing but the traffic of the proxy (bound to an internal address or firewalled; the listener cannot check it), with direct clients on another listener at the default; a value below 512 still holds the proxy to that many places; the clients of the proxy share these places, so one malicious client behind it can hold them all until its handshakes end (at most `HandshakeTimeout`), and the proxy is where per-client limits belong |
| `MaxConnectionsPerAddress` | 0 (its default) | it counts the connections and the handshakes in progress of the address together, so any value below `MaxConnections` plus the handshakes the proxy has in progress at once limits all clients of the proxy together |
| `MaxConnections`, `HandshakeTimeout`, the 512 places | unchanged | the global bounds of the listener, which hold whatever the per-address options say |

The Retry (`OpenTransport.Quic.AlwaysRetry`) is answered by the listener for the address it sees. Reasoned, not captured with a
proxy: a proxy that forwards UDP datagrams from one stable address and port is validated like any peer, and a proxy that sends the
echo of a Retry from another port or address than its first Initial packet, or several instances behind it, need the opt-out and
the cap at 0 (see "Always Retry"); with the cap at 0 on a listener that is reachable directly, one host that echoes the Retry can take all 512 places, and with the
opt-out as well, off-path spoofed Initial packets hold places that nobody has validated, up to the Retry memory limit of msquic (about
33 handshakes on the test host; it grows with the memory of the host), so the network must keep everything but the proxy away from the
listener. Tests:
`HandshakeAdmissionTests.ACapSizedForAReverseProxyKeepsAllConcurrentHandshakesOfOneAddress` (40 concurrent handshakes of one
address with a cap of 64: all kept, none refused), `ACapSizedForAReverseProxyStillBoundsItsAddressAndTheOthersAreServed` (a flood of
600 through that address holds 64 places, the rest are refused and counted, and a client of another address is served),
`ManyConcurrentClientsOfOneAddressAreServedWhenTheCapIsOff` (40 real concurrent sessions with the cap at 0), and the defaults in
`LimitOptionTests.TheDefaultsAreTheDocumentedOnes` and `ConnectionLockoutTests.ThePerAddressLimitIsOffByDefault` (16 and 0, unchanged).

**Other deployments that must set the cap to 0.** Where many unrelated clients share one source address by design, set
`MaxHandshakesPerAddress` to 0 and rely on `MaxConnections` and the other levers:

- a load balancer or proxy that spreads the packets of one client over several instances or source ports: that needs the Retry
  opt-out, and the opt-out needs 0 (a balancer or proxy that sends every client from one stable address and port is sized as in
  "Behind a reverse proxy");
- NAT64, SIIT-DC and other stateless NAT46 translators (all IPv4 clients arrive from one /64), Teredo, and any translator that maps
  many clients to a few addresses;
- a carrier-grade NAT with few public addresses in front of a listener that serves mostly its subscribers.

#### The cap and address validation

msquic sends a Retry packet (which proves that the peer receives at its address, RFC 9000 section 8.1) only once the handshakes in
progress use more than its memory limit, about 33 handshakes on the test host. Until then the source address of an Initial packet
is not validated: an off-path peer can send Initial packets with the address of a victim, and each is counted against that address.
**With the switch off the cap would therefore not be spoof-safe, and the listener refuses to start with it**: a spoofer that sends 16 Initial packets with the victim's address,
while msquic still sends no Retry, fills the victim's 16 places for `HandshakeTimeout`, and the victim's real clients are refused
(the victim being any address in its IPv6 /64) while the spoofer owns nothing. This is reasoned from the measured Retry threshold
and not exercised by a spoofed flood (no spoofed source in the lab, and the threshold depends on the memory of the host); the refusal
to start is tested (`RetryOptOutTests`).

With the switch on (the default) every address the cap counts has received the Retry and echoed its token, so only a peer that
receives at that address holds places of it: **spoof-safe against off-path spoofers**. It is not safe against a peer on the path of
the victim, which can see a Retry token and replay it: msquic's tokens have no replay protection (the key lives about 30 s, plus the
previous key, and the port is compared), so a peer that sees one token can send it again from that address and port while it is valid.
`RetryAdmissionTests` of `OpenTransport.Quic.AlwaysRetryTests` shows the rest with the default: 600 handshakes from the address of the
good client that never answer the Retry hold no place (the places of the backlog taken are 0 at every sample, no handshake is counted
and the cap refuses none) and the good client is served, and 600 that answer the Retry from another address are held at exactly 16,
the others refused and counted. The lab cannot send a spoofed source (it needs a raw socket), so the first test is the nearest honest
thing: a peer that receives the Retry and never echoes the token; the server sees the same in both cases (a Retry sent to an address,
nothing back).

The listener does not start with the cap above 0 unless msquic answers every connection with a Retry packet: it throws an
`InvalidOperationException` that says what to change when `OpenTransport.Quic.AlwaysRetry` is set to false, or when the Retry memory
limit of msquic no longer reads 0 because another user of the msquic module of the process wrote it again. Without that the cap
would count addresses that nobody validated, and a spoofer could use it to get the clients of one address refused (a denial of
service of one address, not of the listener: other addresses are served). The limit is read once, at the start; a change after the
start is not seen (smaller than a gauge that would have to be scraped and acted on, and it fails closed). A deployment that opts out
of the Retry (several instances behind a balancer, clients that ignore a Retry) sets the cap to 0, as it needs for its shared
addresses anyway; it then has no per-address bound, and one host that echoes nothing can still fill the 512 places, which is the state
before issue OpenTransport.Quic-archive#1.

History of the defaults: issue OpenTransport.Quic-archive#3 put four options to the owner, and the owner decision of 2026-12-06 accepted the
defaults then shipped (`MaxConnectionsPerAddress` off, `HandshakeTimeout` 10 s) for a revisit with the benchmark (issue
OpenTransport.Quic-archive#22). Issue OpenTransport.Quic-archive#1 (silent Initial packets fill the backlog, must-fix) is met by a new option and a
default of the QUIC layer, not by changing the accepted default of `MaxConnectionsPerAddress` (which counts connections too, so it
hurts shared addresses): `MaxHandshakesPerAddress` is option 2 of that list with the default of 16 that the list suggested, and the
Retry for every connection is its option 1. Owner decision (2026-12-07): "Option 1: Retry + cap". Choosing the other
option instead would be the cap at 0 and the switch set to false, and a one-line change of `Http3Limits.DefaultMaxHandshakesPerAddress`
with the tests that read the default.

#### Always Retry (on by default, process-wide)

What this section says about the internals of msquic (the limit of the stateless operations, the key of the Retry token and its
replay, that msquic issues no NEW_TOKEN) is read from msquic's main sources by the security review, and is not checked against the
pinned 2.6.5.

The AppContext switch `OpenTransport.Quic.AlwaysRetry` is **on by default**. When the library opens msquic it sets the msquic global
parameter `QUIC_PARAM_GLOBAL_RETRY_MEMORY_PERCENT` (the Retry memory limit, in 1/65535 of the host's memory) to 0, so that every
connection is answered with a Retry packet. Set the switch to `false` in the runtime configuration of the host (under
`configProperties` of `runtimeconfig.json`) to opt out: the library then never writes the parameter and msquic keeps its own limit.
It is a switch and not a listener option because the parameter belongs to the msquic library of the process, not to a listener, and
because a public option on `QuicListenerOptions` would add to the surface that design lock D1 holds identical to `System.Net.Quic`
except for datagrams; the switch adds no public member and is read once, at the first use of the library: this library sets the
parameter once and never again.

- **Cost.** One extra round trip before every connection starts its handshake (the client repeats its Initial packet with the token it
  was given), and one Retry packet sent for each connection attempt. msquic does not issue NEW_TOKEN, so a returning client pays the
  round trip every time. This surface does not enable resumption or 0-RTT (the library sets no server resumption setting), so the Retry
  discarding 0-RTT data costs nothing today; a later change that enables 0-RTT must account for it. The server keeps no state of the
  connection for the first Initial packet; msquic sends the Retry from a stateless operation. A client must handle a Retry (RFC 9000
  sections 8.1.2 and 17.2.5.2); a client that ignores it cannot connect, so set the switch to false for such peers.
- **What it stops.** A peer that sends Initial packets from addresses it cannot receive at (an off-path peer that spoofs the source
  address) never receives the Retry packet, so it never holds one of the 512 places of the backlog, nor one of the 16 places of the
  address it names (RFC 9000 section 8.1; `RetryAdmissionTests` sends the nearest flood a lab can). Retry proves only that the peer
  receives at its address: a peer on the path of its addresses, or one that owns many addresses (a whole IPv6 /64), echoes the token
  and is held like any other, by `MaxHandshakesPerAddress` and `HandshakeTimeout`.
- **The limit of the stateless operations.** A Retry costs one stateless operation, and msquic caps them for each binding
  (`QUIC_MAX_BINDING_STATELESS_OPERATIONS`, 100, each expiring after `QUIC_STATELESS_OPERATION_EXPIRATION_MS`, 100 ms): about 1000
  Retry packets a second for each binding, from msquic's main sources (not checked against the pinned 2.6.5). A flood of Initial
  packets from spoofed addresses of about 1000 a second (1200 bytes each, about 10 Mbit/s) uses all of them, and the new connections
  of real clients are then dropped until it stops. The switch replaces a full backlog by that cost; it is not a rate limit, and a
  spoofed flood at that rate is a denial of service of new connections that the cap does not touch. Both limits are msquic settings
  (`MaxBindingStatelessOperations`, `StatelessOperationExpirationMs`) that this library does not set. The benchmark must measure it
  (below).
- **Bursts.** With the default on, 250 clients that connect at once to one listener all connect inside the handshake timeout
  (`ABurstOfClientsAllConnectThroughTheirRetries`). 1000 clients at once do not (the cause is inferred from msquic's sources, not
  measured: no counter shows dropped stateless operations, and the threshold between 250 and 1000 is not found; issue
  OpenTransport.Quic#25): the ported test that starts 1000 connections to a
  listener with a backlog of 10 (`Listener_BacklogLimitRefusesConnection_ParallelClients_ClientThrows_Slow`, 10 and 1000) failed in
  5 of 5 runs with the default on, because some client did not finish its handshake within 10 s, and passed in 2 of 2 runs with
  the default switched off in code and on the base commit in 2 of 2 runs (the ported functional project therefore opts out; the
  default is tested in `OpenTransport.Quic.AlwaysRetryTests`). A listener that must take about a thousand connection attempts within a second
  from real clients (a reconnect storm after a restart, a deploy or a failover reaches that with no attacker, and an attacker only has
  to use the budget during it) needs the opt-out, or a larger stateless-operation limit (msquic setting), which this library does not
  expose; msquic shows no counter for the operations it drops, so an operator cannot see it. Version negotiation and stateless reset may
  draw on the same per-binding budget (unverified): a spoofed flood of small packets could then use it up at far less than the 10
  Mbit/s stated above. The same outer-loop group also lost the race of a client that disposes its connection before the server's handshake is
  confirmed (the server then queues an authentication failure with the TLS alert user_canceled) in a few runs with any setting; that
  race is in the test and was not seen in two runs on the base commit.
- **Browsers.** RFC 9000 requires every client to handle a Retry packet. How Chrome, Safari and Firefox behave with it on this
  surface was not captured: the browser interop kit was not run for this change.
- **If msquic cannot be set up.** The `SetParam` call that writes the limit is part of opening msquic; if it fails, opening msquic
  fails for the whole process, for clients too, and the failure is the cached result of the library (it does not retry). It is fail
  closed, and not expected.
- **Process-wide.** The parameter belongs to the msquic module of the process. It applies to every listener of this library, QUIC and
  WebTransport, from the first one on, and to every client that connects to any of them; a host cannot have one listener with Retry
  and another without, and a listener cannot switch it on or off. It applies to every other user of the same msquic module too: on
  Linux `System.Net.Quic` (for example a Kestrel HTTP/3 listener) loads the same `libmsquic.so.2`, so a process that also serves
  HTTP/3 through Kestrel sends a Retry for every connection of that listener as well, without having asked for it; on Windows the
  two libraries load different files, so the module is shared only when this library found no packaged file and fell back to the
  framework's copy ([native-build-and-packaging.md](native-build-and-packaging.md) section 2a, unverified on Windows; otherwise
  the framework's module keeps its own limit). Another user of the module can also set the
  parameter again (the listener of the WebTransport layer notices this when it starts with the cap, and does not start). Outgoing connections of the
  process are not affected (Retry is sent by a server); they answer the Retry of a server as usual.
- **Several instances and load balancers.** The token of a Retry is protected with a key that each process picks at random, so a
  client whose first Initial packet reached one instance and whose echo reaches another is dropped by the second, and waits until its
  own timeout. A deployment of several instances behind a balancer that can send the echo to another instance than the first Initial packet
  needs the opt-out, or msquic's shared Retry configuration, and the cap at 0 (see above). A NAT mapping that changes between the Retry and the echo (the source address or port
  differs) stalls the client for the same reason.
- **Evidence.** `OpenTransport.Quic.AlwaysRetryTests` runs with nothing set in its runtime configuration: the parameter reads back 0,
  and one loopback connection sends exactly one Retry packet (`SEND_STATELESS_RETRY`), connects and transfers data; with the switch set
  to `false` (the built runtime configuration edited once) its tests fail. `OpenTransport.Quic.RetryOptOutTests` sets the switch to
  `false` in its runtime configuration: the parameter is not 0 (msquic's own limit, which the test does not copy) and a lone
  connection is not sent a Retry packet.

**What the benchmark (issue OpenTransport.Quic-archive#15) must measure** for this default, once it is unblocked: the cost of the
setup with the Retry (connection time with and without the extra round trip, on a loopback and on a link with delay); a sustained
flood from one host that echoes the Retry and stays silent, measured by the places of the backlog taken and by the memory of the
closing connections, not by the handshakes the listener tracks; and a flood of spoofed Initial packets at the limit of the stateless
operations, with the rate at which a real client still connects. No benchmark or soak was run for this decision.

The tests drive the flood on the wire: `SilentInitialPeer` records the ClientHello of a real client once, then sends it in
Initial packets of its own (RFC 9001 section 5) from one socket per handshake, answers msquic's Retry with its token (or, for the test
of an unanswered Retry, does not), resends after a probe timeout until the server answers, and then stays silent. A flood comes from
127.0.0.2 and the good client from 127.0.0.1. `HandshakeAdmissionTests` sends 600 such handshakes from 127.0.0.2 with no option set
and connects the good client while the flood is going on, as described above; with `MaxConnectionsPerAddress` 4 the flood holds 4
places and the client is served at once (before the fix of #3 the client was not served within 10 s). The same class checks that
`HandshakeTimeout` ends a silent handshake, that a handshake the client refuses is forgotten (the QUIC listener cancels the callback's
token when a handshake fails: [accepted-differences.md](accepted-differences.md)), and N5.

### 4.5 Certificates: renewal and mutual TLS (issues #44 and #45)

Owner decision (2026-12-13), quote "Yes, both (Recommended)": the listener gets a certificate per connection (#44) and mutual TLS
is supported over WebTransport (#45), for the first beta. The raw QUIC layer already had both (`ConnectionOptionsCallback`,
`ClientCertificateRequired`, `ClientCertificates`); the WebTransport layer copied one certificate when it started and had no way to
ask for or send a client certificate. Four options, all of them parameters of the QUIC layer passed through, no serialization or
catalog configuration:

| Option | What it does |
| --- | --- |
| `WebTransportListenerOptions.ServerCertificateSelector` (`Func<SslClientHelloInfo, X509Certificate2>?`) | called for each handshake the listener admits (a ClientHello that a limit refuses never calls it), on a thread-pool thread, after the handshake is registered, so a selector that throws or returns null fails that handshake and gives its place back like any failed handshake; the listener goes on. Exactly one of it and `ServerCertificate` must be set (`ArgumentException` otherwise). The listener makes the QUIC options of the connection from the certificate it returns, so a swap is seen by the connections that start afterwards and the open ones keep theirs. The host owns its certificates and disposes a replaced one no sooner than `HandshakeTimeout` after the swap (a handshake that gets a disposed certificate fails, safely) |
| `WebTransportListenerOptions.ClientCertificateRequired` (`bool`, false) | the listener asks every client for a certificate and refuses the handshake of one that sends none or whose certificate is not accepted (TLS alert; the application sees nothing of the connection) |
| `WebTransportListenerOptions.ClientCertificateValidationCallback` (`RemoteCertificateValidationCallback?`, null) | decides on the certificate of a client; null is the validation of the platform (a chain to a trusted root, and the client-authentication purpose), which a self-signed certificate never passes. Upstream's QUIC layer compared the certificate of the peer with the name of the connection on a server too, which added `RemoteCertificateNameMismatch` to every client certificate on Linux and macOS and made the null callback refuse a certificate of a trusted CA; the QUIC layer here compares a name only on a client (a `LIFT+` change, [accepted-differences.md](accepted-differences.md), the same as `SslStream`), so the chain (untrusted root, expiry, name constraints) and the purpose are still checked and only the name of the server is not asked of a client certificate. The listener also builds the chain of a client certificate without downloading certificates the client names (`DisableCertificateDownloads`: an address the client chose, fetched before any trust decision), so a client sends its intermediate certificates; revocation is not checked, the default of the QUIC layer. Two callbacks are safe: trust a chain (`certificate is not null` and the errors are `None`), or pin (the pin replaces the decision about the chain: SHA-256 of the raw data in constant time, the client-authentication purpose checked, false for everything else). Setting it without `ClientCertificateRequired` is an `ArgumentException` (it would never run). The callback decides and has no link to the connection; the identity of a session is `WebTransportSession.RemoteCertificate`, never state shared between callbacks. The fourth name beyond the three the owner approved by name: the project lead approved it on 2026-12-13 as part of the feature the owner approved, and the owner is informed; without it the accepted case of #45 is untestable and a deployment with its own CA cannot trust a client |
| `WebTransportClientOptions.ClientCertificates` (`X509CertificateCollection`, empty) | the certificates the client offers, copied when `ConnectAsync` starts; the first is sent. A certificate that is not an `X509Certificate2` with its private key is an `ArgumentException` before anything is sent (the QUIC layer would send none and say nothing); the collection is copied and checked once |

A server that refuses the certificate of a client does so after the client considers itself connected (TLS 1.3 sends the client
certificate after the server's Finished), so the client's connection is closed by the alert once it exists. The QUIC layer ends
the accept queue of such a connection with an `AuthenticationException` (a TLS alert, as `SslStream` reports one), which the accept
loop of `Http3Connection` did not treat as the end of the connection: the loop faulted without telling the wait for the SETTINGS,
and a client of a server that refused it waited for `SettingsTimeout` (found by the refused cases of #45; the faulted task also
disturbed later handshakes of the process). The loop now ends the connection on it, and the client fails at once with
`WebTransportError.ConnectionFailed`.

Tests (`CertificateOptionTests`): a renewed certificate is served to the next connection and the open one keeps its own (a client
that trusts only the old certificate is refused after the swap); a selector that throws, or returns null, fails only that handshake;
exactly one of certificate and selector; a client with the pinned certificate is served and the callback saw its thumbprint; three
refused clients (none, an unpinned certificate, a pinned certificate for server authentication, which the pinning callback of the test refuses because it is not for client authentication); the
callback sees a self-signed client certificate with the chain error and no name mismatch, a certificate for servers reported as not valid for
client authentication by the chain the QUIC layer builds (a certificate for clients is not), and the null callback refuses it; at the QUIC
layer (`ClientCertificateValidationTests`) a client certificate issued by a CA the server trusts is accepted with the null callback, and
one issued by another CA is refused; the options
are not read again after the start, also with a selector; the session of an accepted client has its certificate in `RemoteCertificate`; callback without `ClientCertificateRequired`; a client certificate without
private key. The certificates are made for the run and pinned by thumbprint, never trusted blindly.

**No download of what a client certificate names.** The listener builds the chain of a client certificate with
`DisableCertificateDownloads` (a fetch would be a request to an address the peer chose). Two tests hold it:
`TheChainPolicyOfTheListenerDoesNotDownloadTheIssuerOfAClientCertificate` builds a chain in the process with the policy the listener
really hands to the QUIC layer, for a certificate whose Authority Information Access extension names an address the test serves: it
fetches nothing and reports a partial chain, on every OS (no TLS stack of a client takes part, and the address of each run is unique so
that a cache of the platform cannot remember an earlier one). Its control, `TheChainPolicyDownloadControlSeesAFetchWhenDownloadsAreAllowed`,
builds the same chain with downloads allowed and requires that the address is contacted: it passed on Linux and on Windows (host lead),
and is **skipped on macOS with its reason in the report**: the Apple chain builder (SecTrust) fetches no issuer whatever the policy says
(measured on macOS 27.2.1 by a host lead: no download with downloads allowed), so on macOS the claim holds trivially and is not sensitive
to the option; a mutation of the policy is caught on Linux and Windows only. `TheListenerFetchesNothingForAClientCertificateWhoseIssuerTheClientDidNotSend` is the end-to-end check that the QUIC layer applies the
policy to the certificate a client sends. A client of the Schannel stack builds the chain it sends, possibly more than once, and
**fetches the issuer itself** (measured on Windows 11, msquic 2.6.4, by a host lead: with an address that answered after 3 s the client
connect was held for 3.1 s and the callback of the listener started 40 ms later, so the listener did not fetch; with an address that
answered with a certificate the address saw two fetches while the client was connecting). On every other backend the client gives the
intermediates it finds offline (`MsQuicConfiguration`) and fetches nothing. The listener's server credential is created with
`NO_CERTIFICATE_VALIDATION`, so Schannel does not validate the client chain itself and the managed chain build is the only one. The
test therefore uses what a fetch of the listener would do to the listener: the address answers 404 after four seconds, a fetch would
hold the validation of the client certificate, which starts right after the client's connect, and the test requires the validation to
start within three seconds of the end of the connect, whoever fetched; where the client's stack fetches nothing (not Schannel) the
address must have seen no connection at all. A platform cache could hide a fetch of the listener behind the one of a Schannel client;
the in-process test above, whose address is unique and which has a control, is the one that shows the listener's own behaviour. Not measured: macOS. The Schannel and OpenSSL backends may report a missing client certificate differently (the tests assert a refused
connection, not which alert).

## 5. Replay of the captured clients, and the draft matrix (Q2-2)

`CaptureReplayTests` sends, over a hand-written HTTP/3 client on our QUIC layer (`RawHttp3Client`), the captured SETTINGS
payload byte for byte, reads the listener's SETTINGS, applies the client's accept rule from `spec/draft-matrix.md` section 4
to them, sends the captured CONNECT field section encoded by the lifted QPACK encoder, accepts it on the server, and then
uses the session: a bidirectional and a unidirectional WebTransport stream and a datagram each way. The capture files are
copies (`tests/OpenTransport.WebTransport.Tests/Captures`, origin commit in its README; open point Q2-Q7).

Since Q2-2 the listener detects the draft line each peer speaks ([draft-matrix-impl.md](draft-matrix-impl.md); open points Q2-Q17 to
Q2-Q27). With the default lines (02, 07, 13) it sends one static SETTINGS frame at once, the union of their settings, to every
peer (RFC 9114 section 7.2.4.2); only a listener that lists the opt-in lines 15 or 17 answers each peer after the peer's SETTINGS (Q2-Q25).
The six replays assert, for each capture, the exact entries of the listener's SETTINGS, the detected line, the status and the draft-02
reply header:

| Client (capture) | Detected line | Listener's SETTINGS (besides `0x6` and `0x8`=1) | Reply header | Result |
| --- | --- | --- | --- | --- |
| Chrome 158.0.8127.88 (`chrome-all-1`) | `Draft02` | the static frame: `0x33`=1, `0xffd277`=1, `0x2b603742`=1, `0xc671706a`=1, `0x14e9cd29`=1 | `sec-webtransport-http3-draft: draft02` | 200, streams and datagrams both ways |
| Firefox 161.0 (`firefox-all-1`) | `Draft02` | the same frame | echoed | 200, usable |
| `wtransport` 0.7.2 (`rust-wtransport-all-1`) | `Draft07` (it announces the 02 and the 07 line; its request has no draft header) | the same frame | none | 200, usable |
| Dart client 0.1.0 (`mac-dart-all-1`) | `Draft02` | the same frame | echoed | 200, usable |
| Safari 27.2, draft 07 line (`apple2-safari-d07-1`) | `Draft13` (it announces the 07 and the 13 line, and behaves as the 07 line; both requests are identical) | the same frame; no flow-control setting | none | 200, usable |
| Safari 27.2, drafts 02, 07 and 13 (`apple2-safari-d02+07+13-1`) | `Draft13` | the same frame (the capture is the same SETTINGS of Safari) | none | 200, usable |

Each client accepts that frame by its rule of the matrix (the replay checks the rule): the draft-02 enable setting and a datagram
setting for Chrome, Firefox and the Dart client; `0x33`, `0xc671706a` of at least 1, `0x8` and none of the flow-control settings for
Safari. The frame is exactly the set of the Safari capture `apple2-safari-d02+07+13`. The 04 and 06 lines (`0x2b603743`, `0x3c48d522`, in no capture) are opt-in (Q2-Q25).

The two gaps this section pinned in Q2-1 are closed and their markers (`ExpectedGapAsync`) are removed: the reply header is sent to
every client that sent the request header, and `:protocol webtransport-h3` is served for the 15 and 17 lines (opt-in).

`DraftMatrixTests` runs one case for each draft number from 02 to 17 (16 cases): a raw client that sends the settings and the request
the matrix gives for that draft; each asserts the detected line, the exact SETTINGS answer, the status and headers, a protocol
negotiation, and the streams and datagrams. `DraftPairTests` runs every pair of one offered and one served line (49) over the library
client and listener, the default client or listener against each single line (14 more), the request each line makes the client send,
and the client's reading of the draft-02 reply header. `DraftNegativeTests` covers refused settings, requests that do not fit
the announced line, two-line peers, restricted listeners and option validation, and `DraftProfileTests` the table.

Not covered: real browsers (the kit for the hosts is `tests/BrowserInterop.Server` and
[the runbook](../runbooks/browser-interop.md)), Firefox's second connection and its GREASE frame on the control stream, Safari's
CONNECT for the draft 13 line beyond its captured request, flow-control capsules (Q2-Q20), the `reset_stream_at` transport
parameter (Q2-Q21).

## 6. AOT

`tests/AotSmoke.WebTransport` (a listener and a client session on loopback, a stream echo, a datagram echo, a clean close)
published with `dotnet publish -c Release` and `PublishAot` on linux-x64 (re-run after Q2-1 and after Q2-2, and `tests/BrowserInterop.Server` published the same way): 0 warnings, 0 errors, and the native binary
prints `OK: stream echo over loopback`, `OK: datagram echoed`, `OK: session closed` and exits 0. The project is not in
`.github/workflows` (the spike touches no workflow): open point Q2-Q6. Since Q2-3 the check is one command, `dotnet Scripts/AotCheck.cs`, which publishes both smokes and the browser server and fails on any warning ([aot.md](aot.md)); CI is still the owner's step (Q2-Q35).

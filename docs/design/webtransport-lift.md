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
| Idle timeout, stream limits | `IdleTimeout`, `MaxInbound*Streams` | same | unchanged |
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

Linux x64, msquic from the system package, `tests/OpenTransport.WebTransport.Tests` (TUnit, 86 test cases).

| Run | Result |
| --- | --- |
| Ported loopback tests against our QUIC (11 session tests) and the ported protocol cases (varint, Huffman, QPACK, error-code mapping, structured fields, capsules, SETTINGS) | all pass, on the first run that could build |
| Capture replay (6 captured clients, plus 2 gap tests) | all pass (section 5) |
| Hardening tests before the fixes | 24 of 86 fail, exactly the hardening tests: 5 GOAWAY and duplicate QPACK stream cases time out at 10 s (no close), 13 malformed-field cases time out (the request reaches the application; the uppercase-name case already passed), the request and stream pending limits, the truncated capsule, the outgoing field checks and the encoder check fail |
| After the fixes | 86 of 86 pass in 3 s |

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
allocation itself is at the claimed length, before the bytes arrive: finding N1);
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
| F8 | `StructuredFieldStrings.SkipParameters` | parameters after a member are skipped up to the next comma without being parsed, so `"a";;;==` is accepted as `a` (RFC 9651 section 4.2) | strict parameter grammar | open: issue to file |
| F9 | `WebTransportListener.HandleRequestAsync` | the request is handed to the application before the peer's SETTINGS arrived (draft-matrix section 6, rule 5), and without checking that the peer's SETTINGS enable WebTransport | wait for the peer SETTINGS with a configured timeout, refuse a peer without WebTransport settings; belongs with the draft negotiation | open: Q2-2 (pinned as an expected gap in `CaptureReplayTests`) |
| F10 | `Http3Connection` (every inbound stream) | no deadline: a stream that sends part of its first varint, or a request stream that never finishes HEADERS, holds a task and a QUIC stream for the life of the connection; the buffered streams of an unknown session (32) have no age limit either | per-stream and per-buffer deadlines through `TimeProvider`, named options | open: issue to file |
| F11 | `Http3Connection.ReadHeadersAsync`, `ReadControlStreamAsync`, `WebTransportSession.ReadConnectStreamAsync` | unknown frames are skipped without a cap on the number or total size (a peer sends 0-length frames or one 2^62 byte frame for ever, bounded only by its own bandwidth and by the idle timeout); `WebTransportSession.ConnectAsync` accepts any number of 1xx responses | cap skipped bytes per stream and interim responses per request | open: issue to file |
| F12 | `WebTransportListener` | no limit on the number of connections or sessions per listener (the QUIC `ListenBacklog` and stream limits bound each connection only) | `MaxConnections`, per-connection `MaxSessions` enforced by refusing the CONNECT | open: issue to file |
| F13 | `Capsule.ReadCapsules` caller | an unknown capsule larger than 64 KiB closes the session (ExcessiveLoad) where RFC 9297 section 3.2 says to skip unknown capsules; safe but not interoperable with a peer that sends large grease capsules | skip without buffering | open: issue to file |
| F14 | `Http3Connection` fire-and-forget tasks (`_ = AcceptStreamsAsync()`, `_ = HandleInboundStreamAsync(...)`) | catch lists are specific, but an exception outside them (for example `InvalidOperationException` from a closed stream) becomes an unobserved task exception and the stream is leaked until the connection ends | observe the tasks, fault the connection on an unexpected exception | open: issue to file |
| F15 | `WebTransportSession`, `WebTransportListener`, `Http3Connection` | best-effort close paths catch `QuicException`, `ObjectDisposedException`, `InvalidOperationException` and `TimeoutException` and drop them (`CloseAsync`, `CompleteConnectStreamAsync`, `RejectAsync`, `Http3Connection.CloseAsync`); each is a specific catch where the peer is gone, none hides a failure of the caller's request, but none logs | an event source or logger so the drop is counted; keep the catches specific | open: issue to file |
| F16 | `WebTransportSession.IsCertificateHashAllowed`, `CloseTimeout` | `DateTime.UtcNow` and `Task.WaitAsync(TimeSpan)` read the system clock directly | `TimeProvider` injected | open: issue to file |
| F17 | `WebTransportListenerOptions`, `WebTransportClientOptions` | mutable option classes read after the call starts; negative or oversized limits reach the QUIC layer unvalidated | immutable options with validation | open: Q2-Q5 |
| F18 | `Http3Connection.StartAsync` | the control stream is opened (and awaited) before the accept loop starts, so a peer that grants no unidirectional stream credit leaves the server connection without a reader: no request on it is processed until the idle timeout (found when the raw test client first allowed no streams: a test timed out) | start the accept loop before the control stream is opened, and bound the wait for the credit | open: issue to file |

### 4.1 Round 2: the Opus review of the first head

The review of the first head (`7854bb5`) found one blocker and eleven smaller items. The ledger is
`reviews/q2-0-opus.md` of the coordination board and is also on the pull request. Each fixed item has a failing-first test in
`SessionHardeningTests`; commit `6626e2e` holds the tests and the fix commit follows it.

| # | Where | Scenario | Fix | State |
| --- | --- | --- | --- | --- |
| B1 | `WebTransportSession` datagram queue | DATAGRAM capsules of 65,536 bytes: the queue kept 1,024 entries, 64 MiB per session, 6.4 GiB per connection (the capsule cap bounds the parse buffer, not what the session retains) | the queue is bounded in bytes too (`ReceivedDatagramQueueMaxBytes`, default 1 MiB, oldest dropped first) and a payload longer than `Http3Connection.MaxDatagramLength` (1,500, the largest packet msquic sends) is dropped on the capsule path and dropped by the QUIC layer (`DatagramMaxReceiveLength`, counted on its `receive_dropped` meter) | fixed |
| N1 | `Http3FrameReader.ReadPayloadAsync` | HEADERS and SETTINGS payloads are allocated at the claimed length (up to 64 KiB) before a byte arrives: 5 bytes pin 80 KiB | grow as bytes arrive, or a per-connection budget, together with the read deadlines (F10) | open: work package Q2-1 |
| N2 | `WebTransportSession.ReadConnectStreamAsync` | data after a CLOSE capsule was accepted and the session stayed open until the stream ended | the session ends when CLOSE is received; any further capsule or byte resets the CONNECT stream with H3_MESSAGE_ERROR (and `Closed` still reports the close) | fixed |
| N3 | `Http3Connection.HandleInboundStreamAsync` | a FIN of a QPACK stream and a reset of a QPACK or the control stream were swallowed | H3_CLOSED_CRITICAL_STREAM closes the connection (not when the stream ends because this endpoint is shutting down) | fixed |
| N4 | `Http3Connection.ReadControlStreamAsync` | a server GOAWAY whose identifier is not a client bidirectional stream, and MAX_PUSH_ID received by a client, are accepted (client side only) | H3_ID_ERROR and H3_FRAME_UNEXPECTED | open: Q2-1 |
| N5 | `WebTransportListener.HandleRequestAsync` | `:path` without a leading `/`, no `:authority` syntax or `host` comparison, a repeated `origin` or `wt-available-protocols` | refuse as malformed | open: Q2-1 |
| N6 | `WebTransportSessionRequest.AcceptAsync`, `WebTransportSession.ConnectAsync` | the chosen protocol is not checked against the offered ones, on either side | `ArgumentException` on the server, a protocol error on the client | open: Q2-1 |
| N7 | `WebTransportSession.SendDatagram` | the pooled buffer that held the payload went back to the pool uncleared | returned with `clearArray: true` | fixed |
| N8 | `WebTransportSession.ConnectAsync`, `WebTransportListener.ListenAsync` | options were checked after the handshake or not at all: `MaxPendingIncomingStreams` of 0, certificate hashes of the wrong length, null or empty protocols, headers | validated before anything is sent: stream and queue limits in range (`MaxIncomingStreams` of 0 is refused by the client and the listener), `IdleTimeout` zero (the QUIC default), positive or `Timeout.InfiniteTimeSpan` and no other negative value, at most 32 protocols of 1 to 256 characters, 32-byte hashes, header names and values by the field rules, no `wt-available-protocols` header, request fields at most 64 KiB | fixed (immutability stays open: Q2-Q5) |
| N9 | `Capsule.DecodeClose` | an invalid UTF-8 reason closed with H3_GENERAL_PROTOCOL_ERROR (0x101) | H3_MESSAGE_ERROR (0x10E), as the other malformed capsules | fixed |
| N10 | `Http3Connection` fire-and-forget tasks, `WebTransportListener` 503 path | exceptions outside the catch lists go unobserved (no peer input reaches them) | observe the tasks and fault the connection | open: with F14, Q2-1 |
| N11 | this document | claimed that the capsule length cap bounds the buffer ("bounded") and that the claimed-length allocation is sound | the "checked and sound" paragraph above says what the cap does and does not bound | fixed |

The work package that follows (Q2-1, hardening before internet exposure) has its scope and order in
[open-points.md](open-points.md).

## 5. Replay of the captured clients

`CaptureReplayTests` sends, over a hand-written HTTP/3 client on our QUIC layer (`RawHttp3Client`), the captured SETTINGS
payload byte for byte, reads the listener's SETTINGS, applies the client's accept rule from `spec/draft-matrix.md` section 4
to them, sends the captured CONNECT field section encoded by the lifted QPACK encoder, accepts it on the server, and then
uses the session: a bidirectional and a unidirectional WebTransport stream and a datagram each way. The capture files are
copies (`tests/OpenTransport.WebTransport.Tests/Captures`, origin commit in its README; open point Q2-Q7).

The listener's SETTINGS are `0x6` (max field section size 65 536), `0x8` = 1, `0x33` = 1, `0xffd277` = 1, `0x2b603742` = 1
and `0xc671706a` = 100 (the number of sessions it accepts), plus the QUIC `max_datagram_frame_size` parameter.

| Client (capture) | SETTINGS replayed | CONNECT replayed | Listener's SETTINGS acceptable to the client | Result | Gap |
| --- | --- | --- | --- | --- | --- |
| Chrome 158.0.8127.88 (`chrome-all-1`) | 7 entries incl. GREASE | 7 fields, `sec-webtransport-http3-draft02: 1` | yes (`0x2b603742` and a datagram codepoint) | accepted, 200, streams and datagrams usable both ways | no `sec-webtransport-http3-draft: draft02` reply (matrix section 2, row 02; the captures `draft02-no-response-header` connected without it) |
| Firefox 161.0 (`firefox-all-1`) | 6 entries | 17 fields (browser headers) | yes (adds `0x8` and QUIC datagrams) | accepted, 200, usable | the same reply header gap |
| `wtransport` 0.7.2 (`rust-wtransport-all-1`) | 6 entries (reads none of ours) | 5 fields, no draft header, no origin | not read by the client | accepted, 200, usable | none |
| Dart client 0.1.0 (`mac-dart-all-1`) | 6 entries | 6 fields, draft-02 header | yes (as Firefox, inferred rule) | accepted, 200, usable | the same reply header gap |
| Safari 27.2, draft 07 line (`apple2-safari-d07-1`) | 9 entries incl. `0x14e9cd29`, `0xc671706a`, `0x2b61`, `0x2b64`, `0x2b65` | 7 fields, `wt-available-protocols: ""` (empty list) | yes (`0x33`, `0xc671706a`, `0x8`, none of the flow-control settings) | accepted, 200, usable | the value of `0xc671706a` is 100 where the capture used 1 (what Safari accepts is unknown, matrix section 8) |
| Safari 27.2, drafts 02, 07 and 13 (`apple2-safari-d02+07+13-1`) | 9 entries | 7 fields | yes | accepted, 200, usable | as above |

Expected gaps pinned (each test passes while the gap exists and fails when it closes, so the marker is removed with the fix, in Q2-2):

| Gap | Test | Matrix cell |
| --- | --- | --- |
| the draft-02 reply header is not sent | `TheListenerAcceptsTheCapturedClient` (Chrome, Firefox, Dart) | section 2, row 02, "Request header" |
| a request is handed to the application before the peer's SETTINGS arrived | `ARequestBeforeTheClientSettingsIsAnsweredToday` | section 6, rule 5 |
| `:protocol webtransport-h3` (draft 15 and later) is answered 501 | `TheDraft15ProtocolTokenIsAnsweredWith501Today` | section 2, rows 15 to 17 |

Not covered: draft 13 and 17 codepoints on the server side (no captured client needs them), per-peer SETTINGS, Firefox's second
connection and its GREASE frame on the control stream (the capture holds the frame type, not its payload), Safari's CONNECT
for drafts 13 and 15 (no passing capture), real browsers (Q2-2, run by the Mac and Ubuntu hosts).

## 6. AOT

`tests/AotSmoke.WebTransport` (a listener and a client session on loopback, a stream echo, a datagram echo, a clean close)
published with `dotnet publish -c Release` and `PublishAot` on linux-x64: 0 warnings, 0 errors, and the native binary
prints `OK: stream echo over loopback`, `OK: datagram echoed`, `OK: session closed` and exits 0. The project is not in
`.github/workflows` (the spike touches no workflow): open point Q2-Q6.

# WebTransport draft matrix: design of the implementation (work package Q2-2)

Status: design note written before the code (commit 1 of `wp/q2-2-draft-matrix`) and revised after the round 1 review (round 2:
default list, static SETTINGS, kit hardening). The result, the per-draft test table and the deviations are in
[webtransport-lift.md](webtransport-lift.md) section 5 and in [open-points.md](open-points.md) (Q2-Q17 to Q2-Q26).

Input: `DESIGN-LOCK.md` D3 of the spec repository ("a server identifies the draft the peer speaks and speaks that draft,
several at once; a client sends every codepoint it supports"), `spec/draft-matrix.md` (every cell below names its section) and
the capture files under `conformance/captures/` (read only). Where a capture and a text disagree, the capture wins, as the
matrix says.

## 1. What the code does today, and why it is not enough

`Http3Settings.EncodeLocalSettings` sends one static set, before the peer's SETTINGS are known: `0x6`, `0x8`=1, `0x33`=1,
`0xffd277`=1, `0x2b603742`=1, `0xc671706a`=`MaxSessionsPerConnection`. `IndicatesWebTransport` accepts a peer that sends a
datagram codepoint and one of three WebTransport codepoints, and the listener serves `:protocol webtransport` only. The
consequences, each pinned as an expected gap in `CaptureReplayTests`:

| Gap | Matrix cell |
| --- | --- |
| no `sec-webtransport-http3-draft: draft02` reply to a draft-02 request | section 2 row 02 |
| `:protocol webtransport-h3` (drafts 15 to 17) is answered 501 | section 2 rows 15 to 17 |
| a peer of drafts 13, 15, 17 gets a SETTINGS that carries nothing of its draft (`0x14e9cd29`, `0x2c7cf000`, `0x20b8933b`, the initial limits) | section 2 rows 13 to 17 |
| the client speaks the 07 and 02 lines at once, with one request shape | section 6 |

## 2. The model: seven lines, sixteen drafts

A handshake cannot tell some drafts apart (matrix section 2, last paragraph): the SETTINGS codepoints and the request are the
same bytes. The table therefore has one row per wire shape, called a line, and each row says which draft numbers it covers.
`WebTransportDraft` (public enum) names the line by its first draft; the XML docs list the draft numbers.

| `WebTransportDraft` | Drafts | Announced by (peer SETTINGS) | Datagram setting the peer must send | `:protocol` | Request header `sec-webtransport-http3-draft02: 1` | Session limit on the wire | Flow-control settings |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `Draft02` | 02, 03 | `0x2b603742`=1 | `0x33`=1 or `0xffd277`=1 | `webtransport` | required | none | no |
| `Draft04` | 04, 05 | `0x2b603742`=1 and `0x2b603743`>0 | as `Draft02` | `webtransport` | required | `0x2b603743` = limit | no |
| `Draft06` | 06 | `0x2b603742`=1 and `0x3c48d522`>0 | as `Draft02` | `webtransport` | optional (the browsers still send it) | `0x3c48d522` = limit | no |
| `Draft07` | 07 to 12 | `0xc671706a`>0 | `0x33`=1 | `webtransport` | forbidden | `0xc671706a` = limit | no (see Q2-Q20) |
| `Draft13` | 13, 14 | `0x14e9cd29`>0 | `0x33`=1 | `webtransport` | forbidden | `0x14e9cd29` = 1: one session, no flow control | no |
| `Draft15` | 15, 16 | `0x2c7cf000`=1 | `0x33`=1 | `webtransport-h3` | forbidden | none | `0x2b61`, `0x2b64`, `0x2b65` |
| `Draft17` | 17 | `0x20b8933b`=1 | `0x33`=1 | `webtransport-h3` | forbidden | none | `0x2b61`, `0x2b64`, `0x2b65` |

"Forbidden" means a request that carries the header is not a request of that line (section 4). The lines up to 06 do not need the
server to enable extended CONNECT (`0x8`) before a client sends its request, as Chrome does not (matrix section 4,
`no-connect-protocol`); the lines from 07 on do, as Firefox does for every line (Q2-Q26).

**Default lists (Q2-Q27).** The default `Drafts` of the client and of the listener are `Draft13`, `Draft07` and
`Draft02`: the lines whose codepoints a capture of a real client covers. `Draft04` and `Draft06` are opt-in: `0x2b603743` and
`0x3c48d522` are in no capture of any client and no captured browser speaks those lines (owner decision on Q2-Q25); if the Safari row of
the browser runbook shows Safari accepts them, they can join the default. `Draft15` and `Draft17` are opt-in, because this library does not hold its sends and stream opens to the limits a peer
announces (Q2-Q20) and sends no `reset_stream_at` parameter (Q2-Q21): a default client that preferred them would turn a server that also
offers the 02 line into a session that a conforming draft-17 server can end with a flow-control error. Draft 13 is honest: it is sent
with the value 1, which means one session and no flow control.

**What the captures show of Safari, and the line reported for it.** Safari 27.2 sends `0xc671706a`=1 and `0x14e9cd29`=1 together
(and the three flow-control settings, never `0x2b603742`). It connects to a server that sends `0xc671706a` (alone, or with
`0x14e9cd29`, `0x2c7cf000` or the draft-02 codepoints) and refuses a server that sends `0x14e9cd29` without `0xc671706a`
(`apple-safari-draft13-1`), so its behaviour is the 07 line. Its CONNECT (`:protocol webtransport`, no draft header,
`wt-available-protocols`) fits both lines, and the library picks the first announced line in its list, `Draft13`. A session of such a
peer reports `Draft13` and the connection is held to one session (section 3.1); an application must not branch on `Draft07` versus
`Draft13` for Safari. The datagram setting of the
lines up to 06 is either codepoint (captured: both browsers send both and accept either); from 07 on it is `0x33` only
(matrix: "`0x33` = 1 and QUIC datagrams required").

The table is data (`Http3/WebTransportDraftProfile.cs`: one immutable record per line, one static array). Detection, the SETTINGS
a server sends, the request shape of a client and the response header are all derived from the rows; there is no `if (draft == ...)`
chain. A test checks the table against literal values written from the matrix, so a wrong row cannot pass by being wrong in both.

## 3. SETTINGS: who sends what, and when

### 3.1 The server's SETTINGS: one static frame, or an answer to the peer

RFC 9114 section 7.2.4.2 says that an endpoint "MUST NOT require any data to be received from the peer prior to sending the SETTINGS
frame" and that the frame is sent as soon as the transport can send. Matrix section 6 rule 1 says the same for the draft codepoints (the
server speaks first and sends the union). Evidence for a union, from the captures:

| Set sent to Safari 27.2 | Result | Capture |
| --- | --- | --- |
| `0x33`, `0xc671706a`=1 | pass | `apple2-safari-d07-1` |
| plus `0x14e9cd29`=1, `0x2b603742`=1, `0xffd277`=1 | pass | `apple2-safari-d02+07+13-1` |
| plus `0x2c7cf000`=1 | pass | `apple2-safari-d07+15-1` |
| plus `0x20b8933b`=1 and `0x2b61`, `0x2b64`, `0x2b65` | **refused** | `apple2-safari-d07+17-1` |
| `0x14e9cd29`=1 and the three flow settings, no `0xc671706a` | **refused** | `apple2-safari-d13+flow-1` |
| `0x14e9cd29`=1 without `0xc671706a` (with or without the draft-02 codepoints) | **refused** | `apple-safari-draft13-1`, `apple-safari-0x14e9cd29-1` |

Chrome 158 and Firefox 161 accept the matrix profile `all` (every codepoint of the 02, 07, 13, 15 and 17 lines, flow-control settings
included), and the Dart client and `wtransport` accept `all` or `draft02`. So a union without the flow-control settings and without
`0x20b8933b` is accepted by every captured client. The union of the three default lines contains only codepoints and values that a
capture covers (`d02+07+13` for Safari). The settings of the 04 and 06 lines (`0x2b603743`, `0x3c48d522`) are in no capture of any
client, so those lines are opt-in; so are session-limit values other than 1 next to `0x14e9cd29`, which the static frame never sends.

**Mode 1, the default (no line that needs flow-control settings): one static frame, sent at once.** The server opens its control stream
without waiting and sends the base (`0x6`, `0x8`=1), the datagram settings the enabled lines need and every enabled line's settings, the
same frame to every peer. The three default lines give `0x33`, `0xffd277`, `0x2b603742`, `0xc671706a`=1,
`0x14e9cd29`=1, exactly the set of the Safari capture `apple2-safari-d02+07+13` (with `0x6` and `0x8`=1 as before). Every session-limit setting says 1 when `Draft13` is enabled (Q2-Q19: flow control is not implemented, and 1 with 1 is the
only pair captured as accepted by Safari); without `Draft13` they say `MaxSessionsPerConnection`. What the server enforces is decided
per peer, from the lines the peer announced: a peer that announced `Draft13` is held to one session, every other peer to
`MaxSessionsPerConnection`, so Chrome (which announces only the 02 line and ignores the limit settings) is not held to one. A
connection that announced `Draft13` is held to one session whatever line each of its sessions speaks (a peer announcing 02 and 13, as
our own default client does, gets one 02 session too): safe, stricter than needed, and it matters only if a browser pools sessions.
The settings of the 04 and 06 lines contain those of the 02 line, so a draft-02 client that meets a listener of only `Draft04` or `Draft06` sees
its own line announced, sends its request, and gets a 400 (its peer has not announced the session limit those lines need) instead of
an error before the request.

**Mode 2, only when the list has `Draft15` or `Draft17` (opt-in): the server answers the peer.** The flow-control settings and
`0x20b8933b` must not go to a peer that refuses them (Safari), and a draft 15 to 17 peer needs them, so the server opens its control stream
after the peer's SETTINGS arrived and sends the base plus the settings of the lines the peer announced and the listener speaks (one value per
line) and the datagram settings those lines need. A peer that announced none of them gets the base only. This deviates from RFC 9114
section 7.2.4.2. Why it is bounded and acceptable here: the wait ends with the peer's SETTINGS or the `SettingsTimeout` of
`EnforceSettingsDeadlineAsync` (the connection is closed with H3_MISSING_SETTINGS, which the peer would earn anyway); a conforming client
sends its SETTINGS at once (Chrome 158 does, and passed in the headless run; neqo, quic-go and System.Net.Http do by design) so it
costs about zero round trips; only a non-conforming client that also waits for the server first would stall, for that bound. It is
used only by an operator who opted into the lines that are not fully supported anyway. Safari is the one client whose order is not
proven for this mode: the Safari row of the browser runbook records that it connects to a listener with `Draft17` in its list (it proves
that Safari does not wait). Open point Q2-Q25 asks the owner to confirm the deviation, and the spec repository's matrix rule 1 should
say "mode 1 sends the union at once; mode 2 answers after the peer's SETTINGS".

The wait of the server for the stream credit it needs to open its control stream is a timer of its own in both modes (in mode 2 it
starts when the peer's SETTINGS arrived, so a slow peer does not use up its time).

What a line sends, for a peer that announced it (mode 2), or to every peer (mode 1, all enabled lines at once):

| Line | Server SETTINGS entries |
| --- | --- |
| `Draft02` | `0x2b603742`=1 |
| `Draft04` | `0x2b603742`=1, `0x2b603743`=limit |
| `Draft06` | `0x2b603742`=1, `0x3c48d522`=limit |
| `Draft07` | `0xc671706a`=limit |
| `Draft13` | `0x14e9cd29`=1 |
| `Draft15` | `0x2c7cf000`=1, `0x2b61`, `0x2b64`, `0x2b65` |
| `Draft17` | `0x20b8933b`=1, `0x2b61`, `0x2b64`, `0x2b65` |
| any of `Draft02` to `Draft06` | `0x33`=1 and `0xffd277`=1 |
| any of `Draft07` to `Draft17` | `0x33`=1 |

`limit` is 1 when a line with a single session (`Draft13`) is among the lines sent, else `MaxSessionsPerConnection`. The initial limits of
the 15 and 17 lines are the largest the draft allows (streams 2^60, data 2^62-1; Q2-Q20), because a smaller number is a cumulative cap
that only the capsules would raise. `0x1` and `0x7` stay unsent (their default is 0, what the captured clients use).

### 3.2 The client announces everything it supports

`WebTransportClientOptions.Drafts` (an `IReadOnlyList<WebTransportDraft>`, default `Draft13`, `Draft07`, `Draft02`, copied when
`ConnectAsync` starts) is the list of lines the client speaks and its order of preference. The client sends `0x6`, `0x8`=1, the
datagram codepoints its lines need and every line's codepoints with the value 1 (the value of a session limit sent by a client "is
not significant", draft 07), plus the flow-control settings (unbounded, as above) when it lists `Draft15` or `Draft17` (opt-in, Q2-Q27).
It does not wait for the server first.

After the server's SETTINGS arrive, the client takes the first line of its list that the server announced (the same rules as
section 4, applied to the SETTINGS of the server) whose extended-CONNECT rule holds: the lines from 07 on need `0x8`=1 from the server, the
lines up to 06 do not, as Chrome does not ask for it (Q2-Q26). If there is none, `ConnectAsync` throws
`WebTransportException` (`NotSupported`) whose message names the lines offered and the lines the server announced. Then it sends the
request in the shape of that line.

## 4. Detection of the draft a peer speaks

Input: the peer's SETTINGS and, on a server, the CONNECT request. Output: one line, or a refusal.

1. **Announced lines.** A line is announced when every setting of its "Announced by" column is present with an acceptable value and
   the peer sent a datagram setting its line accepts. A line missing a part (a `0x2b603743` without `0x2b603742`, `0xc671706a`
   without `0x33`) is not announced; that is not an error on the connection, the peer simply does not speak it. Lines the
   listener does not support (`Drafts`) are not announced either.
2. **Several lines at once** are normal (`wtransport` sends the 02 and the 07 line, Safari the 07 and 13, draft 17 says a client
   sends one setting per draft it supports). All of them are answered (section 3.1), the request chooses.
3. **The request chooses.** From the announced lines, in the preference order of the listener (default highest first), the first
   whose request shape fits: the token `:protocol` equals the line's token, and the draft-02 header is present with the value `1`
   when the line requires it, absent when it forbids it, either when optional. None fits: the request is answered 400 and the
   connection stays (Q2-Q12 is kept: a plain HTTP/3 client is not a protocol error); the diagnostics counter `refused` is tagged
   `draft-mismatch` or `no-draft`. `CONNECT` with another token is 501 as before.
4. **Ambiguity.** Drafts 02 and 03 (and 04 and 05, 07 to 12, 13 and 14, 15 and 16) are one line: the session reports the line
   (`WebTransportSession.Draft`), never a draft number a handshake cannot show. A draft-12 peer is detected as `Draft07` (its flow-control
   settings are not answered, Q2-Q20).
5. **Strict values.** A setting sent twice, a reserved HTTP/2 identifier, a Boolean setting (`0x8`, `0x33`, `0x2b603742`, `0x2c7cf000`,
   `0x20b8933b`) with a value above 1 are H3_SETTINGS_ERROR on the connection (Q2-Q23; the draft-17 text names the last as an error
   for a client, the others follow RFC 9220 and RFC 9297). A value of 0 on a Boolean is "not announced". Unknown identifiers and
   GREASE are ignored (matrix rule 3). A request header `sec-webtransport-http3-draft02` that is repeated or has another value
   than `1` is a malformed request (H3_MESSAGE_ERROR, like the other repeated single-value fields).
6. A request is not processed before the peer's SETTINGS arrive: unchanged (Q2-1, F9).

## 5. Responses

200: `:status`, `wt-protocol` when the application chose one, the application's headers, and `sec-webtransport-http3-draft: draft02`
when the request carried `sec-webtransport-http3-draft02: 1` (lines 02, 04, 06; the matrix says the browsers accept a 200 without it
but an earlier interoperability proof against Kestrel needed it, so it is sent: the interoperable behaviour). The client side reads it
leniently in one respect only: absent is accepted for the lines that define it (the browsers do the same, `draft02-no-response-header`
captures), present with another value than `draft02` is a protocol error (Q2-Q22). Every other line has no response header.
Rejections are as before.

## 6. Limits, budgets, deadlines

The new code paths add no allocation that depends on peer input beyond the SETTINGS frame that is already budgeted (4 KiB cap, a
dictionary of at most that many entries); the detection runs once per connection over that dictionary; the response header is a
constant. The `SettingsTimeout`, the budgets, the caps and the deadlines of Q2-1 are untouched; the wait of the server for the
peer's SETTINGS is the wait of `EnforceSettingsDeadlineAsync`. Options are copied into `Http3Limits` when the listener starts or the
client connects (finding F17): `Drafts` is copied into an immutable array of profiles there and not read again. The new option is an
`IReadOnlyList<WebTransportDraft>`, replaced as a whole (the other options stay mutable, Q2-Q5).

## 7. What is not implemented, and why (decided here, written as open points)

| Id | What | Evidence | Decision |
| --- | --- | --- | --- |
| Q2-Q20 | Session flow control (drafts 12 to 17: `WT_MAX_DATA`, `WT_MAX_STREAMS`, the blocked capsules) | Safari 27.2 connects with a server that sends none of it and refuses a server that sends the settings (section 3.1); a value of 1 for `0x14e9cd29` switches it off (draft 13 text); no browser speaks 15 to 17 | not implemented. The 15 and 17 lines advertise unbounded initial limits; the capsules are skipped by length like any unknown capsule (F13), so they are accepted and ignored safely. Gap: this endpoint does not hold back its own sends or stream opens to the limits a peer announced, so a 15 to 17 peer with small limits can end the session with a flow-control error. Draft 12 is detected as `Draft07` and gets no flow settings. A package of its own when the first 15 to 17 client exists |
| Q2-Q21 | `reset_stream_at` QUIC transport parameter (drafts 10 and later; required by 14 and later) | msquic 2.6.4 has `ReliableResetEnabled` and the generated binding has the setting bit, but `QuicConnectionOptions` does not expose it. No captured client (Chrome 158, Firefox 161, Safari 27.2, `wtransport`, Dart) needs it: all connected to servers that did not advertise it | gap, documented. A small QUIC-layer package (option, settings bit, functional test) when a client needs it; it is a QUIC-layer change and would need the functional suite, which this package does not run |
| Q2-Q24 | Real browsers | the hosts own them (Q2-2b) | `docs/runbooks/browser-interop.md` and `tests/BrowserInterop.Server` are the ready-to-run kit |

## 8. Tests

| Test class | What it proves |
| --- | --- |
| `DraftProfileTests` | the table equals literal values from the matrix; draft numbers 2 to 17 map to the right line, 1 and 18 map to none; the announced lines, the emitted entries and the limit rule for each combination; duplicate, reserved and Boolean-above-1 refusals |
| `DraftMatrixTests` (one case per draft, 02 to 17) | a raw HTTP/3 client sends exactly the codepoints and request of that draft over our QUIC: the server's detection (`WebTransportSession.Draft`), its SETTINGS reply (present and absent identifiers, values), the 200 and its headers, a bidirectional stream, a unidirectional stream and a datagram each way |
| `DraftNegativeTests` | conflicting and duplicate settings, Booleans above 1, a CONNECT without the settings of its line (400), a header or a token of another line (400), `webtransport-h3` served for 15 and later, the two-line peer (02 and 07) in both request shapes, a listener restricted to one draft answering a peer of another, the plain HTTP/3 client |
| `DraftPairTests` | our client against our listener: every pair of one offered line and one served line (7 x 7): matching pairs connect and use the session, others throw `NotSupported` with the lines in the message; the default client against every single-line listener; the default listener against every single-line client |
| `CaptureReplayTests` | the six captured clients: the gap markers are gone; the draft-02 echo header for Chrome, Firefox and the Dart client; none for `wtransport` and Safari; Safari's SETTINGS answered without flow-control settings; the detected line per client |
| `DraftDefaultTests` | the default lists, a default client against a listener of 17 and 02 speaks 02, the static frame is sent at once and is the same for every captured client, the client's extended-CONNECT rule |
| `DraftKitTests` | the browser kit: loopback by default, escaping and cutting of peer text, strict arguments |
| `ControlStreamTests`, `RequestGateTests`, `CapTests`, `ParserFuzzTests` | the credit timers of both modes, the new SETTINGS encoder; the 2,000-mutation fuzz covers the new announcement and emission code |

Gates: build with warnings as errors, CSharpier, the whole WebTransport suite twice with `--fail-on-unobserved-task-exceptions`,
`tests/AotSmoke.WebTransport` published with `PublishAot`, markdownlint, banned terms, PublicAPI files. The functional suite of the
QUIC layer runs only if QUIC-layer source changes (it is not expected to).

## 9. Public API of the package, and the browser kit (Q2-2b)

New public members: the enum `WebTransportDraft` (the seven lines), `WebTransportClientOptions.Drafts` and
`WebTransportListenerOptions.Drafts` (an `IReadOnlyList<WebTransportDraft>` replaced as a whole, copied when the connection or the
listener starts), `WebTransportSession.Draft` and `WebTransportSessionRequest.Draft` (the line detected for the session), and
`WebTransportSession.PeerSettings` (a read-only identifier-to-value view of the SETTINGS the peer sent, unknown and GREASE identifiers
included, for diagnostics and interoperability reports; the library has read them already). It adds no way to change what is
negotiated.

`tests/BrowserInterop.Server` (an AOT-compilable console) listens on the loopback address (`--bind` widens it, with a warning: anyone who
can reach the port can open sessions) on the port given as its argument with a throw-away ECDSA P-256 certificate
valid for 13 days, echoes every stream and datagram, and prints per connection the detected line and the peer's SETTINGS. It prints the
certificate hash for the page. The page is one static file the human opens with `file://` (serverCertificateHashes works against an IP
address). `docs/runbooks/browser-interop.md` is the runbook. A headless browser is used once if one is installed and can run without
installing anything; the result is recorded in the runbook. What a peer sends is printed escaped (control characters below 0x20, 0x7F
to 0x9F as `\xNN`; U+2028, U+2029 and the invisible format characters of category Cf, among them the bidirectional controls, as
`\uNNNN` or `\UNNNNNNNN`; a backslash as `\\`, so a peer cannot forge an escape, issue OpenTransport.Quic-archive#10) and each value is cut at 256 characters,
because a close reason, a message or a response header can still hold them and a terminal executes escape sequences. The command line is parsed strictly (`--drafts` takes
names, never numbers, and each at most once; a malformed argument prints the usage and exits with 64).

## 10. Safari datagrams (Q2-2c, issue 8)

The macOS browser rows (Safari 27.2, loopback, the kit on `main` at `6ae98f3`) connect. The default list is reported as `Draft13`. The list `Draft07,Draft13,Draft17` is reported as `Draft07`. Both rows echo a bidirectional stream (10 bytes) and read a unidirectional stream (9 bytes), then close with code `7` and reason `done`. The page fails on the datagram step. The server never prints `datagram N: echoed`. Chrome 158 and Firefox 160 on the same server pass that step as `Draft02`. No protocol change is made here: the bytes of a Safari datagram are not in any capture, and a guessed prefix would be a workaround.

### 10.1 What the code and the drafts already decide

**(a) The datagram setting.** `Draft07` and `Draft13` are announced only when the peer sends `0x33` = 1 (`WebTransportDraftProfile.cs`, the `s_datagramSettings` row and `IsAnnouncedBy`). Safari sends `0x33` = 1, and the session was accepted, so that check passed. The server sends `0x33` = 1 whenever a line from `Draft07` upward is enabled (`EncodeSettings`). `0x2b61`, `0x2b64` and `0x2b65` are the flow-control settings, not datagram enables (`Http3SettingsIdentifier`). Draft 13 says flow control is off when either side sends the session limit as 1; both sides send 1, and Safari did send stream data, so the missing flow-control capsules are not what blocked the datagram. Draft 13 counts only stream data in `WT_MAX_DATA`.

**(b) Quarter stream id versus session id, for this session.** Draft 07 and draft 13 put the WebTransport payload unmodified after the Quarter Stream ID of the CONNECT stream (RFC 9297 section 2.1). The send path writes `SessionId / 4` and the receive path looks the session up as `quarter * 4` (`WebTransportSession.SendDatagram`, `Http3Connection.ReceiveDatagramsAsync`). The captured Safari CONNECT is the first client bidirectional stream, session id 0 (`apple2-safari-d02+07+13-1.json`, the `wt-bidi` entry). Quarter id 0 and session id 0 are the same one-byte varint `0x00`, so that difference cannot drop this session's datagram.

**(c) `max_datagram_frame_size` on this server.** The listener sets `DatagramReceiveEnabled`, and the QUIC configuration advertises the transport parameter (`WebTransportListener`, `MsQuicConfiguration`). Chrome and Firefox completed a datagram echo against that listener, so the server offers the parameter and accepts a peer that offers it. Draft 13 section 3.1 requires both sides to send it with a value above 0. The stored captures do not say whether Safari sends it: `quicDatagramsAdvertised` is the capture server's own advertisement. A server learns the peer's answer from `QUIC_PARAM_CONN_DATAGRAM_SEND_ENABLED` at connect time (`QuicConnection.InitializeDatagramState`). If Safari omits the parameter, `SendDatagram` throws, the kit catches that exception, and it prints nothing.

**(d) The echo handler.** `EchoDatagramsAsync` is started for every accepted session. It does not read `session.Draft`. The page writes `hello-datagram` up to five times and fails the step when nothing comes back (`interop.html`).

### 10.2 What is still open, and why a guess is not a fix

`ReceiveDatagramsAsync` drops a datagram whose quarter stream id is not an open session, and it does not log the drop. A payload whose first byte is not `0x00` (the raw text `hello-datagram` starts with `0x68`) is that drop, and the connection stays up, which matches close `7`/`done`. An unparseable datagram would close the connection with `H3_DATAGRAM_ERROR`, which did not happen. The echo line is printed only after a receive and a successful send. The same missing line is therefore three different events: Safari sent no DATAGRAM frame, the bytes were dropped, or the send threw. `datagramsSeen` in the captures is 0 because the tool that wrote them had no datagram API. Until a decryptable capture distinguishes those three, there is nothing to change. The command and the frames are in the browser runbook.

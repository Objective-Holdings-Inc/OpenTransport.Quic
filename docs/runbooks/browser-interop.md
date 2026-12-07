# Browser interoperability run (Q2-2b)

Status: ready to run. The hosts (macOS, Windows, Ubuntu) run it with their real browsers and report the results to the owner
thread. This runbook is what Q2-2 delivers; the per-draft behaviour it checks is specified in
[draft-matrix-impl.md](../design/draft-matrix-impl.md) and the evidence it extends is `spec/draft-matrix.md` of the spec repository.

## What is in the kit

| Part | Where | What it does |
| --- | --- | --- |
| Test server | `tests/BrowserInterop.Server` | a WebTransport server (our listener) on a UDP port the system gives (`0`); prints the address it bound; echoes every bidirectional stream and every datagram, reads unidirectional streams; prints, per session, the draft line it detected, the SETTINGS of the browser and the request |
| Page | `tests/BrowserInterop.Server/interop.html` (copied beside the program) | one static file: connect, bidirectional echo, unidirectional send, datagram echo, close; shows PASS or FAIL per step and sets the page title to `PASS` or `FAIL` |

Nothing else is needed: the page is opened with `file://`, so there is no HTTP server to run. A page from `file://` can open a
WebTransport session to an IP address when the certificate is given by hash (`serverCertificateHashes`), which is how the page does
it.

## Prerequisites

- .NET 11 SDK and `libmsquic` 2.x (the same as for the test suite; on macOS the packaged library, see
  [native-build-and-packaging.md](../design/native-build-and-packaging.md)).
- A browser: Chrome or Edge (current), Firefox (current), Safari 26 or later. Nothing is installed by the kit.
- The server and the browser can be on different machines: start the server with `--bind <its LAN address>` and `--san <that address>`. Without `--bind` it listens on the loopback address only, because anyone who can reach the port can open sessions; `--bind` prints a warning. What a peer sends is printed escaped and cut at 256 characters.

## Certificate rules (why the server prints a hash)

A browser accepts a self-signed certificate for `serverCertificateHashes` only when all of these hold; the server's throw-away
certificate does:

- the key is ECDSA P-256 (an RSA key is refused);
- the validity period is at most 14 days (the server uses 13) and the certificate is valid now (the server starts it one hour ago, so a
  small clock difference between the machines does not matter);
- the SHA-256 hash of the DER encoding of the certificate is in the list the page passes. The server prints it in base64 (the page
  takes this) and in hex.

The certificate lists the address the server is reached at (the loopback address unless `--bind` says otherwise) and what you pass with
`--san` as names, and no other name: pass `--san localhost` if the page uses that name. It is made in memory at every start, and
written to no file or store, so two servers on one machine share nothing and each has its own hash: copy the query string the server
prints.

Safari: the earlier capture work (`conformance/captures/safari`) trusted a fixed certificate in the login keychain once and removed it
afterwards. Try the hash first; if Safari refuses the hash, record that (it is a finding) and use the keychain way.

## Steps

1. Build and start the server. It takes the UDP port the system gives it (`0`; a fixed port would collide with a second checkout
   that runs the same steps):

   ```text
   dotnet run --project tests/BrowserInterop.Server -c Release -- 0 --san <ip or name the browser uses>
   ```

   For a self-contained binary: `dotnet publish tests/BrowserInterop.Server -c Release -r <rid>` (Native AOT).

   Options: `--bind <ip>` (default: `127.0.0.1`), `--san <ip or name>` (repeatable), `--drafts Draft13,Draft07,...` (the lines the
   listener speaks, by name; default: `Draft13`, `Draft07`, `Draft02`; `Draft04`, `Draft06`, `Draft15` and `Draft17` are opt-in; see the
   table below). A malformed argument prints the usage and exits with 64.
2. The server prints the address it bound as one line, `bound: https://<address>:<port>/echo`, and then `?url=...&hash=...`. The
   page takes the address and the hash from that query string, so nothing in the page or in this runbook names a port. Open the page
   in the browser with the query string the server printed:

   ```text
   file:///<path to the build output>/interop.html?url=<URL-encoded bound address>&hash=<base64 hash, URL-encoded>
   ```

   Add `&protocols=proto-a,proto-b` to offer application protocols (the server picks the first), and `&autorun=1` to run on load.
   Otherwise press Run.

   To run two at once (two checkouts, or two drafts side by side), start a second server the same way in a second terminal: it
   prints its own `bound:` line and its own query string, and the two never share a port or a certificate. Open each page with the
   query string of its own server.
3. Read the page (each step is PASS or FAIL, then `RESULT: PASS` or `RESULT: FAIL`) and the server's lines for session `#n`: `draft=`,
   `peer settings:` and `request headers:`.
4. Stop the server with Ctrl+C. Repeat for each browser and for each `--drafts` row you want. A server started as a background
   job of a script (`&` in a non-interactive shell) starts with SIGINT ignored and keeps ignoring it (issue OpenTransport.Quic-archive#34, observed:
   `SigIgn` 0x6); stop such a server with `kill <pid>` (SIGTERM). Plain GNU `timeout -s INT` did not stop it either (not
   explained); `timeout --foreground -s INT` does.

## What to run and what is expected

The expected column is what the implementation is built to do from the captures; a different result is a finding to report, not a
failure of the runbook.

| Browser | `--drafts` | Expected | Why |
| --- | --- | --- | --- |
| Chrome, Edge | default | PASS, `draft=Draft02`, request header `sec-webtransport-http3-draft02: 1` | the draft-02 line (captures `chrome-*`) |
| Chrome, Edge | `Draft02` | PASS, as above | the same, single draft |
| Chrome, Edge, Firefox | `Draft17,Draft02` | PASS, `draft=Draft02` | a listener with an opt-in line answers each peer after its SETTINGS (Q2-Q25); the browsers must accept that order |
| Chrome, Edge | `Draft07,Draft13,Draft17` | connect FAIL | the browsers speak the draft-02 line only (matrix section 4) |
| Firefox | default | PASS, `draft=Draft02` | captures `firefox-*` |
| Firefox | `Draft07,Draft13,Draft17` | connect FAIL | as for Chrome |
| Safari | default | PASS, `draft=Draft13` (it announces the 07 and the 13 line and behaves as the 07 line; the session is held to one), the server sent its static frame: `0x33`, `0xffd277`, `0x2b603742`, `0xc671706a`=1, `0x14e9cd29`=1 | matrix sections 3 and 9 (this is the set of `apple2-safari-d02+07+13`) |
| Safari | `Draft13,Draft07,Draft04,Draft06,Draft02` | PASS, `draft=Draft13`; the static frame adds `0x2b603743`=1 and `0x3c48d522`=1 | **Q2-Q25:** these two codepoints are in no capture of any client; if Safari accepts them, `Draft04` and `Draft06` can join the default list later. Report a refusal |
| Safari | `Draft17,Draft07` | PASS, `draft=Draft07`, answered after Safari's SETTINGS with `0x33`, `0xc671706a`=100 and no flow-control setting | **Q2-Q25:** a pass proves that Safari does not wait for the server's SETTINGS first, and that a limit above 1 is accepted |
| Safari | `Draft07` | PASS, `draft=Draft07`, answered `0xc671706a`=100 | **open question** of matrix section 8: does Safari accept a limit above 1? |
| Safari | `Draft13` | connect FAIL | Safari refuses a server that does not send `0xc671706a` (`apple-safari-draft13-1`) |
| Safari | `Draft02` | connect FAIL | Safari does not speak the draft-02 line |

Also useful once per host: run the page twice in a row against the same server (a second session on a new connection), and run it
with `&protocols=proto-a,proto-b` and check `protocol=proto-a` in the connect step.

## What to report

For every row: the browser and its version, the operating system, the page's `RESULT`, the failing step if any, and the server's
`draft=`, `peer settings:` and `request headers:` lines (paste them). Where a result differs from "Expected", say so first.
New SETTINGS of a browser (identifiers not in `spec/draft-matrix.md` section 3) are the most valuable finding: they go to the matrix
as captured cells.

## Running a headless browser (once, on a host with one installed)

Chrome can run the page without a window. `--dump-dom` is not usable (it prints when the page has loaded, and the process then ends
and closes the session; `--virtual-time-budget` makes the page's own timeouts fire before the network answers). Start Chrome with a
DevTools port the system picks, and read the page title, which the page sets to `PASS` or `FAIL`, from the DevTools list:

```text
google-chrome --headless=new --no-sandbox --user-data-dir=<new empty directory> --remote-debugging-port=0 \
  "file:///<build output>/interop.html?url=<url>&hash=<hash>&autorun=1"
port=$(head -1 <that directory>/DevToolsActivePort)
curl -s http://127.0.0.1:$port/json/list      # repeat until "title" is PASS or FAIL
```

`--no-sandbox` was needed on the capture host, which runs with `no_new_privs` (see the spec repository's `tools/DraftCapture/README.md`).
Start the server first and read the query string it prints. Afterwards stop Chrome (the process you started, by its id), stop the
server, and delete the user data directory. Firefox installed as a snap cannot start under `no_new_privs`; the capture work ran the
binary inside the snap directory with `MOZ_HEADLESS=1 <firefox> -profile <empty dir> -no-remote -headless <url>`.

## Safari datagram capture (Q2-Q38)

The page can fail the datagram step while the server prints no `datagram N: echoed` line. That line is printed only after a datagram is received and sent back. A dropped datagram and a refused send print nothing (`EchoDatagramsAsync` catches the send error). Do not change the server to make the page pass. Capture the frames below and stop.

The capture filters on UDP of the loopback interface, so the port the server picks is known only from its `bound:` line. Build the kit, then in `tests/BrowserInterop.Server/bin/Release/net11.0/BrowserInterop.Server.runtimeconfig.json` add a boolean (not the string `"true"`) under `runtimeOptions.configProperties`:

```json
"OpenTransport.Quic.EnableSslKeyLogging": true
```

Start the capture, then the server, then the page. Keep the key log and the pcap out of the repository: the key log decrypts the traffic.
The server takes a free port (`0`) and prints it on its `bound:` line; the capture takes the UDP of the loopback interface, and
Wireshark filters on that port (`udp.port == <port>`).

```text
tcpdump -i lo0 -n -w "$HOME/wt-safari.pcap" udp
SSLKEYLOGFILE="$HOME/wt-safari-keys.log" \
  dotnet tests/BrowserInterop.Server/bin/Release/net11.0/BrowserInterop.Server.dll 0 --san 127.0.0.1
```

Open the printed `file://` URL in Safari with `&autorun=1`. Repeat with `--drafts Draft07,Draft13,Draft17`. Save the server's whole stdout.

In Wireshark, set the TLS key-log file to `wt-safari-keys.log`. For each row, record only these facts (paste hex, not the pcap and not the key log):

1. The client's QUIC transport parameter `max_datagram_frame_size` (id `0x20`): absent, or present and its integer value. The server's parameter too.
2. Every QUIC DATAGRAM frame (type `0x30` without a length, type `0x31` with a length), each direction, as the hex of the frame payload.
3. Whether the CONNECT stream carries a capsule of type `0x00`. The stored Safari capture has only `0x2843` (the close capsule).

What those bytes mean, for the page's payload `hello-datagram` (`68 65 6c 6c 6f 2d 64 61 74 61 67 72 61 6d`) on session id 0:

| Client DATAGRAM payload | What the server does today |
| --- | --- |
| `00` then the 14 payload bytes | Delivers it (draft 07 and draft 13: quarter stream id 0, then the payload). A missing server DATAGRAM frame means the send was refused. |
| the 14 payload bytes and nothing before them | Drops it. The first byte `0x68` is read as a quarter stream id, and session `0x1a0` does not exist. The connection stays up. |
| anything else | Paste the hex. Do not pick a prefix from it in the same run. |

No client DATAGRAM frame at all means Safari did not send one (the transport parameter in row 1 is then the fact that matters).

## Recorded runs

| Date | Host | Browser | Server | Result |
| --- | --- | --- | --- | --- |
| 2026-12-02 | Ubuntu (Linux x86_64), `no_new_privs`, headless | Chrome 158.0.0.0 (`HeadlessChrome`) | `BrowserInterop.Server` published with Native AOT, `--bind 127.0.0.1`, default drafts | `RESULT: PASS`: connect (`protocol=proto-a`, `reliability=supports-unreliable`), bidirectional echo (10 bytes), unidirectional send (9 bytes), datagram echo (14 bytes), close (`closeCode=7`, reason `done`) |
| 2026-12-02 | macOS 27.2.1 arm64, loopback | Safari 27.2 | `BrowserInterop.Server` Release, default drafts, and `Draft07,Draft13,Draft17` | Page FAIL on the datagram step. Connect, bidirectional echo (10 bytes), unidirectional read (9 bytes) and close `7`/`done` succeeded. The server logged no datagram echo. The datagram bytes were not captured (Q2-Q38). |

Server lines of that run (session `#3`): `draft=Draft02`; `peer settings: 0x1=65536 0x6=16384 0x7=100 0x33=1 0xffd277=1 0x2b603742=1`
and one GREASE entry (the identifier changes at every connection); `request headers: sec-webtransport-http3-draft02: 1; origin: file://;
wt-available-protocols: "proto-a", "proto-b"`. The same settings and request as `chrome-all-1.json` of the spec repository: the
browser sends no `0x8` and accepts the answer (`0x33`, `0xffd277`, `0x2b603742`, plus `0x8` from the server). Chrome sends
`origin: file://` for a page opened from a file, which the listener hands to the application as `Origin`.

Not run in Q2-2: Firefox (a snap launcher that cannot start under `no_new_privs`; not worked around), Safari, Edge, and every row of the
table above except the first Chrome row. The hosts run them.

# Datagram API (RFC 9221)

Pins and evidence key: [README.md](README.md). This is the only intentional addition to the
`System.Net.Quic` surface (`DESIGN-LOCK.md` D4).

## 1. What upstream has said, and what the prior art got wrong

### 1.1 dotnet/runtime#53533 (canonical issue)

Read in full, all 52 comments (`gh api .../issues/53533/comments`, none collapsed in the API)
[verified: 2026-11-30]. Open, `api-suggestion`, `area-System.Net.Quic`, milestone `12.0.0`
(moved from `11.0.0` on 2026-06-30 per the issue timeline), no assignee, no linked PR.

Design points the thread settled or raised:

| Point | Source comment | Consequence for us |
| --- | --- | --- |
| The msquic receive buffer is valid only inside the callback | issue body | Zero-copy receive forces a synchronous callback on the msquic thread; any async model copies |
| The send buffer must stay valid until the datagram's final state | issue body; confirmed in msquic, which stores the caller's `QUIC_BUFFER*` without copying [verified: `src/core/api.c`@msquic v2.6.4 L1984] | Pin until final, or copy into native memory at send time |
| `DatagramMaxSendLength` changes during a connection | comment 852433404 (msquic team) | A property, refreshed from `DATAGRAM_STATE_CHANGED`; sends check it |
| The application decides what happens when the peer does not support datagrams (RFC 9221 § 3) | comments 1232126002, 1232814149 | Expose `DatagramSendEnabled`; never fail the handshake ourselves |
| Datagrams are always prioritised over streams in msquic; `DGRAM_PRIORITY` orders datagrams among themselves | comment 1232814149 | A per-send priority flag, not a numeric priority |
| Per-send `Task`/result objects are too costly for many users | comment 1315205484 | Send must not allocate per datagram by default |
| The team "will look into this internally and align the API shape with standard .NET practices" | runtime#123418, closing comment, 2026-01-21 | Our shape must be easy to adapt, not a bet on theirs |
| Kept open, "re-evaluating this for the next .NET", "mandatory for WebTransport over H/3" | comment 3957777975, 2026-02-25 | Expect a .NET 12 API; plan the migration (§ 7) |

### 1.2 runtime#123418 (closed duplicate)

Read in full: body moved to #53533 (comment 3776842511), three comments, closed `duplicate` and
locked on 2026-01-21 [verified]. Proposal: `event EventHandler<DatagramReceivedEventArgs>`
(`byte[] Buffer`), sync `SendDatagram` overloads, `[Flags] SendDatagramOptions { None,
Allow0Rtt = 1, DatagramPriority = 8, CancelOnBlocked = 64 }`, datagrams enabled on every
connection.

### 1.3 `wes@quic-datagrams` (diff against `runtime@main`)

3 commits ahead, 6 479 behind, 4 files, all dated 2026-01-21 [verified: `gh api
repos/dotnet/runtime/compare/main...wes-sleeman:runtime:quic-datagrams`]. Defects, so we do not
copy it:

1. **Native memory leak per send.** `SendDatagram` builds a `MsQuicBuffers` (which `NativeMemory.Alloc`s
   a copy [verified: `MsQuicBuffers.cs`@v11.0.0 L56]), passes `context: null`, never disposes it,
   and does not handle `DATAGRAM_SEND_STATE_CHANGED`.
2. **Does not compile against its own ref.** The source declares `DatagramRecevied`; the ref
   file declares `DatagramReceived`.
3. **Wrong flag value.** `SendDatagramOptions` is cast straight to `QUIC_SEND_FLAGS`;
   `CancelOnBlocked = 64` is `QUIC_SEND_FLAG_PRIORITY_WORK` (0x40) in `msquic.h`, while
   `CANCEL_ON_BLOCKED` is 0x80 [verified: `src/inc/msquic.h`@msquic v2.6.4 L250-L251]. The msquic
   doc page `docs/api/DatagramSend.md`@v2.6.4 lists 64, which is where the error came from.
4. Enables datagram receive on every connection unconditionally, which advertises
   `max_datagram_frame_size` to peers that did not ask for it.
5. Raises user code on the msquic worker thread, which upstream avoids (§ 4).

### 1.4 `wegylexy@main` (quic-with-datagram)

A renamed copy of `System.Net.Quic` (.NET 7/8 era) plus datagrams [verified: tree and
`QuicConnection.cs`]. Useful design, unusable code:

- Certificate validation calls the framework's private `System.Net.Quic.QuicConnection+SslConnectionOptions.ValidateCertificate`
  through `MethodInfo.Invoke` [verified: `QuicConnection.SslConnectionOptions.cs`]. That is
  reflection into runtime internals, forbidden by our contract and not AOT-safe.
- Send pins the caller's `ReadOnlySequence<byte>` segments with `Memory.Pin()` and a `GCHandle`
  per send until the final state, and allocates a closure, a `MemoryHandle[]` and native memory
  per datagram.
- Receive is a synchronous event with `ReadOnlySpan<byte>` on the msquic thread (zero copy).
- `DatagramReceiveEnabled` / `DatagramSendEnabled` are settable properties on the connection,
  which for send is wrong (it is peer-controlled; msquic documents
  `QUIC_PARAM_CONN_DATAGRAM_SEND_ENABLED` as get-only [verified: `docs/Settings.md`@msquic v2.6.4
  L197]).

### 1.5 msquic facts we build on (`msquic@v2.6.4`)

- `QUIC_SETTINGS.DatagramReceiveEnabled` (default FALSE) advertises
  `max_datagram_frame_size = 0xFFFF` [verified: `src/core/quicdef.h` L453-L459,
  `src/core/connection.c` L2414].
- Events 10 `DATAGRAM_STATE_CHANGED { BOOLEAN SendEnabled; uint16_t MaxSendLength; }`, 11
  `DATAGRAM_RECEIVED { const QUIC_BUFFER* Buffer; QUIC_RECEIVE_FLAGS Flags; }`, 12
  `DATAGRAM_SEND_STATE_CHANGED { void* ClientContext; QUIC_DATAGRAM_SEND_STATE State; }`
  [verified: `msquic.h` L1366-L1433].
- Send states: `UNKNOWN, SENT, LOST_SUSPECT, LOST_DISCARDED, ACKNOWLEDGED,
  ACKNOWLEDGED_SPURIOUS, CANCELED`; final when `>= LOST_DISCARDED` [verified: `msquic.h`
  L256-L271].
- `DatagramSend` returns `QUIC_STATUS_INVALID_STATE` when send is disabled and
  `QUIC_STATUS_INVALID_PARAMETER` when the payload exceeds `MaxSendLength`; queued sends that no
  longer fit after `MaxSendLength` shrinks, or that are pending at shutdown, are completed with
  `CANCELED` [verified: `src/core/datagram.c` L200-L222, L334-L349, L154-L193].
- MaxSendLength is the minimum of the peer's `max_datagram_frame_size` and what the current MTU
  allows; it can shrink on path change [verified: `datagram.c` L252-L292].

## 2. Design goals

1. Same style as the rest of `System.Net.Quic`: options on `QuicConnectionOptions`, members on
   `QuicConnection`, `ValueTask` pull for inbound work (`AcceptInboundStreamAsync`), no events,
   no user code on the msquic thread.
2. No allocation per datagram on send or receive in steady state.
3. Native AOT and trim safe (no reflection, no runtime code generation, no generic virtual
   methods over user types, callbacks only through `[UnmanagedCallersOnly]` function pointers).
4. Every native buffer has one owner and one release path; the caller's managed buffer is never
   referenced after the call returns.
5. A later move to a .NET 12 API is mechanical for the WebTransport layer (§ 7).

## 3. Proposed API (the only additions)

```diff
 namespace OpenTransport.Quic
 {
     public abstract partial class QuicConnectionOptions
     {
+        // Advertise RFC 9221 support (max_datagram_frame_size) to the peer. Default false.
+        public bool DatagramReceiveEnabled { get { throw null; } set { } }
+        // Longest received datagram kept for ReceiveDatagramAsync; longer ones are dropped and counted.
+        // 0 to 65535, default 65535 (keep every datagram).
+        public int DatagramMaxReceiveLength { get { throw null; } set { } }
     }

     public sealed partial class QuicConnection : System.IAsyncDisposable
     {
+        // True once the peer advertised max_datagram_frame_size > 0 and the path allows a datagram.
+        public bool DatagramSendEnabled { get { throw null; } }
+        // Largest payload SendDatagram accepts right now; 0 when DatagramSendEnabled is false. Can change.
+        public int DatagramMaxSendLength { get { throw null; } }
+        public void SendDatagram(System.ReadOnlySpan<byte> datagram, OpenTransport.Quic.QuicDatagramSendOptions options = OpenTransport.Quic.QuicDatagramSendOptions.None) { }
+        public System.Threading.Tasks.ValueTask<int> ReceiveDatagramAsync(System.Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default(System.Threading.CancellationToken)) { throw null; }
     }

+    [System.FlagsAttribute]
+    public enum QuicDatagramSendOptions
+    {
+        None = 0,
+        // msquic QUIC_SEND_FLAG_DGRAM_PRIORITY: sent before datagrams queued without it.
+        Priority = 1,
+        // msquic QUIC_SEND_FLAG_CANCEL_ON_BLOCKED: dropped instead of queued if it cannot be sent now.
+        DropIfBlocked = 2,
+    }
 }
```

Names follow the existing members: `MaxInboundBidirectionalStreams` style options, `Datagram`
prefix as in both upstream proposals and in msquic, `Async` + `ValueTask<int>` +
`Memory<byte>` as `QuicStream.ReadAsync` and `Socket.ReceiveAsync`.

### 3.1 Send semantics

- `SendDatagram` copies `datagram` into one native allocation (`QUIC_BUFFER` header followed by
  the payload; one allocation per datagram, a pool is left to slice D4) and calls
  `DatagramSend` with the block as `ClientSendContext`. The caller's span is not referenced after
  return, so `stackalloc` and pooled arrays are fine. This is the same copy-at-send strategy that
  `QuicStream.WriteAsync` already uses through `MsQuicBuffers` [verified: `MsQuicBuffers.cs`
  L50-L58], so the pinning question of #53533 does not arise.
- The block returns to the pool on the first `DATAGRAM_SEND_STATE_CHANGED` whose state is final
  (`LOST_DISCARDED`, `ACKNOWLEDGED`, `ACKNOWLEDGED_SPURIOUS`, `CANCELED`). That handler is
  static and uses only `ClientContext`, so it frees correctly even if the managed connection is
  already being torn down. msquic delivers every final state before `SHUTDOWN_COMPLETE`
  (`QuicDatagramSendShutdown` cancels the queue [verified: `datagram.c` L154-L193]), and
  `DisposeAsync` already waits for `SHUTDOWN_COMPLETE` before releasing the handle [verified:
  `QuicConnection.cs`@v11.0.0 L852-L855], so no block outlives the connection. If `DatagramSend`
  fails synchronously the block is released at once; no event follows a synchronous failure
  [unverified: proven by a test in slice D2].
- Fire-and-forget: the call returns when msquic has queued the datagram. Loss is normal and not
  reported. Outcome tracking is a deliberate non-goal for v1 (§ 5, alternative S2).
- Errors, checked in this order:
  - disposed connection: `ObjectDisposedException`;
  - loaded msquic older than 2.5.0: `PlatformNotSupportedException` (see
    [msquic version floor](#34-msquic-version-floor));
  - connection closed or aborted: the same `QuicException` that `OpenOutboundStreamAsync` throws
    (through `ThrowHelper`);
  - `DatagramSendEnabled == false`: `InvalidOperationException` (the peer did not advertise
    support; RFC 9221 § 3 leaves the reaction to the application);
  - `datagram.Length > DatagramMaxSendLength`, or msquic returns `QUIC_STATUS_INVALID_PARAMETER`
    because the limit shrank concurrently: `ArgumentOutOfRangeException` for `datagram`.
- `QuicDatagramSendOptions` is mapped explicitly to `QUIC_SEND_FLAGS` (never cast), and
  undefined bits throw `ArgumentOutOfRangeException`. 0-RTT is not offered because
  `System.Net.Quic` exposes no 0-RTT anywhere; a datagram-only 0-RTT switch would be the only
  early-data surface in the library.

### 3.2 Receive semantics

- When `DatagramReceiveEnabled` is true, `MsQuicConfiguration` sets
  `settings.IsSet.DatagramReceiveEnabled = 1; settings.DatagramReceiveEnabled = 1` (part of the
  configuration cache key, see [lift-inventory.md](lift-inventory.md)).
- The `DATAGRAM_RECEIVED` handler copies the payload into a pooled buffer and enqueues it on a
  bounded single-reader queue. No user code runs on the msquic thread.
- The queue holds at most 128 datagrams [design default, to be measured in slice D4]. When full,
  the newest datagram is dropped and a counter on the library's `Meter` increments. Dropping is
  within RFC 9221 (datagrams are unreliable and a receiver may drop them); it is a policy, not a
  silent failure, because it is counted.
- `ReceiveDatagramAsync` completes with the payload length when a datagram is available.
  - `buffer` shorter than the next datagram: `ArgumentException`, and the datagram stays at the
    head of the queue. A buffer of `ushort.MaxValue` bytes always suffices (our advertised
    `max_datagram_frame_size`). The peer chooses the length and msquic has no receive limit, so an
    application whose buffer is sized for its own protocol sets `DatagramMaxReceiveLength` to the
    length of that buffer (security review D1, finding m3): a longer datagram is then dropped on
    arrival and counted on `receive_dropped`, like one that finds the queue full, and can never
    stop the datagrams behind it. Without the option, one oversized datagram makes every call
    with the short buffer throw until a larger buffer is passed. We kept the keep-at-head
    semantics for the default and added the option rather than making the length machine-readable
    on the exception, because only a limit makes the stall impossible; the property is a surface
    addition beyond the two upstream proposals and would be dropped when a native API replaces
    this one (§ 7).
  - `DatagramReceiveEnabled == false`: `InvalidOperationException`.
  - A second concurrent call: `InvalidOperationException`, as concurrent `QuicStream.ReadAsync`.
  - Connection closed: pending and later calls throw the connection's close `QuicException`;
    queued datagrams are discarded (same as streams not yet accepted).
  - Cancellation: `OperationCanceledException`, also for a token that is canceled before the call; nothing is consumed.
- The pending-receive machinery reuses the lifted `ResettableValueTaskSource`, so a steady stream
  of receives does not allocate.

### 3.3 State

- `DatagramSendEnabled` and `DatagramMaxSendLength` are fields written by the
  `DATAGRAM_STATE_CHANGED` handler (event 10) and by the CONNECTED handler, and read with
  `Volatile.Read`. Before the handshake completes they are `false` / `0`.
- **Guarantee: when `ConnectAsync` or `AcceptConnectionAsync` completes, both properties already
  hold the peer's answer, on the client and on the server.** The event alone does not give that on
  a server. Evidence [verified: msquic v2.6.4 source and a trace of the event order]:
  `QuicCryptoProcessData` (`crypto.c`) processes the client's transport parameters while it handles
  the ClientHello, and calls `QuicBindingAcceptConnection` (which sets `ExternalOwner` in
  `QuicListenerClaimConnection`) only afterwards; `QuicDatagramOnSendStateChanged` (`datagram.c`)
  raises the event only for an externally owned connection, and is called again only when a path MTU
  change follows (`loss_detection.c`). So the server's first event arrives after the CONNECTED
  event (as the trace shows, 0.1 to 0.4 ms later on loopback, and on some connections before it,
  depending on when the first ACK arrives). A client is unaffected: it learns the parameters from the
  server's EncryptedExtensions, which it handles after the connection is owned, so the event precedes CONNECTED.
  Before the fix the server was not ready after accept in 1570 of 1600 connections (unloaded) and 924 of 1600
  (32 busy loops on 32 cores); after it, 0 in every run (`DatagramCapabilityTests`).
- The CONNECTED handler therefore reads `QUIC_PARAM_CONN_DATAGRAM_SEND_ENABLED` when no event has
  arrived yet. msquic has **no parameter for the maximum length**, so an enabled connection starts at
  1156 bytes (RFC 9000 section 14: every path carries a 1200 byte UDP payload; minus 25 bytes of 1-RTT
  header, 3 of frame header, 16 of AEAD tag) and the next event, which follows the path MTU change, sets
  what the path allows. A datagram of 1156 bytes is accepted by msquic 2.6.4 on every server connection
  (it holds up to 1168 until it reports), unless the peer advertised less than 1156. A client always
  has the exact value. Options considered: waiting for the first event before completing the accept
  (not deterministic: a path whose MTU does not change never raises it); parsing the client's
  `max_datagram_frame_size` out of the ClientHello (exact for the peer's limit only, and needs the
  path MTU and connection id length as well); probing with real sends (side effects).
- The first datagram a client sends right after `ConnectAsync` was not delivered in about 1 of 500
  loopback connections while the second was (observed in the stress test; the cause, probably that
  it reaches the server before the server has finished its handshake, is not proven [unverified]). This is unrelated to the capability and within
  RFC 9221, which does not retransmit datagrams; an application that needs the first message
  delivered sends it on a stream.
- No change notification. A consumer reads the property before each send; the WebTransport
  layer does so already because it must fit its own header. (Upstream also avoids properties that
  change without user action, comment 852513160; the RFC makes this one unavoidable.)

### 3.4 msquic version floor

Datagrams need msquic 2.5.0 or later (security review D1, finding M2). Two behaviours the design
relies on are missing from older versions [plausible: read from msquic sources at v2.2.2, v2.3.8,
v2.4.1, v2.4.8 and v2.5.0, not run on those versions]:

- Before 2.4.1, msquic clears its connection callback before it uninitializes loss detection, so
  the final state (`LOST_DISCARDED`) of a datagram that was framed into a packet but neither
  acknowledged nor lost when the connection ended is never delivered. The native block of
  § 3.1 is then never freed, and a server that sends datagrams leaks up to one congestion window
  per connection.
- Before 2.5.0, `QUIC_SEND_FLAG_CANCEL_ON_BLOCKED` does not exist and msquic does not validate
  send flags, so `DropIfBlocked` silently queues without bound.

Below 2.5.0 the datagram surface is therefore unavailable rather than leaky: `SendDatagram` throws
`PlatformNotSupportedException`, and `ConnectAsync` or the accept of a connection whose options set
`DatagramReceiveEnabled = true` throws it too (from the options validation, so a server sees it
from `AcceptConnectionAsync`). `DatagramSendEnabled` and `ReceiveDatagramAsync` keep their
semantics; no member is added. The floor is `QuicConnection.IsDatagramSupportedBy(Version?)`, a
pure function pinned by `DatagramsNeedMsQuic250OrLater`. The library-wide minimum stays 2.2.2 so
that streams work as in `System.Net.Quic`. The regression test for the leak is
`OutstandingNativeBlockGaugeReturnsToZeroAfterDispose`; it needs a CI leg with an old msquic to
exercise anything beyond the gate.

## 4. Receive model: alternatives

| Option | Shape | For | Against |
| --- | --- | --- | --- |
| **R1 (recommended)** pull | `ValueTask<int> ReceiveDatagramAsync(Memory<byte>, CancellationToken)` + bounded queue | Matches `AcceptInboundStreamAsync` and `Socket.ReceiveAsync`; no user code on the msquic thread (upstream invokes `StreamCapacityCallback` only after `ConfigureAwaitOptions.ForceYielding`, with the comment "Do not invoke user-defined event handler code on MsQuic thread" [verified: `QuicConnection.cs`@v11.0.0 L245-L265]); AOT trivial | One copy per datagram (at most one packet, about 1.2 to 1.5 KB); a queue bound to choose |
| R2 synchronous callback | `QuicConnectionOptions.DatagramReceivedCallback` delegate `(QuicConnection, ReadOnlySpan<byte>)` on the msquic thread | Zero copy; what wegylexy and #53533's body propose | User code on the msquic thread can stall the whole connection's worker and every connection sharing it; upstream practice says no; an exception must be swallowed or abort the connection |
| R3 callback on the thread pool | Copy, then invoke a delegate after yielding | Familiar to event users | Loses ordering between datagrams unless serialised; still a copy; no back-pressure |
| R4 event | `event EventHandler<DatagramReceivedEventArgs>` (#123418) | Simple | Events are absent from `System.Net.Quic`; allocates `byte[]` + args per datagram |

R1 is the choice most likely to survive the .NET team's "align with standard .NET practices"
review, and the one whose migration (§ 7) is a rename. This is open decision 1.

## 5. Send model: alternatives

| Option | Shape | For | Against |
| --- | --- | --- | --- |
| **S1 (recommended)** copy, fire-and-forget | `void SendDatagram(ReadOnlySpan<byte>, QuicDatagramSendOptions)` | No allocation; caller buffer free on return; accepts `stackalloc`; WebTransport datagrams need nothing more (the W3C API reports no per-datagram outcome) | One copy (same as streams) |
| S2 outcome tracking | `ValueTask<QuicDatagramSendResult> SendDatagramAsync(ReadOnlyMemory<byte>, ...)`, result `Acknowledged / Lost / Canceled`, pooled `IValueTaskSource` | Gives RFC 9221 § 5.2 ack/loss signals | More surface; no consumer needs it yet; add later without breaking S1 |
| S3 pin until final | `SendDatagram(ReadOnlyMemory<byte>)` + `Memory.Pin()` (wegylexy) | No copy | Caller cannot reuse the buffer until an unobservable final state, unless S2 exists; pinning many small buffers fragments the GC heap |
| S4 sequence | `SendDatagram(ReadOnlySequence<byte>)` to prefix a session id without a copy (#53533) | Zero-copy prefixing | With S1's copy, the WebTransport layer writes prefix and payload into one `stackalloc` span; no need |

## 6. Native AOT and trimming

- Handlers are `[UnmanagedCallersOnly]` static methods reached through the existing
  `NativeCallback` function pointer; no delegates are marshalled.
- No reflection, no `Activator`, no generic virtual methods over user types; the only generic
  instantiations are the lifted value-task sources over `int`.
- `QuicDatagramSendOptions` is a plain enum; no serialisation is involved anywhere.
- The AOT smoke test (slice A1 in [slice-plan.md](slice-plan.md)) sends and receives one datagram
  in a `PublishAot=true` binary on linux-x64, win-x64 and osx-arm64.

## 7. Migration to a future `System.Net.Quic` datagram API

1. While .NET 12 is in preview: write an adapter test project that compiles the WebTransport
   layer's datagram calls against both libraries (one `#if`-free source file per library, chosen
   by project), so the diff is visible early.
2. Conversion of a consumer: change `using OpenTransport.Quic;` to `using System.Net.Quic;`,
   then map the datagram calls. With R1/S1 and an upstream design in the same family, that is a
   rename of at most five members; if upstream picks a callback (R2-like), the consumer's receive
   loop becomes the callback body and the queue moves into the consumer (the WebTransport layer
   already demultiplexes by session, so it owns a queue per session anyway).
3. After conversion, `OpenTransport.Quic` keeps shipping for .NET 11 consumers and for macOS
   until `System.Net.Quic` loads msquic there without Homebrew (runtime#130375 / #114912).
4. The WebTransport layer never names `OpenTransport.Quic` types outside one connection-adapter
   file (see [engine-seam.md](engine-seam.md)); that file is the whole migration.

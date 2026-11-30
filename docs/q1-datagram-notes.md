# Q1 spike: RFC 9221 datagrams over our own msquic binding

Status: spike, branch `spike/q1-datagram`. It proves the datagram path on Linux and sketches the managed
shape. It does not port `System.Net.Quic`; that is the job of the lift design.

Superseded by slice D1: the receive shape became a pull API (`ReceiveDatagramAsync`) and the sources were ported onto the lifted types; see
`docs/design/datagram-upstream-comparison.md`. The measurements below stay as evidence.

Tested against libmsquic 2.6.4 (build 2.6.4.163525984, OpenSSL TLS provider), .NET SDK 11.0.100, x64 Linux.
Layouts were written by hand against `msquic.h` and `msquic_posix.h` at tag v2.6.4. No dotnet/runtime file was
copied, so nothing is listed in `THIRD-PARTY-NOTICES.md`.

## What the binding does

- Loads `libmsquic.so.2` (then `libmsquic.so`) with `NativeLibrary.TryLoad`, calls `MsQuicOpenVersion(2)`, and
  keeps the `QUIC_API_TABLE` as a struct of `delegate* unmanaged[Cdecl]` fields. No `DllImport`, no
  marshalling stubs, no delegates handed to native code.
- Native callbacks are `[UnmanagedCallersOnly]` static methods. The context is a `GCHandle` to the owning
  managed object (never to a delegate). The handle is freed only by `MsQuicSafeHandle.ReleaseHandle`, after
  the msquic close call returned (msquic raises no callback after that).
- One registration for the process. Each connection has its own configuration (settings, ALPN, credentials).
- Event payloads are read through plain `unsafe` structs at the 8-byte payload offset; the layout tests pin
  every size and offset used.
- Certificates: the server hands msquic a PKCS#12 blob without a password (the supported OpenSSL route). The
  client uses `DEFER_CERTIFICATE_VALIDATION | INDICATE_CERTIFICATE_RECEIVED | USE_PORTABLE_CERTIFICATES`, never
  `NO_CERTIFICATE_VALIDATION`. With the portable flag the peer certificate arrives as a `QUIC_BUFFER` holding
  its DER encoding, so no raw OpenSSL pointer is needed. The callback copies the DER bytes, returns
  `QUIC_STATUS_PENDING`, runs `RemoteCertificateValidationCallback` on the thread pool, and answers with
  `ConnectionCertificateValidationComplete(accepted, alert)`. The tests pin the SHA-256 thumbprint. A rejected
  certificate fails `ConnectAsync` with `AuthenticationException` and sends TLS alert 42 (`bad_certificate`);
  the server then fails its `AcceptConnectionAsync` with the same alert (msquic status `0xBEBC32A`).
- A client without a `RemoteCertificateValidationCallback` is refused with `NotSupportedException`: system
  trust validation is not implemented in the spike, and failing closed is the only safe default.

## Datagram mechanics

- Send: `SendDatagram` copies the payload into one native block that also holds the `QUIC_BUFFER`. msquic
  keeps pointers to both until it reports a final `DATAGRAM_SEND_STATE_CHANGED` (`LostDiscarded` and up), so the
  block is freed in that event, or immediately if `DatagramSend` fails synchronously. The context pointer is the
  block itself. Evidence: 1,000 and 20,000 datagram bursts, and the leak test, end with zero outstanding blocks.
- Receive: the buffer in `DATAGRAM_RECEIVED` is only valid inside the callback, so the handler gets a
  `ReadOnlySpan<byte>` and must copy what it keeps.
- State: `DATAGRAM_STATE_CHANGED` updates `DatagramSendEnabled` and `DatagramMaxSendLength`.
- Opt in: `QuicConnectionOptions.DatagramReceiveEnabled` sets `QUIC_SETTINGS.DatagramReceiveEnabled`
  (IsSet bit 27, bit 3 of the packed flags byte). Off by default, like msquic.

## API shape: choice and alternatives

Decision D4 says datagrams are shaped like the dotnet/runtime proposals. There are two live proposals:

| | #53533 (author's 2023 revision) | #123418 (closed as a duplicate, branch `wes-sleeman/runtime:quic-datagrams`) |
| --- | --- | --- |
| Options | `QuicConnectionOptions.DatagramReceiveEnabled` | none: always enabled in `MsQuicConfiguration` |
| Receive | `event QuicDatagramReceivedEventHandler(QuicConnection, ReadOnlySpan<byte>)` | `event EventHandler<DatagramReceivedEventArgs>` with a copied `byte[]` |
| Send | sync `SendDatagram(ReadOnlyMemory<byte>/ReadOnlySequence<byte>, QuicDatagramSendOptions?)`; caller keeps the buffer alive | sync `SendDatagram(..., SendDatagramOptions flags)`; no state callbacks, no context |
| State | `DatagramSendEnabled`, `DatagramMaxSendLength` | none |
| Progress | `QuicDatagramSendOptions.StateChanged(state, isFinal)` | none |

What this spike implements, per member:

| Member | Source | Deviation |
| --- | --- | --- |
| `QuicConnectionOptions.DatagramReceiveEnabled` | #53533 | none |
| `QuicConnection.DatagramReceived` (span handler) | #53533 | handler type is `QuicDatagramReceivedHandler` (CA1711 forbids the `EventHandler` suffix) |
| `QuicConnection.DatagramSendEnabled`, `DatagramMaxSendLength` | #53533 | getter only |
| `QuicConnection.SendDatagram(ReadOnlyMemory<byte>, QuicDatagramSendOptions?)` | #53533 | the payload is copied, so the caller never has to keep it alive |
| `QuicDatagramSendOptions { Priority, StateChanged }`, `QuicDatagramSendState`, `QuicDatagramSendStateChangedHandler` | #53533 | `Lost` and `AcknowledgedSpurious` spelled out; values map one to one onto `QUIC_DATAGRAM_SEND_STATE` |

Not implemented: the `ReadOnlySequence<byte>` overload, `Allow0Rtt` and `CancelOnBlocked` (#123418's flags),
and a setter for `DatagramSendEnabled` / `DatagramReceiveEnabled` on a live connection.

Why a copy on send: with `ReadOnlyMemory<byte>` and no copy the caller must keep the buffer alive and
unchanged until the final state, which is easy to get wrong with pooled buffers (the first #53533 example only
works because it awaits the final state). Datagrams are at most a path MTU, so the copy is small. A zero-copy
overload can be added later without changing this one.

### The event has a race. Read this before choosing

`DatagramReceived` is an event, so a datagram that arrives before the application subscribes is dropped.
Measured: a client sent 5 datagrams immediately after `ConnectAsync`, the server subscribed right after
`AcceptConnectionAsync` returned, 20 rounds. Of 100 datagrams, 25 reached the handler (75 % lost, on loopback,
with no packet loss). msquic can deliver a datagram as soon as the handshake is done, which is before the
server's accept continuation runs. The tests therefore exchange one byte over a stream after both sides
subscribed, which is also what an application has to do.

Alternatives that remove the race by construction, none of which is in either proposal:

1. Callback in the options (the idiom `System.Net.Quic` itself uses for `StreamCapacityCallback`):
   `Action<QuicConnection, ReadOnlySpan<byte>>`-style, installed before the first datagram can arrive.
2. Pull API (`ReceiveDatagramAsync`, or a `ChannelReader<byte[]>`), buffered inside the connection like
   `AcceptInboundStreamAsync`. Costs one copy per datagram and needs a bounded queue with a drop policy.
3. Keep the event and have the connection buffer until the first subscriber attaches.

If the aim is a rename when .NET 12 ships, the upstream shape is unknown (the .NET team said it will "align the
API shape with standard .NET practices"), and the upstream design has to survive this race too. Option 1 or 2
is the safer bet for our own consumers (WebTransport).

User code on the msquic thread: the event handler runs synchronously on an msquic worker thread. A handler that
throws closes the connection with `QuicError.CallbackError`. `System.Net.Quic` never runs user code there (it
yields to the thread pool first), which a span-typed handler cannot do.

## What msquic does (from `src/core/datagram.c` v2.6.4, and measured)

- Until the peer's transport parameters are known msquic assumes "enabled, 65535 bytes". `DatagramSend` is
  accepted then and queued; when the parameters arrive it cancels what no longer fits or is disabled and reports
  `Canceled`. Our connections are only handed out after the handshake, so users see the real values.
- `DATAGRAM_STATE_CHANGED` is raised only when the values change. After a handshake the client saw 1379..1439
  and the server 1388..1448 (they differ by connection id length and vary with how far path MTU discovery has
  got). So `DatagramMaxSendLength` is not constant even a few milliseconds after connect: read it right before
  sending. The code also handles a decrease (it cancels queued datagrams that no longer fit), although msquic maintainers said it does not go down today.
- Refusal happens synchronously, in the caller: peer disabled gives `QUIC_STATUS_INVALID_STATE` (we throw
  `InvalidOperationException`), longer than the maximum or above 65535 bytes gives `QUIC_STATUS_INVALID_PARAMETER`
  (we throw `ArgumentException`). No send state event follows a synchronous failure.
- A peer that did not set `DatagramReceiveEnabled` makes `DatagramSendEnabled` false and `DatagramMaxSendLength`
  0, in that direction only. The other direction is independent (tested).
- There is no send backpressure: 20,000 datagrams of 1,000 bytes were queued in 34 ms, all acknowledged after
  276 ms, none lost. The queue is unbounded; `QUIC_SEND_FLAG_CANCEL_ON_BLOCKED` is the only way to bound it.
- A zero-length datagram is accepted and delivered with length 0.
- Priority: `QUIC_SEND_FLAG_DGRAM_PRIORITY` puts a datagram ahead of other datagrams; msquic already sends
  datagrams before stream data (msquic maintainers, dotnet/runtime#53533). A `Priority` datagram is used in the
  stream-and-datagram test, but its effect was not measured.
- 0-RTT: `QUIC_SEND_FLAG_ALLOW_0_RTT` and `QUIC_RECEIVE_FLAG_0_RTT` exist; the spike does not use 0-RTT, so
  nothing is proven about it. The source shows a 0-RTT connection that was disabled before may flip to enabled.
- The client side of `System.Net.Quic` uses `NO_CERTIFICATE_VALIDATION` and validates in managed code, so it
  also receives the certificate event. We use `DEFER_CERTIFICATE_VALIDATION` instead, as required.
- msquic status values are errno based on Linux. Windows and macOS have different values, so the status table
  must become per-platform in the real binding.

## Not proven

- Windows and macOS. Only Linux x64 was run.
- Packet loss and reordering. Loopback delivered everything; the tests state this and assert exact delivery.
- 0-RTT, connection migration, `ReadOnlySequence` sends, large (above path MTU) refusal beyond the 65535 limit.
- Receive flow control on streams: the spike copies every receive into an unbounded queue.
- A real accept backlog policy beyond a counter, client certificates, server certificate selection callback,
  chain building (the chain argument of the validation callback is `null`), and default system trust validation.

## Native AOT

`src/Directory.Build.props` turns on the AOT, trim and single-file analyzers with warnings as errors; the
library builds clean. `tests/AotSmoke` publishes with `PublishAot` and runs the datagram round trip over
loopback; it worked on this host (3.7 MB executable, `clang` and `zlib1g-dev` were already installed).

`System.Net.Quic` places that are not AOT-clean or not allowed here (read from dotnet/runtime main):

- `MsQuicConfiguration.cs` uses `[UnsafeAccessor]` into `SslStreamCertificateContext.Create` and
  `ReleaseResources`: reflection-like access to runtime internals, forbidden by the repository contract.
- `MsQuicApi.cs` carries `[DynamicDependency]` on the constructor so the trimmer keeps the safe handle
  constructors (a workaround for a trimmer bug) and `[UnconditionalSuppressMessage("SingleFile", "IL3000")]`
  around `Assembly.Location`.
- `NetEventSource` (an `EventSource`) is used on every path; `EventSource` is trim-sensitive and needs its own
  switch handling.
- Its interop itself is AOT friendly: function pointers with `[UnmanagedCallersOnly]` callbacks, and weak
  `GCHandle`s to objects.

## Analyzer findings (`AnalysisLevel` is `latest-all`, warnings are errors)

Nothing is disabled globally. These are the narrow `SuppressMessage` sites in `src/`, each with a justification
in the attribute, and they need the owner's decision:

- Parity with `System.Net.Quic` (design lock D1) conflicts with: CA1002 and CA2227 on
  `QuicListenerOptions.ApplicationProtocols` (a settable `List<T>`), CA1032 on `QuicException` (only one public
  constructor).
- CA1003 on `DatagramReceived`: a span cannot be an `EventHandler<T>` argument.
- CA1031 at the native callbacks (an exception must not cross into native code, so it is recorded and surfaces
  on the connection, stream or accept call) and around user callbacks.
- CA2000 where ownership passes to a safe handle, a queue or the caller (the analyzer cannot see it).
- CA5398: `SslClientHelloInfo` needs a protocol and QUIC always uses TLS 1.3.

In `tests/` only, `tests/.editorconfig` turns off CA2007 (TUnit assertions are awaitable objects without
`ConfigureAwait`), CA1515 (TUnit needs public test classes in an executable) and CA5394 (`Random` fills test
payloads). `global.json` gained the `test.runner` setting that `dotnet test` needs for TUnit on the .NET 10+ SDK.

## Questions for the owner

1. Which receive shape: event as in both proposals (race above), options callback, or pull API?
2. May the spike's narrow analyzer suppressions and the test-only `.editorconfig` stand, or should parity or the
   analyzer level give way?
3. Should the real binding expose `ReadOnlySequence<byte>`, `Allow0Rtt` and `CancelOnBlocked`?
4. A change event for `DatagramMaxSendLength` (it moves), or is read-before-send enough?

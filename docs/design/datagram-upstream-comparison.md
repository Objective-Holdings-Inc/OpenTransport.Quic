# Datagram shapes compared with dotnet/runtime#53533 and #123418 (D3)

Status: draft for a possible comment on dotnet/runtime#53533. It is never posted without the owner's
word (`DESIGN-LOCK.md` D4, slice D3). Evidence comes from the implementation of slices D1 and D2 in this
repository and from the msquic v2.6.4 sources; where a claim rests on a measurement, the test or note
that holds it is named.

## What we ship

| Member | Shape |
| --- | --- |
| `QuicConnectionOptions.DatagramReceiveEnabled` | `bool`, default `false`; sets the msquic setting that advertises `max_datagram_frame_size` |
| `QuicConnection.DatagramSendEnabled` | `bool`, read-only, set by the peer's transport parameters |
| `QuicConnection.DatagramMaxSendLength` | `int`, read-only, `0` when sending is disabled, changes during the connection |
| `QuicConnection.SendDatagram(ReadOnlySpan<byte>, QuicDatagramSendOptions)` | synchronous, copies the payload, fire and forget |
| `QuicConnection.ReceiveDatagramAsync(Memory<byte>, CancellationToken)` | `ValueTask<int>`, pull, bounded queue of 128 datagrams per connection, drops counted by a meter counter |
| `QuicDatagramSendOptions` | `[Flags]`: `None`, `Priority`, `DropIfBlocked` |

## Against #53533

| Point in the proposal | Ours | Why |
| --- | --- | --- |
| `QuicConnectionOptions.DatagramReceiveEnabled` | same name and meaning | Opt-in keeps `max_datagram_frame_size` off for peers that never asked for datagrams |
| `DatagramSendEnabled`, `DatagramMaxSendLength` | same names, getter only | msquic documents the send flag as get-only; the limit moves with path MTU discovery, and an extra `DATAGRAM_STATE_CHANGED` event was seen after `ConnectAsync` returned; callers read the limit before each send |
| Receive as an event with a `ReadOnlySpan<byte>` handler | pull `ReceiveDatagramAsync` | An event loses every datagram that arrives before the subscription: with a handler attached right after accept, 75 % of 100 datagrams were lost on loopback with no packet loss (`docs/q1-datagram-notes.md`). The pull queue makes arrival order irrelevant, and no user code runs on the msquic thread, as for `StreamCapacityCallback` |
| `SendDatagram(ReadOnlyMemory<byte>)` and a `ReadOnlySequence<byte>` overload | `ReadOnlySpan<byte>`, always copied | The caller never keeps the buffer alive; `stackalloc` and pooled arrays work. A datagram is at most one packet, so the copy is small. A zero-copy overload can be added later without breaking this one |
| `QuicDatagramSendOptions.StateChanged(state, isFinal)` | not offered | No consumer needs outcomes yet (the W3C WebTransport API reports none). msquic reports every final state, so adding outcome tracking later does not change `SendDatagram` |
| Options type is a class | `[Flags] enum` | No allocation per send, and nothing to mutate between calls |

## Against #123418

| Point in the proposal | Ours | Why |
| --- | --- | --- |
| Datagrams enabled on every connection | opt-in per connection | An unconditional setting advertises `max_datagram_frame_size` to every peer |
| `event EventHandler<DatagramReceivedEventArgs>` with a `byte[]` | pull, caller-supplied buffer | One `byte[]` plus an args object per datagram against a pooled queue entry; same race as above |
| `SendDatagramOptions { Allow0Rtt = 1, DatagramPriority = 8, CancelOnBlocked = 64 }` cast to the msquic flags | explicit mapping, no 0-RTT | In msquic v2.6.4, `QUIC_SEND_FLAG_CANCEL_ON_BLOCKED` is `0x80`; `64` is `QUIC_SEND_FLAG_PRIORITY_WORK` (`msquic.h`). A cast gives priority work instead of cancel-on-blocked. `System.Net.Quic` exposes no 0-RTT anywhere, so a datagram-only switch would be the only early-data surface (`SendOptionsMapToTheMsQuicFlags` writes the msquic values out literally) |

## Behaviour we pinned with tests

These are facts about msquic that any datagram API over it meets:

- A zero-length datagram is accepted and delivered with length 0 (`ZeroLengthDatagramIsDelivered`).
- `DatagramSend` refuses synchronously with `QUIC_STATUS_INVALID_PARAMETER` (longer than the limit) and
  `QUIC_STATUS_INVALID_STATE` (the peer disabled datagrams) and reports no send state for a refused
  send, so the caller's native copy is released at once
  (`SendsThatMsQuicRefusesSynchronouslyReleaseTheirNativeBlock`, and the peer-disabled counterpart).
- msquic has no send back-pressure: 2,000 datagrams queue without error. At shutdown it reports
  `CANCELED` for each queued datagram before `SHUTDOWN_COMPLETE`, so every native copy is freed once
  (`ShutdownCancelsQueuedDatagramsAndFreesEveryNativeBlock`).
- The send-state event must be handled without the managed connection: it carries only the send
  context, and a weak handle to a collected connection must not stop the copy from being freed.

## Where we differ on purpose

- **No block pool.** `datagram-api.md` § 3.1 proposed a per-connection pool of send blocks. The
  implementation allocates one native block per datagram (`NativeMemory.Alloc`), counted by the
  `opentransport.quic.datagram.send_blocks` gauge. Slice D4 decides from measurements whether a pool
  earns its complexity.
- **Receive queue bound.** 128 datagrams, newest dropped and counted, is a first guess; D4 sets it.
- **A pre-canceled token cancels the call** even when a datagram is queued, which is the .NET
  convention; the lifted `ResettableValueTaskSource` registers a token only while idle, so the check is
  explicit.

## If upstream picks a callback

A callback shape (`DatagramReceivedCallback` on the options, run on the msquic thread) would turn our
queue into the consumer's: the WebTransport layer demultiplexes by session and owns a queue per session
anyway (`datagram-api.md` § 7).

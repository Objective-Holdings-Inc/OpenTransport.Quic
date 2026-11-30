# Engine seam (step 4 contingency)

Only used if msquic falls short on macOS (`DESIGN-LOCK.md` D6). Nothing here is built until
then, because a seam with one implementation is a speculative abstraction.

## Where the seam is

The public surface (`QuicListener`, `QuicConnection`, `QuicStream`, options, exceptions,
datagrams) is the contract a WebTransport layer consumes, and it never changes. The engine is
everything under it, and in the lift that is already one narrow band:

| Layer | Files ([lift-inventory.md](lift-inventory.md)) | Engine-specific? |
| --- | --- | --- |
| Public types and their state machines | `QuicConnection`, `QuicListener`, `QuicStream`, options, `QuicException` | No, except for the event handlers and the calls into `MsQuicApi.Api` |
| Value-task sources, receive buffers, certificate validation, key logging | `ResettableValueTaskSource`, `ReceiveBuffers`, `SslConnectionOptions`, `MsQuicTlsSecret` | No (certificate validation already runs in .NET on DER bytes) |
| Native binding and status mapping | `MsQuicApi*`, `MsQuicConfiguration*`, `MsQuicSafeHandle`, `MsQuicBuffers`, `MsQuicHelpers`, `ThrowHelper`, `Interop/*` | Yes |

So a second engine replaces the bottom row and the event handlers' native types, not the public
types.

## Shape if it is ever needed

- An internal `QuicEngine` boundary with the operations the public types call today (open/close
  listener, connection, stream; send, receive-complete, shutdown, abort; set/get settings;
  datagram send), and one internal event struct per object kind carrying the same information
  msquic's `QUIC_*_EVENT` unions carry (connected, peer stream started, receive, send complete,
  shutdown, datagram state/received/send state, peer certificate DER bytes).
- The public types translate engine events exactly as they translate msquic events now, so every
  semantic (error codes, `QuicError` mapping, abort directions, `WritesClosed` completion) stays in
  one place and the WebTransport layer sees no difference.
- Candidate engines and the extra native work, in order: ngtcp2 (C, MIT, RFC 9221; needs our own
  UDP datapath and timer loop, since ngtcp2 is sans-I/O), quiche through its `ffi` C API (BSD-2,
  BoringSSL build), quinn through a small Rust C-ABI shim crate (MIT/Apache-2.0; quinn has no C
  FFI of its own). Each still uses .NET certificate validation by handing the peer DER chain up,
  so `RemoteCertificateValidationCallback` semantics are unchanged.
- Selection is per process at load time (msquic where it works, the other engine on macOS);
  never a runtime switch visible in the public API (D6 guard
  `ArchitectureTests.PublicSurfaceNamesNoEngine`).

## What would trigger it

A failing conformance or datagram test on macOS that is caused by msquic's darwin code and that
msquic does not fix within one release cycle, with the root cause written up and the owner's
go-ahead. Performance alone is not a trigger unless it breaks a stated budget.

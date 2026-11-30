# Q1 datagram spike sources (not built)

These files are the datagram code and tests from the Q1 spike (`docs/q1-datagram-notes.md`,
branch `spike/q1-datagram`, commit `af3cc11`). They sit on the spike's hand-written msquic
binding, which slice L1 replaced with the lift of `System.Net.Quic`, so they cannot compile
against the current library. Nothing in `spike/` is part of any project, solution or package.

Slice D1 ports this behaviour onto the lifted types (`QuicConnection`, `QuicConnectionOptions`,
`MsQuicConfiguration` and the connection event handler) and then deletes this folder. The
placeholders in `tests/OpenTransport.Quic.Tests/DatagramTests.cs` are skipped with the reason
`slice D1` until then.

# Listeners and ports on Linux

On Linux, a `QuicListener` or `WebTransportListener` on port 0 can be handed a port that a listener of **another process** already
holds, and the second process then receives nothing.

## Why

msquic binds a server socket per processor to the same port and sets `SO_REUSEPORT` on each of them (`src/platform/datapath_epoll.c`
of msquic v2.6.5, when the datapath has more than one partition; on Linux the library uses the system `libmsquic`, and CI installs
the current one of the Microsoft apt repository). The kernel treats sockets that all set `SO_REUSEPORT` (same user) as
compatible, so a process that asks for port 0 is not kept away from a port an msquic listener of another process holds, and binding a
held port does not fail with `EADDRINUSE`.

What was measured on one local Linux host with libmsquic 2.6.5 (a throwaway probe, not kept in this repository):

- 4 processes at the same time, each holding 100 listeners on port 0 for 500 ms, 10 rounds: 13 of 4,000 listeners got a port that
  another live process held. With one msquic partition per process (so no `SO_REUSEPORT`) the same load gave no overlap.
- With a second process bound to a held port, 40 connections from a client of that process all arrived at the listener of the first
  process and none at its own. The first process has no listener for the ALPN of the client and answers at once with an error.
- A listener bound to one loopback address is no safer: the sockets are wildcard sockets, so the port space is shared whatever
  address the listener names.

Windows and macOS were not measured. Issue #31 has the details.

When the other process listens for the same ALPN and accepts the client's handshake, as a second run of the same test suite does,
nothing fails: the client is connected, and the accept of the listener it meant waits for ever. Seen on 2026-12-27 in
`QuicStreamTests.ReadWrite_Random_Success` of the ported suite, while another process on the host ran the same suites: a heap dump
held a connected client whose remote port was its listener's port, a pending `AcceptConnectionAsync`, and no server connection.

## What an application does

- Do not rely on port 0 to be exclusive across processes. A port number from port 0 is unique inside one process only.
- Give each server process a fixed port of its own, or run one listener process for a port.

## What this repository does

The test projects open many listeners on port 0 and run as separate processes, so they run one process at a time:
`dotnet test --max-parallel-test-modules 1` (CI does). A run without it can fail at random on Linux (issue #31; issues #32 and #33
are related). The library does not change anything for this.

The option orders the processes of one `dotnet test` only; a test process of another checkout or user session on the same host
shares ports with them. A private network namespace (`unshare -rn`, then `ip link set lo up` inside it) has its own ports. It also
has no DNS, so the `ConnectAsync_InvalidName_ThrowsSocketException` cases of the ported suites get `TryAgain` instead of
`HostNotFound` there, and the tests that restore from nuget.org cannot run in it.

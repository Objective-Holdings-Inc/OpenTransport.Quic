# Listeners and ports

## Linux: a port another process holds

On Linux, a `QuicListener` or `WebTransportListener` on port 0 can be handed a port that a listener of **another process** already
holds, and the second process then receives nothing.

### Why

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

Windows was not measured; macOS is described below. Issue #31 has the details.

When the other process listens for the same ALPN and accepts the client's handshake, as a second run of the same test suite does,
nothing fails: the client is connected, and the accept of the listener it meant waits for ever. Seen on 2026-12-27 in
`QuicStreamTests.ReadWrite_Random_Success` of the ported suite, while another process on the host ran the same suites: a heap dump
held a connected client whose remote port was its listener's port, a pending `AcceptConnectionAsync`, and no server connection.

### What an application does

- Do not rely on port 0 to be exclusive across processes. A port number from port 0 is unique inside one process only.
- Give each server process a fixed port of its own, or run one listener process for a port.

### What this repository does

The test projects open many listeners on port 0 and run as separate processes, so they run one process at a time:
`dotnet test --max-parallel-test-modules 1` (CI does). A run without it can fail at random on Linux (issue #31; issues #32 and #33
are related). The library does not change anything for this.

The option orders the processes of one `dotnet test` only; a test process of another checkout or user session on the same host
shares ports with them. A private network namespace (`unshare -rn`, then `ip link set lo up` inside it) has its own ports. It also
has no DNS, so the `ConnectAsync_InvalidName_ThrowsSocketException` cases of the ported suites get `TryAgain` instead of
`HostNotFound` there, and the tests that restore from nuget.org cannot run in it.

## macOS: a port an IPv4 socket holds

msquic listens on a dual-mode (`[::]`, IPv4 and IPv6) wildcard socket, whatever address the listener names, and macOS lets such a
socket bind a port that IPv4 sockets, of this or any other process, already hold. What is then sent to `127.0.0.1` and that port
goes to the IPv4 socket: the listener receives nothing and the client's handshake times out. Measured on macOS 27.3 (arm64) with
plain UDP sockets: a dual-mode bind succeeds on a port that a socket bound to `0.0.0.0` holds, and with 2,000 IPv4 sockets held,
964 of 8,000 dual-mode port-0 binds got one of their ports. Seen on 2026-12-27 as handshake timeouts of the ported suite, with
another application holding the listener's port over IPv4.

### What the library does

The library binds the port for IPv4 first and keeps that socket open until msquic has bound it.

- **Port 0:** the port is taken from an IPv4 socket, which macOS never hands a port that an IPv4 or dual-mode socket holds. A
  socket that holds the port for IPv6 only (IPv6-only, or bound or connected to an IPv6 address) can still be on it: msquic then
  reports it in use and the next port is tried, up to 32 ports, after which the listener reports address-in-use.
- **Explicit port:** when the IPv4 bind fails and an IPv6 bind of the same port succeeds, an IPv4 socket that is not msquic's holds
  it, and the listener reports address-in-use (`SocketError.AddressAlreadyInUse`). When both fail, msquic decides: its own socket,
  which listeners with different ALPNs share and which lives as long as a connection accepted on it, holds both.
- Every explicit port is checked, also that of a listener on an IPv6 address other than `[::]`. It receives no IPv4, but msquic
  binds the dual-mode port for it, which a later listener on an IPv4 address would share.

One listener start runs at a time in the process. This also keeps two listeners that start together on one port from failing each
other, which msquic does on macOS by itself.

`tests/OpenTransport.Quic.Tests/ListenerPortTests.cs` guards this only when run on macOS by hand: CI has no macOS job, and other
systems do not behave this way.

### What an application does on macOS

A listener on a port that another socket holds reports address-in-use. Give a server a port that nothing else on the host uses.

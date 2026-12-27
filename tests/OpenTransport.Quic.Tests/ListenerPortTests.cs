using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// A listener on port 0 must receive what is sent to its port, whatever UDP sockets the host already has. macOS hands a
/// port-0 bind of a dual-mode socket, which msquic listens on, ports that IPv4 sockets hold, and the datagrams sent to
/// 127.0.0.1 then go to the IPv4 socket (docs/listeners-and-ports.md).
/// </summary>
[NotInParallel]
public sealed class ListenerPortTests
{
    private const int TIMEOUT_MS = 60_000;

    // Of the 16384 ephemeral ports of macOS, enough are held that a port-0 bind that ignores them is all but sure to be
    // handed one of them in the listeners below: (1 - 2000 / 16384) ^ 100 is 2 in a million
    private const int HeldSockets = 2000;
    private const int Listeners = 100;

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task APortZeroListenerNeverGetsThePortOfAnIPv4Socket(
        CancellationToken cancellationToken
    )
    {
        using var held = new HeldPorts(AddressFamily.InterNetwork, IPAddress.Any);
        List<int> ports = await ListenRepeatedlyAsync(cancellationToken);

        await Assert.That(ports.Where(held.Ports.Contains)).IsEmpty();
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task APortZeroListenerStartsBesideIPv6OnlySockets(
        CancellationToken cancellationToken
    )
    {
        using var held = new HeldPorts(AddressFamily.InterNetworkV6, IPAddress.IPv6Any);
        List<int> ports = await ListenRepeatedlyAsync(cancellationToken);

        await Assert.That(ports.Where(held.Ports.Contains)).IsEmpty();
    }

    private static async Task<List<int>> ListenRepeatedlyAsync(CancellationToken cancellationToken)
    {
        List<int> ports = [];
        for (int i = 0; i < Listeners; i++)
        {
            await using QuicListener listener = await QuicListener.ListenAsync(
                new QuicListenerOptions
                {
                    ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                    ApplicationProtocols = [new SslApplicationProtocol("ot-quic-test")],
                    ConnectionOptionsCallback = (_, _, _) =>
                        throw new InvalidOperationException("No client connects."),
                },
                cancellationToken
            );
            ports.Add(listener.LocalEndPoint.Port);
        }

        return ports;
    }

    private sealed class HeldPorts : IDisposable
    {
        private readonly List<Socket> _sockets = [];

        public HeldPorts(AddressFamily family, IPAddress address)
        {
            for (int i = 0; i < HeldSockets; i++)
            {
                var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
                _sockets.Add(socket);
                socket.Bind(new IPEndPoint(address, 0));
                Ports.Add(((IPEndPoint)socket.LocalEndPoint!).Port);
            }
        }

        public HashSet<int> Ports { get; } = [];

        public void Dispose()
        {
            foreach (Socket socket in _sockets)
            {
                socket.Dispose();
            }
        }
    }
}

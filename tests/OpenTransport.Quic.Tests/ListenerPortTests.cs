// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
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
using TUnit.Core.Enums;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// A listener on port 0 must receive what is sent to its port, whatever UDP sockets the host already has. macOS hands a
/// port-0 bind of a dual-mode socket, which msquic listens on, ports that IPv4 sockets hold, and the datagrams sent to
/// 127.0.0.1 then go to the IPv4 socket (docs/listeners-and-ports.md). They guard the fix only when run on macOS by hand:
/// CI has no macOS job, and other systems do not behave this way.
/// </summary>
[NotInParallel]
public sealed class ListenerPortTests
{
    private const int TimeoutMs = 60_000;

    // Of the 16384 ephemeral ports of macOS, enough are held that a port-0 bind that ignores them is all but sure to be
    // handed one of them in the listeners below: (1 - 2000 / 16384) ^ 100 is 2 in a million
    private const int HeldSockets = 2000;
    private const int Listeners = 100;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APortZeroListenerNeverGetsThePortOfAnIPv4Socket(
        CancellationToken cancellationToken
    )
    {
        using var held = new HeldPorts(AddressFamily.InterNetwork, IPAddress.Any);
        List<int> ports = await ListenRepeatedlyAsync(cancellationToken);

        await Assert.That(ports.Where(held.Ports.Contains)).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APortZeroListenerStartsBesideIPv6OnlySockets(
        CancellationToken cancellationToken
    )
    {
        using var held = new HeldPorts(AddressFamily.InterNetworkV6, IPAddress.IPv6Any);
        List<int> ports = await ListenRepeatedlyAsync(cancellationToken);

        await Assert.That(ports.Where(held.Ports.Contains)).IsEmpty();
    }

    [Test]
    [RunOn(OS.MacOs)]
    [Timeout(TimeoutMs)]
    public async Task AListenerOnAPortAnIPv4SocketHoldsReportsAddressInUse(
        CancellationToken cancellationToken
    )
    {
        using var holder = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp
        );
        holder.Bind(new IPEndPoint(IPAddress.Any, 0));
        int port = ((IPEndPoint)holder.LocalEndPoint!).Port;

        // [::1] first: a listener started there would make msquic bind the port, which the one on 127.0.0.1 then shares
        foreach (
            IPAddress address in (IPAddress[])
                [IPAddress.IPv6Loopback, IPAddress.Loopback, IPAddress.IPv6Any]
        )
        {
            await Assert
                .That(async () =>
                {
                    await using QuicListener listener = await ListenAsync(
                        new IPEndPoint(address, port),
                        "ot-quic-test",
                        cancellationToken
                    );
                })
                .Throws<SocketException>()
                .And.Member(
                    e => e.SocketErrorCode,
                    c => c.IsEqualTo(SocketError.AddressAlreadyInUse)
                );
        }
    }

    [Test]
    [RunOn(OS.MacOs)]
    [Timeout(TimeoutMs)]
    public async Task ListenersWithDifferentAlpnsShareAPortWhenStartedTogether(
        CancellationToken cancellationToken
    )
    {
        for (int round = 0; round < 20; round++)
        {
            int port = FreePort();
            var starting = Enumerable
                .Range(0, 8)
                .Select(i =>
                    Task.Run(
                        () =>
                            ListenAsync(
                                new IPEndPoint(IPAddress.Loopback, port),
                                $"ot-quic-{i}",
                                cancellationToken
                            ),
                        cancellationToken
                    )
                )
                .ToArray();
            try
            {
                await Task.WhenAll(starting);
            }
            finally
            {
                foreach (Task<QuicListener> task in starting.Where(t => t.IsCompletedSuccessfully))
                {
                    await (await task).DisposeAsync();
                }
            }
        }
    }

    // msquic keeps the port bound while a connection of a disposed listener lives, and the next listener shares that binding
    [Test]
    [Timeout(TimeoutMs)]
    public async Task AListenerRestartsOnItsPortWhileAnAcceptedConnectionLives(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            serverDatagramReceive: false,
            clientDatagramReceive: false,
            cancellationToken
        );
        IPEndPoint endPoint = pair.Listener.LocalEndPoint;
        await pair.Listener.DisposeAsync();

        await using QuicListener restarted = await ListenAsync(
            endPoint,
            "ot-quic-test",
            cancellationToken
        );

        await Assert.That(restarted.LocalEndPoint.Port).IsEqualTo(endPoint.Port);
    }

    private static int FreePort()
    {
        using var socket = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Dgram,
            ProtocolType.Udp
        );
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private static async Task<QuicListener> ListenAsync(
        IPEndPoint endPoint,
        string alpn,
        CancellationToken cancellationToken
    ) =>
        await QuicListener.ListenAsync(
            new QuicListenerOptions
            {
                ListenEndPoint = endPoint,
                ApplicationProtocols = [new SslApplicationProtocol(alpn)],
                ConnectionOptionsCallback = (_, _, _) =>
                    throw new InvalidOperationException("No client connects."),
            },
            cancellationToken
        );

    private static async Task<List<int>> ListenRepeatedlyAsync(CancellationToken cancellationToken)
    {
        List<int> ports = [];
        for (int i = 0; i < Listeners; i++)
        {
            await using QuicListener listener = await ListenAsync(
                new IPEndPoint(IPAddress.Loopback, 0),
                "ot-quic-test",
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

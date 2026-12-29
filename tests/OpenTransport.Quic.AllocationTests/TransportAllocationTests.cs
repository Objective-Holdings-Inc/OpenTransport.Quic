// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport;
using TUnit.Core;

namespace OpenTransport.Quic.AllocationTests;

/// <summary>
/// Allocation gates of the steady-state transport paths over loopback: a write and the read of the echo, and a datagram and
/// the read of its echo. The operation crosses the native callbacks of msquic, so the bytes the whole process allocates are
/// counted (nothing else runs: every test of this project is <c>NotInParallel</c>), per round trip, after a warm-up. The
/// limits are in <see cref="AllocationBudgets"/>.
/// </summary>
[NotInParallel]
[OptimizedLibraries]
public sealed class TransportAllocationTests
{
    private const int TimeoutMs = 120_000;
    private const int StreamMessageSize = 1024;
    private const int DatagramSize = 1200;

    [Test]
    [LinuxX64Only]
    [Timeout(TimeoutMs)]
    public async Task AQuicStreamRoundTripOf1KiB(CancellationToken cancellationToken)
    {
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using QuicConnection clientConnection = client;
        await using QuicConnection serverConnection = server;

        await using QuicStream clientStream = await client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        byte[] message = new byte[StreamMessageSize];
        await clientStream.WriteAsync(message.AsMemory(0, 1), cancellationToken);
        QuicStream serverStream = await server.AcceptInboundStreamAsync(cancellationToken);
        await using EchoPeer echo = new(serverStream, clientStream);
        await clientStream.ReadExactlyAsync(message.AsMemory(0, 1), cancellationToken);

        for (int i = 0; i < AllocationMeter.Warmup; i++)
        {
            await RoundTripAsync(clientStream, message);
        }

        long before = AllocationMeter.ProcessBytesNow();
        for (int i = 0; i < AllocationMeter.Iterations; i++)
        {
            await RoundTripAsync(clientStream, message);
        }

        long after = AllocationMeter.ProcessBytesNow();
        clientStream.CompleteWrites();

        await AllocationMeter.CheckAsync(
            "QUIC stream write and echo read of 1 KiB",
            (after - before) / (double)AllocationMeter.Iterations,
            AllocationBudgets.QuicStreamRoundTrip
        );
    }

    [Test]
    [LinuxX64Only]
    [Timeout(TimeoutMs)]
    public async Task AQuicDatagramRoundTripOf1200Bytes(CancellationToken cancellationToken)
    {
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using QuicConnection clientConnection = client;
        await using QuicConnection serverConnection = server;
        await WaitUntilAsync(
            () =>
                client.DatagramMaxSendLength >= DatagramSize
                && server.DatagramMaxSendLength >= DatagramSize,
            cancellationToken
        );

        Task echo = EchoDatagramsAsync(server);
        byte[] datagram = new byte[DatagramSize];
        byte[] received = new byte[DatagramSize];

        for (int i = 0; i < AllocationMeter.Warmup; i++)
        {
            client.SendDatagram(datagram);
            await client.ReceiveDatagramAsync(received, CancellationToken.None);
        }

        long before = AllocationMeter.ProcessBytesNow();
        for (int i = 0; i < AllocationMeter.Iterations; i++)
        {
            client.SendDatagram(datagram);
            await client.ReceiveDatagramAsync(received, CancellationToken.None);
        }

        long after = AllocationMeter.ProcessBytesNow();
        client.SendDatagram(datagram.AsSpan(0, 1));
        await echo;

        await AllocationMeter.CheckAsync(
            "QUIC datagram send and echo receive of 1,200 bytes",
            (after - before) / (double)AllocationMeter.Iterations,
            AllocationBudgets.QuicDatagramRoundTrip
        );
    }

    [Test]
    [LinuxX64Only]
    [Timeout(TimeoutMs)]
    public async Task AWebTransportStreamRoundTripOf1KiB(CancellationToken cancellationToken)
    {
        await using WebTransportLoopback loopback = await WebTransportLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        (WebTransportSession client, WebTransportSession server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientSession = client;
        await using WebTransportSession serverSession = server;

        await using WebTransportStream clientStream = await client.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        byte[] message = new byte[StreamMessageSize];
        await clientStream.WriteAsync(message.AsMemory(0, 1), cancellationToken);
        WebTransportStream serverStream = await server.AcceptStreamAsync(cancellationToken);
        await using EchoPeer echo = new(serverStream, clientStream);
        await clientStream.ReadExactlyAsync(message.AsMemory(0, 1), cancellationToken);

        for (int i = 0; i < AllocationMeter.Warmup; i++)
        {
            await RoundTripAsync(clientStream, message);
        }

        long before = AllocationMeter.ProcessBytesNow();
        for (int i = 0; i < AllocationMeter.Iterations; i++)
        {
            await RoundTripAsync(clientStream, message);
        }

        long after = AllocationMeter.ProcessBytesNow();
        clientStream.CompleteWrites();

        await AllocationMeter.CheckAsync(
            "WebTransport stream write and echo read of 1 KiB",
            (after - before) / (double)AllocationMeter.Iterations,
            AllocationBudgets.WebTransportStreamRoundTrip
        );
    }

    [Test]
    [LinuxX64Only]
    [Timeout(TimeoutMs)]
    public async Task AWebTransportDatagramRoundTripOf1200Bytes(CancellationToken cancellationToken)
    {
        await using WebTransportLoopback loopback = await WebTransportLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        (WebTransportSession client, WebTransportSession server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientSession = client;
        await using WebTransportSession serverSession = server;
        await WaitUntilAsync(
            () => client.MaxDatagramSize >= DatagramSize && server.MaxDatagramSize >= DatagramSize,
            cancellationToken
        );

        Task echo = EchoDatagramsAsync(server);
        byte[] datagram = new byte[DatagramSize];

        for (int i = 0; i < AllocationMeter.Warmup; i++)
        {
            client.SendDatagram(datagram);
            await client.ReceiveDatagramAsync(CancellationToken.None);
        }

        long before = AllocationMeter.ProcessBytesNow();
        for (int i = 0; i < AllocationMeter.Iterations; i++)
        {
            client.SendDatagram(datagram);
            await client.ReceiveDatagramAsync(CancellationToken.None);
        }

        long after = AllocationMeter.ProcessBytesNow();
        client.SendDatagram(datagram.AsSpan(0, 1));
        await echo;

        await AllocationMeter.CheckAsync(
            "WebTransport datagram send and echo receive of 1,200 bytes",
            (after - before) / (double)AllocationMeter.Iterations,
            AllocationBudgets.WebTransportDatagramRoundTrip
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SendingAQuicDatagramAllocatesNothing(CancellationToken cancellationToken)
    {
        await using QuicLoopback loopback = await QuicLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        (QuicConnection client, QuicConnection server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using QuicConnection clientConnection = client;
        await using QuicConnection serverConnection = server;
        await WaitUntilAsync(() => client.DatagramMaxSendLength >= DatagramSize, cancellationToken);

        // Nobody reads them: the queue of the peer drops the surplus, which is not the sender's cost. Only the calling thread is
        // counted, because nothing else allocates for a send: the completion handler of msquic is static and frees native memory
        // (HandleEventDatagramSendStateChanged), and what the receiving end allocates belongs to the round trip gate.
        byte[] datagram = new byte[DatagramSize];
        double perCall = AllocationMeter.PerCallOnThread(() => client.SendDatagram(datagram));

        await AllocationMeter.CheckAsync(
            "QUIC SendDatagram of 1,200 bytes",
            perCall,
            AllocationBudgets.QuicSendDatagram
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SendingAWebTransportDatagramAllocatesNothing(
        CancellationToken cancellationToken
    )
    {
        await using WebTransportLoopback loopback = await WebTransportLoopback.StartAsync(
            cancellationToken: cancellationToken
        );
        (WebTransportSession client, WebTransportSession server) = await loopback.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientSession = client;
        await using WebTransportSession serverSession = server;
        await WaitUntilAsync(() => client.MaxDatagramSize >= DatagramSize, cancellationToken);

        byte[] datagram = new byte[DatagramSize];
        double perCall = AllocationMeter.PerCallOnThread(() => client.SendDatagram(datagram));

        await AllocationMeter.CheckAsync(
            "WebTransport SendDatagram of 1,200 bytes",
            perCall,
            AllocationBudgets.WebTransportSendDatagram
        );
    }

    // The datagram size a peer may send grows when path MTU discovery finishes, and a send before that is refused. No event says
    // when, so this waits for the property, at most 30 s: it waits for a state and does not hide a race.
    private static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken
    )
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken
        );
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    // No token: registering a cancelable one costs the caller an allocation per call, which is its own choice and not the library's
    private static async ValueTask RoundTripAsync(Stream stream, byte[] message)
    {
        await stream.WriteAsync(message, CancellationToken.None);
        int received = 0;
        while (received < message.Length)
        {
            received += await stream.ReadAsync(message.AsMemory(received), CancellationToken.None);
        }
    }

    // A datagram of one byte ends the echo. The loops take no token, like the measured side: registering one allocates
    private static async Task EchoDatagramsAsync(QuicConnection connection)
    {
        byte[] buffer = new byte[DatagramSize];
        while (true)
        {
            int read = await connection.ReceiveDatagramAsync(buffer, CancellationToken.None);
            if (read == 1)
            {
                return;
            }

            connection.SendDatagram(buffer.AsSpan(0, read));
        }
    }

    private static async Task EchoDatagramsAsync(WebTransportSession session)
    {
        while (true)
        {
            ReadOnlyMemory<byte> datagram = await session.ReceiveDatagramAsync(
                CancellationToken.None
            );
            if (datagram.Length == 1)
            {
                return;
            }

            session.SendDatagram(datagram.Span);
        }
    }
}

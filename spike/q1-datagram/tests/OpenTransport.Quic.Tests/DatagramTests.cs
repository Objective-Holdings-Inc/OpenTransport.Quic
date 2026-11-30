using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

// Every test runs alone: the leak assertions read process-wide msquic counters.
[NotInParallel]
public sealed class DatagramTests
{
    private const int TIMEOUT_MS = 60_000;

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task DatagramRoundTrip(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        await Assert.That(pair.Client.DatagramSendEnabled).IsTrue();
        await Assert.That(pair.Server.DatagramSendEnabled).IsTrue();

        byte[] request = [1, 2, 3, 4, 5, 6, 7, 8];
        pair.Client.SendDatagram(request);
        byte[] atServer = await pair.ServerSink.ReadAsync(cancellationToken);
        await Assert.That(atServer.AsSpan().SequenceEqual(request)).IsTrue();

        byte[] response = [9, 8, 7];
        pair.Server.SendDatagram(response);
        byte[] atClient = await pair.ClientSink.ReadAsync(cancellationToken);
        await Assert.That(atClient.AsSpan().SequenceEqual(response)).IsTrue();
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task ManyDatagramsAreDelivered(CancellationToken cancellationToken)
    {
        const int COUNT = 1000;
        const int PAYLOAD_LENGTH = 200;
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        int finalStates = 0;
        int acknowledged = 0;
        int lost = 0;
        int canceled = 0;
        var allFinal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var options = new QuicDatagramSendOptions
        {
            StateChanged = (state, isFinal) =>
            {
                if (!isFinal)
                {
                    return;
                }

                switch (state)
                {
                    case QuicDatagramSendState.Acknowledged:
                    case QuicDatagramSendState.AcknowledgedSpurious:
                        Interlocked.Increment(ref acknowledged);
                        break;
                    case QuicDatagramSendState.Lost:
                        Interlocked.Increment(ref lost);
                        break;
                    default:
                        Interlocked.Increment(ref canceled);
                        break;
                }

                if (Interlocked.Increment(ref finalStates) == COUNT)
                {
                    allFinal.TrySetResult();
                }
            },
        };

        // Each datagram starts with its sequence number, the rest is a pattern derived from it.
        byte[] datagram = new byte[PAYLOAD_LENGTH];
        for (int i = 0; i < COUNT; i++)
        {
            BitConverter.TryWriteBytes(datagram, i);
            datagram.AsSpan(4).Fill((byte)i);
            pair.Client.SendDatagram(datagram, options);
        }

        var seen = new HashSet<int>();
        var duplicates = 0;
        var corrupt = 0;
        while (seen.Count < COUNT)
        {
            byte[] received;
            try
            {
                received = await pair.ServerSink.ReadAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Datagrams may be lost: stop waiting and report what arrived instead of hanging.
                break;
            }

            int sequence = BitConverter.ToInt32(received);
            if (!seen.Add(sequence))
            {
                duplicates++;
            }

            if (
                received.Length != PAYLOAD_LENGTH
                || received.AsSpan(4).ToArray().Any(b => b != (byte)sequence)
            )
            {
                corrupt++;
            }
        }

        await allFinal.Task.WaitAsync(cancellationToken);
        Console.WriteLine(
            $"datagrams sent={COUNT} delivered={seen.Count} duplicates={duplicates} corrupt={corrupt} "
                + $"acknowledged={acknowledged} lost={lost} canceled={canceled}"
        );

        await Assert.That(seen.Count).IsEqualTo(COUNT);
        await Assert.That(duplicates).IsEqualTo(0);
        await Assert.That(corrupt).IsEqualTo(0);
        await Assert.That(finalStates).IsEqualTo(COUNT);
        await Assert.That(QuicConnection.OutstandingDatagramSends).IsEqualTo(0L);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task OversizeDatagramIsRefused(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        int maximum = pair.Client.DatagramMaxSendLength;
        Console.WriteLine(
            $"DatagramMaxSendLength after the handshake: client={maximum} server={pair.Server.DatagramMaxSendLength}"
        );
        await Assert.That(maximum).IsGreaterThan(0);
        await Assert.That(maximum).IsLessThan(ushort.MaxValue);

        // A datagram of exactly the maximum is accepted and arrives intact.
        byte[] exact = new byte[maximum];
        Random.Shared.NextBytes(exact);
        pair.Client.SendDatagram(exact);
        byte[] atServer = await pair.ServerSink.ReadAsync(cancellationToken);
        await Assert.That(atServer.AsSpan().SequenceEqual(exact)).IsTrue();

        // One byte more is refused. The maximum grows when path MTU discovery finds a larger MTU, so a
        // send that is accepted is only correct if the maximum has grown to cover it by the time we look again.
        byte[] tooLong = new byte[maximum + 1];
        bool refused = false;
        try
        {
            pair.Client.SendDatagram(tooLong);
        }
        catch (ArgumentException)
        {
            refused = true;
        }

        if (!refused)
        {
            await Assert
                .That(pair.Client.DatagramMaxSendLength)
                .IsGreaterThanOrEqualTo(tooLong.Length);
        }

        // The protocol limit of 65535 bytes is refused whatever the path allows.
        await Assert
            .That(() => pair.Client.SendDatagram(new byte[ushort.MaxValue + 1]))
            .Throws<ArgumentException>();

        await Assert.That(pair.Client.DatagramSendEnabled).IsTrue();
        await Assert.That(pair.Client.DatagramMaxSendLength).IsGreaterThanOrEqualTo(maximum);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task SendIsRefusedWhenThePeerDisabledDatagrams(CancellationToken cancellationToken)
    {
        // The server does not set DatagramReceiveEnabled: it never advertises max_datagram_frame_size.
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            false,
            true,
            cancellationToken
        );

        await Assert.That(pair.Client.DatagramSendEnabled).IsFalse();
        await Assert.That(pair.Client.DatagramMaxSendLength).IsEqualTo(0);
        await Assert
            .That(() => pair.Client.SendDatagram(new byte[] { 1 }))
            .Throws<InvalidOperationException>();

        // The other direction is independent: the client enabled receiving, so the server can send.
        await Assert.That(pair.Server.DatagramSendEnabled).IsTrue();
        pair.Server.SendDatagram(new byte[] { 42 });
        byte[] atClient = await pair.ClientSink.ReadAsync(cancellationToken);
        await Assert.That(atClient.Length).IsEqualTo(1);
        await Assert.That(atClient[0]).IsEqualTo((byte)42);
        await Assert.That(pair.ServerSink.Count).IsEqualTo(0);
    }

    [Test]
    [Timeout(TIMEOUT_MS)]
    public async Task StreamAndDatagramsShareAConnection(CancellationToken cancellationToken)
    {
        const int DATAGRAMS = 50;
        const int STREAM_BYTES = 256 * 1024;
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        byte[] payload = new byte[STREAM_BYTES];
        Random.Shared.NextBytes(payload);

        await using QuicStream clientStream = await pair.Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        Task<QuicStream> acceptTask = pair
            .Server.AcceptInboundStreamAsync(cancellationToken)
            .AsTask();

        // The stream data and the datagrams are in flight on the same connection at the same time.
        Task writing = clientStream
            .WriteAsync(payload, completeWrites: true, cancellationToken)
            .AsTask();
        var priority = new QuicDatagramSendOptions { Priority = true };
        for (int i = 0; i < DATAGRAMS; i++)
        {
            pair.Client.SendDatagram(new byte[] { (byte)i }, i % 2 == 0 ? priority : null);
        }

        await using QuicStream serverStream = await acceptTask;
        byte[] receivedStream = new byte[STREAM_BYTES];
        await serverStream.ReadExactlyAsync(receivedStream, cancellationToken);
        await writing;

        var datagrams = new HashSet<byte>();
        for (int i = 0; i < DATAGRAMS; i++)
        {
            datagrams.Add((await pair.ServerSink.ReadAsync(cancellationToken))[0]);
        }

        await Assert.That(receivedStream.AsSpan().SequenceEqual(payload)).IsTrue();
        await Assert.That(datagrams.Count).IsEqualTo(DATAGRAMS);

        // A server reply datagram arrives while the stream is still open.
        pair.Server.SendDatagram(new byte[] { 200 });
        await Assert
            .That((await pair.ClientSink.ReadAsync(cancellationToken))[0])
            .IsEqualTo((byte)200);
    }
}

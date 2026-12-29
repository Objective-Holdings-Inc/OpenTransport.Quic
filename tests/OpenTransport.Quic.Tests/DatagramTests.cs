// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Quic;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// Design lock D4 and slices D1 and D2: datagrams over real connections on the loopback interface. Datagrams are always
/// received with <see cref="QuicConnection.ReceiveDatagramAsync"/>, which queues what arrives early, so no test depends on
/// when a peer starts receiving. The gauge assertions read process-wide counters, so every test runs alone.
/// </summary>
[NotInParallel]
public sealed class DatagramTests
{
    private const int TimeoutMs = 60_000;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DatagramRoundTrip(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        await Assert.That(pair.Client.DatagramSendEnabled).IsTrue();
        await Assert.That(pair.Server.DatagramSendEnabled).IsTrue();
        await Assert.That(pair.Client.DatagramMaxSendLength).IsGreaterThan(0);

        byte[] request = [1, 2, 3, 4, 5, 6, 7, 8];
        pair.Client.SendDatagram(request);
        await Assert
            .That(await ReceiveAsync(pair.Server, cancellationToken))
            .IsEquivalentTo(request);

        byte[] response = [9, 8, 7];
        pair.Server.SendDatagram(response);
        await Assert
            .That(await ReceiveAsync(pair.Client, cancellationToken))
            .IsEquivalentTo(response);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ZeroLengthDatagramIsDelivered(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        pair.Client.SendDatagram(ReadOnlySpan<byte>.Empty);

        await Assert.That(await ReceiveAsync(pair.Server, cancellationToken)).IsEmpty();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ManyDatagramsAreDelivered(CancellationToken cancellationToken)
    {
        const int Count = 1000;
        const int Window = 100; // below the receive queue bound, so nothing is dropped by design
        const int PayloadLength = 200;
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        // Each datagram starts with its sequence number; the rest is a pattern derived from it.
        byte[] datagram = new byte[PayloadLength];
        HashSet<int> seen = [];
        int corrupt = 0;
        for (int first = 0; first < Count; first += Window)
        {
            for (int i = first; i < first + Window; i++)
            {
                BitConverter.TryWriteBytes(datagram, i);
                datagram.AsSpan(4).Fill((byte)i);
                pair.Client.SendDatagram(datagram);
            }

            for (int i = 0; i < Window; i++)
            {
                byte[] received = await ReceiveAsync(pair.Server, cancellationToken);
                int sequence = BitConverter.ToInt32(received);
                seen.Add(sequence);
                if (
                    received.Length != PayloadLength
                    || received.AsSpan(4).ContainsAnyExcept((byte)sequence)
                )
                {
                    corrupt++;
                }
            }
        }

        await Assert.That(seen.Count).IsEqualTo(Count);
        await Assert.That(corrupt).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task OversizeDatagramIsRefused(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        int maximum = pair.Client.DatagramMaxSendLength;
        await Assert.That(maximum).IsGreaterThan(0);
        await Assert.That(maximum).IsLessThan(ushort.MaxValue);

        // A datagram of exactly the maximum is accepted and arrives intact.
        byte[] exact = RandomNumberGenerator.GetBytes(maximum);
        pair.Client.SendDatagram(exact);
        await Assert.That(await ReceiveAsync(pair.Server, cancellationToken)).IsEquivalentTo(exact);

        // One byte more is refused. The maximum grows when path MTU discovery finds a larger MTU, so a send that is
        // accepted is correct only if the maximum has grown to cover it by the time we look again (it never shrinks).
        bool refused = false;
        try
        {
            pair.Client.SendDatagram(new byte[maximum + 1]);
        }
        catch (ArgumentOutOfRangeException)
        {
            refused = true;
        }

        if (!refused)
        {
            await Assert
                .That(pair.Client.DatagramMaxSendLength)
                .IsGreaterThanOrEqualTo(maximum + 1);
        }

        // 64 KiB is refused whatever the path allows.
        await Assert
            .That(() => pair.Client.SendDatagram(new byte[ushort.MaxValue + 1]))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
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
        await Assert.That(() => pair.Client.SendDatagram([1])).Throws<InvalidOperationException>();

        // The server did not enable receiving, so it cannot call ReceiveDatagramAsync either.
        await Assert
            .That(() => ReceiveOnceAsync(pair.Server, 16, cancellationToken))
            .Throws<InvalidOperationException>();

        // The other direction is independent: the client enabled receiving, so the server can send.
        await Assert.That(pair.Server.DatagramSendEnabled).IsTrue();
        pair.Server.SendDatagram([42]);
        await Assert
            .That(await ReceiveAsync(pair.Client, cancellationToken))
            .IsEquivalentTo(new byte[] { 42 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task StreamAndDatagramsShareAConnection(CancellationToken cancellationToken)
    {
        const int Datagrams = 50; // below the receive queue bound
        const int StreamBytes = 256 * 1024;
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        byte[] payload = RandomNumberGenerator.GetBytes(StreamBytes);
        await using QuicStream clientStream = await pair.Client.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );

        // The stream data and the datagrams are in flight on the same connection at the same time.
        Task writing = clientStream
            .WriteAsync(payload, completeWrites: true, cancellationToken)
            .AsTask();
        for (int i = 0; i < Datagrams; i++)
        {
            pair.Client.SendDatagram(
                [(byte)i],
                i % 2 == 0 ? QuicDatagramSendOptions.Priority : QuicDatagramSendOptions.None
            );
        }

        await using QuicStream serverStream = await pair.Server.AcceptInboundStreamAsync(
            cancellationToken
        );
        byte[] receivedStream = new byte[StreamBytes];
        await serverStream.ReadExactlyAsync(receivedStream, cancellationToken);
        await writing;

        HashSet<byte> datagrams = [];
        for (int i = 0; i < Datagrams; i++)
        {
            datagrams.Add((await ReceiveAsync(pair.Server, cancellationToken))[0]);
        }

        await Assert.That(receivedStream).IsEquivalentTo(payload);
        await Assert.That(datagrams.Count).IsEqualTo(Datagrams);

        // A reply datagram arrives while the stream is still open.
        pair.Server.SendDatagram([200]);
        await Assert
            .That((await ReceiveAsync(pair.Client, cancellationToken))[0])
            .IsEqualTo((byte)200);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DropIfBlockedDatagramsAreDeliveredWhenNothingBlocks(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        pair.Client.SendDatagram([5], QuicDatagramSendOptions.DropIfBlocked);
        pair.Client.SendDatagram(
            [6],
            QuicDatagramSendOptions.Priority | QuicDatagramSendOptions.DropIfBlocked
        );

        HashSet<byte> received = [(await ReceiveAsync(pair.Server, cancellationToken))[0]];
        received.Add((await ReceiveAsync(pair.Server, cancellationToken))[0]);
        await Assert.That(received).IsEquivalentTo(new HashSet<byte> { 5, 6 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ClientWithTheWrongPinnedThumbprintStillFailsWithDatagramsEnabled(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await LoopbackPair.ListenAsync(
            certificate,
            true,
            cancellationToken
        );
        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);

        AuthenticationException? failure = null;
        try
        {
            await using QuicConnection connected = await QuicConnection.ConnectAsync(
                LoopbackPair.ClientOptions(
                    listener.LocalEndPoint,
                    LoopbackCertificate.PinnedTo(new byte[32]),
                    true
                ),
                cancellationToken
            );
        }
        catch (AuthenticationException ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsNotNull();

        // The server never hands out a connection whose handshake failed.
        Exception? serverFailure = null;
        try
        {
            await using QuicConnection accepted = await accept;
        }
        catch (Exception ex) when (ex is QuicException or AuthenticationException)
        {
            serverFailure = ex;
        }

        await Assert.That(serverFailure).IsNotNull();
    }

    // --- Slice D2: errors and lifetime ---

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SendsThatMsQuicRefusesSynchronouslyReleaseTheirNativeBlock(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);

        // The limit "shrank" since the caller read it: managed state says 60000 bytes, msquic allows about 1400. The send
        // passes our check and msquic refuses it with INVALID_PARAMETER. (If a real state event restores the true limit
        // first, our own check refuses it instead, with the same exception.)
        pair.Client.HandleEventDatagramStateChanged(true, 60000);
        await Assert
            .That(() => pair.Client.SendDatagram(new byte[3000]))
            .Throws<ArgumentOutOfRangeException>();
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);

        // Several refusals in a row leave nothing behind, and the connection still works.
        for (int i = 0; i < 20; i++)
        {
            await Assert
                .That(() => pair.Client.SendDatagram(new byte[3000]))
                .Throws<ArgumentOutOfRangeException>();
        }

        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);
        pair.Client.SendDatagram([1, 2, 3]);
        await Assert
            .That(await ReceiveAsync(pair.Server, cancellationToken))
            .IsEquivalentTo(new byte[] { 1, 2, 3 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SendToAPeerThatDisabledDatagramsIsRefusedByMsQuicAndReleasesItsNativeBlock(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            false,
            true,
            cancellationToken
        );
        await Assert.That(pair.Client.DatagramSendEnabled).IsFalse();

        // Stale managed state says "enabled"; msquic knows the peer disabled datagrams and answers INVALID_STATE.
        pair.Client.HandleEventDatagramStateChanged(true, 1000);
        await Assert.That(pair.Client.DatagramSendEnabled).IsTrue();
        await Assert.That(() => pair.Client.SendDatagram([1])).Throws<InvalidOperationException>();
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task StateChangeEventsSetTheSendLimitsAndSendHonoursThem(
        CancellationToken cancellationToken
    )
    {
        // The server disabled datagrams, so msquic raises no further state event on the client: the values set below
        // cannot be overwritten by a late real event (on an enabled connection the limit moves with path MTU discovery).
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            false,
            true,
            cancellationToken
        );
        await Assert.That(pair.Client.DatagramSendEnabled).IsFalse();

        // msquic reports a limit of 10 bytes: a longer datagram is refused before it reaches msquic.
        pair.Client.HandleEventDatagramStateChanged(true, 10);
        await Assert.That(pair.Client.DatagramSendEnabled).IsTrue();
        await Assert.That(pair.Client.DatagramMaxSendLength).IsEqualTo(10);
        await Assert
            .That(() => pair.Client.SendDatagram(new byte[11]))
            .Throws<ArgumentOutOfRangeException>();

        // msquic reports datagrams disabled: the length is 0 whatever msquic says, and sending is refused.
        pair.Client.HandleEventDatagramStateChanged(false, 500);
        await Assert.That(pair.Client.DatagramSendEnabled).IsFalse();
        await Assert.That(pair.Client.DatagramMaxSendLength).IsEqualTo(0);
        await Assert.That(() => pair.Client.SendDatagram([1])).Throws<InvalidOperationException>();
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);
    }

    [Test]
    public async Task NativeBlockIsFreedExactlyOnceOnTheFinalSendState()
    {
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);

        // Per state, the blocks outstanding after reporting that state for one allocated block.
        long[] afterState = BlocksAfterEachSendState();

        // UNKNOWN, SENT and LOST_SUSPECT are not final; LOST_DISCARDED, ACKNOWLEDGED, ACKNOWLEDGED_SPURIOUS and CANCELED are.
        await Assert.That(afterState).IsEquivalentTo(new long[] { 1, 1, 1, 0, 0, 0, 0 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ShutdownCancelsQueuedDatagramsAndFreesEveryNativeBlock(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);

        // msquic has no send back-pressure: this queues far more than one flight. Disposing right away shuts the
        // connection down while datagrams are still queued; msquic reports CANCELED for each before SHUTDOWN_COMPLETE.
        byte[] datagram = new byte[1000];
        for (int i = 0; i < 2000; i++)
        {
            pair.Client.SendDatagram(datagram);
        }

        await pair.Client.DisposeAsync();
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);

        await Assert.That(() => pair.Client.SendDatagram([1])).Throws<ObjectDisposedException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task OutstandingNativeBlockGaugeReturnsToZeroAfterDispose(
        CancellationToken cancellationToken
    )
    {
        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);
        await Assert.That(ReadGauge(QuicConnection.DatagramSendBlocksName)).IsEqualTo(0L);
        await Assert.That(GaugeWithOneBlockOutstanding()).IsEqualTo(1L);

        await using (
            LoopbackPair pair = await LoopbackPair.CreateAsync(true, true, cancellationToken)
        )
        {
            for (int i = 0; i < 500; i++)
            {
                pair.Client.SendDatagram(new byte[100]);
                pair.Server.SendDatagram(new byte[100]);
            }
        }

        await Assert.That(QuicConnection.DatagramSendBlocks).IsEqualTo(0L);
        await Assert.That(ReadGauge(QuicConnection.DatagramSendBlocksName)).IsEqualTo(0L);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ReceiveQueueOverflowDropsTheNewestAndCountsThem(
        CancellationToken cancellationToken
    )
    {
        const int Sent = 300;
        const int Capacity = QuicConnection.DatagramReceiveQueueCapacity;
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        using DropCounter drops = new(Sent - Capacity);

        // Nothing receives yet, so the queue fills and everything after it is dropped.
        byte[] datagram = new byte[100];
        for (int i = 0; i < Sent; i++)
        {
            BitConverter.TryWriteBytes(datagram, i);
            pair.Client.SendDatagram(datagram);
        }

        // Every datagram has arrived once the counter reaches the number that did not fit.
        await drops.Reached.WaitAsync(cancellationToken);
        await Assert.That(drops.Total).IsEqualTo(Sent - Capacity);

        // The datagrams that were kept are the first ones, in order; the newest were dropped.
        for (int i = 0; i < Capacity; i++)
        {
            byte[] received = await ReceiveAsync(pair.Server, cancellationToken);
            await Assert.That(BitConverter.ToInt32(received)).IsEqualTo(i);
        }

        await Assert.That(drops.Total).IsEqualTo(Sent - Capacity);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ShortBufferThrowsAndKeepsTheDatagram(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        byte[] datagram = RandomNumberGenerator.GetBytes(100);
        pair.Client.SendDatagram(datagram);

        await Assert
            .That(() => ReceiveOnceAsync(pair.Server, 50, cancellationToken))
            .Throws<ArgumentException>();

        // The datagram stayed at the head of the queue and a large enough buffer gets it.
        await Assert
            .That(await ReceiveAsync(pair.Server, cancellationToken))
            .IsEquivalentTo(datagram);
    }

    // Security review D1, m3: the peer picks the length of its datagrams, so one datagram longer than the buffer of an application that sizes it
    // for its own protocol would otherwise stay at the head of the queue and fail every ReceiveDatagramAsync.
    [Test]
    [Timeout(TimeoutMs)]
    public async Task DatagramLongerThanTheMaximumIsDroppedAndCountedAndTheNextOneIsReceived(
        CancellationToken cancellationToken
    )
    {
        const int Maximum = 100;
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        await using QuicListener listener = await LoopbackPair.ListenAsync(
            certificate,
            true,
            cancellationToken,
            Maximum
        );
        ValueTask<QuicConnection> accept = listener.AcceptConnectionAsync(cancellationToken);
        await using QuicConnection client = await QuicConnection.ConnectAsync(
            LoopbackPair.ClientOptions(
                listener.LocalEndPoint,
                LoopbackCertificate.PinnedTo(LoopbackCertificate.Thumbprint(certificate)),
                true
            ),
            cancellationToken
        );
        await using QuicConnection server = await accept;

        using DropCounter drops = new(2);
        client.SendDatagram(new byte[Maximum + 1]);
        client.SendDatagram(new byte[1000]); // near the path limit (1187 on loopback)
        byte[] kept = RandomNumberGenerator.GetBytes(Maximum);
        client.SendDatagram(kept);
        client.SendDatagram([]);

        // A buffer of exactly the maximum is never too short: the longer datagrams were dropped on arrival and counted.
        byte[] buffer = new byte[Maximum];
        await Assert
            .That(await server.ReceiveDatagramAsync(buffer, cancellationToken))
            .IsEqualTo(Maximum);
        await Assert.That(buffer).IsEquivalentTo(kept);
        await Assert
            .That(await server.ReceiveDatagramAsync(buffer, cancellationToken))
            .IsEqualTo(0);

        await drops.Reached.WaitAsync(cancellationToken);
        await Assert.That(drops.Total).IsEqualTo(2);
    }

    [Test]
    [Arguments(-1)]
    [Arguments(ushort.MaxValue + 1)]
    public async Task DatagramMaxReceiveLengthOutsideItsRangeIsRefused(int length)
    {
        QuicClientConnectionOptions options = LoopbackPair.ClientOptions(
            new IPEndPoint(IPAddress.Loopback, 1),
            null!,
            true
        );
        options.DatagramMaxReceiveLength = length;

        await Assert
            .That(async () =>
            {
                await using QuicConnection connection = await QuicConnection.ConnectAsync(options);
            })
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ConcurrentReceiveThrows(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        byte[] first = new byte[16];
        ValueTask<int> pending = pair.Server.ReceiveDatagramAsync(first, cancellationToken);
        await Assert
            .That(() => ReceiveOnceAsync(pair.Server, 16, cancellationToken))
            .Throws<InvalidOperationException>();

        // The refused call did not disturb the pending one.
        pair.Client.SendDatagram([11, 12]);
        await Assert.That(await pending).IsEqualTo(2);
        await Assert.That(first.AsSpan(0, 2).ToArray()).IsEquivalentTo(new byte[] { 11, 12 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task CanceledReceiveThrowsAndConsumesNothing(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        // Canceled while pending.
        using (CancellationTokenSource cancellation = new())
        {
            ValueTask<int> pending = pair.Server.ReceiveDatagramAsync(
                new byte[16],
                cancellation.Token
            );
            await cancellation.CancelAsync();
            await Assert
                .That(async () =>
                {
                    await pending;
                })
                .Throws<OperationCanceledException>();
        }

        pair.Client.SendDatagram([7]);
        await Assert
            .That(await ReceiveAsync(pair.Server, cancellationToken))
            .IsEquivalentTo(new byte[] { 7 });

        // Canceled before the call, with a datagram on its way or already queued: the call is canceled, the datagram is kept.
        pair.Client.SendDatagram([8]);
        using (CancellationTokenSource precanceled = new())
        {
            await precanceled.CancelAsync();
            await Assert
                .That(() => ReceiveOnceAsync(pair.Server, 16, precanceled.Token))
                .Throws<OperationCanceledException>();
        }

        await Assert
            .That(await ReceiveAsync(pair.Server, cancellationToken))
            .IsEquivalentTo(new byte[] { 8 });
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task PendingReceiveFailsWhenThePeerClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        ValueTask<int> pending = pair.Client.ReceiveDatagramAsync(new byte[16], cancellationToken);
        await pair.Server.CloseAsync(5, cancellationToken);

        QuicException? failure = null;
        try
        {
            await pending;
        }
        catch (QuicException ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.QuicError).IsEqualTo(QuicError.ConnectionAborted);
        await Assert.That(failure.ApplicationErrorCode).IsEqualTo(5L);

        // Later calls fail the same way, and so does sending.
        await Assert
            .That(() => ReceiveOnceAsync(pair.Client, 16, cancellationToken))
            .Throws<QuicException>();
        await Assert.That(() => pair.Client.SendDatagram([1])).Throws<QuicException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task PendingReceiveFailsWhenTheLocalConnectionCloses(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );

        ValueTask<int> pending = pair.Client.ReceiveDatagramAsync(new byte[16], cancellationToken);
        await pair.Client.CloseAsync(0, cancellationToken);

        await Assert
            .That(async () =>
            {
                await pending;
            })
            .Throws<QuicException>();
        await Assert.That(() => pair.Client.SendDatagram([1])).Throws<QuicException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ReceiveAfterDisposeThrows(CancellationToken cancellationToken)
    {
        await using LoopbackPair pair = await LoopbackPair.CreateAsync(
            true,
            true,
            cancellationToken
        );
        await pair.Client.DisposeAsync();

        await Assert
            .That(() => ReceiveOnceAsync(pair.Client, 16, cancellationToken))
            .Throws<ObjectDisposedException>();
    }

    [Test]
    public async Task UndefinedSendOptionsAreRefused()
    {
        await Assert
            .That(() => QuicConnection.ToDatagramSendFlags((QuicDatagramSendOptions)4))
            .Throws<ArgumentOutOfRangeException>();
        await Assert
            .That(() => QuicConnection.ToDatagramSendFlags((QuicDatagramSendOptions)(-1)))
            .Throws<ArgumentOutOfRangeException>();
    }

    // The version gate (security review D1, M2): msquic before 2.4.1 leaks the native copy of a datagram in flight when the connection ends,
    // and before 2.5.0 it ignores QUIC_SEND_FLAG_CANCEL_ON_BLOCKED. The versions are the ones msquic reports, four components.
    [Test]
    [Arguments("0.0.0.0", false)]
    [Arguments("2.2.2.0", false)]
    [Arguments("2.3.8.0", false)]
    [Arguments("2.4.1.0", false)]
    [Arguments("2.4.8.0", false)]
    [Arguments("2.4.99.99", false)]
    [Arguments("2.5.0.0", true)]
    [Arguments("2.5.10.0", true)]
    [Arguments("2.6.4.0", true)]
    [Arguments("3.0.0.0", true)]
    public async Task DatagramsNeedMsQuic250OrLater(string version, bool supported)
    {
        await Assert
            .That(QuicConnection.IsDatagramSupportedBy(new Version(version)))
            .IsEqualTo(supported);
    }

    [Test]
    public async Task DatagramsAreNotSupportedWithoutALoadedMsQuic()
    {
        await Assert.That(QuicConnection.IsDatagramSupportedBy(null)).IsFalse();
    }

    [Test]
    public async Task TheMsQuicOfThisHostCarriesDatagrams()
    {
        // The other datagram tests need it; this one names the reason when a host with an older msquic runs them.
        await Assert.That(QuicConnection.IsDatagramSupportedBy(MsQuicApi.Version)).IsTrue();
        QuicConnection.ThrowIfDatagramsNotSupported();
    }

    [Test]
    public async Task SendOptionsMapToTheMsQuicFlags()
    {
        // The values are msquic.h v2.6.4: QUIC_SEND_FLAG_DGRAM_PRIORITY 0x0008 and QUIC_SEND_FLAG_CANCEL_ON_BLOCKED 0x0080.
        // They are written out here on purpose; mapping through the same enum would not catch a wrong constant.
        await Assert
            .That((int)QuicConnection.ToDatagramSendFlags(QuicDatagramSendOptions.None))
            .IsEqualTo(0x0000);
        await Assert
            .That((int)QuicConnection.ToDatagramSendFlags(QuicDatagramSendOptions.Priority))
            .IsEqualTo(0x0008);
        await Assert
            .That((int)QuicConnection.ToDatagramSendFlags(QuicDatagramSendOptions.DropIfBlocked))
            .IsEqualTo(0x0080);
        await Assert
            .That(
                (int)
                    QuicConnection.ToDatagramSendFlags(
                        QuicDatagramSendOptions.Priority | QuicDatagramSendOptions.DropIfBlocked
                    )
            )
            .IsEqualTo(0x0088);
    }

    private static async Task ReceiveOnceAsync(
        QuicConnection connection,
        int bufferLength,
        CancellationToken cancellationToken
    ) => await connection.ReceiveDatagramAsync(new byte[bufferLength], cancellationToken);

    private static async Task<byte[]> ReceiveAsync(
        QuicConnection connection,
        CancellationToken cancellationToken
    )
    {
        byte[] buffer = new byte[ushort.MaxValue];
        int length = await connection.ReceiveDatagramAsync(buffer, cancellationToken);
        return buffer.AsSpan(0, length).ToArray();
    }

    private static unsafe long[] BlocksAfterEachSendState()
    {
        QUIC_DATAGRAM_SEND_STATE[] states = Enum.GetValues<QUIC_DATAGRAM_SEND_STATE>();
        long[] outstanding = new long[states.Length];
        for (int i = 0; i < states.Length; i++)
        {
            long before = QuicConnection.DatagramSendBlocks;
            QUIC_BUFFER* block = QuicConnection.AllocateDatagramSendBlock([1, 2, 3]);

            // msquic keeps pointers to the header and the payload: the block holds a copy, laid out as it expects.
            if (block->Length != 3 || block->Buffer != (byte*)(block + 1) || block->Buffer[2] != 3)
            {
                throw new InvalidOperationException(
                    "The native datagram block is not laid out as msquic expects."
                );
            }

            QuicConnection.HandleEventDatagramSendStateChanged(block, states[i]);
            outstanding[i] = QuicConnection.DatagramSendBlocks - before;

            if (outstanding[i] != 0)
            {
                // Not final: report the final state now so the process-wide gauge is back to zero.
                QuicConnection.HandleEventDatagramSendStateChanged(
                    block,
                    QUIC_DATAGRAM_SEND_STATE.CANCELED
                );
            }
        }

        return outstanding;
    }

    private static unsafe long GaugeWithOneBlockOutstanding()
    {
        QUIC_BUFFER* block = QuicConnection.AllocateDatagramSendBlock([1]);
        long gauge = ReadGauge(QuicConnection.DatagramSendBlocksName);
        QuicConnection.HandleEventDatagramSendStateChanged(
            block,
            QUIC_DATAGRAM_SEND_STATE.ACKNOWLEDGED
        );
        return gauge;
    }

    /// <summary>Reads the value of an observable gauge of the library's meter through a <see cref="MeterListener"/>.</summary>
    private static long ReadGauge(string instrumentName)
    {
        long value = -1;
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, subscribed) =>
        {
            if (
                instrument.Meter.Name == QuicConnection.DatagramMeterName
                && instrument.Name == instrumentName
            )
            {
                subscribed.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) => value = measurement);
        listener.Start();
        listener.RecordObservableInstruments();
        return value;
    }

    /// <summary>Sums the measurements of the receive-dropped counter and completes once the sum reaches a target.</summary>
    private sealed class DropCounter : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly long _target;
        private readonly TaskCompletionSource _reached = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private long _total;

        internal DropCounter(long target)
        {
            _target = target;
            _listener.InstrumentPublished = (instrument, subscribed) =>
            {
                if (
                    instrument.Meter.Name == QuicConnection.DatagramMeterName
                    && instrument.Name == QuicConnection.DatagramReceiveDroppedName
                )
                {
                    subscribed.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>(OnMeasurement);
            _listener.Start();
        }

        internal long Total => Interlocked.Read(ref _total);

        internal Task Reached => _reached.Task;

        public void Dispose() => _listener.Dispose();

        private void OnMeasurement(
            Instrument instrument,
            long measurement,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state
        )
        {
            if (Interlocked.Add(ref _total, measurement) >= _target)
            {
                _reached.TrySetResult();
            }
        }
    }
}

// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Round 2 of the Q2-1 review, finding B1: what a peer can make a connection hold is what the budget counts. A DATAGRAM
/// capsule longer than a QUIC datagram is skipped and never buffered, the assembly buffer is charged for its capacity, the
/// decoded fields of a request held for the SETTINGS are charged and counted, a list of protocols is capped, and a queued
/// datagram costs its entry too.
/// </summary>
[NotInParallel]
public sealed class BudgetCompletenessTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    private static List<QPackField> FieldsWithPadding(int padding) =>
        [
            .. ListenerHardeningTests.ConnectFields(),
            new QPackField("x-padding", new string('a', padding)),
        ];

    [Test]
    public async Task AnOversizedDatagramCapsuleIsSkippedWithoutBeingBuffered()
    {
        // 65,536 bytes of DATAGRAM capsule in chunks of 16 KiB, with the 64 KiB limit the session had: it would be dropped as
        // a datagram longer than a QUIC datagram, so it is skipped by its length like a capsule of an unknown type
        byte[] capsule = Capsule.Encode(Capsule.Datagram, new byte[65_536]);
        List<Capsule> capsules = [];
        long skip = 0;
        long consumed = 0;

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int offset = 0; offset < capsule.Length; offset += 16 * 1024)
        {
            ReadOnlySpan<byte> chunk = capsule.AsSpan(
                offset,
                Math.Min(16 * 1024, capsule.Length - offset)
            );
            consumed += Capsule.ReadCapsules(chunk, capsules, 64 * 1024, ref skip);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.That(consumed).IsEqualTo(capsule.Length);
        await Assert.That(capsules).IsEmpty();
        await Assert.That(skip).IsEqualTo(0);
        await Assert.That(allocated).IsLessThan(32 * 1024);
    }

    [Test]
    public async Task ADatagramCapsuleThatFitsAQuicDatagramIsStillRead()
    {
        byte[] capsule = Capsule.Encode(
            Capsule.Datagram,
            new byte[Http3Connection.MaxDatagramLength]
        );
        List<Capsule> capsules = [];
        long skip = 0;

        await Assert
            .That(Capsule.ReadCapsules(capsule, capsules, 2 * 1024, ref skip))
            .IsEqualTo(capsule.Length);
        await Assert
            .That(capsules.Single().Value.Length)
            .IsEqualTo(Http3Connection.MaxDatagramLength);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task RequestsHeldForTheSettingsCountInTheBudget(
        CancellationToken cancellationToken
    )
    {
        // Three requests of 25,000 characters of fields (50,546 bytes decoded each) are held for SETTINGS that never come, and are
        // charged. A further request whose fields do not fit what is left is answered 503 although the SETTINGS never came; the
        // held fields were not charged at all before.
        //
        // Issue OpenTransport.Quic-archive#20: the buffer of each request stream's frame reader grows from 512 bytes to 16 KiB depending on how its bytes
        // arrive (a read that fills it doubles it), and it is charged to the same budget. With a fixed size for the last request
        // the outcome depended on that: when the readers had grown, its HEADERS frame no longer fit and the connection was
        // closed with H3_EXCESSIVE_LOAD instead of a 503 (every time when the test ran alone). The last request is now sized
        // from what is free once the held ones are charged, so that for any reader size its frame fits and its fields do not.
        const int MaxConnectionMemory = 256 * 1024;
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionMemory = MaxConnectionMemory }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );

        List<QuicStream> requests = [];
        long heldSize = Http3Connection.HeldSize(FieldsWithPadding(25_000));
        for (int held = 1; held <= 3; held++)
        {
            requests.Add(await raw.SendRequestAsync(FieldsWithPadding(25_000), cancellationToken));
            await ClaimedLengthTests.WaitUntilAsync(
                () => server.Listener.InFlightBytes >= held * heldSize,
                cancellationToken
            );
        }

        // What the last request needs: its reader (at most 16 KiB) and its HEADERS payload (at most its characters and a few
        // bytes of the other fields) must fit; its decoded fields (two bytes a character) must not, even with a reader of 512
        // bytes. Whatever the readers hold, free is between about 44 KiB and 106 KiB, so the frame stays below its 64 KiB limit.
        long free = MaxConnectionMemory - server.Listener.InFlightBytes;
        int padding = (int)(free / 2) + 1_024;
        await Assert.That(padding).IsLessThan(60_000);
        await Assert
            .That(Http3FrameReader.MaxBufferSize + padding + 1_024L)
            .IsLessThanOrEqualTo(free);
        await Assert
            .That(Http3Connection.HeldSize(FieldsWithPadding(padding)))
            .IsGreaterThan(free - Http3FrameReader.InitialBufferSize);

        QuicStream last = await raw.SendRequestAsync(FieldsWithPadding(padding), cancellationToken);
        List<QPackField> response = await RawHttp3Client
            .ReadResponseAsync(last, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("503");
        await Assert.That(server.Listener.InFlightBytes).IsLessThanOrEqualTo(MaxConnectionMemory);
        await Assert.That(server.Listener.InFlightBytes).IsGreaterThanOrEqualTo(3 * heldSize);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task HeldRequestsAreCappedByCount(CancellationToken cancellationToken)
    {
        // The SETTINGS never come; two requests may wait, the others are answered 503 at once
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxPendingRequestsPerConnection = 2 }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        List<QuicStream> requests = [];
        for (int i = 0; i < 5; i++)
        {
            requests.Add(
                await raw.SendRequestAsync(
                    ListenerHardeningTests.ConnectFields(),
                    cancellationToken
                )
            );
        }

        (List<string> statuses, List<QuicStream> unanswered) = await CapTests.ReadRefusalsAsync(
            requests,
            expected: 3,
            cancellationToken
        );
        await Assert.That(statuses.All(status => status == "503")).IsTrue();
        await Assert.That(unanswered.Count).IsEqualTo(2);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(32, true)]
    [Arguments(33, false)]
    public async Task AListOfProtocolsIsCappedLikeTheOneOfTheClient(
        int count,
        bool accepted,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        string protocols = string.Join(", ", Enumerable.Range(0, count).Select(i => $"\"p{i}\""));
        QuicStream request = await raw.SendRequestAsync(
            [
                .. ListenerHardeningTests.ConnectFields(),
                new QPackField("wt-available-protocols", protocols),
            ],
            cancellationToken
        );

        if (accepted)
        {
            WebTransportSessionRequest sessionRequest = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(s_refusal, cancellationToken);
            await Assert.That(sessionRequest.Protocols.Count).IsEqualTo(32);
            await sessionRequest.RejectAsync(404, cancellationToken: cancellationToken);
        }
        else
        {
            QuicException? exception = await Assert
                .That(async () =>
                    await RawHttp3Client
                        .ReadResponseAsync(request, cancellationToken)
                        .WaitAsync(s_refusal, cancellationToken)
                )
                .Throws<QuicException>();
            await Assert
                .That(exception!.ApplicationErrorCode)
                .IsEqualTo(Http3ErrorCode.MessageError);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task EveryQueuedDatagramIsChargedItsEntryToo(CancellationToken cancellationToken)
    {
        // 1,000 datagrams of one byte are 1,000 bytes of payload and 1,000 entries of the queue
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;
        long before = server.Listener.InFlightBytes;

        byte[] frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Data,
            Capsule.Encode(Capsule.Datagram, new byte[1])
        );
        for (int i = 0; i < 1_000; i++)
        {
            await request.WriteAsync(frame, cancellationToken);
        }

        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.DrainWebTransportSession, [])
            ),
            cancellationToken
        );
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await Assert
            .That(server.Listener.InFlightBytes - before)
            .IsGreaterThanOrEqualTo(1_000 * 48L);
    }
}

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
/// Review finding N1: a HEADERS or SETTINGS frame that claims 64 KiB and sends 5 bytes must hold what arrived and not what it
/// claimed. The reader allocates as bytes arrive, every holder of peer bytes reserves them from the budget of its connection,
/// and a connection that holds more than its budget is closed with H3_EXCESSIVE_LOAD.
/// </summary>
[NotInParallel]
public sealed class ClaimedLengthTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // HEADERS (0x01), length 65,536 as a four-byte variable-length integer: the five bytes of the review ledger
    private static readonly byte[] s_claim64KiB = [0x01, 0x80, 0x01, 0x00, 0x00];

    internal static async Task WaitUntilAsync(
        Func<bool> condition,
        CancellationToken cancellationToken
    )
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken
        );
        limit.CancelAfter(s_refusal);
        while (!condition())
        {
            await Task.Delay(10, limit.Token);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFrameThatClaims64KiBAndSendsNothingAllocatesAFewHundredBytes(
        CancellationToken cancellationToken
    )
    {
        using ScriptedStream stream = new(s_claim64KiB);
        Http3FrameReader reader = new(stream, new ByteBudget(1024 * 1024));
        (long type, long length) = (await reader.ReadFrameHeaderAsync(cancellationToken))!.Value;
        await Assert.That(type).IsEqualTo(Http3FrameType.Headers);
        await Assert.That(length).IsEqualTo(65_536);

        // The call runs on this thread up to the first read that has to wait: what it allocates before is measured
        long before = GC.GetAllocatedBytesForCurrentThread();
        Task<byte[]> payload = reader
            .ReadPayloadAsync(length, 64 * 1024, cancellationToken)
            .AsTask();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        await stream.Blocked;

        await Assert.That(allocated).IsLessThan(4096);
        stream.End();
        Http3ProtocolException? exception = await Assert
            .That(async () => await payload)
            .Throws<Http3ProtocolException>();
        await Assert.That(exception!.ErrorCode).IsEqualTo(Http3ErrorCode.FrameError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheBudgetCountsTheBytesThatArrivedAndReleasesThemWhenTheFrameIsRead(
        CancellationToken cancellationToken
    )
    {
        ByteBudget budget = new(1024 * 1024);
        using ScriptedStream stream = new(s_claim64KiB, new byte[3000]);
        Http3FrameReader reader = new(stream, budget);
        long readerBytes = budget.Used;
        await Assert.That(readerBytes).IsEqualTo(Http3FrameReader.InitialBufferSize);

        _ = await reader.ReadFrameHeaderAsync(cancellationToken);
        Task<byte[]> payload = reader
            .ReadPayloadAsync(65_536, 64 * 1024, cancellationToken)
            .AsTask();
        await stream.Blocked;

        // 3,000 bytes arrived: the payload array doubled to 4,096 and the buffer of the reader grew with the stream, which
        // is a few KiB, and not the 64 KiB the frame claims
        long held = budget.Used - readerBytes;
        await Assert.That(held).IsGreaterThanOrEqualTo(3000);
        await Assert.That(held).IsLessThan(12 * 1024);

        stream.Feed(new byte[65_536 - 3000]);
        byte[] bytes = await payload;
        await Assert.That(bytes.Length).IsEqualTo(65_536);

        // The payload went to its caller: only the buffer of the reader is still counted, and the reader releases that
        await Assert.That(budget.Used).IsLessThanOrEqualTo(Http3FrameReader.MaxBufferSize);
        reader.Release();
        await Assert.That(budget.Used).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFrameBeyondTheBudgetIsRefusedWithExcessiveLoadBeforeItIsAllocated(
        CancellationToken cancellationToken
    )
    {
        ByteBudget budget = new(8 * 1024);
        using ScriptedStream stream = new(s_claim64KiB, new byte[20_000]);
        Http3FrameReader reader = new(stream, budget);
        _ = await reader.ReadFrameHeaderAsync(cancellationToken);

        Http3ProtocolException? exception = await Assert
            .That(async () => await reader.ReadPayloadAsync(65_536, 64 * 1024, cancellationToken))
            .Throws<Http3ProtocolException>();
        await Assert.That(exception!.ErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);

        // What the failed read reserved is given back
        await Assert.That(budget.Used).IsLessThanOrEqualTo(Http3FrameReader.MaxBufferSize);
        reader.Release();
        await Assert.That(budget.Used).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AHundredRequestsThatClaim64KiBHoldKilobytesNotMegabytes(
        CancellationToken cancellationToken
    )
    {
        // The ledger of the review: 5 bytes on each of the 100 streams of a connection pinned 64 KiB and a 16 KiB buffer each,
        // 8 MiB for 500 bytes, with no deadline
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        long controlBytes = Http3FrameReader.InitialBufferSize;
        await WaitUntilAsync(
            () => server.Listener.InFlightBytes == controlBytes,
            cancellationToken
        );

        long allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        for (int i = 0; i < 100; i++)
        {
            await raw.OpenBidirectionalAsync(s_claim64KiB, cancellationToken);
        }

        // Each handler holds the buffer of its reader and the first bytes of the payload, and waits
        long expected =
            controlBytes
            + 100 * (Http3FrameReader.InitialBufferSize + Http3FrameReader.InitialPayloadSize);
        await WaitUntilAsync(() => server.Listener.InFlightBytes >= expected, cancellationToken);
        long allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;

        await Assert.That(server.Listener.InFlightBytes).IsEqualTo(expected);
        await Assert.That(allocated).IsLessThan(3 * 1024 * 1024);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASettingsFrameThatClaimsMoreThanItSendsHoldsWhatArrived(
        CancellationToken cancellationToken
    )
    {
        // SETTINGS (0x04) of 4,000 bytes (0x4FA0), of which one arrives
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.OpenControlStreamAsync(new byte[] { 0x04, 0x4F, 0xA0, 0x01 }, cancellationToken);

        long expected = Http3FrameReader.InitialBufferSize + Http3FrameReader.InitialPayloadSize;
        await WaitUntilAsync(() => server.Listener.InFlightBytes >= expected, cancellationToken);
        await Assert.That(server.Listener.InFlightBytes).IsEqualTo(expected);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASettingsFrameLargerThanTheCapClosesTheConnectionWithExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        // 5,000 bytes (0x5388): nothing a peer sends in SETTINGS needs more than 4 KiB
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.OpenControlStreamAsync(new byte[] { 0x04, 0x53, 0x88 }, cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AConnectionThatHoldsMoreThanItsBudgetIsClosedAndOnlyThatConnection(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxConnectionMemory = 256 * 1024 }
        );
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession goodClient = client;
        await using WebTransportSession goodServer = serverSession;

        // 20 request streams that each send 40,000 bytes of a HEADERS frame that claims 64 KiB: the readers grow with what
        // arrives, 20 times 32 KiB or more, over the 256 KiB of the connection
        await using RawHttp3Client abuser = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await abuser.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        byte[] bytes = new byte[s_claim64KiB.Length + 40_000];
        s_claim64KiB.CopyTo(bytes, 0);
        try
        {
            for (int i = 0; i < 20; i++)
            {
                await abuser.OpenBidirectionalAsync(bytes, cancellationToken);
            }
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.ConnectionAborted)
        {
            // The server closed the connection while the abuser was still sending: that is the refusal under test
        }

        QuicException close = await abuser
            .WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);

        // The well-behaved client on the same listener is served
        await using WebTransportStream opened = await goodClient.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await opened.WriteAsync("still here"u8.ToArray(), completeWrites: true, cancellationToken);
        await using WebTransportStream accepted = await goodServer
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        byte[] buffer = new byte[10];
        await accepted.ReadExactlyAsync(buffer, cancellationToken);
        await Assert.That(System.Text.Encoding.ASCII.GetString(buffer)).IsEqualTo("still here");
    }
}

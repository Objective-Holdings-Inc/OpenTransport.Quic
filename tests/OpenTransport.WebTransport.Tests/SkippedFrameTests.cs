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
/// Finding F11: unknown frames are skipped (RFC 9114 section 9), but not without a limit (RFC 9114 section 10.5).
/// Unknown frames before HEADERS are capped at one field section (64 KiB); control frames after SETTINGS and unknown
/// frames, empty DATA frames, unknown capsules, or repeated DRAIN capsules on a CONNECT stream use a refilling token
/// bucket (64 KiB burst, 2 KiB/s refill) and refuse excess load with H3_EXCESSIVE_LOAD; HEADERS on an open CONNECT
/// stream is H3_FRAME_UNEXPECTED (RFC 9114 section 4.4). A client skips at most eight interim responses.
/// </summary>
[NotInParallel]
public sealed class SkippedFrameTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // A frame of the type 0x21, the first of the reserved types (0x1f * N + 0x21), with a payload of this size
    private static byte[] ReservedFrame(int payloadLength) =>
        Http3FrameReader.EncodeFrame(0x21, new byte[payloadLength]);

    /// <summary>
    /// SETTINGS payload only (no frame header). <see cref="RawHttp3Client.SendSettingsAsync"/> wraps it in a SETTINGS
    /// frame; <see cref="Http3Settings.Encode"/> already returns a full frame and must not be passed there.
    /// </summary>
    private static byte[] SettingsPayload(params KeyValuePair<long, long>[] entries)
    {
        List<byte> payload = [];
        foreach ((long identifier, long value) in entries)
        {
            VariableLengthInteger.Write(payload, identifier);
            VariableLengthInteger.Write(payload, value);
        }

        return [.. payload];
    }

    // A frame header (type + claimed length) with no payload bytes, for testing header-only cap refusal
    private static byte[] FrameHeader(long type, long claimedLength)
    {
        byte[] buffer = new byte[16];
        int length = VariableLengthInteger.Write(buffer, type);
        length += VariableLengthInteger.Write(buffer.AsSpan(length), claimedLength);
        return buffer[..length];
    }

    // Repeats an encoded frame `count` times into one contiguous buffer
    private static byte[] RepeatFrame(byte[] frame, int count)
    {
        byte[] result = new byte[frame.Length * count];
        for (int i = 0; i < count; i++)
        {
            frame.CopyTo(result.AsSpan(i * frame.Length));
        }

        return result;
    }

    [Test]
    public async Task FrameRateBudgetAcceptsExactBurstOfEmptyFramesAndRefusesTheNext()
    {
        ManualTimeProvider clock = new();
        FrameRateBudget budget = new(
            clock,
            Http3Connection.MaxSkippedFrameBytes,
            Http3Connection.SkippedFrameRefillBytesPerSecond
        );

        int maxEmptyFrames = Http3Connection.MaxSkippedFrameBytes / Http3Connection.FrameHeaderCost;
        for (int i = 0; i < maxEmptyFrames; i++)
        {
            await Assert.That(budget.TryConsume(0, Http3Connection.FrameHeaderCost)).IsTrue();
        }

        // The 8,193rd empty frame exceeds the 64 KiB burst at t = 0
        await Assert.That(budget.TryConsume(0, Http3Connection.FrameHeaderCost)).IsFalse();

        // Single frames whose claimed length exceeds the burst are refused without overflow
        FrameRateBudget fresh = new(
            clock,
            Http3Connection.MaxSkippedFrameBytes,
            Http3Connection.SkippedFrameRefillBytesPerSecond
        );
        await Assert
            .That(
                fresh.TryConsume(
                    Http3Connection.MaxSkippedFrameBytes + 1,
                    Http3Connection.FrameHeaderCost
                )
            )
            .IsFalse();
        await Assert
            .That(fresh.TryConsume(VariableLengthInteger.MaxValue, Http3Connection.FrameHeaderCost))
            .IsFalse();
    }

    [Test]
    public async Task FrameRateBudgetRefillsOverTimeAndCapsAtBurst()
    {
        ManualTimeProvider clock = new();
        FrameRateBudget budget = new(
            clock,
            Http3Connection.MaxSkippedFrameBytes,
            Http3Connection.SkippedFrameRefillBytesPerSecond
        );

        // Drain the full 64 KiB burst
        await Assert
            .That(
                budget.TryConsume(
                    Http3Connection.MaxSkippedFrameBytes - Http3Connection.FrameHeaderCost,
                    Http3Connection.FrameHeaderCost
                )
            )
            .IsTrue();
        await Assert.That(budget.TryConsume(0, Http3Connection.FrameHeaderCost)).IsFalse();

        // Advancing one second refills 2 KiB (256 empty frames)
        clock.Advance(TimeSpan.FromSeconds(1));
        int framesPerSecond =
            Http3Connection.SkippedFrameRefillBytesPerSecond / Http3Connection.FrameHeaderCost;
        for (int i = 0; i < framesPerSecond; i++)
        {
            await Assert.That(budget.TryConsume(0, Http3Connection.FrameHeaderCost)).IsTrue();
        }

        await Assert.That(budget.TryConsume(0, Http3Connection.FrameHeaderCost)).IsFalse();

        // Advancing a long time refills to capacity without overflowing or exceeding the burst
        clock.Advance(TimeSpan.FromDays(365));
        await Assert
            .That(
                budget.TryConsume(
                    Http3Connection.MaxSkippedFrameBytes - Http3Connection.FrameHeaderCost,
                    Http3Connection.FrameHeaderCost
                )
            )
            .IsTrue();
        await Assert.That(budget.TryConsume(0, Http3Connection.FrameHeaderCost)).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task UnknownFramesBeforeTheHeadersBeyondTheCapAreExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // 70 frames of 1,000 bytes are 70,000: more than the 64 KiB of a field section
        QuicStream stream = await raw.Connection.OpenOutboundStreamAsync(
            QuicStreamType.Bidirectional,
            cancellationToken
        );
        try
        {
            for (int i = 0; i < 70; i++)
            {
                await stream.WriteAsync(ReservedFrame(1_000), cancellationToken);
            }
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.ConnectionAborted)
        {
            // The server closed the connection while the frames were still being sent: the refusal under test
        }

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFewUnknownFramesBeforeTheHeadersAreSkipped(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        byte[] headers = Http3FrameReader.EncodeFrame(
            Http3FrameType.Headers,
            QPackEncoder.Encode(ListenerHardeningTests.ConnectFields())
        );
        _ = await raw.OpenBidirectionalAsync(
            new byte[][] { ReservedFrame(1_000), ReservedFrame(0), ReservedFrame(2_000), headers }
                .SelectMany(frame => frame)
                .ToArray(),
            cancellationToken
        );

        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task UnknownFramesOnTheControlStreamBeyondTheCapAreExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // 70 frames of 1,000 bytes exceed the 64 KiB burst
        try
        {
            for (int i = 0; i < 70; i++)
            {
                await raw.WriteControlFrameAsync(0x21, new byte[1_000], cancellationToken);
            }
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.ConnectionAborted)
        {
            // The server closed the connection while the frames were still being sent: the refusal under test
        }

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task EmptyUnknownFramesOnTheControlStreamBeyondTheCapAreExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // At 8 bytes per frame header, 8,192 empty frames fill the 64 KiB burst and the 8,193rd exceeds it
        int overCapCount =
            Http3Connection.MaxSkippedFrameBytes / Http3Connection.FrameHeaderCost + 1;
        byte[] flood = RepeatFrame(ReservedFrame(0), overCapCount);
        try
        {
            await raw.WriteControlBytesAsync(flood, cancellationToken);
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.ConnectionAborted)
        {
            // The server closed the connection while the flood was still being written
        }

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task EmptyUnknownFramesOnTheControlStreamWithinTheCapAreAccepted(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // Leave room for two 1-byte MAX_PUSH_ID frames (9 bytes each) at the end of the 64 KiB burst
        int emptyCount =
            (Http3Connection.MaxSkippedFrameBytes - 18) / Http3Connection.FrameHeaderCost;
        await raw.WriteControlBytesAsync(
            RepeatFrame(ReservedFrame(0), emptyCount),
            cancellationToken
        );
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, [5], cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, [4], cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.IdError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(Http3Connection.MaxSkippedFrameBytes + 1L)]
    [Arguments(VariableLengthInteger.MaxValue)]
    public async Task SingleUnknownFrameHeaderClaimingMoreThanCapOnControlStreamIsExcessiveLoad(
        long claimedLength,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // Send only the frame header with no payload: the server refuses from the claimed length alone
        await raw.WriteControlBytesAsync(FrameHeader(0x21, claimedLength), cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task EqualGoAwayFramesOnTheControlStreamBeyondTheCapAreExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // Each GOAWAY(0) is 1 byte of payload + 8 bytes of header cost = 9 bytes; 7,282 frames exceed 64 KiB
        byte[] goAway = Http3FrameReader.EncodeFrame(Http3FrameType.GoAway, [0]);
        int overCapCount =
            Http3Connection.MaxSkippedFrameBytes / (1 + Http3Connection.FrameHeaderCost) + 1;
        try
        {
            await raw.WriteControlBytesAsync(RepeatFrame(goAway, overCapCount), cancellationToken);
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.ConnectionAborted)
        {
            // The server closed the connection while the flood was still being written
        }

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task UnknownFramesOnTheControlStreamSpreadOverTimeDoNotClose(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions clientOptions = server.CreateClientOptions();
        clientOptions.TimeProvider = clock;

        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), clientOptions, cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        await RawHttp3Server.RespondAsync(request, [new(":status", "200")], cancellationToken);
        await using WebTransportSession session = await connecting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        // Batch 1: 50 frames of 1,000 bytes (50,400 bytes) followed by GOAWAY(4); awaiting session.Draining proves
        // the client read all 50 frames before the clock advances.
        for (int i = 0; i < 50; i++)
        {
            await RawHttp3Server.WriteControlFrameAsync(
                control,
                0x21,
                new byte[1_000],
                cancellationToken
            );
        }

        await RawHttp3Server.WriteControlFrameAsync(
            control,
            Http3FrameType.GoAway,
            [4],
            cancellationToken
        );
        await session.Draining.WaitAsync(s_refusal, cancellationToken);

        // Refill the full 64 KiB burst (32 s at 2 KiB/s), then send another 50 frames of 1,000 bytes (total > 100 KiB)
        // followed by MAX_PUSH_ID (forbidden from a server). Reaching H3_FRAME_UNEXPECTED proves the second batch was
        // not refused as H3_EXCESSIVE_LOAD.
        clock.Advance(TimeSpan.FromSeconds(32));
        for (int i = 0; i < 50; i++)
        {
            await RawHttp3Server.WriteControlFrameAsync(
                control,
                0x21,
                new byte[1_000],
                cancellationToken
            );
        }

        await RawHttp3Server.WriteControlFrameAsync(
            control,
            Http3FrameType.MaxPushId,
            [1],
            cancellationToken
        );

        QuicException close = await RawHttp3Server
            .WaitForCloseAsync(connection, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameUnexpected);
        request.CompleteWrites();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFewUnknownFramesOnTheControlStreamAreSkipped(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(0x21, new byte[1_000], cancellationToken);
        await raw.WriteControlFrameAsync(0x21, [], cancellationToken);
        await raw.WriteControlFrameAsync(0x21, new byte[2_000], cancellationToken);

        // Follow the unknown frames on the same control stream with a decreasing MAX_PUSH_ID: H3_ID_ERROR is
        // reachable only after all three unknown frames have been skipped.
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, [5], cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, [4], cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.IdError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task UnknownFramesOnTheConnectStreamBeyondTheCapAbortWithExcessiveLoad(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream connectStream = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        _ = await RawHttp3Client.ReadResponseAsync(connectStream, cancellationToken);

        // Send 70 unknown frames of 1,000 bytes on the CONNECT stream to exceed the 64 KiB burst
        byte[] frame = ReservedFrame(1_000);
        QuicException? aborted = null;
        try
        {
            for (int i = 0; i < 70; i++)
            {
                await connectStream.WriteAsync(frame, cancellationToken);
            }
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.StreamAborted)
        {
            aborted = exception;
        }

        if (aborted is null)
        {
            aborted = await Assert
                .That(async () =>
                {
                    byte[] sink = new byte[64];
                    while (
                        await connectStream
                            .ReadAsync(sink, cancellationToken)
                            .AsTask()
                            .WaitAsync(s_refusal, cancellationToken) > 0
                    ) { }
                })
                .Throws<QuicException>();
        }

        await Assert.That(aborted!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
        WebTransportException? sessionFault = await Assert
            .That(async () => await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(sessionFault!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFewUnknownFramesOnTheConnectStreamAreSkipped(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream connectStream = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        _ = await RawHttp3Client.ReadResponseAsync(connectStream, cancellationToken);

        await connectStream.WriteAsync(ReservedFrame(1_000), cancellationToken);
        await connectStream.WriteAsync(ReservedFrame(0), cancellationToken);
        await connectStream.WriteAsync(ReservedFrame(2_000), cancellationToken);
        byte[] closeData = Http3FrameReader.EncodeFrame(
            Http3FrameType.Data,
            Capsule.EncodeClose(42, "done")
        );
        await connectStream.WriteAsync(closeData, completeWrites: true, cancellationToken);

        WebTransportCloseInfo closeInfo = await serverSession.Closed.WaitAsync(
            s_refusal,
            cancellationToken
        );
        await Assert.That(closeInfo.ErrorCode).IsEqualTo(42u);
        await Assert.That(closeInfo.Reason).IsEqualTo("done");
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(Http3FrameType.Headers)]
    [Arguments(Http3FrameType.Settings)]
    [Arguments(Http3FrameType.GoAway)]
    [Arguments(Http3FrameType.MaxPushId)]
    [Arguments(Http3FrameType.CancelPush)]
    [Arguments(Http3FrameType.PushPromise)]
    [Arguments(0x2L)]
    [Arguments(0x6L)]
    [Arguments(0x8L)]
    [Arguments(0x9L)]
    public async Task UnexpectedFrameOnAnOpenConnectStreamClosesTheConnectionWithFrameUnexpected(
        long frameType,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream connectStream = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        _ = await RawHttp3Client.ReadResponseAsync(connectStream, cancellationToken);

        // RFC 9114 section 4.4: any known non-DATA frame on an open CONNECT stream is a connection error
        byte[] payload =
            frameType == Http3FrameType.Headers ? QPackEncoder.Encode([new("x-trailer", "1")]) : [];
        byte[] frame = Http3FrameReader.EncodeFrame(frameType, payload);
        await connectStream.WriteAsync(frame, cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameUnexpected);
        WebTransportException? sessionFault = await Assert
            .That(async () => await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(sessionFault!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATruncatedFrameAtEndOfConnectStreamClosesTheConnectionWithFrameError(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream connectStream = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        _ = await RawHttp3Client.ReadResponseAsync(connectStream, cancellationToken);

        // RFC 9114 section 7.1: DATA frame claiming 5 bytes with only 1 byte before FIN is H3_FRAME_ERROR on connection
        await connectStream.WriteAsync(
            new byte[] { 0x00, 0x05, 0x01 },
            completeWrites: true,
            cancellationToken
        );

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameError);
        WebTransportException? sessionFault = await Assert
            .That(async () => await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(sessionFault!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(false, Http3ErrorCode.FrameError)]
    [Arguments(true, Http3ErrorCode.FrameUnexpected)]
    public async Task WebTransportStreamFrameOnControlStreamClosesWithDraftErrorCode(
        bool draft17,
        long expectedErrorCode,
        CancellationToken cancellationToken
    )
    {
        WebTransportListenerOptions options = draft17
            ? new WebTransportListenerOptions { Drafts = [WebTransportDraft.Draft17] }
            : new WebTransportListenerOptions();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(options);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        byte[] settings = draft17
            ? SettingsPayload(
                new(Http3SettingsIdentifier.EnableConnectProtocol, 1),
                new(Http3SettingsIdentifier.H3Datagram, 1),
                new(Http3SettingsIdentifier.WebTransportEnabledDraft17, 1)
            )
            : ListenerHardeningTests.s_settings;
        await raw.SendSettingsAsync(settings, cancellationToken);
        await raw.WriteControlBytesAsync(
            new byte[] { 0x40, 0x41, 0x04, 0x01, 0x02, 0x03, 0x04 },
            cancellationToken
        );

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(expectedErrorCode);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(Http3FrameType.Data, Http3ErrorCode.FrameUnexpected)]
    [Arguments(Http3FrameType.WebTransportStream, Http3ErrorCode.FrameError)]
    [Arguments(Http3FrameType.GoAway, Http3ErrorCode.FrameError)]
    [Arguments(Http3FrameType.MaxPushId, Http3ErrorCode.FrameError)]
    [Arguments(Http3FrameType.CancelPush, Http3ErrorCode.FrameError)]
    public async Task ForbiddenControlFrameClaimingLengthOverCapGetsProtocolErrorNotExcessiveLoad(
        long frameType,
        long expectedErrorCode,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // Claimed length 65,536 exceeds MaxSkippedFrameBytes (65,528 payload max), but forbidden types and
        // malformed integer frames must be refused with their protocol error code before the rate budget is charged.
        await raw.WriteControlBytesAsync(
            FrameHeader(frameType, Http3Connection.MaxSkippedFrameBytes),
            cancellationToken
        );

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(expectedErrorCode);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ServerMaxPushIdClaimingLengthOverCapClosesClientWithFrameUnexpected(
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );

        // RFC 9114 section 7.2.7: a server never sends MAX_PUSH_ID; even with claimed length > cap, the client
        // must close with H3_FRAME_UNEXPECTED before charging the rate budget.
        await control.WriteAsync(
            FrameHeader(Http3FrameType.MaxPushId, Http3Connection.MaxSkippedFrameBytes),
            cancellationToken
        );

        QuicException close = await RawHttp3Server
            .WaitForCloseAsync(connection, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameUnexpected);
        await Assert
            .That(async () => await connecting.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(false, Http3ErrorCode.FrameError)]
    [Arguments(true, Http3ErrorCode.FrameUnexpected)]
    public async Task WebTransportStreamFrameBeforeRequestHeadersClosesWithDraftErrorCode(
        bool draft17,
        long expectedErrorCode,
        CancellationToken cancellationToken
    )
    {
        WebTransportListenerOptions options = draft17
            ? new WebTransportListenerOptions { Drafts = [WebTransportDraft.Draft17] }
            : new WebTransportListenerOptions();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(options);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        byte[] settings = draft17
            ? SettingsPayload(
                new(Http3SettingsIdentifier.EnableConnectProtocol, 1),
                new(Http3SettingsIdentifier.H3Datagram, 1),
                new(Http3SettingsIdentifier.WebTransportEnabledDraft17, 1)
            )
            : ListenerHardeningTests.s_settings;
        await raw.SendSettingsAsync(settings, cancellationToken);

        // First frame is 0x21 (starts a request stream), followed by 0x41 (WEBTRANSPORT_STREAM)
        byte[] payload = [.. ReservedFrame(0), 0x40, 0x41, 0x04, 0x01, 0x02, 0x03, 0x04];
        _ = await raw.OpenBidirectionalAsync(payload, cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(expectedErrorCode);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task WebTransportStreamFrameBeforeResponseHeadersClosesClientWithFrameError(
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);

        await request.WriteAsync(
            new byte[] { 0x40, 0x41, 0x04, 0x01, 0x02, 0x03, 0x04 },
            cancellationToken
        );

        QuicException close = await RawHttp3Server
            .WaitForCloseAsync(connection, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameError);
        WebTransportException? exception = await Assert
            .That(async () => await connecting.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(false, Http3ErrorCode.FrameError)]
    [Arguments(true, Http3ErrorCode.FrameUnexpected)]
    public async Task WebTransportStreamFrameOnOpenConnectStreamClosesWithDraftErrorCode(
        bool draft17,
        long expectedErrorCode,
        CancellationToken cancellationToken
    )
    {
        WebTransportListenerOptions options = draft17
            ? new WebTransportListenerOptions { Drafts = [WebTransportDraft.Draft17] }
            : new WebTransportListenerOptions();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(options);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        byte[] settings = draft17
            ? SettingsPayload(
                new(Http3SettingsIdentifier.EnableConnectProtocol, 1),
                new(Http3SettingsIdentifier.H3Datagram, 1),
                new(Http3SettingsIdentifier.WebTransportEnabledDraft17, 1)
            )
            : ListenerHardeningTests.s_settings;
        await raw.SendSettingsAsync(settings, cancellationToken);
        List<QPackField> connectFields = draft17
            ?
            [
                new(":method", "CONNECT"),
                new(":protocol", "webtransport-h3"),
                new(":scheme", "https"),
                new(":authority", "localhost"),
                new(":path", "/"),
            ]
            : ListenerHardeningTests.ConnectFields();
        QuicStream connectStream = await raw.SendRequestAsync(connectFields, cancellationToken);
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        _ = await RawHttp3Client.ReadResponseAsync(connectStream, cancellationToken);

        await connectStream.WriteAsync(
            new byte[] { 0x40, 0x41, 0x04, 0x01, 0x02, 0x03, 0x04 },
            cancellationToken
        );

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(expectedErrorCode);
        WebTransportException? sessionFault = await Assert
            .That(async () => await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(sessionFault!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("same-chunk-unknown-capsule")]
    [Arguments("later-empty-data")]
    [Arguments("later-unknown-frame")]
    public async Task TrailingDataOrFrameAfterCloseCapsuleResetsStreamWithMessageError(
        string kind,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream connectStream, WebTransportSession serverSession) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession sessionScope = serverSession;

        if (kind == "same-chunk-unknown-capsule")
        {
            byte[] data = Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                [.. Capsule.EncodeClose(1, "x"), .. Capsule.Encode(0x1234, [])]
            );
            await connectStream.WriteAsync(data, cancellationToken);
        }
        else
        {
            byte[] closeFrame = Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.EncodeClose(1, "x")
            );
            await connectStream.WriteAsync(closeFrame, cancellationToken);
            await serverSession.Closed.WaitAsync(s_refusal, cancellationToken);

            byte[] trailing =
                kind == "later-empty-data"
                    ? Http3FrameReader.EncodeFrame(Http3FrameType.Data, [])
                    : ReservedFrame(0);
            await connectStream.WriteAsync(trailing, cancellationToken);
        }

        QuicException? abort = await Assert
            .That(async () =>
                await connectStream.WritesClosed.WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<QuicException>();
        await Assert.That(abort!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
        await Assert
            .That(await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .IsEqualTo(new WebTransportCloseInfo(1, "x"));
    }

    [Test]
    public async Task DrainCapsuleWithNonZeroLengthIsRefusedAtHeaderWithMessageError()
    {
        // Header-only DRAIN capsule claiming length 1 (no payload bytes sent)
        byte[] headerOnly = new byte[16];
        int length = VariableLengthInteger.Write(headerOnly, Capsule.DrainWebTransportSession);
        length += VariableLengthInteger.Write(headerOnly.AsSpan(length), 1);

        long skip = 0;
        Http3ProtocolException? exception = await Assert
            .That(() => Capsule.ReadCapsules(headerOnly.AsSpan(0, length), [], 64 * 1024, ref skip))
            .Throws<Http3ProtocolException>();
        await Assert.That(exception!.ErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task DrainCapsuleWithNonZeroLengthOnConnectStreamResetsWithMessageError(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        (RawHttp3Client raw, QuicStream connectStream, WebTransportSession serverSession) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession sessionScope = serverSession;

        byte[] invalidDrain = Http3FrameReader.EncodeFrame(
            Http3FrameType.Data,
            Capsule.Encode(Capsule.DrainWebTransportSession, [0x01])
        );
        await connectStream.WriteAsync(invalidDrain, cancellationToken);

        QuicException? abort = await Assert
            .That(async () =>
                await connectStream.WritesClosed.WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<QuicException>();
        await Assert.That(abort!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
        WebTransportException? sessionFault = await Assert
            .That(async () => await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(sessionFault!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("empty-data")]
    [Arguments("unknown-capsule")]
    [Arguments("repeated-drain")]
    public async Task ConnectStreamControlFloodAbortsWithExcessiveLoad(
        string kind,
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = clock }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        QuicStream connectStream = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        _ = await RawHttp3Client.ReadResponseAsync(connectStream, cancellationToken);

        int overCapCount =
            Http3Connection.MaxSkippedFrameBytes / Http3Connection.FrameHeaderCost + 1;
        byte[] flood = kind switch
        {
            "empty-data" => RepeatFrame(
                Http3FrameReader.EncodeFrame(Http3FrameType.Data, []),
                overCapCount
            ),
            "unknown-capsule" => Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                RepeatFrame(Capsule.Encode(0x1234, []), overCapCount)
            ),
            // The first DRAIN is accepted uncharged; the next 8,193 exceed the 64 KiB burst
            _ => Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                RepeatFrame(Capsule.Encode(Capsule.DrainWebTransportSession, []), overCapCount + 1)
            ),
        };

        QuicException? aborted = null;
        try
        {
            await connectStream.WriteAsync(flood, cancellationToken);
        }
        catch (QuicException exception) when (exception.QuicError is QuicError.StreamAborted)
        {
            aborted = exception;
        }

        if (aborted is null)
        {
            aborted = await Assert
                .That(async () =>
                {
                    byte[] sink = new byte[64];
                    while (
                        await connectStream
                            .ReadAsync(sink, cancellationToken)
                            .AsTask()
                            .WaitAsync(s_refusal, cancellationToken) > 0
                    ) { }
                })
                .Throws<QuicException>();
        }

        await Assert.That(aborted!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.ExcessiveLoad);
        WebTransportException? sessionFault = await Assert
            .That(async () => await serverSession.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(sessionFault!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    private static async Task<WebTransportSession> ConnectThroughInterimResponsesAsync(
        int interim,
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        for (int i = 0; i < interim; i++)
        {
            await RawHttp3Server.RespondAsync(request, [new(":status", "103")], cancellationToken);
        }

        await RawHttp3Server.RespondAsync(request, [new(":status", "200")], cancellationToken);
        return await connecting.WaitAsync(s_refusal, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task EightInterimResponsesAreSkipped(CancellationToken cancellationToken)
    {
        await using WebTransportSession session = await ConnectThroughInterimResponsesAsync(
            8,
            cancellationToken
        );
        await Assert.That(session.SessionId).IsEqualTo(0);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task NineInterimResponsesAreAProtocolError(CancellationToken cancellationToken)
    {
        WebTransportException? exception = await Assert
            .That(async () => await ConnectThroughInterimResponsesAsync(9, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }
}

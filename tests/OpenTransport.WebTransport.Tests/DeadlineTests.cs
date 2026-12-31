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
/// Finding F10 (slowloris): every read of peer-controlled bytes before a session exists, and every frame or capsule left
/// half-read on a CONNECT stream, has a deadline, and a peer that is too slow is answered with a named H3 error. The clock is
/// a <see cref="ManualTimeProvider"/>: a test waits until the code armed its timer, moves the clock and reads the refusal, so
/// nothing sleeps. Each deadline has its own length (7, 5, 3 and 11 seconds) so a test can tell which one it advances.
/// </summary>
[NotInParallel]
public sealed class DeadlineTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_preface = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan s_buffered = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan s_capsule = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan s_settings = TimeSpan.FromSeconds(11);
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    private static Task<LoopbackWebTransport> StartAsync(ManualTimeProvider time) =>
        LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                TimeProvider = time,
                SettingsTimeout = s_settings,
                StreamPrefaceTimeout = s_preface,
                BufferedStreamTimeout = s_buffered,
                CapsuleReadTimeout = s_capsule,
            }
        );

    /// <summary>
    /// The server reset the stream with this code. A bidirectional stream shows it as the reset of its read side (the
    /// RESET_STREAM the server sent); a unidirectional stream of the client has no read side, so its write side shows the
    /// STOP_SENDING.
    /// </summary>
    private static async Task AssertResetAsync(
        QuicStream stream,
        long errorCode,
        CancellationToken cancellationToken
    )
    {
        Task closed =
            stream.Type is QuicStreamType.Bidirectional ? stream.ReadsClosed : stream.WritesClosed;
        QuicException? exception = await Assert
            .That(async () => await closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<QuicException>();
        await Assert.That(exception!.QuicError).IsEqualTo(QuicError.StreamAborted);
        await Assert.That(exception.ApplicationErrorCode).IsEqualTo(errorCode);
    }

    private static async Task AssertConnectionClosedAsync(
        RawHttp3Client raw,
        long errorCode,
        CancellationToken cancellationToken
    )
    {
        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(errorCode);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ABidirectionalStreamThatSendsHalfAVarintIsResetWhenThePrefaceTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);

        // 0x40 starts a two-byte variable-length integer: the stream never says what it is
        QuicStream stream = await raw.OpenBidirectionalAsync(
            new byte[] { 0x40 },
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_preface, 1, cancellationToken);
        time.Advance(s_preface);

        await AssertResetAsync(stream, Http3ErrorCode.RequestIncomplete, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AUnidirectionalStreamThatSendsHalfAVarintIsResetWhenThePrefaceTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);

        QuicStream stream = await raw.OpenUnidirectionalAsync(
            new byte[] { 0x40 },
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_preface, 1, cancellationToken);
        time.Advance(s_preface);

        await AssertResetAsync(stream, Http3ErrorCode.StreamCreationError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARequestWhoseHeadersFrameNeverEndsIsResetWhenThePrefaceTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        // HEADERS (0x01) of 100 bytes, three of which arrive
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);

        QuicStream stream = await raw.OpenBidirectionalAsync(
            new byte[] { 0x01, 0x40, 0x64, 0xAA, 0xBB, 0xCC },
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_preface, 1, cancellationToken);
        time.Advance(s_preface);

        await AssertResetAsync(stream, Http3ErrorCode.RequestIncomplete, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AWebTransportBidirectionalStreamWithHalfASessionIdIsReset(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);

        // The signal 0x41, then the first byte of a two-byte session id
        QuicStream stream = await raw.OpenBidirectionalAsync(
            new byte[] { 0x40, 0x41, 0x40 },
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_preface, 1, cancellationToken);
        time.Advance(s_preface);

        await AssertResetAsync(stream, Http3ErrorCode.RequestIncomplete, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AWebTransportUnidirectionalStreamWithHalfASessionIdIsReset(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);

        // The stream type 0x54, then the first byte of a two-byte session id
        QuicStream stream = await raw.OpenUnidirectionalAsync(
            new byte[] { 0x40, 0x54, 0x40 },
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_preface, 1, cancellationToken);
        time.Advance(s_preface);

        await AssertResetAsync(stream, Http3ErrorCode.StreamCreationError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AStreamOfAnUnknownSessionIsResetWhenTheBufferedStreamTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);

        // A complete preface for session 4, which has no CONNECT request: the stream waits for it
        QuicStream stream = await raw.OpenUnidirectionalAsync(
            RawHttp3Client.WebTransportStreamStart(Http3StreamType.WebTransport, 4, []),
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_buffered, 1, cancellationToken);
        time.Advance(s_buffered);

        await AssertResetAsync(
            stream,
            Http3ErrorCode.WebTransportBufferedStreamRejected,
            cancellationToken
        );
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AStreamThatWaitedForItsSessionIsDeliveredAndItsTimerIsGone(
        CancellationToken cancellationToken
    )
    {
        // The stream arrives before its CONNECT request (session 0 is the first request stream of the client)
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);

        // The control stream is read and the SETTINGS are in: the only timer left is the one of the stream under test
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);
        QuicStream early = await raw.OpenUnidirectionalAsync(
            RawHttp3Client.WebTransportStreamStart(Http3StreamType.WebTransport, 0, "early"u8),
            cancellationToken
        );
        early.CompleteWrites();
        await time.WaitForPendingTimersAsync(s_buffered, 1, cancellationToken);

        QuicStream request = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await RawHttp3Client.ReadResponseAsync(request, cancellationToken);

        await using WebTransportStream accepted = await session
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        byte[] buffer = new byte[5];
        await accepted.ReadExactlyAsync(buffer, cancellationToken);
        await Assert.That(System.Text.Encoding.ASCII.GetString(buffer)).IsEqualTo("early");
        await time.WaitForTimersToEndAsync(s_buffered, cancellationToken);
    }

    /// <summary>
    /// Issue OpenTransport.Quic-archive#20: the listener arms two waits of the SETTINGS time, one for the SETTINGS of the peer and one for the credit to open
    /// its own control stream. The peer grants the credit, so the second ends once the control stream is written. Exactly one
    /// pending timer is a moment before the second is armed as well as the state after it ended; moving the clock in that moment
    /// fires both (H3_STREAM_CREATION_ERROR instead of H3_MISSING_SETTINGS). Waiting for both to have been armed first makes the
    /// wait observe the state (the same fix as RequestGateTests).
    /// </summary>
    private static async Task WaitForTheSettingsDeadlineAloneAsync(
        ManualTimeProvider time,
        CancellationToken cancellationToken
    )
    {
        await time.WaitForTimersCreatedAsync(s_settings, 2, cancellationToken);
        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APeerThatSendsNoSettingsIsClosedWithMissingSettings(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );

        await WaitForTheSettingsDeadlineAloneAsync(time, cancellationToken);
        time.Advance(s_settings);

        await AssertConnectionClosedAsync(raw, Http3ErrorCode.MissingSettings, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APeerThatSendsHalfAnSettingsFrameIsClosedWithMissingSettings(
        CancellationToken cancellationToken
    )
    {
        // SETTINGS (0x04) that claims 32 bytes and sends one
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.OpenControlStreamAsync(new byte[] { 0x04, 0x20, 0x01 }, cancellationToken);

        await WaitForTheSettingsDeadlineAloneAsync(time, cancellationToken);
        time.Advance(s_settings);

        await AssertConnectionClosedAsync(raw, Http3ErrorCode.MissingSettings, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AGoodClientIsNotAffectedByTheDeadlines(CancellationToken cancellationToken)
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        (WebTransportSession client, WebTransportSession serverSession) = await server.ConnectAsync(
            cancellationToken
        );
        await using WebTransportSession clientSession = client;
        await using WebTransportSession accepted = serverSession;

        await using WebTransportStream opened = await clientSession.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await opened.WriteAsync("ping"u8.ToArray(), completeWrites: true, cancellationToken);
        await using WebTransportStream stream = await accepted
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        byte[] buffer = new byte[4];
        await stream.ReadExactlyAsync(buffer, cancellationToken);
        await Assert.That(System.Text.Encoding.ASCII.GetString(buffer)).IsEqualTo("ping");
        // A timer ends when the task it bounds has completed and its continuation has run, a moment after the session is there
        await time.WaitForTimersToEndAsync(s_preface, cancellationToken);
        await time.WaitForTimersToEndAsync(s_settings, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AHalfReadCapsuleEndsTheSessionWhenTheCapsuleTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        // A DATA frame of 10 bytes that carries the start of a DATAGRAM capsule of 5 bytes: three bytes arrive
        await request.WriteAsync(new byte[] { 0x00, 0x0A, 0x00, 0x05, 0xAA }, cancellationToken);
        await time.WaitForPendingTimersAsync(s_capsule, 1, cancellationToken);
        time.Advance(s_capsule);

        await AssertResetAsync(request, Http3ErrorCode.MessageError, cancellationToken);
        WebTransportException? exception = await Assert
            .That(async () => await session.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AHalfReadFrameHeaderEndsTheSessionWhenTheCapsuleTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        // The type of a frame, and not its length
        await request.WriteAsync(new byte[] { 0x00 }, cancellationToken);
        await time.WaitForPendingTimersAsync(s_capsule, 1, cancellationToken);
        time.Advance(s_capsule);

        await AssertResetAsync(request, Http3ErrorCode.MessageError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFrameHeaderSplitInsideAPendingCapsuleDoesNotLeaveAStaleDeadline(
        CancellationToken cancellationToken
    )
    {
        // Round 2, N2: a capsule spans two DATA frames, and the header of the second arrives in two reads. The deadline of the
        // capsule must not be replaced by one for the header, because the one it replaced would stay armed and end the session
        // although the capsule was complete in time.
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        byte[] capsule = Capsule.Encode(Capsule.Datagram, new byte[100]);
        byte[] first = Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule.AsSpan(0, 50));
        byte[] second = Http3FrameReader.EncodeFrame(Http3FrameType.Data, capsule.AsSpan(50));

        // The first half of the capsule: its deadline is armed
        await request.WriteAsync(first, cancellationToken);
        await time.WaitForPendingTimersAsync(s_capsule, 1, cancellationToken);

        // One byte of the next header, a second later
        await request.WriteAsync(second.AsMemory(0, 1), cancellationToken);
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(100, cancellationToken);

        // The rest of the header and of the capsule: it is complete 1 s after it began
        await request.WriteAsync(second.AsMemory(1), cancellationToken);
        await time.WaitForPendingTimersAsync(s_capsule, 0, cancellationToken);

        // Past the first deadline: the session is alive, it reads a DRAIN capsule
        time.Advance(TimeSpan.FromSeconds(10));
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.DrainWebTransportSession, [])
            ),
            cancellationToken
        );
        await session.Draining.WaitAsync(s_refusal, cancellationToken);
        await Assert.That(session.Closed.IsCompleted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnIdleSessionHasNoDeadlineAndACompleteCapsuleLeavesNoTimer(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        // A whole capsule, then a DRAIN capsule so the test knows both were read
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.Datagram, "complete"u8)
            ),
            cancellationToken
        );
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.DrainWebTransportSession, [])
            ),
            cancellationToken
        );
        await session.Draining.WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        // A capsule that arrives in two reads arms its deadline at the first, and the session ends the deadline after it
        // dispatched the capsule (Draining is signalled first): the count reaches 0 once the capsule is done, not at the signal
        await time.WaitForPendingTimersAsync(s_capsule, 0, cancellationToken);
        time.Advance(TimeSpan.FromHours(3));
        await Assert.That(session.Closed.IsCompleted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AFrameHeaderArrivingInPiecesWhileSkippingAnUnknownCapsuleDoesNotLeaveAStaleDeadline(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await StartAsync(time);
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        // Send the header and first half (50 of 100 bytes) of an unknown capsule: skipRemaining = 50, capsuleBuffer = 0
        byte[] unknownCapsule = Capsule.Encode(0x1234, new byte[100]);
        int split = unknownCapsule.Length - 50;
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(Http3FrameType.Data, unknownCapsule.AsSpan(0, split)),
            cancellationToken
        );

        // Send a 2-byte empty DATA frame header (0x00 0x00) in two pieces so the partial-header deadline arms
        await request.WriteAsync(new byte[] { 0x00 }, cancellationToken);
        await time.WaitForPendingTimersAsync(s_capsule, 1, cancellationToken);
        await request.WriteAsync(new byte[] { 0x00 }, cancellationToken);

        // Once the frame header is complete, the deadline must clear even though skipRemaining > 0
        await time.WaitForPendingTimersAsync(s_capsule, 0, cancellationToken);
        time.Advance(TimeSpan.FromSeconds(10));

        // Finish the skipped capsule and follow with DRAIN to confirm the session stayed healthy
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(Http3FrameType.Data, unknownCapsule.AsSpan(split)),
            cancellationToken
        );
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                Capsule.Encode(Capsule.DrainWebTransportSession, [])
            ),
            cancellationToken
        );
        await session.Draining.WaitAsync(s_refusal, cancellationToken);
        await Assert.That(session.Closed.IsCompleted).IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AServerThatSendsNoSettingsFailsTheClientWhenTheSettingsTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        // The pinned certificate is valid for the real time of the day, which the clock of the client options must say
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using RawHttp3Server silent = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = silent.CreateClientOptions();
        options.TimeProvider = time;
        options.SettingsTimeout = s_settings;

        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(silent.GetUri("/"), options, cancellationToken)
            .AsTask();
        await using QuicConnection connection = await silent.AcceptAsync(cancellationToken);
        await time.WaitForPendingTimersAsync(s_settings, 1, cancellationToken);
        time.Advance(s_settings);

        WebTransportException? exception = await Assert
            .That(async () => await connect.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ConnectionFailed);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AServerThatSendsHalfAResponseFailsTheClientWhenThePrefaceTimeoutPasses(
        CancellationToken cancellationToken
    )
    {
        // The pinned certificate is valid for the real time of the day, which the clock of the client options must say
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using RawHttp3Server silent = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = silent.CreateClientOptions();
        options.TimeProvider = time;
        options.StreamPrefaceTimeout = s_preface;

        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(silent.GetUri("/"), options, cancellationToken)
            .AsTask();
        await using QuicConnection connection = await silent.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );

        // The response is HEADERS of 100 bytes, three of which arrive: the wait for the first byte has no deadline (the
        // application of the server decides how long it takes to answer), the rest has
        await request.WriteAsync(
            new byte[] { 0x01, 0x40, 0x64, 0xAA, 0xBB, 0xCC },
            cancellationToken
        );
        await time.WaitForPendingTimersAsync(s_preface, 1, cancellationToken);
        time.Advance(s_preface);

        WebTransportException? exception = await Assert
            .That(async () => await connect.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACloseThePeerCannotReceiveEndsAfterTheCloseCapsuleTimeout(
        CancellationToken cancellationToken
    )
    {
        // Issue OpenTransport.Quic-archive#6: the wait of CloseAsync for the end of the CONNECT stream had no test. A client that reads nothing more on its
        // request stream and allows 128 bytes there cannot receive a CLOSE capsule with a reason of 1,024 bytes, so the end of
        // the stream is never acknowledged; the close ends when CloseCapsuleTimeout (2 s, on the clock of the options) has passed.
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );
        (RawHttp3Client raw, _, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 128
            );
        await using RawHttp3Client rawClient = raw;
        await using WebTransportSession serverSession = session;

        // The request stream of the raw client stays open (nothing more is read from it) until the raw client is disposed
        Task closing = session.CloseAsync(7, new string('r', 1024), cancellationToken).AsTask();
        await time.WaitForPendingTimersAsync(
            WebTransportSession.CloseCapsuleTimeout,
            1,
            cancellationToken
        );
        await Assert.That(closing.IsCompleted).IsFalse();

        time.Advance(WebTransportSession.CloseCapsuleTimeout);
        await closing.WaitAsync(s_refusal, cancellationToken);
        WebTransportCloseInfo closed = await session.Closed.WaitAsync(s_refusal, cancellationToken);
        await Assert.That(closed.ErrorCode).IsEqualTo(7u);
    }
}

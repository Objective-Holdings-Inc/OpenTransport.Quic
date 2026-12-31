// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// Issue #59: a session must finish disposing whatever its peer does with the CONNECT stream, and what it leaves behind must end:
/// a peer whose transport goes silent holds the end of a stream for ever (a disposal that waits for it holds its caller), and the
/// writers that still queue behind a write that cannot finish must not be left waiting on a lock that the disposal destroyed. The
/// stream is given back (the gauge of streams msquic has allocated returns to where it started).
/// </summary>
[NotInParallel]
public sealed class ConnectStreamDisposalTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(10);

    // Counts the disposals of a stream that were not waited for to their end (the bound of CloseTimeout was reached)
    private sealed class BoundReached : IDisposable
    {
        private readonly MeterListener _meters = new();
        private int _count;

        public BoundReached()
        {
            _meters.InstrumentPublished = (instrument, listener) =>
            {
                if (
                    instrument.Meter.Name == WebTransportDiagnostics.MeterName
                    && instrument.Name == WebTransportDiagnostics.DroppedExceptionsName
                )
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _meters.SetMeasurementEventCallback<long>(
                (_, _, tags, _) =>
                {
                    foreach (KeyValuePair<string, object?> tag in tags)
                    {
                        if (tag.Key == "operation" && tag.Value is "dispose-stream-timeout")
                        {
                            Interlocked.Increment(ref _count);
                        }
                    }
                }
            );
            _meters.Start();
        }

        public int Count => Volatile.Read(ref _count);

        public void Dispose() => _meters.Dispose();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADisposedSessionLeavesNoWriterWaitingOnItsConnectStream(
        CancellationToken cancellationToken
    )
    {
        // The peer allows 16 KiB on the CONNECT stream and reads none of it, and 60,000 DRAIN capsules (each in its own DATA
        // frame: 420,000 bytes, more than the send buffer of msquic plus that window) are queued for it: one write cannot finish
        // and the others wait for the lock of the stream behind it. The close capsule of DisposeAsync waits behind them and ends
        // after CloseCapsuleTimeout. The disposal then must end, and every writer that still queued must end with it, failing with
        // ObjectDisposedException (the session is disposed): the lock was disposed, which does not complete the waiters of a
        // SemaphoreSlim, and they waited for ever (found by this test). The disposal of the stream ends without the clock being
        // advanced again, so not through the bound
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );
        using StreamGauge streams = new();
        long before = streams.Read();

        (RawHttp3Client raw, _, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 16 * 1024
            );
        try
        {
            List<Task> drains = new(60_000);
            for (int i = 0; i < 60_000; i++)
            {
                drains.Add(session.DrainAsync(cancellationToken).AsTask());
            }

            Task allDrains = Task.WhenAll(drains).Observed();
            Task disposing = session.DisposeAsync().AsTask().Observed();
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);

            // The close is stuck in the write behind the drains: the last of them has not been written
            await Assert.That(drains[^1].IsCompleted).IsFalse();

            time.Advance(WebTransportSession.CloseCapsuleTimeout);
            await disposing.WaitAsync(s_bound, cancellationToken);

            // No writer is left waiting, and what failed failed because the session is disposed
            await Task.WhenAny(allDrains).WaitAsync(s_bound, cancellationToken);
            await Assert.That(allDrains.IsCompleted).IsTrue();
            foreach (Task drain in drains)
            {
                if (drain.IsFaulted)
                {
                    await Assert
                        .That(drain.Exception!.InnerException is ObjectDisposedException)
                        .IsTrue();
                }
            }
        }
        finally
        {
            await raw.DisposeAsync();
        }

        await streams.WaitForAtMostAsync(before, s_bound, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASessionWhosePeerClosedItFinishesDisposingAndGivesItsStreamBack(
        CancellationToken cancellationToken
    )
    {
        // The close of the issue seen from the server: the peer closes the session with a CLOSE capsule and the end of its side of
        // the CONNECT stream and reads nothing more. The session is seen as ended and its disposal ends too; the stream is given
        // back. (A guard of the ordering of a peer's close and our disposal: a cooperative transport finishes this on the code of
        // main as well; what a peer can hold is in the tests around it)
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        using StreamGauge streams = new();
        long before = streams.Read();

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 128
            );
        try
        {
            await request.WriteAsync(
                Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(0, "bye")),
                completeWrites: true,
                cancellationToken
            );
            WebTransportCloseInfo closed = await session.Closed.WaitAsync(
                s_bound,
                cancellationToken
            );
            await Assert.That(closed.ErrorCode).IsEqualTo(0u);

            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }

        await streams.WaitForAtMostAsync(before, s_bound, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASessionWhosePeerClosedItButNeverEndsItsStreamFinishesDisposing(
        CancellationToken cancellationToken
    )
    {
        // The shape of the issue: the peer sends a CLOSE capsule, does not end its side of the CONNECT stream (the browser keeps it
        // open until it exits) and keeps the connection open. The session is seen as ended and its disposal ends too; the stream
        // is given back once the peer's connection goes. (A guard: with a transport that answers, a disposal finishes this on the
        // code of main as well, because disposing a stream aborts its read side, and a peer's transport answers that
        // with a reset: RFC 9000 section 3.5, "An endpoint that receives a STOP_SENDING frame MUST send a RESET_STREAM frame if the
        // stream is in the "Ready" or "Send" state.")
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        using StreamGauge streams = new();
        long before = streams.Read();

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 128
            );
        try
        {
            await request.WriteAsync(
                Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(0, "bye")),
                completeWrites: false,
                cancellationToken
            );
            WebTransportCloseInfo closed = await session.Closed.WaitAsync(
                s_bound,
                cancellationToken
            );
            await Assert.That(closed.ErrorCode).IsEqualTo(0u);

            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }

        await streams.WaitForAtMostAsync(before, s_bound, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASessionWhosePeerWentSilentIsDisposedAtItsCloseBound(
        CancellationToken cancellationToken
    )
    {
        // A peer whose transport goes silent: nothing it sends reaches the server any more, so nothing it holds is acknowledged
        // and no reset arrives. The close of the session ends at CloseCapsuleTimeout (OT-SES-240), and the disposal of its CONNECT
        // stream adds no wait: it goes on in the background, and the caller is released at that bound
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );
        await using UdpRelay relay = new(server.Listener.LocalEndPoint);
        using StreamGauge streams = new();
        long before = streams.Read();

        RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            relay.EndPoint,
            SHA256.HashData(server.Certificate.RawData),
            cancellationToken
        );
        WebTransportSession? session = null;
        try
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
            QuicStream request = await raw.SendRequestAsync(
                ListenerHardeningTests.ConnectFields(),
                cancellationToken
            );
            WebTransportSessionRequest sessionRequest = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            session = await sessionRequest.AcceptAsync(cancellationToken: cancellationToken);
            _ = await RawHttp3Client.ReadResponseAsync(request, cancellationToken);

            relay.DropClientPackets = true;
            await session.DrainAsync(cancellationToken);

            Task disposing = session.DisposeAsync().AsTask().Observed();
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);
            time.Advance(WebTransportSession.CloseCapsuleTimeout);

            // The disposal returns at the bound: no second wait is armed for the stream
            await disposing.WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            relay.DropClientPackets = false;
            await raw.DisposeAsync();
            if (session is not null)
            {
                await session.DisposeAsync();
            }
        }

        // The connection of the peer is closed through the relay: the disposal that went on in the background ends with it
        await streams.WaitForAtMostAsync(before, s_bound, cancellationToken);
    }

    // A stream of a session that is closed in the meantime still holds what the application wrote to a stream: a stream whose
    // disposal waits for the peer stays registered with the session, so the close resets its bytes (OT-SES-241). The peer's window is
    // 128 bytes and it reads only after the close: the reset comes before the rest of the data, and the stream ends with the reset
    [Test]
    [Timeout(TimeoutMs)]
    public async Task AStreamDisposedWhileItsPeerGivesNoCreditIsResetWhenItsSessionCloses(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );
        RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            server.Listener.LocalEndPoint,
            SHA256.HashData(server.Certificate.RawData),
            cancellationToken,
            requestStreamReceiveWindow: 128,
            remotelyInitiatedStreamReceiveWindow: 128
        );
        WebTransportSession? session = null;
        List<QuicStream> acceptedStreams = [];
        try
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
            QuicStream request = await raw.SendRequestAsync(
                ListenerHardeningTests.ConnectFields(),
                cancellationToken
            );
            WebTransportSessionRequest sessionRequest = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            session = await sessionRequest.AcceptAsync(cancellationToken: cancellationToken);
            _ = await RawHttp3Client.ReadResponseAsync(request, cancellationToken);

            // Buffering is on (the default): the 8 MiB are accepted into the send buffer, and the peer gives 128 bytes of credit. The
            // payload is far larger than the credit, so the peer never has all of it: the stream is still open when the session closes
            WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
                cancellationToken
            );
            await stream.WriteAsync(new byte[8 * 1024 * 1024], cancellationToken);

            // The disposal waits for the peer, which never acknowledges the rest: it is not awaited here (the clock is not advanced)
            _ = stream.DisposeAsync().AsTask().Observed();

            // Skip server-initiated unidirectional streams (such as the HTTP/3 control stream) until the bidirectional WebTransport stream arrives
            QuicStream peerStream;
            while (true)
            {
                QuicStream accepted = await raw
                    .Connection.AcceptInboundStreamAsync(cancellationToken)
                    .AsTask()
                    .WaitAsync(s_bound, cancellationToken);
                acceptedStreams.Add(accepted);
                if (accepted.CanWrite && (accepted.Id & 0x3) == 1)
                {
                    peerStream = accepted;
                    break;
                }
            }

            _ = session.CloseAsync(7, "closed", cancellationToken).AsTask().Observed();

            // The close reset the stream when it started: the peer's read ends with the reset, never with the rest of the bytes and the end
            byte[] buffer = new byte[4096];
            QuicException? reset = null;
            try
            {
                while (
                    await peerStream
                        .ReadAsync(buffer, cancellationToken)
                        .AsTask()
                        .WaitAsync(s_bound, cancellationToken) > 0
                ) { }
            }
            catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted)
            {
                reset = ex;
            }

            await Assert.That(reset).IsNotNull();
            await Assert
                .That(reset!.ApplicationErrorCode)
                .IsEqualTo(Http3ErrorCode.WebTransportSessionGone);
        }
        finally
        {
            await raw.DisposeAsync();
            foreach (QuicStream accepted in acceptedStreams)
            {
                await accepted.DisposeAsync();
            }
            if (session is not null)
            {
                await session.DisposeAsync();
            }
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AStreamOfASessionWhosePeerWentSilentFinishesDisposingWhenCloseTimeoutHasPassed(
        CancellationToken cancellationToken
    )
    {
        // The same peer, and the application's own disposal of a stream it wrote to: it must not wait for the peer for ever
        // either (the end of the stream is acknowledged by the peer)
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );
        await using UdpRelay relay = new(server.Listener.LocalEndPoint);
        using StreamGauge streams = new();
        using BoundReached bound = new();
        long before = streams.Read();

        RawHttp3Client raw = await RawHttp3Client.ConnectAsync(
            relay.EndPoint,
            SHA256.HashData(server.Certificate.RawData),
            cancellationToken
        );
        WebTransportSession? session = null;
        try
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
            QuicStream request = await raw.SendRequestAsync(
                ListenerHardeningTests.ConnectFields(),
                cancellationToken
            );
            WebTransportSessionRequest sessionRequest = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            session = await sessionRequest.AcceptAsync(cancellationToken: cancellationToken);
            _ = await RawHttp3Client.ReadResponseAsync(request, cancellationToken);

            WebTransportStream stream = await session.OpenBidirectionalStreamAsync(
                cancellationToken
            );
            await stream.WriteAsync(new byte[] { 1, 2, 3 }, cancellationToken);

            relay.DropClientPackets = true;
            Task disposing = stream.DisposeAsync().AsTask().Observed();
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);
            time.Advance(WebTransportSession.CloseTimeout);
            await disposing.WaitAsync(s_bound, cancellationToken);
            await Assert.That(bound.Count).IsEqualTo(1);
        }
        finally
        {
            relay.DropClientPackets = false;
            await raw.DisposeAsync();
            if (session is not null)
            {
                await session.DisposeAsync();
            }
        }

        // The connection of the peer is closed through the relay: the disposal that went on in the background ends with it
        await streams.WaitForAtMostAsync(before, s_bound, cancellationToken);
    }
}

// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// OT-SES-240 / OT-SES-945: the close of a session ends within CloseCapsuleTimeout (2 s, on the clock of the options) only when the
/// peer has acknowledged the close capsule and the FIN and has ended its side of CONNECT. What is still open at the end of that wait
/// is reset: the sending direction with H3_NO_ERROR, and the receiving direction stopped with WT_SESSION_GONE (STOP_SENDING). The
/// local acceptance of the capsule into a send buffer does not satisfy the bound.
/// </summary>
[NotInParallel]
public sealed class CloseCapsuleAbortTests
{
    private const int TimeoutMs = 120_000;
    private const int Drains = 60_000;
    private const int SmallPeerWindow = 128;
    private static readonly TimeSpan s_bound = TimeSpan.FromSeconds(10);
    private static readonly string s_largeCloseReason = new('x', Capsule.MaxCloseReasonLength);
    private static readonly int s_overloadedFrameLength = Http3FrameReader
        .EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(7, "overloaded"))
        .Length;

    private static async Task<(
        QuicConnection Connection,
        QuicStream Request,
        WebTransportSession Session,
        ManualTimeProvider Time,
        Func<ValueTask> Dispose
    )> ConnectOwnedClientAsync(RawHttp3Server server, CancellationToken cancellationToken)
    {
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        WebTransportClientOptions options = server.CreateClientOptions();
        options.TimeProvider = time;
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/close-abort"), options, cancellationToken)
            .AsTask()
            .Observed();
        QuicConnection connection = await server.AcceptAsync(cancellationToken);
        QuicStream control = await RawHttp3Server.SendSettingsAsync(connection, cancellationToken);
        QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        await RawHttp3Server.RespondAsync(request, [new(":status", "200")], cancellationToken);
        WebTransportSession session = await connecting.WaitAsync(s_bound, cancellationToken);
        return (
            connection,
            request,
            session,
            time,
            async () =>
            {
                await session.DisposeAsync();
                await request.DisposeAsync();
                await control.DisposeAsync();
                await connection.DisposeAsync();
            }
        );
    }

    /// <summary>
    /// Fills the peer CONNECT receive window so a later close capsule cannot be taken (same shape as CloseOrderingTests).
    /// </summary>
    private static List<Task> FillConnectSendWindow(
        WebTransportSession session,
        CancellationToken cancellationToken
    )
    {
        List<Task> drains = new(Drains);
        for (int i = 0; i < Drains; i++)
        {
            drains.Add(session.DrainAsync(cancellationToken).AsTask());
        }

        return drains;
    }

    // The peer's receiving direction was reset by our RESET_STREAM: its read side ends with the reset, whose code is NoError (OT-SES-240)
    private static async Task AssertPeerSawConnectResetAsync(
        QuicStream request,
        CancellationToken cancellationToken
    )
    {
        byte[] buffer = new byte[64];
        QuicException? aborted = null;
        try
        {
            // Drain buffered DRAIN capsules until RESET_STREAM arrives.
            while (
                await request
                    .ReadAsync(buffer, cancellationToken)
                    .AsTask()
                    .WaitAsync(s_bound, cancellationToken)
                    .ConfigureAwait(false) > 0
            ) { }
        }
        catch (QuicException ex)
        {
            aborted = ex;
        }

        await Assert.That(aborted).IsNotNull();
        await Assert.That(aborted!.QuicError).IsEqualTo(QuicError.StreamAborted);
        await Assert.That(aborted.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
    }

    // The peer's sending direction was stopped by our STOP_SENDING: its write side fails with WT_SESSION_GONE (OT-SES-240)
    private static async Task AssertPeerSawStopSendingAsync(
        QuicStream request,
        CancellationToken cancellationToken
    )
    {
        QuicException? stopped = null;
        try
        {
            await request.WritesClosed.WaitAsync(s_bound, cancellationToken).ConfigureAwait(false);
        }
        catch (QuicException ex)
        {
            stopped = ex;
        }

        await Assert.That(stopped).IsNotNull();
        await Assert.That(stopped!.QuicError).IsEqualTo(QuicError.StreamAborted);
        await Assert
            .That(stopped.ApplicationErrorCode)
            .IsEqualTo(Http3ErrorCode.WebTransportSessionGone);
    }

    // The clock is never advanced: DisposeAsync must not wait on it (the close ended at its bound, and the stream goes on in the background)
    // The cancel path is proven on a session that does not own its connection: an owned one closes the connection right
    // after the reset, so its peer cannot tell the two apart.
    [Test]
    [Timeout(TimeoutMs)]
    public async Task NonOwnedServerCloseAsyncCancelledResetsConnect(
        CancellationToken cancellationToken
    )
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 16 * 1024
            );
        try
        {
            List<Task> drains = FillConnectSendWindow(session, cancellationToken);
            _ = Task.WhenAll(drains).Observed();
            await Assert.That(drains[^1].IsCompleted).IsFalse();

            using CancellationTokenSource cancel = new();
            Task closing = session.CloseAsync(7, "overloaded", cancel.Token).AsTask().Observed();
            await Assert.That(closing.IsCompleted).IsFalse();
            await cancel.CancelAsync();
            await Assert
                .That(async () => await closing.WaitAsync(s_bound, cancellationToken))
                .Throws<OperationCanceledException>();

            // The peer never ends its own side: DisposeAsync returns with the clock still at its start
            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
            await AssertPeerSawConnectResetAsync(request, cancellationToken);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task NonOwnedServerCloseTimeoutResetsConnect(CancellationToken cancellationToken)
    {
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 16 * 1024
            );
        try
        {
            List<Task> drains = FillConnectSendWindow(session, cancellationToken);
            _ = Task.WhenAll(drains).Observed();
            await Assert.That(drains[^1].IsCompleted).IsFalse();

            Task closing = session.CloseAsync(0, "", CancellationToken.None).AsTask().Observed();
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);
            await Assert.That(closing.IsCompleted).IsFalse();

            // The bound ends the close: the capsule is still behind the drains, and nothing of it was acknowledged
            time.Advance(WebTransportSession.CloseCapsuleTimeout);
            await closing.WaitAsync(s_bound, cancellationToken);

            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
            await AssertPeerSawConnectResetAsync(request, cancellationToken);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task BufferingOffCloseCancelResetsConnectWithNoErrorAndStopsSending(
        CancellationToken cancellationToken
    )
    {
        // Buffering off + peer window smaller than the close capsule: CloseAsync stalls inside WriteAsync. Nothing else writes
        // on CONNECT here (a DrainAsync queued on the write lock would hold the close before WriteAsync), so the capsule's
        // first bytes reach the peer only once WriteAsync is in flight. Cancel must then reset with H3_NO_ERROR, and stop the
        // peer's sending direction with WT_SESSION_GONE.
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SendBufferingEnabled = false }
        );

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: SmallPeerWindow
            );
        try
        {
            await Assert
                .That(session.Connection.Quic.GetSendBufferingEnabledSetting())
                .IsEqualTo((byte)0);

            using CancellationTokenSource cancel = new();
            Task closing = session
                .CloseAsync(7, s_largeCloseReason, cancel.Token)
                .AsTask()
                .Observed();
            await Assert.That(closing.IsCompleted).IsFalse();

            // The peer reads the capsule's first byte only once WriteAsync has started; the write lock is free, so nothing else
            // is ahead of it
            byte[] head = new byte[1];
            int first = await request
                .ReadAsync(head, cancellationToken)
                .AsTask()
                .WaitAsync(s_bound, cancellationToken);
            await Assert.That(first).IsEqualTo(1);

            await cancel.CancelAsync();
            await Assert
                .That(async () => await closing.WaitAsync(s_bound, cancellationToken))
                .Throws<OperationCanceledException>();

            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
            await AssertPeerSawConnectResetAsync(request, cancellationToken);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task CloseAsyncWithoutCancelDisposeDuringStalledWriteCompletes(
        CancellationToken cancellationToken
    )
    {
        // The clock is never advanced and no token is cancelled: only DisposeAsync can end the stalled capsule write. Yield before
        // racing DisposeAsync against the stalled CloseAsync, as in CloseAsyncDisposeDuringStalledWriteDoesNotHang.
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SendBufferingEnabled = false }
        );

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: SmallPeerWindow
            );
        try
        {
            Task closing = session
                .CloseAsync(7, s_largeCloseReason, CancellationToken.None)
                .AsTask()
                .Observed();
            await Assert.That(closing.IsCompleted).IsFalse();
            await Task.Yield();

            Task disposing = session.DisposeAsync().AsTask().Observed();
            await closing.WaitAsync(s_bound, cancellationToken);
            await disposing.WaitAsync(s_bound, cancellationToken);
            await AssertPeerSawConnectResetAsync(request, cancellationToken);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task CloseAsyncDisposeDuringStalledWriteDoesNotHang(
        CancellationToken cancellationToken
    )
    {
        // Blocker: DisposeAsync during a stalled close write used to dispose the stream (Abort becomes a no-op) while
        // WriteAsync still awaited CancellationToken.None, hanging CloseAsync. WaitAsync + abort-before-dispose end both.
        // Either the cancel or DisposeAsync ends the write first: both end in the same resets, so both tasks must complete,
        // and the peer must see RESET_STREAM and STOP_SENDING with WT_SESSION_GONE.
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SendBufferingEnabled = false }
        );

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: SmallPeerWindow
            );
        try
        {
            using CancellationTokenSource cancel = new();
            Task closing = session
                .CloseAsync(7, s_largeCloseReason, cancel.Token)
                .AsTask()
                .Observed();
            await Assert.That(closing.IsCompleted).IsFalse();
            await Task.Yield();

            Task disposing = session.DisposeAsync().AsTask().Observed();
            await cancel.CancelAsync();

            try
            {
                await closing.WaitAsync(s_bound, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // Cancel won the race against DisposeAsync's Abort.
            }

            await disposing.WaitAsync(s_bound, cancellationToken);
            await AssertPeerSawConnectResetAsync(request, cancellationToken);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task BufferingOnUnacknowledgedCapsuleIsResetAtTheBound(
        CancellationToken cancellationToken
    )
    {
        // Buffering on: WriteAsync completes on the send-buffer acceptance, but the peer acknowledges nothing, so WritesClosed stays
        // pending. Acceptance does not satisfy the bound (OT-SES-240, OT-SES-945). The relay holds everything the server sends
        // until the bound has fired, so the peer has none of the capsule when the bound fires (a 1 KiB capsule would otherwise
        // be delivered whole inside the stream's initial credit, and then the peer would see the end of the stream, not a reset).
        // At CloseCapsuleTimeout the capsule is reset with H3_NO_ERROR, and the peer's sending direction is stopped with
        // WT_SESSION_GONE. The relay then releases the datagrams, and the peer reads the reset with no byte of the capsule.
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time, SendBufferingEnabled = true }
        );
        await using UdpRelay relay = new(server.Listener.LocalEndPoint);

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: SmallPeerWindow,
                relay: relay
            );
        try
        {
            await Assert
                .That(session.Connection.Quic.GetSendBufferingEnabledSetting())
                .IsEqualTo((byte)1);

            relay.DropServerPackets = true;
            Task closing = session
                .CloseAsync(0, s_largeCloseReason, CancellationToken.None)
                .AsTask()
                .Observed();

            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);
            await Assert.That(closing.IsCompleted).IsFalse();

            time.Advance(WebTransportSession.CloseCapsuleTimeout);
            await closing.WaitAsync(s_bound, cancellationToken);

            // The bound has fired and the reset is sent: the datagrams are released, and the peer reads the reset with no byte of the
            // capsule (no end of the stream, no FIN)
            relay.DropServerPackets = false;
            (bool aborted, uint? code, long bytes) = await ReadConnectOutcomeAsync(
                    request,
                    cancellationToken,
                    completeWrites: false
                )
                .ConfigureAwait(false);
            await Assert.That(bytes).IsEqualTo(0L);
            await Assert.That(aborted).IsTrue();
            await Assert.That(code).IsEqualTo((uint?)Http3ErrorCode.NoError);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task SuccessfulOwnedCloseIsNotReset(CancellationToken cancellationToken)
    {
        // Peer has a normal receive window and reads: the capsule and the FIN are acknowledged, the peer ends its side, and
        // nothing is reset or stopped. CompleteWrites after EOF so the owned session's ReadsClosed wait ends (CloseCapsuleTimeout
        // on ManualTimeProvider is never advanced).
        RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        (_, QuicStream request, WebTransportSession session, _, Func<ValueTask> dispose) =
            await ConnectOwnedClientAsync(server, cancellationToken);

        // Owned CloseAsync waits on ReadsClosed, which needs the peer to CompleteWrites after EOF. The peer
        // read task must complete before request/server disposal on every path (CA2025).
        Task<(bool Aborted, uint? Code, long Bytes)> reading = ReadConnectOutcomeAsync(
            request,
            cancellationToken
        );
        try
        {
            await session.CloseAsync(0, "done", cancellationToken).ConfigureAwait(false);
            (bool aborted, uint? code, _) = await reading.ConfigureAwait(false);
            await Assert.That(aborted).IsFalse();
            await Assert.That(code).IsNull();
            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            await ((Task)reading).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await dispose();
            await server.DisposeAsync();
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    [Timeout(TimeoutMs)]
    public async Task AcknowledgedCloseWhosePeerNeverEndsItsSideIsStoppedAtTheBound(
        bool sendBuffering,
        CancellationToken cancellationToken
    )
    {
        // The peer acknowledges the capsule and the FIN (it reads to their end) and never ends its own side. The close waits for
        // the peer's end of CONNECT, which does not come, so the bound ends it: the sending direction is complete and is not reset,
        // the receiving direction is stopped with WT_SESSION_GONE, and the peer reads the end of the stream, not a reset. The
        // real clock is used: the acknowledgement comes at once on loopback, long before the bound
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { SendBufferingEnabled = sendBuffering }
        );
        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(server, cancellationToken);
        // The bound is the read's own cancellation (real clock), so a read that never ends fails the test rather than hanging.
        // The close runs beside the read: only the close is a task, and it completes before raw is disposed on every path (CA2025)
        using CancellationTokenSource bound = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken
        );
        bound.CancelAfter(s_bound);
        Task closing = session.CloseAsync(7, "overloaded", cancellationToken).AsTask();
        try
        {
            (bool aborted, uint? code, long bytes) = await ReadConnectOutcomeAsync(
                request,
                bound.Token,
                completeWrites: false
            );
            await closing.ConfigureAwait(false);
            await Assert.That(aborted).IsFalse();
            await Assert.That(code).IsNull();
            await Assert.That(bytes).IsEqualTo(s_overloadedFrameLength);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            await closing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await raw.DisposeAsync();
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task PeerCloseWithStalledWriteIsResetAtTheBound(
        CancellationToken cancellationToken
    )
    {
        // The peer withholds CONNECT credit until a DrainAsync stalls and holds the write lock, then sends its close capsule. The
        // completion of the peer's close waits for that lock, and the wait is bounded by CloseCapsuleTimeout: at the bound the
        // sending direction is reset with H3_NO_ERROR (which also fails the stalled write) and the receiving direction is stopped
        // with WT_SESSION_GONE (OT-SES-240, "a side that learns of the peer's close").
        ManualTimeProvider time = new();
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { TimeProvider = time }
        );

        (RawHttp3Client raw, QuicStream request, WebTransportSession session) =
            await SessionHardeningTests.OpenSessionAsync(
                server,
                cancellationToken,
                requestStreamReceiveWindow: 16 * 1024
            );
        try
        {
            List<Task> drains = FillConnectSendWindow(session, cancellationToken);
            _ = Task.WhenAll(drains).Observed();
            await Assert.That(drains[^1].IsCompleted).IsFalse();

            await request.WriteAsync(
                Http3FrameReader.EncodeFrame(
                    Http3FrameType.Data,
                    Capsule.EncodeClose(7, "overloaded")
                ),
                completeWrites: false,
                cancellationToken
            );

            // The bound starts when this side learns of the close, and it waits for the stalled write behind the drains
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_bound, cancellationToken);
            time.Advance(WebTransportSession.CloseCapsuleTimeout);

            await AssertPeerSawConnectResetAsync(request, cancellationToken);
            await AssertPeerSawStopSendingAsync(request, cancellationToken);
            await session.DisposeAsync().AsTask().WaitAsync(s_bound, cancellationToken);
        }
        finally
        {
            await raw.DisposeAsync();
        }
    }

    // Reads the peer's CONNECT stream to its end: a reset (its code) or the FIN, with the bytes read on the way. With completeWrites,
    // the peer then ends its own side, which lets an owned CloseAsync finish ReadsClosed
    private static async Task<(bool Aborted, uint? Code, long Bytes)> ReadConnectOutcomeAsync(
        QuicStream request,
        CancellationToken cancellationToken,
        bool completeWrites = true
    )
    {
        byte[] buffer = new byte[4096];
        long bytes = 0;
        try
        {
            int read;
            while (
                (read = await request.ReadAsync(buffer, cancellationToken).ConfigureAwait(false))
                > 0
            )
            {
                bytes += read;
            }

            if (completeWrites)
            {
                // Peer ends its send side so the owned CloseAsync can finish ReadsClosed without advancing ManualTime.
                request.CompleteWrites();
            }

            return (false, null, bytes);
        }
        catch (QuicException ex) when (ex.QuicError == QuicError.StreamAborted)
        {
            return (true, (uint?)ex.ApplicationErrorCode, bytes);
        }
    }
}

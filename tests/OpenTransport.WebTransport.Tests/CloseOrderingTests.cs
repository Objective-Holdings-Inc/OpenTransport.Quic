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
/// Issue #39: a session that closes the connection it owns right after its CLOSE capsule was acknowledged can make the peer
/// see the end of the connection before it has read the capsule, so the peer reports the connection error and not the code
/// and the reason. The draft (WebTransport over HTTP/3, section 6) asks the endpoint to wait until the peer has closed the
/// CONNECT stream before it closes the connection. Not run in parallel with the other classes: it opens QUIC streams, and the
/// classes that read the gauge of streams msquic has allocated (a process-wide count) must not see them move (no failure was
/// observed without it; the order is the guard).
/// </summary>
[NotInParallel]
public sealed class CloseOrderingTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan s_drained = TimeSpan.FromSeconds(60);

    // How long the connection of the closing side is watched while the peer has not closed the CONNECT stream. The check
    // is one-sided: a library that closes the connection too early is seen within a few milliseconds of the acknowledgement,
    // and a library that waits is never failed by a short window.
    private static readonly TimeSpan s_watch = TimeSpan.FromMilliseconds(500);

    private static async Task<(
        QuicConnection Connection,
        QuicStream Request,
        WebTransportSession Session,
        ManualTimeProvider Time,
        Func<ValueTask> Dispose
    )> ConnectAsync(RawHttp3Server server, CancellationToken cancellationToken)
    {
        ManualTimeProvider time = new(DateTimeOffset.UtcNow);
        WebTransportClientOptions options = server.CreateClientOptions();
        options.TimeProvider = time;
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/close"), options, cancellationToken)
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
        WebTransportSession session = await connecting.WaitAsync(s_refusal, cancellationToken);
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

    private static async Task ReadToTheEndAsync(
        QuicStream stream,
        CancellationToken cancellationToken
    )
    {
        byte[] buffer = new byte[256];
        while (await stream.ReadAsync(buffer, cancellationToken) > 0) { }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClosingClientKeepsItsConnectionUntilThePeerClosesTheConnectStream(
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        (
            QuicConnection connection,
            QuicStream request,
            WebTransportSession session,
            ManualTimeProvider time,
            Func<ValueTask> dispose
        ) = await ConnectAsync(server, cancellationToken);
        try
        {
            Task<QuicException> connectionClosed = RawHttp3Server
                .WaitForCloseAsync(connection, cancellationToken)
                .Observed();

            Task closing = session.CloseAsync(7, "bye", cancellationToken).AsTask().Observed();
            // The peer has the capsule and the end of the stream, and it is in no hurry to close its side
            await ReadToTheEndAsync(request, cancellationToken);
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_refusal, cancellationToken);

            await Assert
                .That(async () => await connectionClosed.WaitAsync(s_watch, cancellationToken))
                .Throws<TimeoutException>();
            await Assert.That(closing.IsCompleted).IsFalse();

            // The peer closes its side: the closing side closes the connection with no error
            request.CompleteWrites();
            await closing.WaitAsync(s_refusal, cancellationToken);
            QuicException closedBy = await connectionClosed.WaitAsync(s_refusal, cancellationToken);
            await Assert.That(closedBy.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
        }
        finally
        {
            await dispose();
        }
    }

    // Issue #42: the token of CloseAsync stops the wait for the peer, it does not hand the connection back to the caller. The
    // session is terminated by then and owns the connection, so the connection is closed whichever way the call ends.
    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACancelledCloseStillClosesTheConnectionTheSessionOwns(
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        (
            QuicConnection connection,
            QuicStream request,
            WebTransportSession session,
            ManualTimeProvider time,
            Func<ValueTask> dispose
        ) = await ConnectAsync(server, cancellationToken);
        try
        {
            Task<QuicException> connectionClosed = RawHttp3Server
                .WaitForCloseAsync(connection, cancellationToken)
                .Observed();

            using CancellationTokenSource closeToken =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task closing = session.CloseAsync(7, "bye", closeToken.Token).AsTask().Observed();
            // The peer has the capsule and the end of the stream, and it never closes its side
            await ReadToTheEndAsync(request, cancellationToken);
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_refusal, cancellationToken);

            await closeToken.CancelAsync();
            await Assert
                .That(async () => await closing.WaitAsync(s_refusal, cancellationToken))
                .Throws<OperationCanceledException>();

            QuicException closedBy = await connectionClosed.WaitAsync(s_refusal, cancellationToken);
            await Assert.That(closedBy.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
        }
        finally
        {
            await dispose();
        }
    }

    // Issue #47: a token that is cancelled before the call (the capsule is not written) ends the same way as one that is cancelled
    // during the wait: the call throws, and the session that owns the connection has closed it
    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACloseWithACancelledTokenStillClosesTheConnectionTheSessionOwns(
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        (QuicConnection connection, _, WebTransportSession session, _, Func<ValueTask> dispose) =
            await ConnectAsync(server, cancellationToken);
        try
        {
            Task<QuicException> connectionClosed = RawHttp3Server
                .WaitForCloseAsync(connection, cancellationToken)
                .Observed();

            using CancellationTokenSource closeToken = new();
            await closeToken.CancelAsync();
            await Assert
                .That(async () => await session.CloseAsync(7, "bye", closeToken.Token))
                .Throws<OperationCanceledException>();

            QuicException closedBy = await connectionClosed.WaitAsync(s_refusal, cancellationToken);
            await Assert.That(closedBy.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
        }
        finally
        {
            await dispose();
        }
    }

    // Issue #47: CloseCapsuleTimeout bounds the write of the CLOSE capsule too. The peer allows 16 KiB on its request stream and reads
    // none of it, and 60,000 DRAIN capsules, each in its own DATA frame (420,000 bytes on the stream, more than the send buffer of
    // msquic plus that window: the test checks it, the last drain must still be waiting), are queued, so a write of the stream waits
    // for the peer and the capsule of CloseAsync waits for its place behind them. The timer of CloseCapsuleTimeout must exist while it
    // waits: with the timer made after the write, nothing ever ends this call
    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACloseWhoseCapsuleCannotBeWrittenEndsAfterTheCloseCapsuleTimeout(
        CancellationToken cancellationToken
    )
    {
        const int Drains = 60_000;
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(
            cancellationToken,
            requestStreamReceiveWindow: 16 * 1024
        );
        (
            QuicConnection connection,
            _,
            WebTransportSession session,
            ManualTimeProvider time,
            Func<ValueTask> dispose
        ) = await ConnectAsync(server, cancellationToken);
        try
        {
            Task<QuicException> connectionClosed = RawHttp3Server
                .WaitForCloseAsync(connection, cancellationToken)
                .Observed();

            List<Task> drains = new(Drains);
            for (int i = 0; i < Drains; i++)
            {
                drains.Add(session.DrainAsync(cancellationToken).AsTask());
            }

            Task allDrains = Task.WhenAll(drains).Observed();
            Task closing = session.CloseAsync(7, "bye", cancellationToken).AsTask().Observed();
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_refusal, cancellationToken);
            await Assert.That(closing.IsCompleted).IsFalse();

            // The close is stuck in the write: the last drain queued ahead of its capsule has not been written, so the capsule has not
            // started to be (a close that only waited for the peer would also be incomplete, and would not prove the timer)
            await Assert.That(drains[^1].IsCompleted).IsFalse();

            time.Advance(WebTransportSession.CloseCapsuleTimeout);
            await closing.WaitAsync(s_refusal, cancellationToken);
            QuicException closedBy = await connectionClosed.WaitAsync(s_refusal, cancellationToken);
            await Assert.That(closedBy.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);

            // The drains that were queued end with the connection (whether they complete or fail): none is left running after the test
            await Task.WhenAny(allDrains).WaitAsync(s_drained, cancellationToken);
        }
        finally
        {
            // A failing run ends here in seconds, not at the timeout of the test: the stream of the session waits for a peer that reads
            // nothing, so its disposal waits until the connection is closed, and the peer's end is closed first
            await connection.DisposeAsync();
            await dispose();
        }
    }

    // A guard for the bound of the wait, not the proof of the ordering (the first test is). The timer of CloseCapsuleTimeout exists
    // from the start of the call, so it also bounds the write of the capsule
    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClosingClientClosesItsConnectionWhenThePeerDoesNotCloseTheConnectStream(
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        (
            QuicConnection connection,
            QuicStream request,
            WebTransportSession session,
            ManualTimeProvider time,
            Func<ValueTask> dispose
        ) = await ConnectAsync(server, cancellationToken);
        try
        {
            Task<QuicException> connectionClosed = RawHttp3Server
                .WaitForCloseAsync(connection, cancellationToken)
                .Observed();

            Task closing = session.CloseAsync(7, "bye", cancellationToken).AsTask().Observed();
            await ReadToTheEndAsync(request, cancellationToken);
            await time.WaitForPendingTimersAsync(
                    WebTransportSession.CloseCapsuleTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_refusal, cancellationToken);

            // A peer that never answers does not hold the closing side for ever
            time.Advance(WebTransportSession.CloseCapsuleTimeout);
            await closing.WaitAsync(s_refusal, cancellationToken);
            QuicException closedBy = await connectionClosed.WaitAsync(s_refusal, cancellationToken);
            await Assert.That(closedBy.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.NoError);
        }
        finally
        {
            await dispose();
        }
    }
}

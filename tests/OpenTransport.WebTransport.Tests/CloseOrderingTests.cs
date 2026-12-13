// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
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
/// CONNECT stream before it closes the connection.
/// </summary>
public sealed class CloseOrderingTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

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
                    WebTransportSession.CloseTimeout,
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
                    WebTransportSession.CloseTimeout,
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

    // A guard for the bound of the wait, not the proof of the ordering (the first test is): when the acknowledgement of the
    // peer is still on its way, the timer exists a moment earlier than it does with the ordering fix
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
                    WebTransportSession.CloseTimeout,
                    1,
                    cancellationToken
                )
                .WaitAsync(s_refusal, cancellationToken);

            // A peer that never answers does not hold the closing side for ever
            time.Advance(WebTransportSession.CloseTimeout);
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

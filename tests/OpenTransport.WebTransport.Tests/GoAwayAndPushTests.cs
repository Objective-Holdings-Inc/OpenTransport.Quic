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
/// Review finding N4 (RFC 9114 sections 5.2, 7.2.3, 7.2.6 and 7.2.7): a GOAWAY of a server names a request stream of the client,
/// a client never receives MAX_PUSH_ID or a CANCEL_PUSH it has no push for, and a server checks the push frames of a client. The
/// GOAWAY of a client carries a push identifier, so the rule for the stream identifier of a server does not apply to it.
/// </summary>
[NotInParallel]
public sealed class GoAwayAndPushTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // The varint of a small number is one byte
    private static byte[] Varint(long value)
    {
        byte[] bytes = new byte[8];
        int length = VariableLengthInteger.Write(bytes, value);
        return bytes[..length];
    }

    /// <summary>Connects the library client to a raw server that has sent its SETTINGS, and returns what the server holds.</summary>
    private static async Task<(
        RawHttp3Server Server,
        QuicConnection Connection,
        QuicStream Control,
        Task<WebTransportSession> Connect
    )> ConnectToRawServerAsync(CancellationToken cancellationToken)
    {
        RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        Task<WebTransportSession> connect = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask()
            .Observed();
        QuicConnection connection = await server.AcceptAsync(cancellationToken);
        QuicStream control = await RawHttp3Server.SendSettingsAsync(connection, cancellationToken);
        return (server, connection, control, connect);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(1L)]
    [Arguments(2L)]
    [Arguments(3L)]
    [Arguments(5L)]
    public async Task AServerGoAwayThatIsNotAClientRequestStreamClosesTheClientWithIdError(
        long identifier,
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 5.2: the identifier is that of a client-initiated bidirectional stream, a multiple of four
        (
            RawHttp3Server server,
            QuicConnection connection,
            QuicStream control,
            Task<WebTransportSession> connect
        ) = await ConnectToRawServerAsync(cancellationToken);
        await using RawHttp3Server serverScope = server;
        await using QuicConnection connectionScope = connection;
        await using QuicStream controlScope = control;

        await RawHttp3Server.WriteControlFrameAsync(
            control,
            Http3FrameType.GoAway,
            Varint(identifier),
            cancellationToken
        );

        QuicException close = await RawHttp3Server
            .WaitForCloseAsync(connection, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.IdError);
        await Assert
            .That(async () => await connect.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AServerGoAwayForARequestStreamDrainsTheSessionOfTheClient(
        CancellationToken cancellationToken
    )
    {
        (
            RawHttp3Server server,
            QuicConnection connection,
            QuicStream control,
            Task<WebTransportSession> connect
        ) = await ConnectToRawServerAsync(cancellationToken);
        await using RawHttp3Server serverScope = server;
        await using QuicConnection connectionScope = connection;
        await using QuicStream controlScope = control;
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        await RawHttp3Server.RespondAsync(request, [new(":status", "200")], cancellationToken);
        await using WebTransportSession session = await connect.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        // The first request stream of the client is 0: the server will not process the requests from 4 on
        await RawHttp3Server.WriteControlFrameAsync(
            control,
            Http3FrameType.GoAway,
            Varint(4),
            cancellationToken
        );

        await session.Draining.WaitAsync(s_refusal, cancellationToken);
        // The peer closes the CONNECT stream as a server does, so that disposing the session does not wait for it
        request.CompleteWrites();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task MaxPushIdReceivedByAClientClosesItWithFrameUnexpected(
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 7.2.7: a server does not send MAX_PUSH_ID
        (
            RawHttp3Server server,
            QuicConnection connection,
            QuicStream control,
            Task<WebTransportSession> connect
        ) = await ConnectToRawServerAsync(cancellationToken);
        await using RawHttp3Server serverScope = server;
        await using QuicConnection connectionScope = connection;
        await using QuicStream controlScope = control;

        await RawHttp3Server.WriteControlFrameAsync(
            control,
            Http3FrameType.MaxPushId,
            Varint(1),
            cancellationToken
        );

        QuicException close = await RawHttp3Server
            .WaitForCloseAsync(connection, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameUnexpected);
        await Assert
            .That(async () => await connect.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACancelPushReceivedByAClientClosesItWithIdError(
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 7.2.3: the client never sent MAX_PUSH_ID, so no push identifier is valid
        (
            RawHttp3Server server,
            QuicConnection connection,
            QuicStream control,
            Task<WebTransportSession> connect
        ) = await ConnectToRawServerAsync(cancellationToken);
        await using RawHttp3Server serverScope = server;
        await using QuicConnection connectionScope = connection;
        await using QuicStream controlScope = control;

        await RawHttp3Server.WriteControlFrameAsync(
            control,
            Http3FrameType.CancelPush,
            Varint(0),
            cancellationToken
        );

        QuicException close = await RawHttp3Server
            .WaitForCloseAsync(connection, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.IdError);
        await Assert
            .That(async () => await connect.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AClientGoAwayWithAPushIdentifierIsNotAStreamIdentifierAndIsAccepted(
        CancellationToken cancellationToken
    )
    {
        // The GOAWAY of a client carries a push identifier (RFC 9114 section 7.2.6): 1 is a fine one
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.GoAway, Varint(1), cancellationToken);

        QuicStream request = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await sessionRequest.RejectAsync(404, cancellationToken: cancellationToken);
        List<QPackField> response = await RawHttp3Client.ReadResponseAsync(
            request,
            cancellationToken
        );
        await Assert.That(response[0].Value).IsEqualTo("404");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AMaxPushIdThatDecreasesClosesTheServerWithIdError(
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 7.2.7: the maximum push identifier does not decrease
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, Varint(5), cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, Varint(4), cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.IdError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(Http3FrameType.MaxPushId)]
    [Arguments(Http3FrameType.CancelPush)]
    public async Task APushFrameThatIsNotOneIntegerClosesTheServerWithFrameError(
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
        await raw.WriteControlFrameAsync(frameType, [], cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.FrameError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(-1L, 0L)] // no MAX_PUSH_ID: any push identifier is beyond the maximum
    [Arguments(3L, 4L)] // beyond the maximum of 3
    public async Task ACancelPushBeyondTheMaximumClosesTheServerWithIdError(
        long maxPushId,
        long cancelled,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        if (maxPushId >= 0)
        {
            await raw.WriteControlFrameAsync(
                Http3FrameType.MaxPushId,
                Varint(maxPushId),
                cancellationToken
            );
        }

        await raw.WriteControlFrameAsync(
            Http3FrameType.CancelPush,
            Varint(cancelled),
            cancellationToken
        );

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.IdError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ACancelPushWithinTheMaximumIsAccepted(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.MaxPushId, Varint(3), cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.CancelPush, Varint(3), cancellationToken);

        QuicStream request = await raw.SendRequestAsync(
            ListenerHardeningTests.ConnectFields(),
            cancellationToken
        );
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(s_refusal, cancellationToken);
        await sessionRequest.RejectAsync(404, cancellationToken: cancellationToken);
        await Assert.That(request).IsNotNull();
    }
}

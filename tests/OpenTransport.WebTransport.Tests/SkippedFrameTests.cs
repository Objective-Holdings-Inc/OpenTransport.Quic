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
/// Finding F11: the frames of a type nobody knows are skipped (RFC 9114 section 9), but not for ever. A request that sends
/// more than a field section's worth of them before its HEADERS frame is excessive load, and a server that answers with more than
/// eight interim responses is a protocol error.
/// </summary>
[NotInParallel]
public sealed class SkippedFrameTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // A frame of the type 0x21, the first of the reserved types (0x1f * N + 0x21), with a payload of this size
    private static byte[] ReservedFrame(int payloadLength) =>
        Http3FrameReader.EncodeFrame(0x21, new byte[payloadLength]);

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

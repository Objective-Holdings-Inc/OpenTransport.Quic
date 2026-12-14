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
/// The security read of the lifted parsers (docs/design/webtransport-lift.md, findings table): each test is one named
/// refusal or bound, driven over the wire by <see cref="RawHttp3Client"/> so the bytes are the ones a hostile peer sends.
/// </summary>
[NotInParallel]
public sealed class ListenerHardeningTests
{
    private const int TimeoutMs = 120_000;

    // Refusals are answered at once; a missing refusal shows as this timeout
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // The SETTINGS of the client the shared request fields (ConnectFields: no draft header, `webtransport`) belong to: wtransport 0.7.2
    internal static readonly byte[] s_settings = CaptureReplayTests
        .Capture.Load("rust-wtransport-all-1.json")
        .SettingsPayload;

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADuplicateQPackEncoderStreamClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        // RFC 9204 section 4.2: each endpoint opens at most one encoder stream; a second one is H3_STREAM_CREATION_ERROR
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        await raw.OpenUnidirectionalAsync(
            new byte[] { (byte)Http3StreamType.QPackEncoder },
            cancellationToken
        );
        await raw.OpenUnidirectionalAsync(
            new byte[] { (byte)Http3StreamType.QPackEncoder },
            cancellationToken
        );

        await AssertClosedWithAsync(raw, Http3ErrorCode.StreamCreationError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADuplicateQPackDecoderStreamClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        await raw.OpenUnidirectionalAsync(
            new byte[] { (byte)Http3StreamType.QPackDecoder },
            cancellationToken
        );
        await raw.OpenUnidirectionalAsync(
            new byte[] { (byte)Http3StreamType.QPackDecoder },
            cancellationToken
        );

        await AssertClosedWithAsync(raw, Http3ErrorCode.StreamCreationError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AGoAwayWithoutAnIdentifierClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 7.2.6: the frame carries one variable-length integer
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(Http3FrameType.GoAway, [], cancellationToken);

        await AssertClosedWithAsync(raw, Http3ErrorCode.FrameError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AGoAwayWithTrailingBytesClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(
            Http3FrameType.GoAway,
            new byte[] { 0x04, 0x00 },
            cancellationToken
        );

        await AssertClosedWithAsync(raw, Http3ErrorCode.FrameError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AGoAwayIdentifierThatIncreasesClosesTheConnection(
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 5.2: the identifier of a later GOAWAY may not be larger than the one before
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        await raw.WriteControlFrameAsync(
            Http3FrameType.GoAway,
            new byte[] { 0x04 },
            cancellationToken
        );
        await raw.WriteControlFrameAsync(
            Http3FrameType.GoAway,
            new byte[] { 0x08 },
            cancellationToken
        );

        await AssertClosedWithAsync(raw, Http3ErrorCode.IdError, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("x-bad", "a\nb")]
    [Arguments("x-bad", "a\rb")]
    [Arguments("x-bad", "a\0b")]
    [Arguments("x-bad", " leading")]
    [Arguments("x-bad", "trailing ")]
    [Arguments("x bad", "1")]
    [Arguments("x:bad", "1")]
    [Arguments("X-Upper", "1")]
    [Arguments("connection", "keep-alive")]
    [Arguments("keep-alive", "timeout=5")]
    [Arguments("proxy-connection", "keep-alive")]
    [Arguments("transfer-encoding", "chunked")]
    [Arguments("upgrade", "websocket")]
    [Arguments("te", "gzip")]
    public async Task AMalformedFieldMakesTheRequestMalformed(
        string name,
        string value,
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 4.2 and 10.3: field names are lowercase tokens, values hold no NUL, CR or LF and no leading or
        // trailing whitespace, connection-specific fields are refused: the request is malformed (H3_MESSAGE_ERROR), and
        // it never reaches the application
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);

        QuicStream request = await raw.SendRequestAsync(
            [.. ConnectFields(), new QPackField(name, value)],
            cancellationToken
        );

        QuicException? exception = await Assert
            .That(async () =>
                await RawHttp3Client
                    .ReadResponseAsync(request, cancellationToken)
                    .WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<QuicException>();
        await Assert.That(exception!.QuicError).IsEqualTo(QuicError.StreamAborted);
        await Assert.That(exception!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATrailingTeFieldWithTrailersIsAllowed(CancellationToken cancellationToken)
    {
        // RFC 9114 section 4.2: `te: trailers` is the one connection-specific field a request may carry
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);

        await raw.SendRequestAsync(
            [.. ConnectFields(), new QPackField("te", "trailers")],
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await Assert
            .That(request.Headers.Single(header => header.Key == "te").Value)
            .IsEqualTo("trailers");
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATruncatedCapsuleAtTheEndOfTheConnectStreamIsAProtocolError(
        CancellationToken cancellationToken
    )
    {
        // RFC 9297 section 3.3: a stream that ends inside a capsule is malformed
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        QuicStream request = await raw.SendRequestAsync(ConnectFields(), cancellationToken);
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await RawHttp3Client.ReadResponseAsync(request, cancellationToken);

        byte[] capsule = Capsule.EncodeClose(1, "reason");
        await request.WriteAsync(
            Http3FrameReader.EncodeFrame(
                Http3FrameType.Data,
                capsule.AsSpan(0, capsule.Length - 1)
            ),
            completeWrites: true,
            cancellationToken
        );

        WebTransportException? exception = await Assert
            .That(async () => await session.Closed.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task RequestsBeyondThePendingLimitAreAnsweredWith503(
        CancellationToken cancellationToken
    )
    {
        // The queue of requests nobody accepted is bounded: a peer cannot make the listener hold requests without limit
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxPendingRequests = 2 }
        );
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);

        List<QuicStream> requests = [];
        for (int i = 0; i < 5; i++)
        {
            requests.Add(await raw.SendRequestAsync(ConnectFields(), cancellationToken));
        }

        // The requests are held until the SETTINGS arrive and then handled together, so which two are queued is not fixed:
        // three of the five are answered at once with 503 and two wait for the application
        (List<string> statuses, List<QuicStream> unanswered) = await CapTests.ReadRefusalsAsync(
            requests,
            expected: 3,
            cancellationToken
        );
        await Assert.That(statuses).IsEquivalentTo(["503", "503", "503"]);
        await Assert.That(unanswered.Count).IsEqualTo(2);
        for (int i = 0; i < 2; i++)
        {
            WebTransportSessionRequest queued = await server
                .Listener.AcceptAsync(cancellationToken)
                .AsTask()
                .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
            await queued.RejectAsync(404, cancellationToken: cancellationToken);
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task StreamsBeyondThePendingLimitAreReset(CancellationToken cancellationToken)
    {
        // The queue of streams the application did not accept is bounded: the others are reset with WT_SESSION_GONE
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { MaxPendingIncomingStreams = 2 }
        );
        await using RawHttp3Client raw = await ConnectAsync(server, cancellationToken);
        await raw.SendSettingsAsync(s_settings, cancellationToken);
        QuicStream request = await raw.SendRequestAsync(ConnectFields(), cancellationToken);
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await RawHttp3Client.ReadResponseAsync(request, cancellationToken);

        byte[] start = RawHttp3Client.WebTransportStreamStart(
            Http3StreamType.WebTransport,
            request.Id,
            []
        );
        List<QuicStream> streams = [];
        for (int i = 0; i < 4; i++)
        {
            streams.Add(await raw.OpenUnidirectionalAsync(start, cancellationToken));
        }

        // Two of the four are reset, the other two wait to be accepted
        List<Task> pending = [.. streams.Select(stream => stream.WritesClosed)];
        for (int reset = 0; reset < 2; reset++)
        {
            Task done = await Task.WhenAny(pending).WaitAsync(s_refusal, cancellationToken);
            pending.Remove(done);
            QuicException? exception = await Assert
                .That(async () => await done)
                .Throws<QuicException>();
            await Assert
                .That(exception!.ApplicationErrorCode)
                .IsEqualTo(Http3ErrorCode.WebTransportSessionGone);
        }

        await Assert.That(pending.Count(task => task.IsCompleted)).IsEqualTo(0);
        await using WebTransportStream first = await session.AcceptStreamAsync(cancellationToken);
        await using WebTransportStream second = await session.AcceptStreamAsync(cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnInvalidResponseFieldThrowsAndTheRequestCanStillBeAnswered(
        CancellationToken cancellationToken
    )
    {
        // What the application adds to a response is validated like what arrives: a line break in a value would be
        // header injection for a peer that does not check, and a refused call must not use up the one answer
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        Task<WebTransportSession> connectTask = WebTransportSession
            .ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellationToken)
            .AsTask();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await Assert
            .That(async () =>
                await request.AcceptAsync(
                    headers: [KeyValuePair.Create("x-a", "1\r\nx-b: 2")],
                    cancellationToken: cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await request.RejectAsync(404, [KeyValuePair.Create("x a", "1")], cancellationToken)
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await request.RejectAsync(
                    404,
                    [KeyValuePair.Create(":status", "200")],
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await request.RejectAsync(400, cancellationToken: cancellationToken);

        WebTransportException? exception = await Assert
            .That(async () => await connectTask)
            .Throws<WebTransportException>();
        await Assert.That(exception!.StatusCode).IsEqualTo(400);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AnInvalidRequestFieldInTheClientOptionsThrowsBeforeAnythingIsSent(
        CancellationToken cancellationToken
    )
    {
        WebTransportClientOptions options = new();
        options.Headers.Add(KeyValuePair.Create("x-a", "1\r\nx-b: 2"));

        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    new Uri("https://127.0.0.1:1/"),
                    options,
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task TheQPackEncoderRefusesACharacterAboveU00FF()
    {
        // Latin-1 would turn the euro sign into '?' and send a different value
        await Assert
            .That(() => QPackEncoder.Encode([new QPackField("x-price", "5 €")]))
            .Throws<ArgumentException>();
        await Assert
            .That(() => QPackEncoder.Encode([new QPackField("x-€", "5")]))
            .Throws<ArgumentException>();
        byte[] encoded = QPackEncoder.Encode([new QPackField("x-name", "café")]);
        await Assert.That(QPackDecoder.Decode(encoded, 1024).Single().Value).IsEqualTo("café");
    }

    internal static List<QPackField> ConnectFields() =>
        [
            new(":method", "CONNECT"),
            new(":scheme", "https"),
            new(":authority", "localhost"),
            new(":path", "/"),
            new(":protocol", "webtransport"),
        ];

    private static async Task AssertClosedWithAsync(
        RawHttp3Client raw,
        long errorCode,
        CancellationToken cancellationToken
    )
    {
        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(errorCode);
    }

    internal static Task<RawHttp3Client> ConnectAsync(
        LoopbackWebTransport server,
        CancellationToken cancellationToken,
        int maxInboundUnidirectionalStreams = 16,
        int requestStreamReceiveWindow = 64 * 1024
    ) =>
        RawHttp3Client.ConnectAsync(
            server.Listener.LocalEndPoint,
            System.Security.Cryptography.SHA256.HashData(server.Certificate.RawData),
            cancellationToken,
            maxInboundUnidirectionalStreams,
            requestStreamReceiveWindow
        );
}

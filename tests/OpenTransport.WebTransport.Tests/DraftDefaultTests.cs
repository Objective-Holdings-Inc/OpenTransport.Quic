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
/// Round 2 of the Q2-2 review: the default draft list holds only the lines that are fully or honestly supported (B1), a listener whose
/// list has no flow-control line sends one static SETTINGS frame at once, as RFC 9114 section 7.2.4.2 wants (N1), and the client asks
/// for extended CONNECT only on the lines whose text asks for it (N6).
/// </summary>
[NotInParallel]
public sealed class DraftDefaultTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // The union of the codepoints of the default lines (02, 07, 13) with the datagram settings they need. The session-limit
    // settings say 1: the line of draft 13 is enabled, flow control is not implemented, and 1 is the only value Safari 27.2 is
    // captured accepting (`apple2-safari-d07+13`, open point Q2-Q19).
    private static readonly string[] s_staticDefault =
    [
        "0x33=1",
        "0xffd277=1",
        "0x2b603742=1",
        "0xc671706a=1",
        "0x14e9cd29=1",
    ];

    [Test]
    public async Task TheDefaultDraftsHoldOnlyTheLinesThatAreFullyOrHonestlySupported()
    {
        WebTransportDraft[] expected =
        [
            WebTransportDraft.Draft13,
            WebTransportDraft.Draft07,
            WebTransportDraft.Draft02,
        ];

        await Assert.That(new WebTransportClientOptions().Drafts.SequenceEqual(expected)).IsTrue();
        await Assert
            .That(new WebTransportListenerOptions().Drafts.SequenceEqual(expected))
            .IsTrue();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADefaultClientSpeaksTheDraft02LineToAListenerThatAlsoOffersDraft17(
        CancellationToken cancellationToken
    )
    {
        // The review's input: a server that offers the 02 line and draft 17. The client does not hold its sends to the limits of draft
        // 17 and has no reset_stream_at, so it must not choose that line unless asked to
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft17, WebTransportDraft.Draft02],
            }
        );
        WebTransportClientOptions options = server.CreateClientOptions();
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/default"), options, cancellationToken)
            .AsTask()
            .Observed();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession client = await connecting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );

        await Assert.That(client.Draft).IsEqualTo(WebTransportDraft.Draft02);
        await Assert.That(serverSession.Draft).IsEqualTo(WebTransportDraft.Draft02);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ADefaultListenerDoesNotSpeakDraft17ToAPeerThatAnnouncesIt(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(
                (DraftTestSupport.EnabledDraft17, 1),
                (DraftTestSupport.Datagram, 1),
                (DraftTestSupport.InitialMaxData, 1048576),
                (DraftTestSupport.InitialMaxStreamsUni, 100),
                (DraftTestSupport.InitialMaxStreamsBidi, 100)
            ),
            cancellationToken
        );
        Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        QuicStream stream = await raw.SendRequestAsync(
            DraftTestSupport.Request("webtransport-h3", draftHeader: false),
            cancellationToken
        );
        List<QPackField> response = await RawHttp3Client
            .ReadResponseAsync(stream, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);

        // No setting of draft 17 or of the flow control goes out, and the request is refused
        await Assert.That(DraftTestSupport.Present(answer)).IsEquivalentTo(s_staticDefault);
        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("400");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AListenerWithoutAFlowControlLineSendsItsSettingsBeforeThoseOfThePeer(
        CancellationToken cancellationToken
    )
    {
        // RFC 9114 section 7.2.4.2: an endpoint does not wait for data from the peer before it sends its SETTINGS
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );

        Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);

        await Assert.That(DraftTestSupport.Present(answer)).IsEquivalentTo(s_staticDefault);
        await Assert.That(answer.Get(Http3SettingsIdentifier.EnableConnectProtocol)).IsEqualTo(1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheStaticSetIsTheSameForEveryPeer(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        foreach (
            string capture in new[]
            {
                "chrome-all-1.json",
                "firefox-all-1.json",
                "apple2-safari-d07-1.json",
                "rust-wtransport-all-1.json",
            }
        )
        {
            await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                server,
                cancellationToken
            );
            await raw.SendSettingsAsync(
                CaptureReplayTests.Capture.Load(capture).SettingsPayload,
                cancellationToken
            );
            Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
                .WaitAsync(s_refusal, cancellationToken);

            await Assert
                .That(DraftTestSupport.Present(answer))
                .IsEquivalentTo(s_staticDefault)
                .Because(capture);
        }
    }

    // ---- N6: extended CONNECT on the draft-02 line ----

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientConnectsToADraft02ServerThatDoesNotSendExtendedConnect(
        CancellationToken cancellationToken
    )
    {
        // Matrix section 2, row 02: extended CONNECT is implied, and Chrome connects to such a server (`no-connect-protocol`)
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = server.CreateClientOptions();
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/no-connect-protocol"), options, cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await connection.OpenOutboundStreamAsync(
            QuicStreamType.Unidirectional,
            cancellationToken
        );
        byte[] frame = Http3FrameReader.EncodeFrame(
            Http3FrameType.Settings,
            DraftTestSupport.Payload(
                (DraftTestSupport.EnableDraft02, 1),
                (DraftTestSupport.Datagram, 1)
            )
        );
        byte[] bytes = [(byte)Http3StreamType.Control, .. frame];
        await control.WriteAsync(bytes, cancellationToken);
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        await RawHttp3Server.RespondAsync(request, [new(":status", "200")], cancellationToken);

        await using WebTransportSession session = await connecting.WaitAsync(
            s_refusal,
            cancellationToken
        );
        await Assert.That(session.Draft).IsEqualTo(WebTransportDraft.Draft02);
        // The peer closes the CONNECT stream as a server does, so that disposing the session does not wait for it
        request.CompleteWrites();
    }
}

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
/// The library client against the library listener, a draft at a time: the client offers one draft (or all), the listener serves one
/// draft (or all). A pair of the same draft connects and the session works; any other pair is refused by the client with a clear
/// <see cref="WebTransportError.NotSupported"/>. Then the client against a hand-written server: the request it sends for each draft
/// and the way it reads the draft header of the response.
/// </summary>
[NotInParallel]
public sealed class DraftPairTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    // Every line, the newest first: the opt-in lines 15 and 17 included
    private static readonly WebTransportDraft[] s_everyLine =
    [
        .. WebTransportDraftProfiles.All.Select(line => line.Draft),
    ];

    private static async Task<(
        WebTransportSession Client,
        WebTransportSession Server
    )> ConnectAsync(
        LoopbackWebTransport server,
        IReadOnlyList<WebTransportDraft> clientDrafts,
        CancellationToken cancellationToken
    )
    {
        WebTransportClientOptions options = server.CreateClientOptions();
        options.Drafts = clientDrafts;
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/pair"), options, cancellationToken)
            .AsTask()
            .Observed();
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        WebTransportSession serverSession = await request.AcceptAsync(
            cancellationToken: cancellationToken
        );
        WebTransportSession client = await connecting.WaitAsync(
            LoopbackWebTransport.Timeout,
            cancellationToken
        );
        return (client, serverSession);
    }

    private static async Task UseSessionAsync(
        WebTransportSession client,
        WebTransportSession server,
        CancellationToken cancellationToken
    )
    {
        await using WebTransportStream opened = await client.OpenBidirectionalStreamAsync(
            cancellationToken
        );
        await opened.WriteAsync("ping"u8.ToArray(), completeWrites: true, cancellationToken);
        await using WebTransportStream accepted = await server
            .AcceptStreamAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        byte[] buffer = new byte[4];
        await accepted.ReadExactlyAsync(buffer, cancellationToken);
        await Assert.That(System.Text.Encoding.ASCII.GetString(buffer)).IsEqualTo("ping");

        client.SendDatagram("up"u8);
        ReadOnlyMemory<byte> datagram = await server
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(System.Text.Encoding.ASCII.GetString(datagram.Span)).IsEqualTo("up");
        server.SendDatagram("down"u8);
        ReadOnlyMemory<byte> reply = await client
            .ReceiveDatagramAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(System.Text.Encoding.ASCII.GetString(reply.Span)).IsEqualTo("down");
    }

    // Every pair of one offered draft and one served draft: 7 x 7
    [Test]
    [Timeout(TimeoutMs)]
    [MatrixDataSource]
    public async Task AClientAndAListenerOfOneDraftEach(
        [Matrix(
            WebTransportDraft.Draft02,
            WebTransportDraft.Draft04,
            WebTransportDraft.Draft06,
            WebTransportDraft.Draft07,
            WebTransportDraft.Draft13,
            WebTransportDraft.Draft15,
            WebTransportDraft.Draft17
        )]
            WebTransportDraft offered,
        [Matrix(
            WebTransportDraft.Draft02,
            WebTransportDraft.Draft04,
            WebTransportDraft.Draft06,
            WebTransportDraft.Draft07,
            WebTransportDraft.Draft13,
            WebTransportDraft.Draft15,
            WebTransportDraft.Draft17
        )]
            WebTransportDraft served,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { Drafts = [served] }
        );

        if (offered == served)
        {
            (WebTransportSession client, WebTransportSession serverSession) = await ConnectAsync(
                server,
                [offered],
                cancellationToken
            );
            await using WebTransportSession clientSide = client;
            await using WebTransportSession serverSide = serverSession;
            await Assert.That(client.Draft).IsEqualTo(offered);
            await Assert.That(serverSession.Draft).IsEqualTo(offered);
            await UseSessionAsync(client, serverSession, cancellationToken);
            return;
        }

        WebTransportClientOptions options = server.CreateClientOptions();
        options.Drafts = [offered];
        WebTransportException? exception = await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    server.GetUri("/pair"),
                    options,
                    cancellationToken
                )
            )
            .Throws<WebTransportException>();
        if (
            offered == WebTransportDraft.Draft02
            && served is WebTransportDraft.Draft04 or WebTransportDraft.Draft06
        )
        {
            // The settings of the 04 and 06 lines contain those of the 02 line, so the client sees its own line announced and sends
            // its request; the listener refuses it, because a draft-02 peer has not announced the session limit its line needs
            await Assert.That(exception!.Error).IsEqualTo(WebTransportError.SessionRejected);
            await Assert.That(exception.StatusCode).IsEqualTo(400);
            return;
        }

        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.NotSupported);
        await Assert.That(exception.Message).Contains($"Offered: {offered}.");
        await Assert.That(exception.Message).Contains("Announced by the server: ");
    }

    [Test]
    [Timeout(TimeoutMs)]
    [MatrixDataSource]
    public async Task AClientOfEveryLineSpeaksTheOneDraftOfTheListener(
        [Matrix(
            WebTransportDraft.Draft02,
            WebTransportDraft.Draft04,
            WebTransportDraft.Draft06,
            WebTransportDraft.Draft07,
            WebTransportDraft.Draft13,
            WebTransportDraft.Draft15,
            WebTransportDraft.Draft17
        )]
            WebTransportDraft served,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { Drafts = [served] }
        );

        (WebTransportSession client, WebTransportSession serverSession) = await ConnectAsync(
            server,
            s_everyLine,
            cancellationToken
        );
        await using WebTransportSession clientSide = client;
        await using WebTransportSession serverSide = serverSession;

        await Assert.That(client.Draft).IsEqualTo(served);
        await Assert.That(serverSession.Draft).IsEqualTo(served);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [MatrixDataSource]
    public async Task AClientOfOneDraftIsServedByTheDefaultListener(
        [Matrix(
            WebTransportDraft.Draft02,
            WebTransportDraft.Draft04,
            WebTransportDraft.Draft06,
            WebTransportDraft.Draft07,
            WebTransportDraft.Draft13,
            WebTransportDraft.Draft15,
            WebTransportDraft.Draft17
        )]
            WebTransportDraft offered,
        CancellationToken cancellationToken
    )
    {
        // The default listener has the three default lines; the opt-in lines (04, 06, 15, 17) need a listener that lists them
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            offered
                is WebTransportDraft.Draft04
                    or WebTransportDraft.Draft06
                    or WebTransportDraft.Draft15
                    or WebTransportDraft.Draft17
                ? new WebTransportListenerOptions { Drafts = s_everyLine }
                : new WebTransportListenerOptions()
        );

        (WebTransportSession client, WebTransportSession serverSession) = await ConnectAsync(
            server,
            [offered],
            cancellationToken
        );
        await using WebTransportSession clientSide = client;
        await using WebTransportSession serverSide = serverSession;

        await Assert.That(client.Draft).IsEqualTo(offered);
        await Assert.That(serverSession.Draft).IsEqualTo(offered);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheDefaultClientAndTheDefaultListenerSpeakDraft13(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        (WebTransportSession client, WebTransportSession serverSession) = await ConnectAsync(
            server,
            new WebTransportClientOptions().Drafts,
            cancellationToken
        );
        await using WebTransportSession clientSide = client;
        await using WebTransportSession serverSide = serverSession;

        await Assert.That(client.Draft).IsEqualTo(WebTransportDraft.Draft13);
        await Assert.That(serverSession.Draft).IsEqualTo(WebTransportDraft.Draft13);
        await UseSessionAsync(client, serverSession, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(WebTransportDraft.Draft02, WebTransportDraft.Draft07, WebTransportDraft.Draft02)]
    [Arguments(WebTransportDraft.Draft07, WebTransportDraft.Draft02, WebTransportDraft.Draft07)]
    [Arguments(WebTransportDraft.Draft13, WebTransportDraft.Draft15, WebTransportDraft.Draft13)]
    public async Task TheFirstDraftOfTheClientListThatTheListenerSpeaksWins(
        WebTransportDraft first,
        WebTransportDraft second,
        WebTransportDraft expected,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        (WebTransportSession client, WebTransportSession serverSession) = await ConnectAsync(
            server,
            [first, second],
            cancellationToken
        );
        await using WebTransportSession clientSide = client;
        await using WebTransportSession serverSide = serverSession;

        await Assert.That(client.Draft).IsEqualTo(expected);
        await Assert.That(serverSession.Draft).IsEqualTo(expected);
        await UseSessionAsync(client, serverSession, cancellationToken);
    }

    // ---- the request the client sends to a hand-written server, and the way it reads the answer ----

    private static async Task<List<QPackField>> RequestOfAsync(
        WebTransportDraft draft,
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = server.CreateClientOptions();
        options.Drafts = [draft];
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/shape"), options, cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken,
            [WebTransportDraftProfiles.All.Single(line => line.Draft == draft)]
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        List<QPackField> fields = await RawHttp3Server.ReadRequestFieldsAsync(
            request,
            cancellationToken
        );
        await RawHttp3Server.RespondAsync(request, [new(":status", "200")], cancellationToken);
        await using WebTransportSession session = await connecting.WaitAsync(
            s_refusal,
            cancellationToken
        );
        // The peer closes the CONNECT stream as a server does, so that disposing the session does not wait for it
        request.CompleteWrites();
        return fields;
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(WebTransportDraft.Draft02, "webtransport", true)]
    [Arguments(WebTransportDraft.Draft04, "webtransport", true)]
    [Arguments(WebTransportDraft.Draft06, "webtransport", false)]
    [Arguments(WebTransportDraft.Draft07, "webtransport", false)]
    [Arguments(WebTransportDraft.Draft13, "webtransport", false)]
    [Arguments(WebTransportDraft.Draft15, "webtransport-h3", false)]
    [Arguments(WebTransportDraft.Draft17, "webtransport-h3", false)]
    public async Task TheClientSendsTheRequestOfTheDraftItSpeaks(
        WebTransportDraft draft,
        string token,
        bool draftHeader,
        CancellationToken cancellationToken
    )
    {
        List<QPackField> fields = await RequestOfAsync(draft, cancellationToken);

        await Assert.That(fields.Single(field => field.Name == ":protocol").Value).IsEqualTo(token);
        string[] headers =
        [
            .. fields
                .Where(field => field.Name == "sec-webtransport-http3-draft02")
                .Select(field => field.Value),
        ];
        string[] expectedHeader = draftHeader ? ["1"] : [];
        await Assert.That(headers).IsEquivalentTo(expectedHeader);

        // The pseudo-header fields come first (RFC 9114 section 4.3)
        int lastPseudo = fields.FindLastIndex(field => field.Name is [':', ..]);
        await Assert
            .That(fields.Take(lastPseudo + 1).All(field => field.Name is [':', ..]))
            .IsTrue();
    }

    private static async Task<WebTransportSession> ConnectWithAnswerAsync(
        QPackField[] answer,
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = server.CreateClientOptions();
        options.Drafts = [WebTransportDraft.Draft02];
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/answer"), options, cancellationToken)
            .AsTask()
            .Observed();
        await using QuicConnection connection = await server.AcceptAsync(cancellationToken);
        await using QuicStream control = await RawHttp3Server.SendSettingsAsync(
            connection,
            cancellationToken,
            [WebTransportDraftProfiles.All.Single(line => line.Draft == WebTransportDraft.Draft02)]
        );
        await using QuicStream request = await RawHttp3Server.AcceptRequestStreamAsync(
            connection,
            cancellationToken
        );
        _ = await RawHttp3Server.ReadRequestFieldsAsync(request, cancellationToken);
        await RawHttp3Server.RespondAsync(
            request,
            [new(":status", "200"), .. answer],
            cancellationToken
        );
        return await connecting.WaitAsync(s_refusal, cancellationToken);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientAcceptsTheDraft02AnswerWithAndWithoutItsHeader(
        CancellationToken cancellationToken
    )
    {
        // The browsers connect without the header (draft-matrix section 4, `draft02-no-response-header`); with it, it says draft02
        await using WebTransportSession with = await ConnectWithAnswerAsync(
            [new("sec-webtransport-http3-draft", "draft02")],
            cancellationToken
        );
        await using WebTransportSession without = await ConnectWithAnswerAsync(
            [],
            cancellationToken
        );

        await Assert.That(with.Draft).IsEqualTo(WebTransportDraft.Draft02);
        await Assert.That(without.Draft).IsEqualTo(WebTransportDraft.Draft02);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientRefusesADraft02AnswerHeaderOfAnotherDraft(
        CancellationToken cancellationToken
    )
    {
        WebTransportException? exception = await Assert
            .That(async () =>
                await ConnectWithAnswerAsync(
                    [new("sec-webtransport-http3-draft", "draft03")],
                    cancellationToken
                )
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientRefusesARepeatedDraft02AnswerHeader(
        CancellationToken cancellationToken
    )
    {
        WebTransportException? exception = await Assert
            .That(async () =>
                await ConnectWithAnswerAsync(
                    [
                        new("sec-webtransport-http3-draft", "draft02"),
                        new("sec-webtransport-http3-draft", "draft02"),
                    ],
                    cancellationToken
                )
            )
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.ProtocolError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheClientRefusesAServerThatDoesNotEnableExtendedConnect(
        CancellationToken cancellationToken
    )
    {
        // A server that announces a draft but not extended CONNECT (0x8) cannot be sent a CONNECT with :protocol
        await using RawHttp3Server server = await RawHttp3Server.StartAsync(cancellationToken);
        WebTransportClientOptions options = server.CreateClientOptions();
        Task<WebTransportSession> connecting = WebTransportSession
            .ConnectAsync(server.GetUri("/"), options, cancellationToken)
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
                (DraftTestSupport.MaxSessionsDraft07, 1),
                (DraftTestSupport.Datagram, 1)
            )
        );
        byte[] bytes = [(byte)Http3StreamType.Control, .. frame];
        await control.WriteAsync(bytes, cancellationToken);

        WebTransportException? exception = await Assert
            .That(async () => await connecting.WaitAsync(s_refusal, cancellationToken))
            .Throws<WebTransportException>();
        await Assert.That(exception!.Error).IsEqualTo(WebTransportError.NotSupported);
    }
}

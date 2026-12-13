// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using OpenTransport.Quic;
using OpenTransport.Quic.Tests;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// What the listener refuses, and what it does when a peer speaks more than one draft or the request does not match the SETTINGS
/// (open points Q2-Q12, Q2-Q17, Q2-Q19, Q2-Q23). Refusals are strict: a request of another line than the SETTINGS announced is a 400
/// and never a session of a guessed draft.
/// </summary>
[NotInParallel]
public sealed class DraftNegativeTests
{
    private const int TimeoutMs = 120_000;
    private static readonly TimeSpan s_refusal = TimeSpan.FromSeconds(10);

    private static (long, long)[] Settings(params (long, long)[] entries) => entries;

    private static async Task<string> StatusOfAsync(
        LoopbackWebTransport server,
        (long, long)[] clientSettings,
        List<QPackField> request,
        CancellationToken cancellationToken
    )
    {
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(DraftTestSupport.Payload(clientSettings), cancellationToken);
        QuicStream stream = await raw.SendRequestAsync(request, cancellationToken);
        List<QPackField> response = await RawHttp3Client
            .ReadResponseAsync(stream, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        return response.Single(field => field.Name == ":status").Value;
    }

    // ---- settings that are errors on the connection: H3_SETTINGS_ERROR ----

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(DraftTestSupport.EnableDraft02)]
    [Arguments(DraftTestSupport.EnabledDraft15)]
    [Arguments(DraftTestSupport.EnabledDraft17)]
    [Arguments(DraftTestSupport.DatagramDraft)]
    [Arguments(DraftTestSupport.Datagram)]
    public async Task ABooleanSettingAboveOneClosesTheConnection(
        long identifier,
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(DraftTestSupport.Payload((identifier, 2)), cancellationToken);

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.SettingsError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(DraftTestSupport.EnableDraft02)]
    [Arguments(DraftTestSupport.MaxSessionsDraft07)]
    [Arguments(DraftTestSupport.MaxSessionsDraft13)]
    [Arguments(DraftTestSupport.EnabledDraft17)]
    [Arguments(DraftTestSupport.InitialMaxData)]
    public async Task ADuplicateSettingClosesTheConnection(
        long identifier,
        CancellationToken cancellationToken
    )
    {
        // Two values for one identifier are two drafts' worth of disagreement: refused whatever the values
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(
                (identifier, 1),
                (DraftTestSupport.Datagram, 1),
                (identifier, 1)
            ),
            cancellationToken
        );

        QuicException close = await raw.WaitForCloseAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(close.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.SettingsError);
    }

    // ---- a CONNECT without the settings of its line: 400 (Q2-Q12 stays), and a plain HTTP/3 peer gets the base only ----

    // Each is a client that speaks the request of the line but did not send everything the line needs
    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(2, "webtransport", true)] // the enable setting without an HTTP datagram setting
    [Arguments(7, "webtransport", false)] // 0xc671706a without 0x33
    [Arguments(8, "webtransport", false)] // 0xc671706a and the draft datagram codepoint 0xffd277 only: a line from 07 needs 0x33
    [Arguments(9, "webtransport", false)] // 0xc671706a = 0: no sessions
    [Arguments(13, "webtransport", false)] // 0x14e9cd29 without 0x33
    [Arguments(15, "webtransport-h3", false)] // 0x2c7cf000 without 0x33
    [Arguments(17, "webtransport-h3", false)] // 0x20b8933b without 0x33
    [Arguments(18, "webtransport-h3", false)] // 0x20b8933b = 0
    public async Task ARequestWithoutTheSettingsOfItsLineIsAnsweredWith400(
        int variant,
        string token,
        bool draftHeader,
        CancellationToken cancellationToken
    )
    {
        (long, long)[] settings = variant switch
        {
            2 => Settings((DraftTestSupport.EnableDraft02, 1)),
            7 => Settings((DraftTestSupport.MaxSessionsDraft07, 1)),
            8 => Settings(
                (DraftTestSupport.MaxSessionsDraft07, 1),
                (DraftTestSupport.DatagramDraft, 1)
            ),
            9 => Settings((DraftTestSupport.MaxSessionsDraft07, 0), (DraftTestSupport.Datagram, 1)),
            13 => Settings((DraftTestSupport.MaxSessionsDraft13, 1)),
            15 => Settings((DraftTestSupport.EnabledDraft15, 1)),
            17 => Settings((DraftTestSupport.EnabledDraft17, 1)),
            18 => Settings((DraftTestSupport.EnabledDraft17, 0), (DraftTestSupport.Datagram, 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(variant)),
        };
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        string status = await StatusOfAsync(
            server,
            settings,
            DraftTestSupport.Request(token, draftHeader),
            cancellationToken
        );

        await Assert.That(status).IsEqualTo("400");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APerPeerListenerGivesAPeerThatAnnouncesNoDraftTheBaseSettingsOnly(
        CancellationToken cancellationToken
    )
    {
        // A listener with a flow-control line (opt-in) answers each peer; one without answers every peer with one static frame
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft17, WebTransportDraft.Draft02],
            }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );

        // A plain HTTP/3 client: no WebTransport and no datagram setting
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload((Http3SettingsIdentifier.MaxFieldSectionSize, 4096)),
            cancellationToken
        );
        Http3Settings serverSettings = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);

        await Assert.That(DraftTestSupport.Present(serverSettings)).IsEmpty();
        await Assert
            .That(serverSettings.Get(Http3SettingsIdentifier.EnableConnectProtocol))
            .IsEqualTo(1);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AServerWithAFlowControlLineSendsItsSettingsOnlyAfterThoseOfThePeer(
        CancellationToken cancellationToken
    )
    {
        // Open point Q2-Q25: with a line that sends flow-control settings the server answers the peer, so nothing is on its control stream
        // before the peer's SETTINGS (the default listener sends its static frame at once: DraftDefaultTests)
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft17, WebTransportDraft.Draft02],
            }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        Task<Http3Settings> reading = raw.ReadServerSettingsAsync(cancellationToken);
        await Task.WhenAny(reading, Task.Delay(500, cancellationToken));
        await Assert.That(reading.IsCompleted).IsFalse();

        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(
                (DraftTestSupport.EnableDraft02, 1),
                (DraftTestSupport.Datagram, 1)
            ),
            cancellationToken
        );
        Http3Settings serverSettings = await reading.WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(DraftTestSupport.Present(serverSettings))
            .IsEquivalentTo(["0x33=1", "0xffd277=1", "0x2b603742=1"]);
    }

    // ---- the request is of another line than the SETTINGS announced ----

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("webtransport-h3", false, "draft07")] // a token of drafts 15 and later on a draft 07 peer
    [Arguments("webtransport", true, "draft07")] // the draft-02 header on a line that forbids it
    [Arguments("webtransport", false, "draft02")] // no draft-02 header on a line that requires it
    [Arguments("webtransport", true, "draft13")]
    [Arguments("webtransport", false, "draft17")] // the old token on a draft 17 peer
    [Arguments("webtransport", false, "draft15")]
    [Arguments("webtransport-h3", true, "draft17")] // the draft-02 header on a draft 17 request
    [Arguments("webtransport-h3", false, "draft02")]
    public async Task ARequestThatDoesNotMatchTheAnnouncedDraftIsAnsweredWith400(
        string token,
        bool draftHeader,
        string announced,
        CancellationToken cancellationToken
    )
    {
        (long, long)[] settings = announced switch
        {
            "draft02" => [(DraftTestSupport.EnableDraft02, 1), (DraftTestSupport.Datagram, 1)],
            "draft07" => [(DraftTestSupport.MaxSessionsDraft07, 1), (DraftTestSupport.Datagram, 1)],
            "draft13" => [(DraftTestSupport.MaxSessionsDraft13, 1), (DraftTestSupport.Datagram, 1)],
            "draft15" => [(DraftTestSupport.EnabledDraft15, 1), (DraftTestSupport.Datagram, 1)],
            _ => [(DraftTestSupport.EnabledDraft17, 1), (DraftTestSupport.Datagram, 1)],
        };
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        string status = await StatusOfAsync(
            server,
            settings,
            DraftTestSupport.Request(token, draftHeader),
            cancellationToken
        );

        await Assert.That(status).IsEqualTo("400");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AConnectWithAnUnknownTokenIsAnsweredWith501(
        CancellationToken cancellationToken
    )
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();

        string status = await StatusOfAsync(
            server,
            Settings((DraftTestSupport.MaxSessionsDraft07, 1), (DraftTestSupport.Datagram, 1)),
            DraftTestSupport.Request("webtransport-x", draftHeader: false),
            cancellationToken
        );

        await Assert.That(status).IsEqualTo("501");
    }

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments("2")] // another value than 1
    [Arguments("")]
    [Arguments("draft02")]
    public async Task AWrongValueOfTheDraftHeaderIsAMalformedRequest(
        string value,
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
                (DraftTestSupport.EnableDraft02, 1),
                (DraftTestSupport.Datagram, 1)
            ),
            cancellationToken
        );
        List<QPackField> fields = DraftTestSupport.Request("webtransport", draftHeader: false);
        fields.Add(new("sec-webtransport-http3-draft02", value));
        QuicStream stream = await raw.SendRequestAsync(fields, cancellationToken);

        QuicException? exception = await Assert
            .That(async () =>
                await RawHttp3Client
                    .ReadResponseAsync(stream, cancellationToken)
                    .WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<QuicException>();
        await Assert.That(exception!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ARepeatedDraftHeaderIsAMalformedRequest(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(
                (DraftTestSupport.EnableDraft02, 1),
                (DraftTestSupport.Datagram, 1)
            ),
            cancellationToken
        );
        List<QPackField> fields = DraftTestSupport.Request("webtransport", draftHeader: true);
        fields.Add(new("sec-webtransport-http3-draft02", "1"));
        QuicStream stream = await raw.SendRequestAsync(fields, cancellationToken);

        QuicException? exception = await Assert
            .That(async () =>
                await RawHttp3Client
                    .ReadResponseAsync(stream, cancellationToken)
                    .WaitAsync(s_refusal, cancellationToken)
            )
            .Throws<QuicException>();
        await Assert.That(exception!.ApplicationErrorCode).IsEqualTo(Http3ErrorCode.MessageError);
    }

    // ---- a peer that speaks several drafts: the request chooses (matrix section 6, rules 2 and 4) ----

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATwoLinePeerIsServedTheLineOfItsRequest(CancellationToken cancellationToken)
    {
        // The settings of wtransport 0.7.2 (the draft-02 and the draft-07 line): with the draft header the request is draft 02,
        // without it draft 07 (the same connection could carry both)
        (long, long)[] settings =
        [
            (DraftTestSupport.EnableDraft02, 1),
            (DraftTestSupport.MaxSessionsDraft07, 1),
            (DraftTestSupport.Datagram, 1),
            (DraftTestSupport.ConnectProtocol, 1),
        ];
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft07, WebTransportDraft.Draft02],
            }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(DraftTestSupport.Payload(settings), cancellationToken);
        Http3Settings serverSettings = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert
            .That(DraftTestSupport.Present(serverSettings))
            .IsEquivalentTo(["0x33=1", "0xffd277=1", "0x2b603742=1", "0xc671706a=100"]);

        QuicStream withHeader = await raw.SendRequestAsync(
            DraftTestSupport.Request("webtransport", draftHeader: true),
            cancellationToken
        );
        WebTransportSessionRequest first = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        QuicStream withoutHeader = await raw.SendRequestAsync(
            DraftTestSupport.Request("webtransport", draftHeader: false),
            cancellationToken
        );
        WebTransportSessionRequest second = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);

        await Assert.That(first.Draft).IsEqualTo(WebTransportDraft.Draft02);
        await Assert.That(second.Draft).IsEqualTo(WebTransportDraft.Draft07);
        await using WebTransportSession firstSession = await first.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await using WebTransportSession secondSession = await second.AcceptAsync(
            cancellationToken: cancellationToken
        );
        List<QPackField> firstResponse = await RawHttp3Client.ReadResponseAsync(
            withHeader,
            cancellationToken
        );
        List<QPackField> secondResponse = await RawHttp3Client.ReadResponseAsync(
            withoutHeader,
            cancellationToken
        );
        await Assert
            .That(firstResponse.Any(field => field.Name == "sec-webtransport-http3-draft"))
            .IsTrue();
        await Assert
            .That(secondResponse.Any(field => field.Name == "sec-webtransport-http3-draft"))
            .IsFalse();
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task APeerOfTheDraft13LineIsHeldToOneSession(CancellationToken cancellationToken)
    {
        // Open point Q2-Q19: draft 13 says a value of 1 means one session and no flow control, and flow control is not implemented
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync();
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(
                (DraftTestSupport.MaxSessionsDraft13, 100),
                (DraftTestSupport.Datagram, 1)
            ),
            cancellationToken
        );
        Http3Settings serverSettings = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(serverSettings.Get(DraftTestSupport.MaxSessionsDraft13)).IsEqualTo(1);

        QuicStream first = await raw.SendRequestAsync(
            DraftTestSupport.Request("webtransport", draftHeader: false),
            cancellationToken
        );
        WebTransportSessionRequest accepted = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await using WebTransportSession session = await accepted.AcceptAsync(
            cancellationToken: cancellationToken
        );
        await Assert.That(session.Draft).IsEqualTo(WebTransportDraft.Draft13);

        QuicStream second = await raw.SendRequestAsync(
            DraftTestSupport.Request("webtransport", draftHeader: false),
            cancellationToken
        );
        List<QPackField> refusal = await RawHttp3Client
            .ReadResponseAsync(second, cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(refusal.Single(field => field.Name == ":status").Value).IsEqualTo("503");
        await Assert.That(first).IsNotNull();
    }

    // ---- a listener restricted to some drafts ----

    [Test]
    [Timeout(TimeoutMs)]
    public async Task AListenerOfOneDraftAnswersOnlyThatDraft(CancellationToken cancellationToken)
    {
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { Drafts = [WebTransportDraft.Draft07] }
        );

        // A draft-02 peer: nothing it announced is spoken here. It gets the static settings of the listener, and its CONNECT is a 400
        await using (
            RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                server,
                cancellationToken
            )
        )
        {
            await raw.SendSettingsAsync(
                DraftTestSupport.Payload(
                    (DraftTestSupport.EnableDraft02, 1),
                    (DraftTestSupport.Datagram, 1)
                ),
                cancellationToken
            );
            Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
                .WaitAsync(s_refusal, cancellationToken);
            await Assert
                .That(DraftTestSupport.Present(answer))
                .IsEquivalentTo(["0x33=1", "0xc671706a=100"]);
            QuicStream stream = await raw.SendRequestAsync(
                DraftTestSupport.Request("webtransport", draftHeader: true),
                cancellationToken
            );
            List<QPackField> response = await RawHttp3Client
                .ReadResponseAsync(stream, cancellationToken)
                .WaitAsync(s_refusal, cancellationToken);
            await Assert
                .That(response.Single(field => field.Name == ":status").Value)
                .IsEqualTo("400");
        }

        // A peer of the two lines (wtransport): only the line the listener speaks is answered, and the request of the other is refused
        await using (
            RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
                server,
                cancellationToken
            )
        )
        {
            await raw.SendSettingsAsync(ListenerHardeningTests.s_settings, cancellationToken);
            Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
                .WaitAsync(s_refusal, cancellationToken);
            await Assert
                .That(DraftTestSupport.Present(answer))
                .IsEquivalentTo(["0x33=1", "0xc671706a=100"]);
            QuicStream stream = await raw.SendRequestAsync(
                DraftTestSupport.Request("webtransport", draftHeader: true),
                cancellationToken
            );
            List<QPackField> response = await RawHttp3Client
                .ReadResponseAsync(stream, cancellationToken)
                .WaitAsync(s_refusal, cancellationToken);
            await Assert
                .That(response.Single(field => field.Name == ":status").Value)
                .IsEqualTo("400");
        }
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ASafariLikePeerOfAListenerWithoutDraft13IsAnsweredWithTheDraft07Line(
        CancellationToken cancellationToken
    )
    {
        // Safari announces the draft-07 and the draft-13 lines; a listener that does not speak 13 sends its own static set, with its own
        // limit (the limit of 1 is for a connection whose listener or peer has the draft-13 line), and holds Safari to that set
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft07, WebTransportDraft.Draft02],
            }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(
            CaptureReplayTests.Capture.Load("apple2-safari-d07-1.json").SettingsPayload,
            cancellationToken
        );
        Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);

        await Assert
            .That(DraftTestSupport.Present(answer))
            .IsEquivalentTo(["0x33=1", "0xffd277=1", "0x2b603742=1", "0xc671706a=100"]);
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ALaterDraftListenerDoesNotSpeakTheOldTokenToAnOldPeer(
        CancellationToken cancellationToken
    )
    {
        // Version skew: a listener of drafts 15 and 17 and a peer of draft 02
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft17, WebTransportDraft.Draft15],
            }
        );

        string status = await StatusOfAsync(
            server,
            Settings((DraftTestSupport.EnableDraft02, 1), (DraftTestSupport.Datagram, 1)),
            DraftTestSupport.Request("webtransport", draftHeader: true),
            cancellationToken
        );

        await Assert.That(status).IsEqualTo("400");
    }

    [Test]
    [Timeout(TimeoutMs)]
    public async Task ATwoLaterLinePeerGetsBothLinesAndTheNewestIsSpoken(
        CancellationToken cancellationToken
    )
    {
        // Draft 17 text: a client sends one setting per draft it supports. The listener answers both and speaks the first of its list
        // whose request shape fits (both fit: the token is the same). The 15 and 17 lines are opt-in.
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions
            {
                Drafts = [WebTransportDraft.Draft17, WebTransportDraft.Draft15],
            }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(
                (DraftTestSupport.EnabledDraft15, 1),
                (DraftTestSupport.EnabledDraft17, 1),
                (DraftTestSupport.Datagram, 1)
            ),
            cancellationToken
        );
        Http3Settings answer = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(s_refusal, cancellationToken);
        await Assert.That(answer.Get(DraftTestSupport.EnabledDraft15)).IsEqualTo(1);
        await Assert.That(answer.Get(DraftTestSupport.EnabledDraft17)).IsEqualTo(1);

        _ = await raw.SendRequestAsync(
            DraftTestSupport.Request("webtransport-h3", draftHeader: false),
            cancellationToken
        );
        WebTransportSessionRequest request = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(request.Draft).IsEqualTo(WebTransportDraft.Draft17);
        await request.RejectAsync(404, cancellationToken: cancellationToken);
    }

    // ---- the options ----

    [Test]
    [Timeout(TimeoutMs)]
    public async Task TheDraftsOptionIsValidatedBeforeAnythingIsBound(
        CancellationToken cancellationToken
    )
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();
        WebTransportListenerOptions Listener(IReadOnlyList<WebTransportDraft> drafts) =>
            new()
            {
                ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
                ServerCertificate = certificate,
                Drafts = drafts,
            };
        Uri uri = new("https://127.0.0.1:1/");

        await Assert
            .That(async () =>
                await WebTransportListener.ListenAsync(Listener([]), cancellationToken)
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await WebTransportListener.ListenAsync(
                    Listener([WebTransportDraft.Draft07, WebTransportDraft.Draft07]),
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await WebTransportListener.ListenAsync(
                    Listener([(WebTransportDraft)99]),
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    uri,
                    new WebTransportClientOptions { Drafts = [] },
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    uri,
                    new WebTransportClientOptions
                    {
                        Drafts = [WebTransportDraft.Draft13, WebTransportDraft.Draft13],
                    },
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
        await Assert
            .That(async () =>
                await WebTransportSession.ConnectAsync(
                    uri,
                    new WebTransportClientOptions { Drafts = [(WebTransportDraft)(-1)] },
                    cancellationToken
                )
            )
            .Throws<ArgumentException>();
    }
}

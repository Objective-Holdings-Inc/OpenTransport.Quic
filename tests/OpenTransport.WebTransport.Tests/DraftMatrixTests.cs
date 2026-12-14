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
/// One test per draft of <c>spec/draft-matrix.md</c> (02 to 17): a raw HTTP/3 client over our QUIC sends exactly the SETTINGS and the
/// CONNECT request of a client of that draft, and the listener must detect the draft, answer with the SETTINGS of that draft, answer
/// the request in the shape of that draft and serve a bidirectional stream, a unidirectional stream and a datagram each way. The
/// rows are written out from the matrix, not derived from the library's table, so a wrong row of the table fails here.
/// </summary>
[NotInParallel]
public sealed class DraftMatrixTests
{
    private const int TimeoutMs = 120_000;

    private sealed record Row(
        WebTransportDraft Line,
        (long Id, long Value)[] ClientSettings,
        string Token,
        bool SendsDraftHeader,
        string[] ServerSettings,
        string Cell
    );

    // 2^62-1 and 2^60: the initial limits of the 15 and 17 lines (open point Q2-Q20)
    private const string UnboundedData = "4611686018427387903";
    private const string UnboundedStreams = "1152921504606846976";

    private static readonly (long, long)[] s_draft02Client =
    [
        (DraftTestSupport.EnableDraft02, 1),
        (DraftTestSupport.Datagram, 1),
        (DraftTestSupport.DatagramDraft, 1),
    ];

    private static readonly (long, long)[] s_draft07Client =
    [
        (DraftTestSupport.MaxSessionsDraft07, 1),
        (DraftTestSupport.Datagram, 1),
        (DraftTestSupport.ConnectProtocol, 1),
    ];

    private static readonly (long, long)[] s_draft13Client =
    [
        (DraftTestSupport.MaxSessionsDraft13, 1),
        (DraftTestSupport.Datagram, 1),
        (DraftTestSupport.ConnectProtocol, 1),
    ];

    private static readonly string[] s_draft02Answer = ["0x33=1", "0xffd277=1", "0x2b603742=1"];
    private static readonly string[] s_draft07Answer = ["0x33=1", "0xc671706a=100"];
    private static readonly string[] s_draft13Answer = ["0x33=1", "0x14e9cd29=1"];

    private static string[] LaterAnswer(string enable) =>
        [
            "0x33=1",
            enable,
            $"0x2b61={UnboundedData}",
            $"0x2b64={UnboundedStreams}",
            $"0x2b65={UnboundedStreams}",
        ];

    private static readonly (long, long)[] s_flowControl =
    [
        (DraftTestSupport.InitialMaxData, 1048576),
        (DraftTestSupport.InitialMaxStreamsUni, 100),
        (DraftTestSupport.InitialMaxStreamsBidi, 100),
    ];

    // Draft numbers 02 to 17. A draft whose handshake is the one of another (03 of 02, 05 of 04, 08 to 11 of 07, 14 of 13, 16 of 15)
    // is detected as the line it shares the bytes with: the session reports the line.
    private static Row For(int draft) =>
        draft switch
        {
            2 or 3 => new(
                WebTransportDraft.Draft02,
                s_draft02Client,
                "webtransport",
                SendsDraftHeader: true,
                s_draft02Answer,
                "section 2, row 02"
            ),
            4 or 5 => new(
                WebTransportDraft.Draft04,
                [.. s_draft02Client, (DraftTestSupport.MaxSessionsDraft04, 1)],
                "webtransport",
                SendsDraftHeader: true,
                [.. s_draft02Answer, "0x2b603743=100"],
                "section 2, rows 04 and 05"
            ),
            6 => new(
                WebTransportDraft.Draft06,
                [.. s_draft02Client, (DraftTestSupport.MaxSessionsDraft06, 1)],
                "webtransport",
                SendsDraftHeader: false,
                [.. s_draft02Answer, "0x3c48d522=100"],
                "section 2, row 06 (no request header in the text)"
            ),
            >= 7 and <= 11 => new(
                WebTransportDraft.Draft07,
                s_draft07Client,
                "webtransport",
                SendsDraftHeader: false,
                s_draft07Answer,
                "section 2, rows 07 to 11"
            ),

            // A draft-12 peer also sends the flow-control settings; they are not answered (open point Q2-Q20), the session works
            12 => new(
                WebTransportDraft.Draft07,
                [.. s_draft07Client, .. s_flowControl],
                "webtransport",
                SendsDraftHeader: false,
                s_draft07Answer,
                "section 2, row 12 (flow-control settings not answered, Q2-Q20)"
            ),
            13 or 14 => new(
                WebTransportDraft.Draft13,
                s_draft13Client,
                "webtransport",
                SendsDraftHeader: false,
                s_draft13Answer,
                "section 2, rows 13 and 14"
            ),
            15 or 16 => new(
                WebTransportDraft.Draft15,
                [
                    (DraftTestSupport.EnabledDraft15, 1),
                    (DraftTestSupport.Datagram, 1),
                    .. s_flowControl,
                ],
                "webtransport-h3",
                SendsDraftHeader: false,
                LaterAnswer("0x2c7cf000=1"),
                "section 2, rows 15 and 16"
            ),
            17 => new(
                WebTransportDraft.Draft17,
                [
                    (DraftTestSupport.EnabledDraft17, 1),
                    (DraftTestSupport.Datagram, 1),
                    .. s_flowControl,
                ],
                "webtransport-h3",
                SendsDraftHeader: false,
                LaterAnswer("0x20b8933b=1"),
                "section 2, row 17"
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(draft)),
        };

    [Test]
    [Timeout(TimeoutMs)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    [Arguments(7)]
    [Arguments(8)]
    [Arguments(9)]
    [Arguments(10)]
    [Arguments(11)]
    [Arguments(12)]
    [Arguments(13)]
    [Arguments(14)]
    [Arguments(15)]
    [Arguments(16)]
    [Arguments(17)]
    public async Task TheListenerSpeaksTheDraftOfTheClient(
        int draft,
        CancellationToken cancellationToken
    )
    {
        Row row = For(draft);
        // A listener of the one line: the answer is that line's settings (the lines 15 and 17 are opt-in, and a listener with one answers
        // each peer after its SETTINGS)
        await using LoopbackWebTransport server = await LoopbackWebTransport.StartAsync(
            new WebTransportListenerOptions { Drafts = [row.Line] }
        );
        await using RawHttp3Client raw = await ListenerHardeningTests.ConnectAsync(
            server,
            cancellationToken
        );

        // The SETTINGS of the client, and the SETTINGS the listener answers with: the codepoints of this draft and no other
        await raw.SendSettingsAsync(
            DraftTestSupport.Payload(row.ClientSettings),
            cancellationToken
        );
        Http3Settings serverSettings = await raw.ReadServerSettingsAsync(cancellationToken)
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert
            .That(DraftTestSupport.Present(serverSettings))
            .IsEquivalentTo(row.ServerSettings)
            .Because($"draft {draft}, spec/draft-matrix.md {row.Cell}");
        await Assert
            .That(serverSettings.Get(Http3SettingsIdentifier.EnableConnectProtocol))
            .IsEqualTo(1);

        // The request of this draft, with an offered protocol (the matrix: honoured on every line the browsers send it on)
        QuicStream request = await raw.SendRequestAsync(
            DraftTestSupport.Request(row.Token, row.SendsDraftHeader, "\"proto-a\""),
            cancellationToken
        );
        WebTransportSessionRequest sessionRequest = await server
            .Listener.AcceptAsync(cancellationToken)
            .AsTask()
            .WaitAsync(LoopbackWebTransport.Timeout, cancellationToken);
        await Assert.That(sessionRequest.Draft).IsEqualTo(row.Line);
        await Assert.That(sessionRequest.Protocols).IsEquivalentTo(["proto-a"]);
        await using WebTransportSession session = await sessionRequest.AcceptAsync(
            "proto-a",
            cancellationToken: cancellationToken
        );
        await Assert.That(session.Draft).IsEqualTo(row.Line);

        // The response: 200, the chosen protocol, and the draft-02 header exactly when the request carried it
        List<QPackField> response = await RawHttp3Client.ReadResponseAsync(
            request,
            cancellationToken
        );
        await Assert.That(response.Single(field => field.Name == ":status").Value).IsEqualTo("200");
        await Assert
            .That(response.Single(field => field.Name == "wt-protocol").Value)
            .IsEqualTo("\"proto-a\"");
        string[] expectedReply = row.SendsDraftHeader ? ["draft02"] : [];
        await Assert
            .That(
                response
                    .Where(field => field.Name == "sec-webtransport-http3-draft")
                    .Select(field => field.Value)
                    .ToArray()
            )
            .IsEquivalentTo(expectedReply);

        // A bidirectional stream, a unidirectional stream and a datagram, each way
        await CaptureReplayTests.ExerciseSessionAsync(raw, request.Id, session, cancellationToken);
    }
}

// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenTransport.WebTransport.Http3;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.WebTransport.Tests;

/// <summary>
/// The table of draft lines (<see cref="WebTransportDraftProfiles"/>) against literal values written from
/// <c>spec/draft-matrix.md</c> section 2, and the detection and emission rules that are derived from it, without a connection.
/// </summary>
public sealed class DraftProfileTests
{
    private static Http3Settings Parse(params (long Id, long Value)[] entries) =>
        Http3Settings.Parse(DraftTestSupport.Payload(entries));

    private static string[] Names(IEnumerable<WebTransportDraftProfile> lines) =>
        [.. lines.Select(line => line.Draft.ToString())];

    [Test]
    [Arguments(0, null)]
    [Arguments(1, null)]
    [Arguments(2, WebTransportDraft.Draft02)]
    [Arguments(3, WebTransportDraft.Draft02)]
    [Arguments(4, WebTransportDraft.Draft04)]
    [Arguments(5, WebTransportDraft.Draft04)]
    [Arguments(6, WebTransportDraft.Draft06)]
    [Arguments(7, WebTransportDraft.Draft07)]
    [Arguments(8, WebTransportDraft.Draft07)]
    [Arguments(9, WebTransportDraft.Draft07)]
    [Arguments(10, WebTransportDraft.Draft07)]
    [Arguments(11, WebTransportDraft.Draft07)]
    [Arguments(12, WebTransportDraft.Draft07)]
    [Arguments(13, WebTransportDraft.Draft13)]
    [Arguments(14, WebTransportDraft.Draft13)]
    [Arguments(15, WebTransportDraft.Draft15)]
    [Arguments(16, WebTransportDraft.Draft15)]
    [Arguments(17, WebTransportDraft.Draft17)]
    [Arguments(18, null)]
    [Arguments(-3, null)]
    public async Task EveryDraftNumberOfTheMatrixIsOneLine(int number, WebTransportDraft? line)
    {
        await Assert.That(WebTransportDraftProfiles.ForDraftNumber(number)?.Draft).IsEqualTo(line);
    }

    [Test]
    public async Task TheLinesAreOrderedFromTheNewestAndCoverEachDraftOnce()
    {
        IReadOnlyList<WebTransportDraftProfile> all = WebTransportDraftProfiles.All;

        await Assert
            .That(Names(all))
            .IsEquivalentTo([
                "Draft17",
                "Draft15",
                "Draft13",
                "Draft07",
                "Draft06",
                "Draft04",
                "Draft02",
            ]);
        await Assert
            .That(
                all.Select(line => line.FirstDraft)
                    .SequenceEqual(all.Select(line => line.FirstDraft).OrderDescending())
            )
            .IsTrue();
        for (int draft = 2; draft <= 17; draft++)
        {
            await Assert
                .That(all.Count(line => line.FirstDraft <= draft && draft <= line.LastDraft))
                .IsEqualTo(1);
        }

        await Assert
            .That(
                WebTransportDraftProfiles.DefaultDrafts.SequenceEqual([
                    WebTransportDraft.Draft13,
                    WebTransportDraft.Draft07,
                    WebTransportDraft.Draft02,
                ])
            )
            .IsTrue();
        await Assert
            .That(WebTransportDraftProfiles.AnswersPerPeer(WebTransportDraftProfiles.All))
            .IsTrue();
        await Assert
            .That(
                WebTransportDraftProfiles.AnswersPerPeer(
                    WebTransportDraftProfiles.Resolve(
                        WebTransportDraftProfiles.DefaultDrafts,
                        "drafts"
                    )
                )
            )
            .IsFalse();
    }

    // Literal rows of matrix section 2: the announcing setting(s), the token and the request header rule
    [Test]
    [Arguments(WebTransportDraft.Draft02, "0x2b603742", "webtransport", "Required")]
    [Arguments(WebTransportDraft.Draft04, "0x2b603742,0x2b603743", "webtransport", "Required")]
    [Arguments(WebTransportDraft.Draft06, "0x2b603742,0x3c48d522", "webtransport", "Optional")]
    [Arguments(WebTransportDraft.Draft07, "0xc671706a", "webtransport", "Forbidden")]
    [Arguments(WebTransportDraft.Draft13, "0x14e9cd29", "webtransport", "Forbidden")]
    [Arguments(WebTransportDraft.Draft15, "0x2c7cf000", "webtransport-h3", "Forbidden")]
    [Arguments(WebTransportDraft.Draft17, "0x20b8933b", "webtransport-h3", "Forbidden")]
    public async Task ARowOfTheTableIsARowOfTheMatrix(
        WebTransportDraft draft,
        string settings,
        string token,
        string header
    )
    {
        ArgumentNullException.ThrowIfNull(settings);
        WebTransportDraftProfile line = WebTransportDraftProfiles.All.Single(l => l.Draft == draft);

        await Assert
            .That(line.Settings.Select(setting => $"0x{setting.Identifier:x}"))
            .IsEquivalentTo(settings.Split(','));
        await Assert.That(line.ProtocolToken).IsEqualTo(token);
        await Assert.That(line.RequestHeader.ToString()).IsEqualTo(header);

        // Datagram settings: either codepoint up to draft 06, 0x33 from draft 07 (matrix section 2, column "Datagram setting")
        string[] datagram = draft <= WebTransportDraft.Draft06 ? ["0x33", "0xffd277"] : ["0x33"];
        await Assert
            .That(line.DatagramSettings.Select(identifier => $"0x{identifier:x}"))
            .IsEquivalentTo(datagram);
        await Assert.That(line.FlowControl).IsEqualTo(draft >= WebTransportDraft.Draft15);
        await Assert.That(line.SingleSession).IsEqualTo(draft == WebTransportDraft.Draft13);
        await Assert
            .That(line.RequiresConnectProtocol)
            .IsEqualTo(draft >= WebTransportDraft.Draft07);
    }

    // ---- what a peer announces ----

    [Test]
    public async Task APeerAnnouncesTheLinesWhoseSettingsItSent()
    {
        Http3Settings safari = Parse(
            (0x1, 16383),
            (0x7, 100),
            (0x33, 1),
            (0x1f * 5 + 0x21, 7), // GREASE
            (0x14e9cd29, 1),
            (0xc671706a, 1),
            (0x2b61, 8388608),
            (0x2b64, 100),
            (0x2b65, 100)
        );
        Http3Settings chrome = Parse((0x1, 65536), (0x33, 1), (0xffd277, 1), (0x2b603742, 1));
        Http3Settings wtransport = Parse(
            (0x2b603742, 1),
            (0x33, 1),
            (0x1, 0),
            (0xc671706a, 1),
            (0x8, 1),
            (0x7, 0)
        );

        await Assert
            .That(Names(WebTransportDraftProfiles.Announced(safari, WebTransportDraftProfiles.All)))
            .IsEquivalentTo(["Draft13", "Draft07"]);
        await Assert
            .That(Names(WebTransportDraftProfiles.Announced(chrome, WebTransportDraftProfiles.All)))
            .IsEquivalentTo(["Draft02"]);
        await Assert
            .That(
                Names(
                    WebTransportDraftProfiles.Announced(wtransport, WebTransportDraftProfiles.All)
                )
            )
            .IsEquivalentTo(["Draft07", "Draft02"]);
    }

    [Test]
    public async Task ALineThatIsMissingAPartIsNotAnnounced()
    {
        // 0x2b603743 needs 0x2b603742; the enable setting needs a datagram setting; a limit of 0 is no sessions; a Boolean of 0 is off
        (string Name, Http3Settings Settings)[] cases =
        [
            ("max sessions of draft 04 alone", Parse((0x2b603743, 1), (0x33, 1))),
            ("enable alone", Parse((0x2b603742, 1))),
            ("limit 0", Parse((0xc671706a, 0), (0x33, 1))),
            ("Boolean 0", Parse((0x20b8933b, 0), (0x33, 1))),
            ("draft datagram codepoint on a later line", Parse((0xc671706a, 1), (0xffd277, 1))),
            ("datagram 0", Parse((0x14e9cd29, 1), (0x33, 0))),
            ("nothing", Parse()),
        ];
        foreach ((string name, Http3Settings settings) in cases)
        {
            await Assert
                .That(WebTransportDraftProfiles.Announced(settings, WebTransportDraftProfiles.All))
                .IsEmpty()
                .Because(name);
        }
    }

    [Test]
    public async Task TheDraft04AndDraft06CompanionsMakeTheHigherLine()
    {
        Http3Settings draft04 = Parse((0x2b603742, 1), (0x2b603743, 5), (0x33, 1));
        Http3Settings draft06 = Parse((0x2b603742, 1), (0x3c48d522, 5), (0xffd277, 1));

        await Assert
            .That(
                Names(WebTransportDraftProfiles.Announced(draft04, WebTransportDraftProfiles.All))
            )
            .IsEquivalentTo(["Draft04", "Draft02"]);
        await Assert
            .That(
                Names(WebTransportDraftProfiles.Announced(draft06, WebTransportDraftProfiles.All))
            )
            .IsEquivalentTo(["Draft06", "Draft02"]);
    }

    [Test]
    public async Task OnlyTheLinesOfTheListAreAnnouncedAndTheirOrderIsKept()
    {
        Http3Settings both = Parse((0x2b603742, 1), (0xc671706a, 1), (0x33, 1));
        WebTransportDraftProfile[] lines = WebTransportDraftProfiles.Resolve(
            [WebTransportDraft.Draft02, WebTransportDraft.Draft07],
            "drafts"
        );

        await Assert
            .That(Names(WebTransportDraftProfiles.Announced(both, lines)))
            .IsEquivalentTo(["Draft02", "Draft07"]);
        await Assert
            .That(Names(WebTransportDraftProfiles.Announced(both, [lines[1]])))
            .IsEquivalentTo(["Draft07"]);
    }

    // ---- the request chooses ----

    [Test]
    public async Task TheRequestPicksTheFirstAnnouncedLineWhoseShapeItHas()
    {
        IReadOnlyList<WebTransportDraftProfile> both = WebTransportDraftProfiles.Announced(
            Parse((0x2b603742, 1), (0xc671706a, 1), (0x33, 1)),
            WebTransportDraftProfiles.All
        );

        await Assert
            .That(
                WebTransportDraftProfiles.Select(both, "webtransport", hasDraftHeader: true)?.Draft
            )
            .IsEqualTo(WebTransportDraft.Draft02);
        await Assert
            .That(
                WebTransportDraftProfiles.Select(both, "webtransport", hasDraftHeader: false)?.Draft
            )
            .IsEqualTo(WebTransportDraft.Draft07);
        await Assert
            .That(WebTransportDraftProfiles.Select(both, "webtransport-h3", hasDraftHeader: false))
            .IsNull();
        await Assert
            .That(WebTransportDraftProfiles.Select([], "webtransport", hasDraftHeader: false))
            .IsNull();
    }

    [Test]
    public async Task TheOptionalHeaderOfDraft06FitsBothWays()
    {
        IReadOnlyList<WebTransportDraftProfile> draft06 = WebTransportDraftProfiles.Resolve(
            [WebTransportDraft.Draft06],
            "drafts"
        );

        await Assert
            .That(WebTransportDraftProfiles.Select(draft06, "webtransport", true))
            .IsNotNull();
        await Assert
            .That(WebTransportDraftProfiles.Select(draft06, "webtransport", false))
            .IsNotNull();
    }

    // ---- what this endpoint sends ----

    private static string[] Sent(IReadOnlyList<WebTransportDraftProfile> lines, int limit)
    {
        byte[] frame = WebTransportDraftProfiles.EncodeSettings(
            Http3Connection.MaxFieldSectionSize,
            lines,
            limit
        );
        VariableLengthInteger.TryRead(frame, out _, out int typeLength);
        VariableLengthInteger.TryRead(
            frame.AsSpan(typeLength),
            out long length,
            out int lengthLength
        );
        ReadOnlySpan<byte> payload = frame.AsSpan(typeLength + lengthLength, (int)length);
        List<string> entries = [];
        while (!payload.IsEmpty)
        {
            VariableLengthInteger.TryRead(payload, out long id, out int idLength);
            VariableLengthInteger.TryRead(payload[idLength..], out long value, out int valueLength);
            entries.Add($"0x{id:x}={value}");
            payload = payload[(idLength + valueLength)..];
        }

        return [.. entries];
    }

    [Test]
    public async Task TheBaseIsSentForNoLine()
    {
        await Assert.That(Sent([], 100)).IsEquivalentTo(["0x6=65536", "0x8=1"]);
    }

    [Test]
    public async Task EachLineSendsItsOwnSettingsAndTheDatagramSettingsItNeeds()
    {
        string[] baseEntries = ["0x6=65536", "0x8=1"];
        (WebTransportDraft Draft, string[] Entries)[] cases =
        [
            (WebTransportDraft.Draft02, ["0x33=1", "0xffd277=1", "0x2b603742=1"]),
            (WebTransportDraft.Draft04, ["0x33=1", "0xffd277=1", "0x2b603742=1", "0x2b603743=7"]),
            (WebTransportDraft.Draft06, ["0x33=1", "0xffd277=1", "0x2b603742=1", "0x3c48d522=7"]),
            (WebTransportDraft.Draft07, ["0x33=1", "0xc671706a=7"]),
            (WebTransportDraft.Draft13, ["0x33=1", "0x14e9cd29=7"]),
            (
                WebTransportDraft.Draft15,
                [
                    "0x33=1",
                    "0x2c7cf000=1",
                    "0x2b61=4611686018427387903",
                    "0x2b64=1152921504606846976",
                    "0x2b65=1152921504606846976",
                ]
            ),
            (
                WebTransportDraft.Draft17,
                [
                    "0x33=1",
                    "0x20b8933b=1",
                    "0x2b61=4611686018427387903",
                    "0x2b64=1152921504606846976",
                    "0x2b65=1152921504606846976",
                ]
            ),
        ];
        foreach ((WebTransportDraft draft, string[] entries) in cases)
        {
            await Assert
                .That(Sent(WebTransportDraftProfiles.Resolve([draft], "drafts"), 7))
                .IsEquivalentTo([.. baseEntries, .. entries])
                .Because(draft.ToString());
        }
    }

    [Test]
    public async Task SeveralLinesShareTheirSettingsOnce()
    {
        // Draft 02 and draft 06 both announce 0x2b603742: it is sent once, and so is the datagram setting
        await Assert
            .That(
                Sent(
                    WebTransportDraftProfiles.Resolve(
                        [WebTransportDraft.Draft06, WebTransportDraft.Draft02],
                        "drafts"
                    ),
                    3
                )
            )
            .IsEquivalentTo([
                "0x6=65536",
                "0x8=1",
                "0x33=1",
                "0xffd277=1",
                "0x2b603742=1",
                "0x3c48d522=3",
            ]);

        // The newest line adds the flow-control settings; no line before draft 15 does
        await Assert
            .That(
                Sent(
                    WebTransportDraftProfiles.Resolve(
                        [WebTransportDraft.Draft07, WebTransportDraft.Draft17],
                        "drafts"
                    ),
                    3
                )
            )
            .IsEquivalentTo([
                "0x6=65536",
                "0x8=1",
                "0x33=1",
                "0xc671706a=3",
                "0x20b8933b=1",
                "0x2b61=4611686018427387903",
                "0x2b64=1152921504606846976",
                "0x2b65=1152921504606846976",
            ]);
    }

    [Test]
    public async Task TheSessionLimitIsOneForTheLineWhoseFlowControlIsNotImplemented()
    {
        IReadOnlyList<WebTransportDraftProfile> safari = WebTransportDraftProfiles.Announced(
            Parse((0xc671706a, 1), (0x14e9cd29, 1), (0x33, 1)),
            WebTransportDraftProfiles.All
        );
        IReadOnlyList<WebTransportDraftProfile> draft07 = WebTransportDraftProfiles.Announced(
            Parse((0xc671706a, 1), (0x33, 1)),
            WebTransportDraftProfiles.All
        );

        await Assert.That(WebTransportDraftProfiles.SessionLimit(safari, 100)).IsEqualTo(1);
        await Assert.That(WebTransportDraftProfiles.SessionLimit(draft07, 100)).IsEqualTo(100);
        await Assert.That(WebTransportDraftProfiles.SessionLimit([], 100)).IsEqualTo(100);

        // Safari gets the pair that the capture shows it accepts: 1 and 1
        await Assert
            .That(Sent(safari, WebTransportDraftProfiles.SessionLimit(safari, 100)))
            .IsEquivalentTo(["0x6=65536", "0x8=1", "0x33=1", "0xc671706a=1", "0x14e9cd29=1"]);
    }

    [Test]
    public async Task TheSettingsAreParsedBackAsTheyWereSent()
    {
        foreach (WebTransportDraftProfile line in WebTransportDraftProfiles.All)
        {
            byte[] frame = WebTransportDraftProfiles.EncodeSettings(
                Http3Connection.MaxFieldSectionSize,
                [line],
                100
            );
            VariableLengthInteger.TryRead(frame, out _, out int typeLength);
            VariableLengthInteger.TryRead(
                frame.AsSpan(typeLength),
                out long length,
                out int lengthLength
            );
            Http3Settings parsed = Http3Settings.Parse(
                frame.AsSpan(typeLength + lengthLength, (int)length)
            );

            // A peer of the same line reads what this endpoint sent as an announcement of the line
            await Assert.That(line.IsAnnouncedBy(parsed)).IsTrue().Because(line.Draft.ToString());
        }
    }

    // ---- the options ----

    [Test]
    public async Task TheDraftsOptionIsResolvedInTheOrderGiven()
    {
        WebTransportDraftProfile[] lines = WebTransportDraftProfiles.Resolve(
            [WebTransportDraft.Draft13, WebTransportDraft.Draft02],
            "drafts"
        );

        await Assert.That(Names(lines)).IsEquivalentTo(["Draft13", "Draft02"]);
        await Assert.That(lines[0].Draft).IsEqualTo(WebTransportDraft.Draft13);
        await Assert
            .That(() => WebTransportDraftProfiles.Resolve(null, "drafts"))
            .Throws<ArgumentNullException>();
        await Assert
            .That(() => WebTransportDraftProfiles.Resolve([], "drafts"))
            .Throws<ArgumentException>();
        await Assert
            .That(() => WebTransportDraftProfiles.Resolve([(WebTransportDraft)42], "drafts"))
            .Throws<ArgumentException>();
        await Assert
            .That(() =>
                WebTransportDraftProfiles.Resolve(
                    [WebTransportDraft.Draft17, WebTransportDraft.Draft17],
                    "drafts"
                )
            )
            .Throws<ArgumentException>();
    }
}

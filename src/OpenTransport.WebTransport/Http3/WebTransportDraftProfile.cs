// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.WebTransport.Http3;

// Whether a CONNECT request of a line carries the request header sec-webtransport-http3-draft02: 1
internal enum DraftHeaderRule
{
    Forbidden,
    Optional,
    Required,
}

// A setting that announces a line: a Boolean (value 1) or a limit on the sessions of the connection (value above 0, and the value
// this endpoint sends is its own limit)
internal readonly record struct DraftSetting(long Identifier, bool IsSessionLimit);

// One line of spec/draft-matrix.md section 2: the drafts that put the same bytes on the wire. Everything this layer does for a draft
// (what a peer announces, what this endpoint sends, the shape of the request and of the response) is read from these rows.
internal sealed record WebTransportDraftProfile(
    WebTransportDraft Draft,
    int FirstDraft,
    int LastDraft,
    // Every one of them must be in the SETTINGS of a peer for the peer to speak the line
    IReadOnlyList<DraftSetting> Settings,
    // The peer must send one of them with the value 1; this endpoint sends all of them
    IReadOnlyList<long> DatagramSettings,
    string ProtocolToken,
    DraftHeaderRule RequestHeader,
    // A value of 1 means one session and no flow control (draft 13): the session limit of the connection is 1
    bool SingleSession,
    // The initial flow-control settings are sent (drafts 15 and later). This implementation does not hold its sends to the limits a
    // peer announces and has no reset_stream_at (open points Q2-Q20, Q2-Q21), so these lines are never in the default list.
    bool FlowControl,
    // A client asks the server for SETTINGS_ENABLE_CONNECT_PROTOCOL (0x8) before it sends this line's request. The draft-02 text
    // implies extended CONNECT, and Chrome connects to a server without it (matrix section 4, `no-connect-protocol`), so the lines
    // up to 06 do not ask for it; Firefox and drafts 07 and later do.
    bool RequiresConnectProtocol
)
{
    // The SETTINGS of a peer say that it speaks this line: the settings of the line, with acceptable values, and a datagram setting
    public bool IsAnnouncedBy(Http3Settings settings)
    {
        foreach (var setting in Settings)
        {
            var value = settings.Get(setting.Identifier);
            if (setting.IsSessionLimit ? value is not > 0 : value != 1)
                return false;
        }

        foreach (var identifier in DatagramSettings)
        {
            if (settings.Get(identifier) == 1)
                return true;
        }

        return false;
    }

    // The request is a request of this line: its CONNECT token, and its draft header as the line wants it
    public bool Fits(string? protocolToken, bool hasDraftHeader) =>
        protocolToken == ProtocolToken
        && RequestHeader switch
        {
            DraftHeaderRule.Required => hasDraftHeader,
            DraftHeaderRule.Forbidden => !hasDraftHeader,
            _ => true,
        };
}

internal static class WebTransportDraftProfiles
{
    // The request header of the draft-02 line, and the response header that answers it (matrix section 2, row 02)
    public const string RequestHeaderName = "sec-webtransport-http3-draft02";
    public const string RequestHeaderValue = "1";
    public const string ResponseHeaderName = "sec-webtransport-http3-draft";
    public const string ResponseHeaderValue = "draft02";

    // The initial limits of the 15 and 17 lines: the largest the drafts allow (streams 2^60, data 2^62-1). A smaller number is a
    // total that only the flow-control capsules would raise, and they are not sent (open point Q2-Q20); QUIC and
    // MaxStreamsPerSession bound what a peer holds.
    private const long InitialMaxStreams = 1L << 60;
    private const long InitialMaxData = VariableLengthInteger.MaxValue;

    private static readonly long[] s_datagramSettingsDraft02 =
    [
        Http3SettingsIdentifier.H3Datagram,
        Http3SettingsIdentifier.H3DatagramDraft04,
    ];

    private static readonly long[] s_datagramSettings = [Http3SettingsIdentifier.H3Datagram];

    private static readonly DraftSetting s_enableWebTransport = new(
        Http3SettingsIdentifier.EnableWebTransport,
        IsSessionLimit: false
    );

    // The lines, the highest first: that is the default order of preference
    public static IReadOnlyList<WebTransportDraftProfile> All { get; } =
    [
        new(
            WebTransportDraft.Draft17,
            17,
            17,
            [new(Http3SettingsIdentifier.WebTransportEnabledDraft17, IsSessionLimit: false)],
            s_datagramSettings,
            "webtransport-h3",
            DraftHeaderRule.Forbidden,
            SingleSession: false,
            FlowControl: true,
            RequiresConnectProtocol: true
        ),
        new(
            WebTransportDraft.Draft15,
            15,
            16,
            [new(Http3SettingsIdentifier.WebTransportEnabledDraft15, IsSessionLimit: false)],
            s_datagramSettings,
            "webtransport-h3",
            DraftHeaderRule.Forbidden,
            SingleSession: false,
            FlowControl: true,
            RequiresConnectProtocol: true
        ),
        new(
            WebTransportDraft.Draft13,
            13,
            14,
            [new(Http3SettingsIdentifier.WebTransportMaxSessions, IsSessionLimit: true)],
            s_datagramSettings,
            "webtransport",
            DraftHeaderRule.Forbidden,
            SingleSession: true,
            FlowControl: false,
            RequiresConnectProtocol: true
        ),
        new(
            WebTransportDraft.Draft07,
            7,
            12,
            [new(Http3SettingsIdentifier.WebTransportMaxSessionsDraft07, IsSessionLimit: true)],
            s_datagramSettings,
            "webtransport",
            DraftHeaderRule.Forbidden,
            SingleSession: false,
            FlowControl: false,
            RequiresConnectProtocol: true
        ),
        new(
            WebTransportDraft.Draft06,
            6,
            6,
            [
                s_enableWebTransport,
                new(Http3SettingsIdentifier.WebTransportMaxSessionsDraft06, IsSessionLimit: true),
            ],
            s_datagramSettingsDraft02,
            "webtransport",
            DraftHeaderRule.Optional,
            SingleSession: false,
            FlowControl: false,
            RequiresConnectProtocol: false
        ),
        new(
            WebTransportDraft.Draft04,
            4,
            5,
            [
                s_enableWebTransport,
                new(Http3SettingsIdentifier.WebTransportMaxSessionsDraft04, IsSessionLimit: true),
            ],
            s_datagramSettingsDraft02,
            "webtransport",
            DraftHeaderRule.Required,
            SingleSession: false,
            FlowControl: false,
            RequiresConnectProtocol: false
        ),
        new(
            WebTransportDraft.Draft02,
            2,
            3,
            [s_enableWebTransport],
            s_datagramSettingsDraft02,
            "webtransport",
            DraftHeaderRule.Required,
            SingleSession: false,
            FlowControl: false,
            RequiresConnectProtocol: false
        ),
    ];

    // The default of the Drafts option: the lines this implementation supports fully or honestly and whose codepoints a capture of a
    // real client covers, the newest first. The 15 and 17 lines (flow-control settings, no reset_stream_at) are opt-in, and so are the
    // 04 and 06 lines: `0x2b603743` and `0x3c48d522` are in no capture of any client, and no captured browser speaks them (open point
    // Q2-Q25). Draft 13 is sent with the value 1, which means no flow control.
    public static IReadOnlyList<WebTransportDraft> DefaultDrafts { get; } =
    [WebTransportDraft.Draft13, WebTransportDraft.Draft07, WebTransportDraft.Draft02];

    // A listener whose lines need no flow-control settings sends one SETTINGS frame at once, the union of its lines, as RFC 9114
    // section 7.2.4.2 asks. A listener with such a line answers each peer after the peer's SETTINGS (open point Q2-Q25).
    public static bool AnswersPerPeer(IReadOnlyList<WebTransportDraftProfile> lines) =>
        lines.Any(line => line.FlowControl);

    public static WebTransportDraftProfile? ForDraftNumber(int draftNumber) =>
        All.FirstOrDefault(profile =>
            draftNumber >= profile.FirstDraft && draftNumber <= profile.LastDraft
        );

    // The Drafts option as lines, in the order the caller gave them (the order of preference); refused when it is null, empty,
    // names a draft that is not a line or names one twice
    public static WebTransportDraftProfile[] Resolve(
        IReadOnlyList<WebTransportDraft>? drafts,
        string parameterName
    )
    {
        ArgumentNullException.ThrowIfNull(drafts, parameterName);
        if (drafts.Count == 0)
            throw new ArgumentException("At least one draft is needed.", parameterName);

        var lines = new WebTransportDraftProfile[drafts.Count];
        for (var i = 0; i < lines.Length; i++)
        {
            var draft = drafts[i];
            lines[i] =
                All.FirstOrDefault(profile => profile.Draft == draft)
                ?? throw new ArgumentException(
                    $"{draft} is not a WebTransport draft this library speaks.",
                    parameterName
                );
            for (var j = 0; j < i; j++)
            {
                if (lines[j].Draft == draft)
                    throw new ArgumentException(
                        $"{draft} is listed more than once.",
                        parameterName
                    );
            }
        }

        return lines;
    }

    // The lines of `supported` (in its order) that the SETTINGS of a peer announce
    public static WebTransportDraftProfile[] Announced(
        Http3Settings peer,
        IReadOnlyList<WebTransportDraftProfile> supported
    ) => [.. supported.Where(profile => profile.IsAnnouncedBy(peer))];

    // The line a request speaks: the first announced line, in the order of preference, whose request shape the request has; null when
    // none does (the peer announced nothing this endpoint speaks, or the request is of another line than its SETTINGS)
    public static WebTransportDraftProfile? Select(
        IReadOnlyList<WebTransportDraftProfile> announced,
        string? protocolToken,
        bool hasDraftHeader
    ) => announced.FirstOrDefault(profile => profile.Fits(protocolToken, hasDraftHeader));

    // The number of sessions the connection allows, which is also the value sent for the lines that carry one: the limit of the
    // endpoint, and 1 when a line is spoken whose flow control is not implemented (a value of 1 switches it off, matrix section 2)
    public static int SessionLimit(
        IReadOnlyList<WebTransportDraftProfile> announced,
        int maxSessions
    ) => announced.Any(profile => profile.SingleSession) ? 1 : maxSessions;

    // The SETTINGS frame of this endpoint for these lines: the base, the datagram settings the lines need, the settings of each line
    // (ascending draft order, an identifier once) and the initial flow-control limits when a line asks for them
    public static byte[] EncodeSettings(
        int maxFieldSectionSize,
        IReadOnlyList<WebTransportDraftProfile> lines,
        int sessionLimit
    )
    {
        List<KeyValuePair<long, long>> entries =
        [
            new(Http3SettingsIdentifier.MaxFieldSectionSize, maxFieldSectionSize),
            new(Http3SettingsIdentifier.EnableConnectProtocol, 1),
        ];
        var sent = new HashSet<long>();
        void Add(long identifier, long value)
        {
            if (sent.Add(identifier))
                entries.Add(new(identifier, value));
        }

        // The union of the datagram settings of the lines, in the order of s_datagramSettingsDraft02
        foreach (var identifier in s_datagramSettingsDraft02)
        {
            if (lines.Any(line => line.DatagramSettings.Contains(identifier)))
                Add(identifier, 1);
        }

        for (var i = All.Count - 1; i >= 0; i--)
        {
            var all = All[i];
            if (!lines.Any(line => line.Draft == all.Draft))
                continue;

            foreach (var setting in all.Settings)
            {
                Add(setting.Identifier, setting.IsSessionLimit ? sessionLimit : 1);
            }
        }

        if (lines.Any(line => line.FlowControl))
        {
            Add(Http3SettingsIdentifier.WebTransportInitialMaxData, InitialMaxData);
            Add(Http3SettingsIdentifier.WebTransportInitialMaxStreamsUni, InitialMaxStreams);
            Add(Http3SettingsIdentifier.WebTransportInitialMaxStreamsBidi, InitialMaxStreams);
        }

        return Http3Settings.Encode(entries);
    }
}

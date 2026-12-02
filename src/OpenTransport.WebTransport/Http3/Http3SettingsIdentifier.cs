// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/Http3SettingsIdentifier.cs.
// See THIRD-PARTY-NOTICES.md.
namespace OpenTransport.WebTransport.Http3;

// The identifiers of the SETTINGS frame
internal static class Http3SettingsIdentifier
{
    public const long QPackMaxTableCapacity = 0x01;
    public const long MaxFieldSectionSize = 0x06;
    public const long QPackBlockedStreams = 0x07;

    // RFC 8441 and RFC 9220
    public const long EnableConnectProtocol = 0x08;

    // RFC 9297, and the value of draft-ietf-masque-h3-datagram-04 that older implementations use
    public const long H3Datagram = 0x33;
    public const long H3DatagramDraft04 = 0xFFD277;

    // draft-ietf-webtrans-http3: SETTINGS_ENABLE_WEBTRANSPORT (drafts 02 to 06), SETTINGS_MAX_WEBTRANSPORT_SESSIONS (drafts 04 and
    // 05), WEBTRANSPORT_MAX_SESSIONS (draft 06), SETTINGS_WEBTRANSPORT_MAX_SESSIONS (drafts 07 to 12), SETTINGS_WT_MAX_SESSIONS
    // (drafts 13 and 14), SETTINGS_WT_ENABLED (drafts 15 and 16, and 17 with its own codepoint)
    public const long EnableWebTransport = 0x2B603742;
    public const long WebTransportMaxSessionsDraft04 = 0x2B603743;
    public const long WebTransportMaxSessionsDraft06 = 0x3C48D522;
    public const long WebTransportMaxSessionsDraft07 = 0xC671706A;
    public const long WebTransportMaxSessions = 0x14E9CD29;
    public const long WebTransportEnabledDraft15 = 0x2C7CF000;
    public const long WebTransportEnabledDraft17 = 0x20B8933B;

    // The initial flow-control limits of drafts 12 and later (SETTINGS_WT_INITIAL_MAX_DATA, ..._STREAMS_UNI, ..._STREAMS_BIDI)
    public const long WebTransportInitialMaxData = 0x2B61;
    public const long WebTransportInitialMaxStreamsUni = 0x2B64;
    public const long WebTransportInitialMaxStreamsBidi = 0x2B65;

    // The settings whose value is 0 or 1 (RFC 9220 section 3, RFC 9297 section 2.1.1, the WebTransport drafts): any other value is
    // H3_SETTINGS_ERROR
    public static bool IsBoolean(long identifier) =>
        identifier
            is EnableConnectProtocol
                or H3Datagram
                or H3DatagramDraft04
                or EnableWebTransport
                or WebTransportEnabledDraft15
                or WebTransportEnabledDraft17;

    // HTTP/2 settings that are reserved in HTTP/3: receiving one is a connection error (RFC 9114, section 7.2.4.1)
    public static bool IsReservedHttp2Setting(long identifier) =>
        identifier is 0x00 or 0x02 or 0x03 or 0x04 or 0x05;
}

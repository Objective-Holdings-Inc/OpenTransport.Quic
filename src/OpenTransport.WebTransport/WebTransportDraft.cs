// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.WebTransport;

/// <summary>
/// A WebTransport over HTTP/3 draft line: the drafts of the IETF WebTransport working group that put the same bytes on the wire. A
/// handshake cannot tell the drafts of one line apart, so the library names the line by its first draft; the same value is used to
/// choose the drafts to speak (<see cref="WebTransportClientOptions.Drafts"/>, <see cref="WebTransportListenerOptions.Drafts"/>) and to
/// report the draft a session speaks (<see cref="WebTransportSession.Draft"/>). The numeric values are not the draft numbers and may change.
/// </summary>
public enum WebTransportDraft
{
    /// <summary>Drafts 02 and 03: <c>SETTINGS_ENABLE_WEBTRANSPORT</c> (<c>0x2b603742</c>) and the request header <c>sec-webtransport-http3-draft02</c>. Chrome and Firefox speak this line.</summary>
    Draft02,

    /// <summary>Drafts 04 and 05: the draft-02 line plus <c>SETTINGS_MAX_WEBTRANSPORT_SESSIONS</c> (<c>0x2b603743</c>). Opt-in: that codepoint is in no capture of any client and no captured browser speaks this line.</summary>
    Draft04,

    /// <summary>Draft 06: the draft-02 line plus <c>WEBTRANSPORT_MAX_SESSIONS</c> (<c>0x3c48d522</c>); the request header is optional. Opt-in, like <see cref="Draft04"/> (<c>0x3c48d522</c> is in no capture of any client).</summary>
    Draft06,

    /// <summary>Drafts 07 to 12: <c>SETTINGS_WEBTRANSPORT_MAX_SESSIONS</c> (<c>0xc671706a</c>), no request header. Safari 27.2 announces this line together with <see cref="Draft13"/> and refuses a server that does not send <c>0xc671706a</c>, so its behaviour is this line's; the library reports such a peer as <see cref="Draft13"/>, the higher line whose request is identical.</summary>
    Draft07,

    /// <summary>Drafts 13 and 14: <c>SETTINGS_WT_MAX_SESSIONS</c> (<c>0x14e9cd29</c>), a limit of one session and no flow control. A connection whose peer announces this line is held to one session, whatever line each session speaks.</summary>
    Draft13,

    /// <summary>Drafts 15 and 16: <c>SETTINGS_WT_ENABLED</c> (<c>0x2c7cf000</c>), the CONNECT token <c>webtransport-h3</c> and the initial flow-control settings. Opt-in: the default lists leave it out, because this library does not hold its sends and stream opens to the limits a peer announces (open point Q2-Q20) and sends no <c>reset_stream_at</c> transport parameter (Q2-Q21).</summary>
    Draft15,

    /// <summary>Draft 17: <c>SETTINGS_WT_ENABLED</c> (<c>0x20b8933b</c>), the CONNECT token <c>webtransport-h3</c> and the initial flow-control settings. Opt-in, with the gaps of <see cref="Draft15"/>.</summary>
    Draft17,
}

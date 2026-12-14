// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTransport.WebTransport.Http3;

namespace OpenTransport.WebTransport.Tests;

/// <summary>Builders for the draft tests: the bytes of a SETTINGS frame and of a CONNECT request, written from the matrix and not from the library's own table.</summary>
internal static class DraftTestSupport
{
    /// <summary>The payload of a SETTINGS frame with exactly these entries, in this order.</summary>
    internal static byte[] Payload(params (long Id, long Value)[] entries)
    {
        List<byte> bytes = [];
        foreach ((long id, long value) in entries)
        {
            VariableLengthInteger.Write(bytes, id);
            VariableLengthInteger.Write(bytes, value);
        }

        return [.. bytes];
    }

    /// <summary>The fields of a CONNECT request of a client: the token, optionally the draft-02 header and the offered protocols.</summary>
    internal static List<QPackField> Request(
        string token,
        bool draftHeader,
        string? offeredProtocols = null
    )
    {
        List<QPackField> fields =
        [
            new(":method", "CONNECT"),
            new(":protocol", token),
            new(":scheme", "https"),
            new(":authority", "localhost"),
            new(":path", "/matrix"),
        ];
        if (draftHeader)
        {
            fields.Add(new("sec-webtransport-http3-draft02", "1"));
        }

        if (offeredProtocols is not null)
        {
            fields.Add(new("wt-available-protocols", offeredProtocols));
        }

        return fields;
    }

    /// <summary>The identifiers (and values) of the datagram and WebTransport settings of a SETTINGS frame, as "0xid=value".</summary>
    internal static string[] Present(Http3Settings settings) =>
        [
            .. s_webTransportSettings
                .Where(identifier => settings.Get(identifier) is not null)
                .Select(identifier => $"0x{identifier:x}={settings.Get(identifier)}"),
        ];

    private static readonly long[] s_webTransportSettings =
    [
        Http3SettingsIdentifier.H3Datagram,
        Http3SettingsIdentifier.H3DatagramDraft04,
        Http3SettingsIdentifier.EnableWebTransport,
        Http3SettingsIdentifier.WebTransportMaxSessionsDraft04,
        Http3SettingsIdentifier.WebTransportMaxSessionsDraft06,
        Http3SettingsIdentifier.WebTransportMaxSessionsDraft07,
        Http3SettingsIdentifier.WebTransportMaxSessions,
        Http3SettingsIdentifier.WebTransportEnabledDraft15,
        Http3SettingsIdentifier.WebTransportEnabledDraft17,
        Http3SettingsIdentifier.WebTransportInitialMaxData,
        Http3SettingsIdentifier.WebTransportInitialMaxStreamsUni,
        Http3SettingsIdentifier.WebTransportInitialMaxStreamsBidi,
    ];

    // Setting identifiers of the matrix, written as numbers so that a wrong constant in the library cannot hide a wrong table row
    internal const long Datagram = 0x33;
    internal const long DatagramDraft = 0xffd277;
    internal const long ConnectProtocol = 0x8;
    internal const long EnableDraft02 = 0x2b603742;
    internal const long MaxSessionsDraft04 = 0x2b603743;
    internal const long MaxSessionsDraft06 = 0x3c48d522;
    internal const long MaxSessionsDraft07 = 0xc671706a;
    internal const long MaxSessionsDraft13 = 0x14e9cd29;
    internal const long EnabledDraft15 = 0x2c7cf000;
    internal const long EnabledDraft17 = 0x20b8933b;
    internal const long InitialMaxData = 0x2b61;
    internal const long InitialMaxStreamsUni = 0x2b64;
    internal const long InitialMaxStreamsBidi = 0x2b65;
}

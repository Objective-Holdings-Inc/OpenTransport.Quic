// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
using System;
using System.Globalization;
using System.Text;

namespace OpenTransport.WebTransport.BrowserInterop;

/// <summary>
/// What the server prints of a peer. Any client can reach the server, and a close reason, an exception message or a header of a
/// response can hold an escape sequence that a terminal would execute (title, clipboard), or characters that print nothing or
/// reorder the rest of the line (issue OpenTransport.Quic-archive#10). Everything of a peer goes through here.
/// </summary>
internal static class LogText
{
    /// <summary>The most characters of one escaped value that are printed.</summary>
    internal const int MaxValueLength = 256;

    /// <summary>
    /// Escapes the control characters (below 0x20, 0x7F to 0x9F) as <c>\xNN</c>, the line and paragraph separators and the
    /// invisible format characters (Unicode category Cf: the bidirectional controls U+202A to U+202E and U+2066 to U+2069, the
    /// marks U+200E, U+200F and U+061C, the zero width characters, U+FEFF, the tag characters) as <c>\uNNNN</c> or
    /// <c>\UNNNNNNNN</c>, and a backslash as <c>\\</c>, so a peer cannot write text that reads as an escape.
    /// </summary>
    internal static string Escape(string? text) => Build(text, int.MaxValue);

    /// <summary>The value of a peer for a log line: escaped, and cut at <see cref="MaxValueLength"/> characters.</summary>
    internal static string Value(string? text) => Build(text, MaxValueLength);

    private static string Build(string? text, int limit)
    {
        if (text is null)
        {
            return "-";
        }

        var builder = new StringBuilder(Math.Min(text.Length, limit));
        bool cut = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            string piece = rune.Value switch
            {
                '\\' => "\\\\",
                < 0x20 or (>= 0x7F and <= 0x9F) => string.Create(
                    CultureInfo.InvariantCulture,
                    $"\\x{rune.Value:x2}"
                ),
                0x2028 or 0x2029 => string.Create(
                    CultureInfo.InvariantCulture,
                    $"\\u{rune.Value:x4}"
                ),
                _ when Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format => rune.IsBmp
                    ? string.Create(CultureInfo.InvariantCulture, $"\\u{rune.Value:x4}")
                    : string.Create(CultureInfo.InvariantCulture, $"\\U{rune.Value:x8}"),
                _ => rune.ToString(),
            };
            if (builder.Length + piece.Length > limit)
            {
                cut = true;
                break;
            }

            builder.Append(piece);
        }

        if (cut)
        {
            builder.Append("...[cut]");
        }

        return builder.ToString();
    }
}

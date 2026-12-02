using System;
using System.Globalization;
using System.Text;

namespace OpenTransport.WebTransport.BrowserInterop;

/// <summary>
/// What the server prints of a peer. Any client can reach the server and the library refuses only NUL, CR and LF in request fields
/// (open point Q2-Q16), so a path, an origin, a header value or a close reason can hold an escape sequence that a terminal would
/// execute (title, clipboard). Everything of a peer goes through here.
/// </summary>
internal static class LogText
{
    /// <summary>The most characters of one escaped value that are printed.</summary>
    internal const int MaxValueLength = 256;

    /// <summary>Escapes the control characters (below 0x20, 0x7F to 0x9F, U+2028 and U+2029) as <c>\xNN</c> or <c>\uNNNN</c>.</summary>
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
                < 0x20 or (>= 0x7F and <= 0x9F) => string.Create(
                    CultureInfo.InvariantCulture,
                    $"\\x{rune.Value:x2}"
                ),
                0x2028 or 0x2029 => string.Create(
                    CultureInfo.InvariantCulture,
                    $"\\u{rune.Value:x4}"
                ),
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

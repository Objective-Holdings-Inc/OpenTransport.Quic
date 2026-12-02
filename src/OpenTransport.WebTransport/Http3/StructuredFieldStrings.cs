// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/StructuredFieldStrings.cs.
// See THIRD-PARTY-NOTICES.md.
using System.Text;

namespace OpenTransport.WebTransport.Http3;

// The sf-string items and lists of RFC 9651 that wt-available-protocols (a list of strings) and wt-protocol (a string)
// use
internal static class StructuredFieldStrings
{
    public static string SerializeString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var c in value)
        {
            if (c is < ' ' or > '~')
                throw new ArgumentException(
                    "A protocol must contain printable ASCII characters only.",
                    nameof(value)
                );

            if (c is '"' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        builder.Append('"');
        return builder.ToString();
    }

    public static string SerializeList(IEnumerable<string> values) =>
        string.Join(", ", values.Select(SerializeString));

    // Returns null when the value is not a list of strings (parameters are ignored)
    public static List<string>? ParseList(string value)
    {
        var result = new List<string>();
        var position = 0;
        SkipWhitespace(value, ref position);
        if (position == value.Length)
            return result;

        while (true)
        {
            var item = ParseString(value, ref position);
            if (item is null)
                return null;

            result.Add(item);
            if (!TrySkipParameters(value, ref position))
                return null;

            SkipWhitespace(value, ref position);
            if (position == value.Length)
                return result;

            if (value[position] != ',')
                return null;

            position++;
            SkipWhitespace(value, ref position);
            if (position == value.Length)
                return null;
        }
    }

    public static string? ParseItem(string value)
    {
        var position = 0;
        SkipWhitespace(value, ref position);
        var result = ParseString(value, ref position);
        if (result is null)
            return null;

        if (!TrySkipParameters(value, ref position))
            return null;

        SkipWhitespace(value, ref position);
        return position == value.Length ? result : null;
    }

    private static string? ParseString(string value, ref int position)
    {
        if (position >= value.Length || value[position] != '"')
            return null;

        position++;
        var builder = new StringBuilder();
        while (position < value.Length)
        {
            var c = value[position++];
            if (c == '\\')
            {
                if (position >= value.Length || value[position] is not ('"' or '\\'))
                    return null;

                builder.Append(value[position++]);
            }
            else if (c == '"')
            {
                return builder.ToString();
            }
            else if (c is < ' ' or > '~')
            {
                return null;
            }
            else
            {
                builder.Append(c);
            }
        }

        return null;
    }

    // The parameters of a member (RFC 9651, section 4.2.3.2): ";" key [ "=" bare-item ], any number of them. They are not used,
    // but they are parsed: a value that is not a structured field is refused, and a comma or a quote inside a parameter value
    // is part of the value.
    private static bool TrySkipParameters(string value, ref int position)
    {
        while (position < value.Length && value[position] == ';')
        {
            position++;
            while (position < value.Length && value[position] == ' ')
            {
                position++;
            }

            // key = ( lcalpha / "*" ) *( lcalpha / DIGIT / "_" / "-" / "." / "*" )
            if (
                position >= value.Length
                || !(char.IsAsciiLetterLower(value[position]) || value[position] == '*')
            )
                return false;

            position++;
            while (
                position < value.Length
                && (
                    char.IsAsciiLetterLower(value[position])
                    || char.IsAsciiDigit(value[position])
                    || value[position] is '_' or '-' or '.' or '*'
                )
            )
            {
                position++;
            }

            if (position < value.Length && value[position] == '=')
            {
                position++;
                if (!TrySkipBareItem(value, ref position))
                    return false;
            }
        }

        return true;
    }

    private static bool TrySkipBareItem(string value, ref int position)
    {
        if (position >= value.Length)
            return false;

        switch (value[position])
        {
            case '"':
                return ParseString(value, ref position) is not null;

            case '?':
                if (position + 1 >= value.Length || value[position + 1] is not ('0' or '1'))
                    return false;

                position += 2;
                return true;

            case ':':
            {
                // A byte sequence: base64 between two colons
                var end = value.IndexOf(':', position + 1, StringComparison.Ordinal);
                if (end < 0)
                    return false;

                for (var i = position + 1; i < end; i++)
                {
                    if (!(char.IsAsciiLetterOrDigit(value[i]) || value[i] is '+' or '/' or '='))
                        return false;
                }

                position = end + 1;
                return true;
            }

            case '@':
                // A date: an integer of seconds
                position++;
                return TrySkipNumber(value, ref position, allowDecimal: false);

            case '%':
                return TrySkipDisplayString(value, ref position);

            default:
                if (value[position] is '-' || char.IsAsciiDigit(value[position]))
                    return TrySkipNumber(value, ref position, allowDecimal: true);

                return TrySkipToken(value, ref position);
        }
    }

    // An integer of at most 15 digits, or a decimal of at most 12 digits, a point and 1 to 3 digits
    private static bool TrySkipNumber(string value, ref int position, bool allowDecimal)
    {
        var index = position;
        if (index < value.Length && value[index] == '-')
        {
            index++;
        }

        var integerStart = index;
        while (index < value.Length && char.IsAsciiDigit(value[index]))
        {
            index++;
        }

        var integerDigits = index - integerStart;
        if (integerDigits is 0 or > 15)
            return false;

        if (index < value.Length && value[index] == '.')
        {
            if (!allowDecimal || integerDigits > 12)
                return false;

            index++;
            var fractionStart = index;
            while (index < value.Length && char.IsAsciiDigit(value[index]))
            {
                index++;
            }

            if (index - fractionStart is 0 or > 3)
                return false;
        }

        position = index;
        return true;
    }

    // A token: ( ALPHA / "*" ) *( tchar / ":" / "/" )
    private static bool TrySkipToken(string value, ref int position)
    {
        if (!(char.IsAsciiLetter(value[position]) || value[position] == '*'))
            return false;

        position++;
        while (
            position < value.Length
            && (
                char.IsAsciiLetterOrDigit(value[position])
                || value[position]
                    is '!'
                        or '#'
                        or '$'
                        or '%'
                        or '&'
                        or '\''
                        or '*'
                        or '+'
                        or '-'
                        or '.'
                        or '^'
                        or '_'
                        or '`'
                        or '|'
                        or '~'
                        or ':'
                        or '/'
            )
        )
        {
            position++;
        }

        return true;
    }

    // A display string: %"...", printable ASCII except % and ", or % and two lowercase hexadecimal digits (RFC 9651)
    private static bool TrySkipDisplayString(string value, ref int position)
    {
        if (position + 1 >= value.Length || value[position + 1] != '"')
            return false;

        var index = position + 2;
        while (index < value.Length)
        {
            var c = value[index];
            if (c == '"')
            {
                position = index + 1;
                return true;
            }

            if (c == '%')
            {
                if (
                    index + 2 >= value.Length
                    || !IsLowerHex(value[index + 1])
                    || !IsLowerHex(value[index + 2])
                )
                    return false;

                index += 3;
            }
            else if (c is < ' ' or > '~')
            {
                return false;
            }
            else
            {
                index++;
            }
        }

        return false;
    }

    private static bool IsLowerHex(char c) => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f';

    private static void SkipWhitespace(string value, ref int position)
    {
        while (position < value.Length && value[position] is ' ' or '\t')
        {
            position++;
        }
    }
}

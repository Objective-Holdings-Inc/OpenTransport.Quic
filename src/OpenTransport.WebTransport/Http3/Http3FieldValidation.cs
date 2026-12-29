// Copyright (c) 2026 Objective Holdings Inc.
// SPDX-License-Identifier: LicenseRef-Objective-Holdings-SAL-1.0
// Source-available, not open source. Use is subject to LICENSE.md in the repository root.
namespace OpenTransport.WebTransport.Http3;

// The rules for HTTP/3 field names and values that the QPACK decoder does not check (RFC 9114 sections 4.2 and 10.3): a
// message that breaks them is malformed, and a sender must not produce one. Names are lowercase tokens (a pseudo-header
// name is a colon followed by one), values hold no control character but the tab (RFC 9110 section 5.5: visible
// characters, spaces and tabs; RFC 9114 names NUL, CR and LF, review finding N6 refuses the others too, so an escape
// sequence never reaches a log of the application) and do not start or end with whitespace, and a field section carries
// no connection-specific field.
internal static class Http3FieldValidation
{
    // The fields of HTTP/1.1 that are about the connection, not the message: HTTP/3 has no use for them
    private static readonly string[] s_connectionSpecificNames =
    [
        "connection",
        "proxy-connection",
        "keep-alive",
        "transfer-encoding",
        "upgrade",
    ];

    // A caller may write a name in any case; a field name on the wire is lowercase by definition
    public static string LowercaseName(string name) =>
#pragma warning disable CA1308 // HTTP/3 field names are lowercase by definition: this is not a case-insensitive comparison key
        name.ToLowerInvariant();
#pragma warning restore CA1308

    public static bool IsValidName(string name)
    {
        ReadOnlySpan<char> token = name is [':', ..] ? name.AsSpan(1) : name;
        if (token.IsEmpty)
            return false;

        foreach (char c in token)
        {
            if (!IsTokenCharacter(c) || char.IsAsciiLetterUpper(c))
                return false;
        }

        return true;
    }

    public static bool IsValidValue(string value)
    {
        if (value.Length == 0)
            return true;

        if (value[0] is ' ' or '\t' || value[^1] is ' ' or '\t')
            return false;

        foreach (char c in value)
        {
            // QPACK strings are bytes: a character above U+00FF cannot be sent (and Latin-1 would change it)
            if ((IsAsciiControl(c) && c != '\t') || c > 'ÿ')
                return false;
        }

        return true;
    }

    // `te: trailers` is the one connection-specific field HTTP/3 allows (RFC 9114 section 4.2)
    public static bool IsConnectionSpecific(string name, string value) =>
        Array.IndexOf(s_connectionSpecificNames, name) >= 0
        || (name == "te" && !string.Equals(value, "trailers", StringComparison.Ordinal));

    public static bool IsValid(QPackField field) =>
        IsValidName(field.Name)
        && IsValidValue(field.Value)
        && !IsConnectionSpecific(field.Name, field.Value);

    // The fields an application adds to a request or a response: the pseudo-headers are the library's
    public static void ThrowIfInvalidOutgoing(string name, string value, string parameterName)
    {
        if (name is [':', ..] || !IsValid(new QPackField(name, value)))
            throw new ArgumentException(
                $"The field '{name}' is not a valid HTTP/3 field.",
                parameterName
            );
    }

    // The authority of a request (RFC 9114 section 4.3.1, RFC 3986 section 3.2): a host and an optional port, without user
    // information. The host is a name of unreserved characters, sub-delimiters and percent-encoded bytes (an international name
    // arrives as punycode), an IPv4 address (which is such a name) or an IPv6 address in brackets.
    public static bool IsValidAuthority(string authority)
    {
        if (authority.Length == 0)
            return false;

        if (authority[0] == '[')
        {
            var end = authority.IndexOf(']', StringComparison.Ordinal);
            if (end < 0)
                return false;

            var literal = authority.AsSpan(1, end - 1);
            if (
                literal.Contains('%')
                || !System.Net.IPAddress.TryParse(literal, out var address)
                || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6
            )
                return false;

            var rest = authority.AsSpan(end + 1);
            return rest.IsEmpty || (rest[0] == ':' && IsValidPort(rest[1..]));
        }

        var colon = authority.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            return IsValidRegisteredName(authority);

        // A second colon is no host and no port
        return authority.IndexOf(':', colon + 1, StringComparison.Ordinal) < 0
            && IsValidRegisteredName(authority.AsSpan(0, colon))
            && IsValidPort(authority.AsSpan(colon + 1));
    }

    private static bool IsValidPort(ReadOnlySpan<char> port) =>
        port.Length is >= 1 and <= 5
        && port.IndexOfAnyExceptInRange('0', '9') < 0
        && int.Parse(port, System.Globalization.CultureInfo.InvariantCulture) <= ushort.MaxValue;

    private static bool IsValidRegisteredName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty)
            return false;

        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '%')
            {
                // A percent-encoded control byte (%00 to %1F, %7F) is no part of a host name (review finding N6)
                if (
                    i + 2 >= name.Length
                    || !byte.TryParse(
                        name.Slice(i + 1, 2),
                        System.Globalization.NumberStyles.AllowHexSpecifier,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out var encoded
                    )
                    || IsAsciiControl((char)encoded)
                )
                    return false;

                i += 2;
            }
            else if (
                !(
                    char.IsAsciiLetterOrDigit(c)
                    || c
                        is '-'
                            or '.'
                            or '_'
                            or '~'
                            or '!'
                            or '$'
                            or '&'
                            or '\''
                            or '('
                            or ')'
                            or '*'
                            or '+'
                            or ','
                            or ';'
                            or '='
                )
            )
                return false;
        }

        return true;
    }

    // The control characters of ASCII, C0 and DEL; the bytes above (obs-text) are field content
    private static bool IsAsciiControl(char c) => c < ' ' || c == '\u007f';

    // RFC 9110 section 5.6.2: token = 1*tchar
    private static bool IsTokenCharacter(char c) =>
        char.IsAsciiLetterOrDigit(c)
        || c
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
                or '~';
}

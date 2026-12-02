namespace OpenTransport.WebTransport.Http3;

// The rules for HTTP/3 field names and values that the QPACK decoder does not check (RFC 9114 sections 4.2 and 10.3): a
// message that breaks them is malformed, and a sender must not produce one. Names are lowercase tokens (a pseudo-header
// name is a colon followed by one), values hold no NUL, CR or LF and do not start or end with whitespace, and a field
// section carries no connection-specific field.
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
            if (c is '\0' or '\r' or '\n' || c > 'ÿ')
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

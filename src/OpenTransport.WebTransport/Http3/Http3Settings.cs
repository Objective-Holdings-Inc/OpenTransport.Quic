// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/Http3Settings.cs.
// See THIRD-PARTY-NOTICES.md.
namespace OpenTransport.WebTransport.Http3;

// The SETTINGS frame (RFC 9114, section 7.2.4). Which WebTransport drafts a peer speaks is read from it by
// WebTransportDraftProfiles; what this endpoint sends is built there too.
internal sealed class Http3Settings
{
    private readonly Dictionary<long, long> _values = [];

    public Http3Settings() =>
        Values = new System.Collections.ObjectModel.ReadOnlyDictionary<long, long>(_values);

    // Every setting the peer sent (identifier to value), unknown and GREASE identifiers included, read only
    public IReadOnlyDictionary<long, long> Values { get; }

    public long? Get(long identifier) =>
        _values.TryGetValue(identifier, out var value) ? value : null;

    public static Http3Settings Parse(ReadOnlySpan<byte> payload)
    {
        var settings = new Http3Settings();
        while (!payload.IsEmpty)
        {
            if (
                !VariableLengthInteger.TryRead(
                    payload,
                    out var identifier,
                    out var identifierLength
                )
                || !VariableLengthInteger.TryRead(
                    payload[identifierLength..],
                    out var value,
                    out var valueLength
                )
            )
                throw new Http3ProtocolException(
                    Http3ErrorCode.FrameError,
                    "Truncated SETTINGS frame."
                );

            if (Http3SettingsIdentifier.IsReservedHttp2Setting(identifier))
                throw new Http3ProtocolException(
                    Http3ErrorCode.SettingsError,
                    $"The setting 0x{identifier:X} is reserved."
                );

            if (!settings._values.TryAdd(identifier, value))
                throw new Http3ProtocolException(
                    Http3ErrorCode.SettingsError,
                    $"The setting 0x{identifier:X} is duplicated."
                );

            // The Boolean settings are 0 or 1: RFC 9220 section 3, RFC 9297 section 2.1.1, and the WebTransport drafts
            if (Http3SettingsIdentifier.IsBoolean(identifier) && value > 1)
                throw new Http3ProtocolException(
                    Http3ErrorCode.SettingsError,
                    $"The value {value} of the Boolean setting 0x{identifier:X} is not 0 or 1."
                );

            payload = payload[(identifierLength + valueLength)..];
        }

        return settings;
    }

    // The SETTINGS frame with these entries, in this order
    public static byte[] Encode(IReadOnlyList<KeyValuePair<long, long>> entries)
    {
        var payload = new List<byte>();
        foreach (var (identifier, value) in entries)
        {
            VariableLengthInteger.Write(payload, identifier);
            VariableLengthInteger.Write(payload, value);
        }

        return Http3FrameReader.EncodeFrame(Http3FrameType.Settings, [.. payload]);
    }
}

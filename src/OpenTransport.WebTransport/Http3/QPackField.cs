// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/QPackField.cs.
// See THIRD-PARTY-NOTICES.md.
namespace OpenTransport.WebTransport.Http3;

internal readonly record struct QPackField(string Name, string Value)
{
    // The size of a field for SETTINGS_MAX_FIELD_SECTION_SIZE (RFC 9114, section 4.2.2)
    public int Size => Name.Length + Value.Length + 32;
}

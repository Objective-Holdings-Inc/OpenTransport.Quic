// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/Http3/Http3StreamType.cs.
// See THIRD-PARTY-NOTICES.md.
namespace OpenTransport.WebTransport.Http3;

// The types of the unidirectional streams (RFC 9114, section 6.2; RFC 9204, section 4.2; draft-ietf-webtrans-http3)
internal static class Http3StreamType
{
    public const long Control = 0x00;
    public const long Push = 0x01;
    public const long QPackEncoder = 0x02;
    public const long QPackDecoder = 0x03;
    public const long WebTransport = 0x54;
}

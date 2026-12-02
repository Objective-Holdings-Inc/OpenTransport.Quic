// Lifted from https://github.com/meziantou/Meziantou.Framework (MIT, Copyright (c) Gérald Barré),
// commit bfb923350dc1c0cebe1a622b899ac7c6458305a9, path src/Meziantou.Framework.WebTransport/WebTransportCloseInfo.cs.
// See THIRD-PARTY-NOTICES.md.
namespace OpenTransport.WebTransport;

/// <summary>The application error code and reason of a closed session (the CLOSE_WEBTRANSPORT_SESSION capsule).</summary>
/// <param name="ErrorCode">The application error code.</param>
/// <param name="Reason">The reason, at most 1024 bytes in UTF-8.</param>
public sealed record WebTransportCloseInfo(uint ErrorCode, string Reason);

# OpenTransport.Quic

QUIC for .NET with the public surface of `System.Net.Quic`, in the namespace `OpenTransport.Quic`, plus RFC 9221 datagrams, on
[msquic](https://github.com/microsoft/msquic) through its own binding.

Windows x64 and arm64 and macOS arm64 get msquic from the `OpenTransport.Quic.Native` package, which this one depends on. The
release pack builds the macOS library from the pinned source on a Mac (arm64) and packs with `-p:RequireMacOsAsset=true`; a
checkout of the source builds it with `dotnet Scripts/BuildMsQuic.cs`. Linux uses
the system `libmsquic`; keep it current: 2.6.5 or later, or 2.5.14 or later on the 2.5 line only.
Older versions, including 2.6.0 to 2.6.4, have known vulnerabilities. Datagrams need msquic 2.5.0 or later.
`QuicConnectionOptions.SendBufferingEnabled` maps to msquic send buffering (OT-SES-945); see the repository README.

Documentation: <https://github.com/Objective-Holdings-Inc/OpenTransport.Quic>

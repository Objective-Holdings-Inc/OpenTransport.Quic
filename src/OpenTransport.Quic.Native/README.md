# OpenTransport.Quic.Native

The msquic libraries of [OpenTransport.Quic](https://github.com/Objective-Holdings-Inc/OpenTransport.Quic), as
`runtimes/<rid>/native` assets: Microsoft's signed msquic for Windows x64 and arm64 (as `opentransport-msquic.dll`) and a
self-contained build for macOS arm64, which the release pack builds from the pinned msquic source on a Mac (arm64), packing
with `-p:RequireMacOsAsset=true`. A checkout of the source builds it with `Scripts/BuildMsQuic.cs`.
The package has no managed code; reference `OpenTransport.Quic`, which depends on it.

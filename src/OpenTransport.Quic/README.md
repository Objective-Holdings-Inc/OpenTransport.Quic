# OpenTransport.Quic

QUIC for .NET with the public surface of `System.Net.Quic`, in the namespace `OpenTransport.Quic`, plus RFC 9221 datagrams, on
[msquic](https://github.com/microsoft/msquic) through its own binding.

Windows x64 and arm64 and macOS arm64 get msquic from the `OpenTransport.Quic.Native` package, which this one depends on. Linux uses
the system `libmsquic`; keep it current, at 2.6.5 or 2.5.14 or later for its security fixes. Datagrams need msquic 2.5.0 or later.

Documentation: <https://github.com/Objective-Holdings-Inc/OpenTransport.Quic>

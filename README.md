# OpenTransport.Quic

A QUIC library for .NET whose public surface is identical to `System.Net.Quic`, plus
**RFC 9221 datagrams**. It runs on [msquic](https://github.com/microsoft/msquic) through our own
binding on Windows, Linux and macOS. The package ships the native library where one is needed:
Microsoft's signed `msquic.dll` on Windows (unmodified, so Native AOT and self-contained apps
work without a shared framework) and a statically linked OpenSSL build of msquic on macOS (no
Homebrew install). Linux uses the system `libmsquic`.

Status: **pre-alpha, private**. Nothing is published.

## Why

.NET's `System.Net.Quic` does not expose datagrams ([dotnet/runtime#53533](https://github.com/dotnet/runtime/issues/53533),
milestone .NET 12), and its public types expose no msquic handle, so datagrams cannot be added
from outside. This library lifts the `System.Net.Quic` managed layer (MIT, with attribution) onto
our own msquic binding and adds datagrams. When .NET ships native datagrams, switching is a
namespace change, and anything built on top (such as WebTransport) is correct on either.

## Layout

| Path | What |
| --- | --- |
| `src/OpenTransport.Quic` | the managed library (namespace `OpenTransport.Quic`) |
| `src/OpenTransport.Quic.Native` | the msquic libraries shipped as `runtimes/<rid>/native` (pins: `eng/msquic.json`; staged by `Scripts/FetchNative.cs`) |
| `tests/` | TUnit tests, ported from and compared with the `System.Net.Quic` functional tests |
| `docs/design/` | design notes and the upstream-monitor design |
| `DESIGN-LOCK.md` | decisions that change only with the owner's say-so |

## Build

```text
dotnet tool restore
dotnet csharpier check .
dotnet build
dotnet test
```

The native libraries are not built or committed. To pack `OpenTransport.Quic.Native`, stage them first:

```text
dotnet Scripts/FetchNative.cs                       # Windows: Microsoft's msquic.dll, verified against eng/msquic.json
dotnet Scripts/FetchNative.cs --osx-dylib <path>    # macOS: our own build, verified against the pin
dotnet pack -c Release                               # fails when the Windows files are not staged
```

Licence: MIT. Lifted code keeps its upstream headers and is listed in `THIRD-PARTY-NOTICES.md`.

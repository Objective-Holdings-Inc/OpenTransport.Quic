# OpenTransport.Quic

A QUIC library for .NET whose public surface is identical to `System.Net.Quic`, plus
**RFC 9221 datagrams**. It runs on [msquic](https://github.com/microsoft/msquic) through our own
binding on Windows, Linux and macOS (macOS uses a statically linked OpenSSL build of msquic that
ships inside the package, so no Homebrew install is needed).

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
| `src/OpenTransport.Quic.Native` | per-RID msquic builds shipped as `runtimes/<rid>/native` |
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

Licence: MIT. Lifted code keeps its upstream headers and is listed in `THIRD-PARTY-NOTICES.md`.

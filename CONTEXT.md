# Glossary

- **msquic**: Microsoft's MIT-licensed C QUIC implementation; the engine under this library.
- **System.Net.Quic**: the QUIC API in the .NET base class library; our public surface mirrors it.
- **Lift**: copying a dotnet/runtime source file (MIT) into this repository with its header kept,
  and listing it in `THIRD-PARTY-NOTICES.md`.
- **Datagram**: an unreliable, unordered QUIC payload (RFC 9221), sent in a single packet.
- **MaxSendLength**: the largest datagram the connection can send right now; it can change
  during a connection.
- **RID**: .NET runtime identifier, such as `linux-x64`, `win-arm64`, `osx-arm64`.
- **Native asset**: the msquic library for one RID, shipped under `runtimes/<rid>/native`.
- **Surface parity**: our public API matches `System.Net.Quic`'s for everything except datagrams.

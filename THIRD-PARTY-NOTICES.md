# Third-party notices

OpenTransport.Quic is MIT-licensed (see `LICENSE`). It contains code and binaries from the
projects below. Every lifted source file keeps its original header and is listed in the table of
its project with the upstream path and commit it was taken from. `LicenseTests` fails the build
when a file with an upstream header is missing from this file.

The tables are maintained by the slices that add or change lifted code (see
`docs/design/slice-plan.md`). A file that is not marked as changed is the upstream file as it was at the
listed commit, except that line endings are LF (`.gitattributes`); the upstream byte order marks are kept.

## dotnet/runtime

- Project: <https://github.com/dotnet/runtime>
- Licence: MIT
- Copyright: Copyright (c) .NET Foundation and Contributors
- Base: tag `v11.0.0`, commit `deae2e32bf0e018e09d64597b7c59b62b73bb3ce`, plus the cherry-picks
  listed per file.

| Our path | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| `.editorconfig` | `.editorconfig` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Attribution comment at the top; repository additions in the last section |
| `src/OpenTransport.Quic/Resources/Strings.resx` | `src/libraries/System.Net.Quic/src/Resources/Strings.resx` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | two messages name OpenTransport.Quic instead of System.Net.Quic; resource names unchanged; five added messages for datagrams (`net_quic_datagram_*`) |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicApi.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicApi.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; native loader per OS without `Assembly.Location` (Windows: shared-framework directory then app directory, macOS: packaged library, other Unix: system package); `OperatingSystem` checks instead of `#if TARGET_WINDOWS`; registration name; no IL3000 suppression, `DynamicDependency` kept |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicApi.NativeMethods.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicApi.NativeMethods.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicBuffers.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicBuffers.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicConfiguration.Cache.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicConfiguration.Cache.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicConfiguration.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicConfiguration.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; `OperatingSystem.IsWindows()` instead of `#if TARGET_WINDOWS`; narrow `SuppressMessage` attributes with justification; `DatagramReceiveEnabled` sets the msquic setting |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicExtensions.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicExtensions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | `using OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicHelpers.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicHelpers.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; endpoint conversion on public `SocketAddress`, `IPEndPoint.Create` and `IPEndPoint.Serialize` instead of the runtime-private `SocketAddressPal` and `IPEndPointExtensions` |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicSafeHandle.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicSafeHandle.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/MsQuicTlsSecret.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicTlsSecret.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/Internal/ReceiveBuffers.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/ReceiveBuffers.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/ResettableValueTaskSource.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/ResettableValueTaskSource.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/Internal/ThrowHelper.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/ThrowHelper.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/Internal/ValueTaskSource.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/ValueTaskSource.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/Interop/msquic.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/msquic.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Quic/Interop/msquic_extensions.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/msquic_extensions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/msquic_generated.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | removed the two unused `DllImport` declarations (msquic is loaded with `NativeLibrary` and function pointers); the execution-config size constant is computed with a pointer instead of `Marshal.OffsetOf`; `QUIC_SEND_FLAGS.CANCEL_ON_BLOCKED = 0x0080` added (msquic.h v2.6.4), used by `QuicDatagramSendOptions.DropIfBlocked` |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated_linux.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/msquic_generated_linux.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated_macos.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/msquic_generated_macos.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated_windows.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/msquic_generated_windows.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Quic/Interop/QUIC_SETTINGS.IEquattable.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Interop/QUIC_SETTINGS.IEquattable.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Quic/LocalAppContextSwitches.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/LocalAppContextSwitches.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | switch names `OpenTransport.Quic.*`, environment variable `OPENTRANSPORT_QUIC_DISABLE_CONFIGURATION_CACHE` |
| `src/OpenTransport.Quic/Quic/NetEventSource.Quic.Counters.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/NetEventSource.Quic.Counters.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Meter name `Private.InternalDiagnostics.OpenTransport.Quic.MsQuic`; `using OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/NetEventSource.Quic.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/NetEventSource.Quic.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | EventSource name `Private.InternalDiagnostics.OpenTransport.Quic`; `using OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/QuicAbortDirection.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicAbortDirection.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/QuicConnection.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicConnection.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification; datagram events dispatched (`DATAGRAM_STATE_CHANGED`, `DATAGRAM_RECEIVED`, and `DATAGRAM_SEND_STATE_CHANGED` before the instance lookup so the native copy is freed even without a managed connection); the shutdown handlers complete the datagram receive queue; the datagram members are in `Datagrams/QuicConnection.Datagram.cs` |
| `src/OpenTransport.Quic/Quic/QuicConnectionOptions.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicConnectionOptions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; doc cref names `System.Threading.CancellationToken`; narrow `SuppressMessage` attributes with justification; `DatagramReceiveEnabled` added (datagram-api.md section 3) |
| `src/OpenTransport.Quic/Quic/QuicConnection.SslConnectionOptions.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicConnection.SslConnectionOptions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; host-name check chosen per OS (Schannel policy on Windows, `X509Certificate2.MatchesHostname` elsewhere); chain data parameter is `ReadOnlySpan<byte>` (CA1517); narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/QuicDefaults.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicDefaults.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/QuicError.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicError.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Quic/QuicException.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicException.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/QuicListener.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicListener.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/QuicListenerOptions.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicListenerOptions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/QuicStream.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicStream.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/QuicStream.Stream.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicStream.Stream.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Quic/QuicStreamType.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicStreamType.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic` |
| `src/OpenTransport.Quic/Common/DisableRuntimeMarshalling.cs` | `src/libraries/Common/src/DisableRuntimeMarshalling.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/LocalAppContextSwitches.Common.cs` | `src/libraries/Common/src/System/LocalAppContextSwitches.Common.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/LocalAppContextSwitches.Net.cs` | `src/libraries/Common/src/System/Net/LocalAppContextSwitches.Net.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/SafeHandleCache.cs` | `src/libraries/Common/src/System/Net/SafeHandleCache.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/ArrayBuffer.cs` | `src/libraries/Common/src/System/Net/ArrayBuffer.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Common/System/Net/MultiArrayBuffer.cs` | `src/libraries/Common/src/System/Net/MultiArrayBuffer.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Common/System/Net/Logging/NetEventSource.Common.cs` | `src/libraries/Common/src/System/Net/Logging/NetEventSource.Common.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Common/System/Net/Security/TlsAlertMessage.cs` | `src/libraries/Common/src/System/Net/Security/TlsAlertMessage.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/HexConverter.cs` | `src/libraries/Common/src/System/HexConverter.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/Security/TargetHostNameHelper.cs` | `src/libraries/Common/src/System/Net/Security/TargetHostNameHelper.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/Security/SslKeyLogger.cs` | `src/libraries/Common/src/System/Net/Security/SslKeyLogger.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Common/Interop/Windows/Interop.Libraries.cs` | `src/libraries/Common/src/Interop/Windows/Interop.Libraries.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CERT_CONTEXT.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CERT_CONTEXT.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CERT_INFO.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CERT_INFO.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CERT_PUBLIC_KEY_INFO.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CERT_PUBLIC_KEY_INFO.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CRYPT_ALGORITHM_IDENTIFIER.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CRYPT_ALGORITHM_IDENTIFIER.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CRYPT_BIT_BLOB.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CRYPT_BIT_BLOB.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.DATA_BLOB.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.DATA_BLOB.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.certificates.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.certificates.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.certificates_types.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.certificates_types.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CertEnumCertificatesInStore.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CertEnumCertificatesInStore.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.MsgEncodingType.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.MsgEncodingType.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CertContextPropId.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CertContextPropId.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CertDuplicateCertificateContext.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CertDuplicateCertificateContext.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/Crypt32/Interop.CertGetCertificateContextProperty_NO_NULLABLE.cs` | `src/libraries/Common/src/Interop/Windows/Crypt32/Interop.CertGetCertificateContextProperty_NO_NULLABLE.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Microsoft/Win32/SafeHandles/SafeCrypt32Handle.cs` | `src/libraries/Common/src/Microsoft/Win32/SafeHandles/SafeCrypt32Handle.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Microsoft/Win32/SafeHandles/SafeHandleCache.cs` | `src/libraries/Common/src/Microsoft/Win32/SafeHandles/SafeHandleCache.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | narrow `SuppressMessage` attributes with justification |
| `src/OpenTransport.Quic/Common/Microsoft/Win32/SafeHandles/SafeCertContextHandle.cs` | `src/libraries/Common/src/Microsoft/Win32/SafeHandles/SafeCertContextHandle.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/Interop/Windows/SChannel/Interop.SECURITY_STATUS.cs` | `src/libraries/Common/src/Interop/Windows/SChannel/Interop.SECURITY_STATUS.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/Security/CertificateValidation.Windows.cs` | `src/libraries/Common/src/System/Net/Security/CertificateValidation.Windows.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `src/OpenTransport.Quic/Common/System/Net/Security/CertificateValidation.Unix.cs` | `src/libraries/Common/src/System/Net/Security/CertificateValidation.OSX.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | renamed from `CertificateValidation.OSX.cs`; used on Linux and macOS and replaces the OpenSSL-shim variant `CertificateValidation.Unix.cs` of upstream (host-name check through `X509Certificate2.MatchesHostname`) |

Licence text:

```text
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## microsoft/msquic

- Project: <https://github.com/microsoft/msquic>
- Licence: MIT
- Copyright: Copyright (c) Microsoft Corporation
- Used for: the C# interop files under `Interop/` (originally `src/cs/lib`, as carried by
  dotnet/runtime), and the native `libmsquic` binaries in `OpenTransport.Quic.Native`.
- Native base: tag `v2.6.4`, commit `4504c53564948c8075d6854a08c77e574c5cd3f9`.

| Our path or asset | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| `src/OpenTransport.Quic/Quic/Interop/msquic.cs` | `src/cs/lib/msquic.cs` | `4504c53564948c8075d6854a08c77e574c5cd3f9` | Origin of the file; the lifted text is the dotnet/runtime copy listed above, which differs from msquic v2.6.4 |
| `src/OpenTransport.Quic/Quic/Interop/msquic_extensions.cs` | `src/cs/lib/msquic_extensions.cs` | `4504c53564948c8075d6854a08c77e574c5cd3f9` | Origin of the file; the lifted text is the dotnet/runtime copy listed above, which differs from msquic v2.6.4 |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated.cs` | `src/cs/lib/msquic_generated.cs` | `4504c53564948c8075d6854a08c77e574c5cd3f9` | Origin of the file; the lifted text is the dotnet/runtime copy listed above, which differs from msquic v2.6.4 |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated_linux.cs` | `src/cs/lib/msquic_generated_linux.cs` | `4504c53564948c8075d6854a08c77e574c5cd3f9` | Origin of the file; the lifted text is the dotnet/runtime copy listed above, which differs from msquic v2.6.4 |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated_macos.cs` | `src/cs/lib/msquic_generated_macos.cs` | `4504c53564948c8075d6854a08c77e574c5cd3f9` | Origin of the file; the lifted text is the dotnet/runtime copy listed above, which differs from msquic v2.6.4 |
| `src/OpenTransport.Quic/Quic/Interop/msquic_generated_windows.cs` | `src/cs/lib/msquic_generated_windows.cs` | `4504c53564948c8075d6854a08c77e574c5cd3f9` | Origin of the file; the lifted text is the dotnet/runtime copy listed above, which differs from msquic v2.6.4 |

Licence text:

```text
Copyright (c) Microsoft Corporation.

MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED *AS IS*, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## quictls (OpenSSL fork), statically linked into the macOS `libmsquic.dylib`

- Project: <https://github.com/quictls/openssl>
- Licence: Apache License 2.0 (`LICENSE.txt` at the pinned commit begins "Apache License, Version
  2.0, January 2004")
- Pinned commit: `ff36838bb69801cad56823159a036977bcbe5c75` (the msquic `v2.6.4` submodule)
- The full Apache-2.0 text and any `NOTICE` content from that commit are copied here by slice N1.

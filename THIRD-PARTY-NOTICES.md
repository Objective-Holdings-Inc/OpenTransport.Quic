# Third-party notices

The code of OpenTransport.Quic that Objective Holdings Inc. wrote is source-available under the Objective Holdings
Source-Available License 1.0 (see `LICENSE.md`). It contains code and binaries from the projects below, which stay under
their own licences (`LICENSE.md`, Section 11). Every lifted source file keeps its original header and is listed in the
table of its project with the upstream path and commit it was taken from. `LicenseTests` fails the build when a file with
an upstream header is missing from this file, and when a file without one lacks our header.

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
| `src/OpenTransport.Quic/Quic/Internal/MsQuicApi.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/Internal/MsQuicApi.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; native loader per OS without `Assembly.Location` (Windows: the packaged `opentransport-msquic.dll` by full path (application directory, assembly directory, `runtimes/<rid>/native`, the host's native search directories), then the shared framework's `msquic.dll` unless `AppLocalMsQuic` is set; macOS: packaged library by the same search; other Unix: system package); `OperatingSystem` checks instead of `#if TARGET_WINDOWS`; registration name; no IL3000 suppression, `DynamicDependency` kept |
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
| `src/OpenTransport.Quic/Quic/QuicListener.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicListener.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | Namespace `OpenTransport.Quic`; narrow `SuppressMessage` attributes with justification; on macOS a listener binds its port for IPv4 before msquic binds it (`docs/listeners-and-ports.md`) |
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

### Test sources (`tests/ThirdParty`)

The ported `System.Net.Quic` functional suite and the test helpers it compiles, from the same base commit except where a row names another commit. Each file sits under `tests/ThirdParty` at its upstream path with `src/libraries/` removed. A file that is not marked as changed is the upstream file as it was at the listed commit (line endings LF). `tests/TestSupport` re-creates a few shapes of `Microsoft.DotNet.XUnitExtensions` and `TestUtilities` on xunit v3; those files are our own code and are not listed.

| Our path | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| `tests/ThirdParty/Common/src/System/IO/DelegatingStream.cs` | `src/libraries/Common/src/System/IO/DelegatingStream.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/src/System/Net/StreamBuffer.cs` | `src/libraries/Common/src/System/Net/StreamBuffer.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/StreamConformanceTests/System/IO/StreamConformanceTests.cs` | `src/libraries/Common/tests/StreamConformanceTests/System/IO/StreamConformanceTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/IO/CallTrackingStream.cs` | `src/libraries/Common/tests/System/IO/CallTrackingStream.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/IO/ConnectedStreams.cs` | `src/libraries/Common/tests/System/IO/ConnectedStreams.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Net/Configuration.Certificates.Dynamic.cs` | `src/libraries/Common/tests/System/Net/Configuration.Certificates.Dynamic.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Net/Configuration.Certificates.cs` | `src/libraries/Common/tests/System/Net/Configuration.Certificates.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Net/Configuration.Sockets.cs` | `src/libraries/Common/tests/System/Net/Configuration.Sockets.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Net/Configuration.cs` | `src/libraries/Common/tests/System/Net/Configuration.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Security/Cryptography/X509Certificates/CertificateAuthority.cs` | `src/libraries/Common/tests/System/Security/Cryptography/X509Certificates/CertificateAuthority.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Security/Cryptography/X509Certificates/RevocationResponder.cs` | `src/libraries/Common/tests/System/Security/Cryptography/X509Certificates/RevocationResponder.cs` | `1273a6c41dd287e51d554997fd88dc1c96011555` | none (verbatim) |
| `tests/ThirdParty/Common/tests/System/Threading/Tasks/TaskTimeoutExtensions.cs` | `src/libraries/Common/tests/System/Threading/Tasks/TaskTimeoutExtensions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/TestUtilities/System/AssertExtensions.cs` | `src/libraries/Common/tests/TestUtilities/System/AssertExtensions.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/Common/tests/TestUtilities/System/DisableParallelization.cs` | `src/libraries/Common/tests/TestUtilities/System/DisableParallelization.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/src/Resources/Strings.resx` | `src/libraries/System.Net.Quic/src/Resources/Strings.resx` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/src/System/Net/Quic/QuicDefaults.cs` | `src/libraries/System.Net.Quic/src/System/Net/Quic/QuicDefaults.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicCipherSuitesPolicyTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/MsQuicCipherSuitesPolicyTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicInteropTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/MsQuicInteropTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicPlatformDetectionTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/MsQuicPlatformDetectionTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/MsQuicTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicConnectionTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/QuicConnectionTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicListenerTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/QuicListenerTests.cs` | `dd0b8503cbb3e056248dc1bdc9f7632c3d6b4218` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicStreamConnectedStreamConformanceTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/QuicStreamConnectedStreamConformanceTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicStreamTests.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/QuicStreamTests.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | none (verbatim) |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | The AppContext switch name comes from `QuicLibrary.AppLocalMsQuicSwitch` (the test project's `QuicLibrary.cs`) instead of the literal `System.Net.Quic.AppLocalMsQuic` |
| `tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestCollection.cs` | `src/libraries/System.Net.Quic/tests/FunctionalTests/QuicTestCollection.cs` | `deae2e32bf0e018e09d64597b7c59b62b73bb3ce` | The four `Type.GetType("System.Net.Quic.MsQuicApi, System.Net.Quic")` calls use `QuicLibrary.MsQuicApiTypeName`, so the library under test is the one read |

Not ported: `src/libraries/System.Net.Quic/tests/FunctionalTests/MsQuicRemoteExecutorTests.cs` (one theory; it needs `Microsoft.DotNet.RemoteExecutor`, which is not published on nuget.org).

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

## dotnet/runtime-assets

- Project: <https://github.com/dotnet/runtime-assets>
- Licence: MIT
- Copyright: Copyright (c) .NET Foundation and Contributors
- Used for: the five test certificates that `System.Net.TestData` ships to the `System.Net.Quic` tests (public test data, password published in the upstream test sources).
- Base: commit `60aef74b20edf24857020e0b7baeab78233c1196`, the one dotnet/runtime `v11.0.0` pins for `System.Net.TestData`.

| Our path | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| `tests/ThirdParty/runtime-assets/System.Net.TestData/TestDataCertificates/testclienteku.contoso.com.pfx` | `src/System.Net.TestData/TestDataCertificates/testclienteku.contoso.com.pfx` | `60aef74b20edf24857020e0b7baeab78233c1196` | none (verbatim) |
| `tests/ThirdParty/runtime-assets/System.Net.TestData/TestDataCertificates/testnoeku.contoso.com.pfx` | `src/System.Net.TestData/TestDataCertificates/testnoeku.contoso.com.pfx` | `60aef74b20edf24857020e0b7baeab78233c1196` | none (verbatim) |
| `tests/ThirdParty/runtime-assets/System.Net.TestData/TestDataCertificates/testselfsignedclienteku.contoso.com.pfx` | `src/System.Net.TestData/TestDataCertificates/testselfsignedclienteku.contoso.com.pfx` | `60aef74b20edf24857020e0b7baeab78233c1196` | none (verbatim) |
| `tests/ThirdParty/runtime-assets/System.Net.TestData/TestDataCertificates/testselfsignedservereku.contoso.com.pfx` | `src/System.Net.TestData/TestDataCertificates/testselfsignedservereku.contoso.com.pfx` | `60aef74b20edf24857020e0b7baeab78233c1196` | none (verbatim) |
| `tests/ThirdParty/runtime-assets/System.Net.TestData/TestDataCertificates/testservereku.contoso.com.pfx` | `src/System.Net.TestData/TestDataCertificates/testservereku.contoso.com.pfx` | `60aef74b20edf24857020e0b7baeab78233c1196` | none (verbatim) |

The licence text is the same MIT text as for dotnet/runtime above.

## meziantou/Meziantou.Framework

- Project: <https://github.com/meziantou/Meziantou.Framework>
- Licence: MIT
- Copyright: Copyright (c) Gérald Barré
- Used for: the HTTP/3, QPACK, capsule and WebTransport layer of `OpenTransport.WebTransport` and its loopback tests (lifted from the `Meziantou.Framework.WebTransport` package sources; the `Meziantou.Framework.MsQuic` package is not lifted, `OpenTransport.Quic` replaces it).
- Base: commit `bfb923350dc1c0cebe1a622b899ac7c6458305a9` (2026-12-01). Every lifted file starts with a three-line header comment that names this commit and its upstream path.
- The "Changes" column lists what differs from the upstream file; the first commit of each file is the upstream text plus the header, so `git log -p` shows each change.

| Our path | Upstream path | Upstream commit | Changes |
| --- | --- | --- | --- |
| `src/OpenTransport.WebTransport/Http3/Capsule.cs` | `src/Meziantou.Framework.WebTransport/Http3/Capsule.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace `OpenTransport.WebTransport.Http3`; formatted with CSharpier; round 2: an invalid UTF-8 close reason is H3_MESSAGE_ERROR (N9); Q2-1: a capsule of an unknown type is skipped by its length without buffering (F13); round 2: a DATAGRAM capsule above a QUIC datagram is skipped |
| `src/OpenTransport.WebTransport/Http3/Http3Connection.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3Connection.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; `QuicConnection`, `QuicStream` and `QuicAbortDirection` for the MsQuic types; a `Closed` task and the datagram members (`SendDatagram`, `MaxDatagramSendLength`, a receive loop over `ReceiveDatagramAsync(Memory<byte>)` with one reusable buffer) replace the MsQuic ones; the header length no longer travels with a buffered stream; formatted; security hardening F1 to F7 (docs/design/webtransport-lift.md section 4); round 2: `MaxDatagramLength`; H3_CLOSED_CRITICAL_STREAM for a FIN or reset of a QPACK or control stream (N3); `ThrowIfInvalidIdleTimeout` (NB-1); Q2-4: `ThrowIfInvalidKeepAliveInterval`; Q2-1: limits and budget per connection, read deadlines through `TimeProvider`, observed background tasks, request held until the peer's SETTINGS, caps on sessions and pending requests, GOAWAY and push frame rules, skipped frame cap (F9 to F12, F14, F15, F18, N1, N4, N10); round 2: held requests charged and counted, no-session timer, `Closed` completes in a finally, token inside the try, QPACK streams read with a small buffer |
| `src/OpenTransport.WebTransport/Http3/Http3ErrorCode.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3ErrorCode.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/Http3FrameReader.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3FrameReader.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted; Q2-1: buffer and payload grow as bytes arrive and are counted in the budget of the connection (N1); `WaitForDataAsync`, `TryReadFrameHeader`, `ReadPayloadSegmentAsync`, `Release` |
| `src/OpenTransport.WebTransport/Http3/Http3FrameType.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3FrameType.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/Http3ProtocolException.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3ProtocolException.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted; a constructor with an error code and an inner exception |
| `src/OpenTransport.WebTransport/Http3/Http3Settings.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3Settings.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted; Q2-1: `IndicatesWebTransport` for the SETTINGS of a client (F9) |
| `src/OpenTransport.WebTransport/Http3/Http3SettingsIdentifier.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3SettingsIdentifier.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/Http3StreamType.cs` | `src/Meziantou.Framework.WebTransport/Http3/Http3StreamType.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/Huffman.cs` | `src/Meziantou.Framework.WebTransport/Http3/Huffman.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/Huffman.Table.cs` | `src/Meziantou.Framework.WebTransport/Http3/Huffman.Table.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/QPackDecoder.cs` | `src/Meziantou.Framework.WebTransport/Http3/QPackDecoder.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/QPackEncoder.cs` | `src/Meziantou.Framework.WebTransport/Http3/QPackEncoder.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted; security hardening F1 to F7 (docs/design/webtransport-lift.md section 4) |
| `src/OpenTransport.WebTransport/Http3/QPackField.cs` | `src/Meziantou.Framework.WebTransport/Http3/QPackField.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/QPackStaticTable.cs` | `src/Meziantou.Framework.WebTransport/Http3/QPackStaticTable.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/Http3/StructuredFieldStrings.cs` | `src/Meziantou.Framework.WebTransport/Http3/StructuredFieldStrings.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted; Q2-1: the parameters of a member are parsed (F8) |
| `src/OpenTransport.WebTransport/Http3/VariableLengthInteger.cs` | `src/Meziantou.Framework.WebTransport/Http3/VariableLengthInteger.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/WebTransportClientOptions.cs` | `src/Meziantou.Framework.WebTransport/WebTransportClientOptions.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; `CongestionControlAlgorithm` removed (not in the System.Net.Quic surface); formatted; `MaxPendingIncomingStreams` added; `ReceivedDatagramQueueMaxBytes` added; Q2-1: deadlines, memory budget, streams per session and `TimeProvider`; Q2-4: `KeepAliveInterval` |
| `src/OpenTransport.WebTransport/WebTransportCloseInfo.cs` | `src/Meziantou.Framework.WebTransport/WebTransportCloseInfo.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/WebTransportError.cs` | `src/Meziantou.Framework.WebTransport/WebTransportError.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/WebTransportException.cs` | `src/Meziantou.Framework.WebTransport/WebTransportException.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; formatted |
| `src/OpenTransport.WebTransport/WebTransportListener.cs` | `src/Meziantou.Framework.WebTransport/WebTransportListener.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; `QuicListener` and `QuicServerConnectionOptions` (`DatagramReceiveEnabled`, three-argument connection options callback, `ApplicationProtocols` in the options); waits on `Http3Connection.Closed`; `CongestionControlAlgorithm` and the QUIC datagram queue capacity removed; formatted; security hardening F1 to F7 (docs/design/webtransport-lift.md section 4); round 2: option validation (N8), QUIC datagram receive length; Q2-1: caps, request gate, observed accept loop that survives a failed handshake, options copied (F9, F12, F14, F17, F19, N5); round 2: the accept loop ends only when the listener is disposed, per-address cap, release in a finally, protocol list cap; Q2-4: `KeepAliveInterval` copied onto the QUIC options |
| `src/OpenTransport.WebTransport/WebTransportListenerOptions.cs` | `src/Meziantou.Framework.WebTransport/WebTransportListenerOptions.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; `CongestionControlAlgorithm` removed; formatted; `MaxPendingRequests`, `MaxPendingIncomingStreams` added; `ReceivedDatagramQueueMaxBytes` added; Q2-1: deadlines, caps, memory budget and `TimeProvider`; round 2: `NoSessionTimeout`, `MaxConnectionsPerAddress`, lower defaults; Q2-4: `KeepAliveInterval` |
| `src/OpenTransport.WebTransport/WebTransportSession.cs` | `src/Meziantou.Framework.WebTransport/WebTransportSession.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; QUIC types; `SendDatagramAsync` becomes `SendDatagram(ReadOnlySpan<byte>)`; the `waitUntilAvailable` parameters and `GetConnectionStatistics` removed; DNS and certificate failures of the QUIC connect map to `ConnectionFailed`; formatted; security hardening F1 to F7 (docs/design/webtransport-lift.md section 4); round 2: datagram queue bounded in bytes (B1), pooled buffer cleared (N7), data after CLOSE (N2), client options validated before connecting (N8); Q2-1: deadlines, budget accounting of capsules and datagrams, stream cap, unknown capsules skipped, protocol selection checked, interim response cap, `TimeProvider`, observed background tasks (F10 to F16, N6, N10); round 2: capsule buffer charged by capacity, 2 KiB capsule limit, datagram entry overhead, one deadline for a split header; Q2-4: `KeepAliveInterval` copied onto the QUIC options |
| `src/OpenTransport.WebTransport/WebTransportSessionRequest.cs` | `src/Meziantou.Framework.WebTransport/WebTransportSessionRequest.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; `QuicException`; formatted; security hardening F1 to F7 (docs/design/webtransport-lift.md section 4); Q2-1: the protocol picked is one the client offered (N6), the fields of a waiting request count in the budget of the connection |
| `src/OpenTransport.WebTransport/WebTransportStream.cs` | `src/Meziantou.Framework.WebTransport/WebTransportStream.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Namespace; QUIC types and error classification; `BytesRead` and `BytesWritten` counted here; `Priority` is a `byte`; no header length; formatted; Q2-1: `AbortWithHttp3Error` replaces the session-gone abort |
| `tests/OpenTransport.WebTransport.Tests/Http3ProtocolTests.cs` | `tests/Meziantou.Framework.WebTransport.Tests/Http3ProtocolTests.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Ported from xunit to TUnit (same cases and names); namespace; Q2-1: `ReadCapsules` takes the skip state |
| `tests/OpenTransport.WebTransport.Tests/LoopbackWebTransport.cs` | `tests/Meziantou.Framework.WebTransport.Tests/LoopbackWebTransport.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Reimplemented for TUnit and `LoopbackCertificate`; connects to `127.0.0.1`; listener options can be given; pairs sessions through `tests/Common/LoopbackSessions.cs` |
| `tests/OpenTransport.WebTransport.Tests/WebTransportSessionTests.cs` | `tests/Meziantou.Framework.WebTransport.Tests/WebTransportSessionTests.cs` | `bfb923350dc1c0cebe1a622b899ac7c6458305a9` | Ported from xunit to TUnit; `127.0.0.1`; `SendDatagram`; no polling for `MaxDatagramSize`; the DNS failure test expects a `SocketException` inside |

Not lifted: `src/Meziantou.Framework.MsQuic` (replaced by `OpenTransport.Quic`), the `Meziantou.NET.Sdk` project setup, the package readme, and the upstream test helper `common/QuicTestHelpers.cs`.

Licence text:

```text
MIT License

Copyright (c) Gérald Barré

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
  dotnet/runtime), and the native msquic binaries in `OpenTransport.Quic.Native`.
- Native base: tag `v2.6.5`, commit `a184457bfdc955bf06591583e8b95e0c84267bcb`.

Binaries in `OpenTransport.Quic.Native` (pins and checks: `eng/msquic.json`, `Scripts/FetchNative.cs` for the Windows
files, `Scripts/BuildMsQuic.cs` for the macOS one, which is built from source by whoever packs the package):

| Platform | Asset in the package and source | SHA-256 | Changes |
| --- | --- | --- | --- |
| win-x64 | `runtimes/win-x64/native/opentransport-msquic.dll` from `build/native/bin/x64/msquic.dll` in Microsoft's `Microsoft.Native.Quic.MsQuic.Schannel` 2.6.5 package (nuget.org, MIT, signed by Microsoft) | `62ec00e47a20b6140eafcf5eac0baf2ad87e5e6d65e5b08e48f47b96f9dc0deb` | none to the bytes; file renamed (the Authenticode signature covers the contents, not the name) |
| win-arm64 | `runtimes/win-arm64/native/opentransport-msquic.dll` from `build/native/bin/arm64/msquic.dll` in the same package | `7a843ab3bd0fe2d7582ff75c7ff3b4b1e3b8a8fcbceffafd9f8430ed5171ba6f` | none to the bytes; file renamed (the Authenticode signature covers the contents, not the name) |
| osx-arm64 | `runtimes/osx-arm64/native/libmsquic.dylib`, built from msquic `v2.6.5` with the quictls fork linked statically (see the quictls section) | depends on the toolchain that built it; `23d6040c7ceedbd8e134e897f30eceaa789df27df7a4d88cfa690892e286fb97` with the one `eng/msquic.json` names | install name set to `@rpath/libmsquic.dylib`, ad-hoc signed |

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
- Copyright: The OpenSSL Project Authors and the contributors to the quictls fork (the source files
  carry the per-file headers)
- Pinned commit: `ff36838bb69801cad56823159a036977bcbe5c75` (the msquic `v2.6.5` submodule)
- Used for: the TLS stack linked statically into `runtimes/osx-arm64/native/libmsquic.dylib`; it exports
  no OpenSSL symbol (the dylib exports `MsQuicOpenVersion` and `MsQuicClose` only). Only the macOS
  library contains it; the Windows libraries use Schannel.
- `NOTICE`: the repository has no `NOTICE` file at the pinned commit (the `NOTICE` and `NOTICE.md`
  paths return 404), so there is no notice text to carry.

The licence text, copied from `LICENSE.txt` at the pinned commit (only the leading blank line and trailing
whitespace are removed):

```text
                                 Apache License
                           Version 2.0, January 2004
                        https://www.apache.org/licenses/

   TERMS AND CONDITIONS FOR USE, REPRODUCTION, AND DISTRIBUTION

   1. Definitions.

      "License" shall mean the terms and conditions for use, reproduction,
      and distribution as defined by Sections 1 through 9 of this document.

      "Licensor" shall mean the copyright owner or entity authorized by
      the copyright owner that is granting the License.

      "Legal Entity" shall mean the union of the acting entity and all
      other entities that control, are controlled by, or are under common
      control with that entity. For the purposes of this definition,
      "control" means (i) the power, direct or indirect, to cause the
      direction or management of such entity, whether by contract or
      otherwise, or (ii) ownership of fifty percent (50%) or more of the
      outstanding shares, or (iii) beneficial ownership of such entity.

      "You" (or "Your") shall mean an individual or Legal Entity
      exercising permissions granted by this License.

      "Source" form shall mean the preferred form for making modifications,
      including but not limited to software source code, documentation
      source, and configuration files.

      "Object" form shall mean any form resulting from mechanical
      transformation or translation of a Source form, including but
      not limited to compiled object code, generated documentation,
      and conversions to other media types.

      "Work" shall mean the work of authorship, whether in Source or
      Object form, made available under the License, as indicated by a
      copyright notice that is included in or attached to the work
      (an example is provided in the Appendix below).

      "Derivative Works" shall mean any work, whether in Source or Object
      form, that is based on (or derived from) the Work and for which the
      editorial revisions, annotations, elaborations, or other modifications
      represent, as a whole, an original work of authorship. For the purposes
      of this License, Derivative Works shall not include works that remain
      separable from, or merely link (or bind by name) to the interfaces of,
      the Work and Derivative Works thereof.

      "Contribution" shall mean any work of authorship, including
      the original version of the Work and any modifications or additions
      to that Work or Derivative Works thereof, that is intentionally
      submitted to Licensor for inclusion in the Work by the copyright owner
      or by an individual or Legal Entity authorized to submit on behalf of
      the copyright owner. For the purposes of this definition, "submitted"
      means any form of electronic, verbal, or written communication sent
      to the Licensor or its representatives, including but not limited to
      communication on electronic mailing lists, source code control systems,
      and issue tracking systems that are managed by, or on behalf of, the
      Licensor for the purpose of discussing and improving the Work, but
      excluding communication that is conspicuously marked or otherwise
      designated in writing by the copyright owner as "Not a Contribution."

      "Contributor" shall mean Licensor and any individual or Legal Entity
      on behalf of whom a Contribution has been received by Licensor and
      subsequently incorporated within the Work.

   2. Grant of Copyright License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      copyright license to reproduce, prepare Derivative Works of,
      publicly display, publicly perform, sublicense, and distribute the
      Work and such Derivative Works in Source or Object form.

   3. Grant of Patent License. Subject to the terms and conditions of
      this License, each Contributor hereby grants to You a perpetual,
      worldwide, non-exclusive, no-charge, royalty-free, irrevocable
      (except as stated in this section) patent license to make, have made,
      use, offer to sell, sell, import, and otherwise transfer the Work,
      where such license applies only to those patent claims licensable
      by such Contributor that are necessarily infringed by their
      Contribution(s) alone or by combination of their Contribution(s)
      with the Work to which such Contribution(s) was submitted. If You
      institute patent litigation against any entity (including a
      cross-claim or counterclaim in a lawsuit) alleging that the Work
      or a Contribution incorporated within the Work constitutes direct
      or contributory patent infringement, then any patent licenses
      granted to You under this License for that Work shall terminate
      as of the date such litigation is filed.

   4. Redistribution. You may reproduce and distribute copies of the
      Work or Derivative Works thereof in any medium, with or without
      modifications, and in Source or Object form, provided that You
      meet the following conditions:

      (a) You must give any other recipients of the Work or
          Derivative Works a copy of this License; and

      (b) You must cause any modified files to carry prominent notices
          stating that You changed the files; and

      (c) You must retain, in the Source form of any Derivative Works
          that You distribute, all copyright, patent, trademark, and
          attribution notices from the Source form of the Work,
          excluding those notices that do not pertain to any part of
          the Derivative Works; and

      (d) If the Work includes a "NOTICE" text file as part of its
          distribution, then any Derivative Works that You distribute must
          include a readable copy of the attribution notices contained
          within such NOTICE file, excluding those notices that do not
          pertain to any part of the Derivative Works, in at least one
          of the following places: within a NOTICE text file distributed
          as part of the Derivative Works; within the Source form or
          documentation, if provided along with the Derivative Works; or,
          within a display generated by the Derivative Works, if and
          wherever such third-party notices normally appear. The contents
          of the NOTICE file are for informational purposes only and
          do not modify the License. You may add Your own attribution
          notices within Derivative Works that You distribute, alongside
          or as an addendum to the NOTICE text from the Work, provided
          that such additional attribution notices cannot be construed
          as modifying the License.

      You may add Your own copyright statement to Your modifications and
      may provide additional or different license terms and conditions
      for use, reproduction, or distribution of Your modifications, or
      for any such Derivative Works as a whole, provided Your use,
      reproduction, and distribution of the Work otherwise complies with
      the conditions stated in this License.

   5. Submission of Contributions. Unless You explicitly state otherwise,
      any Contribution intentionally submitted for inclusion in the Work
      by You to the Licensor shall be under the terms and conditions of
      this License, without any additional terms or conditions.
      Notwithstanding the above, nothing herein shall supersede or modify
      the terms of any separate license agreement you may have executed
      with Licensor regarding such Contributions.

   6. Trademarks. This License does not grant permission to use the trade
      names, trademarks, service marks, or product names of the Licensor,
      except as required for reasonable and customary use in describing the
      origin of the Work and reproducing the content of the NOTICE file.

   7. Disclaimer of Warranty. Unless required by applicable law or
      agreed to in writing, Licensor provides the Work (and each
      Contributor provides its Contributions) on an "AS IS" BASIS,
      WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or
      implied, including, without limitation, any warranties or conditions
      of TITLE, NON-INFRINGEMENT, MERCHANTABILITY, or FITNESS FOR A
      PARTICULAR PURPOSE. You are solely responsible for determining the
      appropriateness of using or redistributing the Work and assume any
      risks associated with Your exercise of permissions under this License.

   8. Limitation of Liability. In no event and under no legal theory,
      whether in tort (including negligence), contract, or otherwise,
      unless required by applicable law (such as deliberate and grossly
      negligent acts) or agreed to in writing, shall any Contributor be
      liable to You for damages, including any direct, indirect, special,
      incidental, or consequential damages of any character arising as a
      result of this License or out of the use or inability to use the
      Work (including but not limited to damages for loss of goodwill,
      work stoppage, computer failure or malfunction, or any and all
      other commercial damages or losses), even if such Contributor
      has been advised of the possibility of such damages.

   9. Accepting Warranty or Additional Liability. While redistributing
      the Work or Derivative Works thereof, You may choose to offer,
      and charge a fee for, acceptance of support, warranty, indemnity,
      or other liability obligations and/or rights consistent with this
      License. However, in accepting such obligations, You may act only
      on Your own behalf and on Your sole responsibility, not on behalf
      of any other Contributor, and only if You agree to indemnify,
      defend, and hold each Contributor harmless for any liability
      incurred by, or claims asserted against, such Contributor by reason
      of your accepting any such warranty or additional liability.

   END OF TERMS AND CONDITIONS
```

## Vendored process skills (`.agents/skills`)

- Project: <https://github.com/mattpocock/skills>
- Licence: MIT
- Copyright: Copyright (c) 2026 Matt Pocock
- Base: commit `abeeaf95660ba9e8b7c753eb38f441ca707a8823` (recorded per skill in `skills-lock.json`).

These 24 skills are copies of the upstream files, byte for byte (checked against the git tree of that commit):
`ask-matt`, `code-review`, `codebase-design`, `diagnosing-bugs`, `domain-modeling`, `grill-me`, `grill-with-docs`, `grilling`, `handoff`, `implement`, `improve-codebase-architecture`, `prototype`, `research`, `setup-matt-pocock-skills`, `tdd`, `teach`, `to-questionnaire`, `to-spec`, `to-tickets`, `triage`, `wait-what`, `wayfinder`, `wizard`, `writing-for-agents`.
They are not part of the Software under the Objective Holdings Source-Available License (`LICENSE.md`, Section 11), carry
no header of ours, and stay under the MIT License below. The other skills in the folder
(`ot-csharp-coding-standards`, `ot-review-quality`, `ot-review-security`) were written by Objective Holdings Inc. and are under `LICENSE.md`.

The licence text of the upstream project, as published in its repository:

```text
MIT License

Copyright (c) 2026 Matt Pocock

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

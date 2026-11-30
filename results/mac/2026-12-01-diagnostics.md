<!-- markdownlint-disable MD013 -->

# macOS diagnostics: loopback handshake `UserCanceled` (2026-11-30)

Follow-up to `results/mac/2026-11-30.md`. Host: Apple M4 Max, macOS 27.2.1 (26B131), arm64, .NET SDK 11.0.100, repo `main` at `e803354`. No product code was changed, nothing was fixed. Raw outputs follow.

## Summary

- On macOS, the certificate that `LoopbackCertificate.Create()` returns (a `LoadPkcs12(..., null)` object, default key storage flags) **cannot be exported again**: `certificate.Export(X509ContentType.Pkcs12)`, which `MsQuicConfiguration.cs` line 269 performs on the server certificate, throws `AppleCommonCryptoCryptographicException: The contents of this item cannot be retrieved.` The key is held non-exportable in the Apple keychain (`ExportPkcs8PrivateKey` throws `The key does not permit being exported`).
- The PKCS#12 that .NET does produce on macOS parses fine (3DES/SHA1 PBE, no RC2-40): hypothesis A as stated (unsupported PBE/MAC) is **not** what fails in this test.
- The msquic trace shows the server side creating a configuration for the new connection and destroying it again with no credential load and no TLS handshake data, then shutting the connection down from the application (`App Shutdown: 0`), then sending `CONN_CLOSE`; the client sees it as the TLS alert `UserCanceled`. This fits the managed server path failing before msquic ever has a credential. The trace alone does not show the managed exception; the link to the export failure is an inference.

- Re-run after the owner's fix (section 3): TUnit host total 13, 8 passed, 0 failed, 5 skipped; AotSmoke prints both `OK:` lines and exits 0; same with Homebrew folders denied.

## 1. PKCS#12 check

Throwaway console project (net11.0) outside the repo, certificate built as `tests/Common/LoopbackCertificate.cs` (ECDSA P-256, `CN=localhost`, SAN `localhost` and `127.0.0.1`, basic constraints, key usage, server-auth EKU, self-signed, valid -1 h to +1 day). Program:

```csharp
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

// Same certificate as tests/Common/LoopbackCertificate.cs, exported exactly as MsQuicConfiguration does (Export(Pkcs12), no password).
using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
var names = new SubjectAlternativeNameBuilder();
names.AddDnsName("localhost");
names.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(names.Build());
request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true));
using X509Certificate2 created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1));
File.WriteAllBytes("loopback-from-created.p12", created.Export(X509ContentType.Pkcs12));
Console.WriteLine($"created.Export(Pkcs12) ok: {new FileInfo("loopback-from-created.p12").Length} bytes, HasPrivateKey={created.HasPrivateKey}");
byte[] firstExport = created.Export(X509ContentType.Pkcs12);
// What LoopbackCertificate.Create returns, then what MsQuicConfiguration does with it:
using X509Certificate2 loaded = X509CertificateLoader.LoadPkcs12(firstExport, null);
Console.WriteLine($"loaded (LoadPkcs12 default flags) HasPrivateKey={loaded.HasPrivateKey}");
try { File.WriteAllBytes("loopback-as-msquic-sends.p12", loaded.Export(X509ContentType.Pkcs12)); Console.WriteLine("loaded.Export(Pkcs12) ok"); }
catch (Exception e) { Console.WriteLine("loaded.Export(Pkcs12) THROWS " + e.GetType().FullName + ": " + e.Message); }
try { var k = loaded.GetECDsaPrivateKey()!; var b = k.ExportPkcs8PrivateKey(); Console.WriteLine("loaded private key ExportPkcs8PrivateKey ok " + b.Length); }
catch (Exception e) { Console.WriteLine("loaded private key ExportPkcs8PrivateKey THROWS " + e.GetType().FullName + ": " + e.Message); }
// Diagnostic only: the same bytes loaded with Exportable.
using X509Certificate2 exportable = X509CertificateLoader.LoadPkcs12(firstExport, null, X509KeyStorageFlags.Exportable);
try { File.WriteAllBytes("loopback-exportable-flag.p12", exportable.Export(X509ContentType.Pkcs12)); Console.WriteLine("loaded(Exportable).Export(Pkcs12) ok " + new FileInfo("loopback-exportable-flag.p12").Length + " bytes"); }
catch (Exception e) { Console.WriteLine("loaded(Exportable).Export(Pkcs12) THROWS " + e.GetType().FullName + ": " + e.Message); }
```

Run output:

```text
created.Export(Pkcs12) ok: 888 bytes, HasPrivateKey=True
loaded (LoadPkcs12 default flags) HasPrivateKey=True
loaded.Export(Pkcs12) THROWS Interop+AppleCrypto+AppleCommonCryptoCryptographicException: The contents of this item cannot be retrieved.
loaded private key ExportPkcs8PrivateKey THROWS System.Security.Cryptography.CryptographicException: The key does not permit being exported.
loaded(Exportable).Export(Pkcs12) ok 888 bytes
```

Stack of the first throw (`loaded.Export`):

```text
Unhandled exception. Interop+AppleCrypto+AppleCommonCryptoCryptographicException: The contents of this item cannot be retrieved.
   at Interop.AppleCrypto.SecKeyExportData(SafeSecKeyRefHandle key, Boolean exportPrivate, ReadOnlySpan`1 password)
   at System.Security.Cryptography.X509Certificates.AppleCertificatePal.ExportPkcs8(SafeSecKeyRefHandle key, PbeParameters pbeParameters, ReadOnlySpan`1 password)
   at System.Security.Cryptography.X509Certificates.AppleCertificatePal.ExportPkcs8(PbeParameters pbeParameters, ReadOnlySpan`1 password)
   at System.Security.Cryptography.X509Certificates.UnixExportProvider.<ExportPkcs12>g__AddCertPalToSafeContents|11_0(...)
   at System.Security.Cryptography.X509Certificates.UnixExportProvider.ExportPkcs12(PbeParameters exportParameters, SafePasswordHandle password)
   at System.Security.Cryptography.X509Certificates.AppleCertificatePal.Export(X509ContentType contentType, SafePasswordHandle password)
   at System.Security.Cryptography.X509Certificates.X509Certificate.Export(X509ContentType contentType, String password)
```

`openssl pkcs12 -in <file> -passin pass: -info -noout` on the 888-byte export (the same text for the `Exportable` file):

```text
== /usr/bin/openssl  (LibreSSL 3.3.6)
MAC Iteration 2000
MAC verified OK
PKCS7 Encrypted data: pbeWithSHA1And3-KeyTripleDES-CBC, Iteration 2000
Certificate bag
PKCS7 Data
Shrouded Keybag: pbeWithSHA1And3-KeyTripleDES-CBC, Iteration 2000
exit=0

== /opt/homebrew/opt/openssl/bin/openssl  (OpenSSL 4.1.0 23 Oct 2026; not quictls)
MAC: sha1, Iteration 2000
MAC length: 20, salt length: 20
PKCS7 Encrypted data: pbeWithSHA1And3-KeyTripleDES-CBC, Iteration 2000
Certificate bag
PKCS7 Data
Shrouded Keybag: pbeWithSHA1And3-KeyTripleDES-CBC, Iteration 2000
exit=0
```

Not done: the quictls `openssl` application. The msquic build tree builds quictls as static libraries and contains no `openssl` executable (searched `build/` and `artifacts/`), so the parser msquic itself uses was not run standalone.

## 2. msquic trace

Build: same pins as before (msquic `4504c53564948c8075d6854a08c77e574c5cd3f9`, quictls `ff36838bb69801cad56823159a036977bcbe5c75`), separate folder, `-j2`, `nice`, ad hoc signed, for diagnostics only. The build script's option is **`-LoggingType stdout`** (there is no `-LogProvider`); on macOS CMake accepts only `QUIC_LOGGING_TYPE=stdout` and otherwise turns logging off with a warning. No CLOG sidecar step was needed. Command: `pwsh ./scripts/build.ps1 -Config Release -Platform macos -Arch arm64 -Tls quictls -LoggingType stdout -DisableTest -DisableTools -DisablePerf` (with the `dotnet` directory on `PATH`, see the previous result file).

Run: only `BidirectionalStreamEchoesOverLoopback` (`--treenode-filter "/*/*/ConnectionTests/BidirectionalStreamEchoesOverLoopback"`), trace dylib beside the host, no `DYLD_*`. Result: total 1, failed 1, `AuthenticationException: Authentication failed because the remote party sent a TLS alert: 'UserCanceled'.` The full trace is 652 lines: `results/mac/2026-12-01-diagnostics-trace.txt` (source-path tags stripped). Search the whole trace for `credential`, `pkcs`, `alert`, `cert`: none of those words appear on any server or client line (only the `Failed to open global settings` storage lines and the generic matches below).

Client side, configuration set and handshake start (lines 178 to 181, 299 to 316):

```text
178: [ api] Enter 5 (0x7a3f27d180).
179: [cnfg][0x7a3e9d9a00] Failed to open app specific settings, 0x66
180: [cnfg][0x7a3e9d9a00] Created, Registration=0x7a3f27d180
181: [cnfg][0x7a3e9d9a00] Settings 0x7a3e9d9a40 Updated
299: Configuration set, 0x7a3e9d9a00
300: [conn][0x7a3eacc010] QUIC Version: 0x1000000
301: [conn][0x7a3eacc010] Handshake start
302: Encoding Transport Parameters (Server = 0)
315: TLS context Created
316: Sending 285 handshake bytes (Level = 0)
```

Server side: new connection indicated to the application, then a configuration is created and destroyed (settings dump between lines 477 and 525 omitted):

```text
390: Peer Transport Parameters Set
391: Datagram send shutdown
392: [conn][0x7a3eace810] Unregistered from 0x7a3f27d400
393: [conn][0x7a3eace810] Registered with 0x7a3f27d180
394: [conn][0x7a3eace810] (SeqNum=0) New Source CID: c8179058ff6878e5ec
395: [list][0x7a3ea1e400] Indicating NEW_CONNECTION 0x7a3eace810
474: [ api] Enter 5 (0x7a3f27d180).
475: [cnfg][0x7a3e9d9c00] Failed to open app specific settings, 0x66
476: [cnfg][0x7a3e9d9c00] Created, Registration=0x7a3f27d180
477: [cnfg][0x7a3e9d9c00] Settings 0x7a3e9d9c40 Updated
...
526: [ api] Exit 0
527: [ api] Enter 6 (0x7a3e9d9c00).
528: [cnfg][0x7a3e9d9c00] Cleaning up
529: [cnfg][0x7a3e9d9c00] Destroyed
530: [ api] Exit
```

No line between the server's `Configuration Created` and `Destroyed` mentions a credential, TLS context or handshake data. The server TLS context is never created: the only `TLS context Created` / `Sending 285 handshake bytes` lines are the client's (lines 315 and 316). Next the connection is shut down by the application and closed:

```text
542: [conn][0x7a3eace810] App Shutdown: 0 (Remote=0)
543: [conn][0x7a3eace810] Execute: 4
544: [conn][0x7a3eace810] Flushing Send. Allowance=3660 bytes
545: [pack][1099511627779] Created in batch 1099511627779
546: [S][TX][34] LH Ver:0x1000000 DestCid: SrcCid:c8179058ff6878e5ec Type:I (Token 0 bytes) (Payload 1241 bytes)
547: [S][TX][34]   CONN_CLOSE ErrorCode:0xB FrameType:0
553: [data][0x7a4046c000] Send 1260 bytes in 1 buffers (segment=0) Dst=127.0.0.1:64191, Src=127.0.0.1:60238
572: [C][RX][34]   CONN_CLOSE ErrorCode:0xB FrameType:0
573: [C][RX][34]   PADDING Len:1217
574: [conn][0x7a3eacc010][RX][34]  (1244 bytes)
575: [conn][0x7a3eacc010] Received APPLICATION_ERROR error, delaying close in expectation of a 1-RTT CONNECTION_CLOSE frame.
581: Indicating QUIC_CONNECTION_EVENT_SHUTDOWN_INITIATED_BY_TRANSPORT [0x69]
582: [conn][0x7a3eacc010] STATS: SRtt=30342 CongestionCount=0 PersistentCongestionCount=0 SendTotalBytes=1220 RecvTotalBytes=2520 CongestionWindow=12200 Cc=Cubic EcnCongestionCount=0
583: [conn][0x7a3eacc010] STATS: SendTotalPackets=1 SendSuspectedLostPackets=0 SendSpuriousLostPackets=0 RecvTotalPackets=2 RecvReorderedPackets=0 RecvDroppedPackets=0 RecvDuplicatePackets=0 RecvDecryptionFailures=0
584: [conn][0x7a3eacc010] Transport Shutdown: 11 (Remote=1) (QS=0)
```

Handshake-related lines in the whole trace (`grep -n -i "tls\|handshake"`):

```text
23: [sett] HandshakeIdleTimeoutMs = 10000
26: [sett] TlsClientMaxSendBuffer = 4096
27: [sett] TlsServerMaxSendBuffer = 8192
90: [sett] HandshakeIdleTimeoutMs = 10000
93: [sett] TlsClientMaxSendBuffer = 4096
94: [sett] TlsServerMaxSendBuffer = 8192
199: [sett] HandshakeIdleTimeoutMs = 10000
202: [sett] TlsClientMaxSendBuffer = 4096
203: [sett] TlsServerMaxSendBuffer = 8192
263: [sett] HandshakeIdleTimeoutMs = 10000
266: [sett] TlsClientMaxSendBuffer = 4096
267: [sett] TlsServerMaxSendBuffer = 8192
301: [conn][0x7a3eacc010] Handshake start
315: TLS context Created
316: Sending 285 handshake bytes (Level = 0)
495: [sett] HandshakeIdleTimeoutMs = 10000
498: [sett] TlsClientMaxSendBuffer = 4096
499: [sett] TlsServerMaxSendBuffer = 8192
626:   TUnit.Engine.Exceptions.TestFailedException: [Test Failure] AuthenticationException: Authentication failed because the remote party sent a TLS alert: 'UserCanceled'.
```

## What I did not do

- The quictls `openssl` application check (not built).
- No managed-side trace of the exception in `ConnectionOptionsCallback`; the link between the Export failure and the server abort is inferred from the two raw results above.

## Started and stopped

Started: one `dotnet run` of the throwaway project, one msquic trace build (`pwsh`, `-j2`, `nice`), one test-host run. All finished. Deleted afterwards: the trace build folder, the throwaway project, the test-host rebuild artifacts, `dotnet build-server shutdown` run.

## 3. Re-run after the fix (repo `main` at `6a7fea1`, which contains `848a086` "test: load the loopback certificate with an exportable key")

Same laptop and the same ad hoc signed library as the first run (`~/build/msquic-v2.6.4/out/osx-arm64/libmsquic.dylib`, not the trace build; sha256 `83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b`, 3,520,944 bytes). The trace build was deleted and not used (the owner skipped it). No `DYLD_*` variable was set (`env | grep -c "^DYLD_"` printed 0).

| Step | Command | Exit | Result |
| --- | --- | --- | --- |
| Build | `dotnet build OpenTransport.Quic.slnx -c Release -m:1` (nice) | 0 | 0 Warning(s), 0 Error(s) |
| TUnit host | `./OpenTransport.Quic.Tests` with the dylib beside it | 0 | `Passed!` total 13, failed 0, succeeded 8, skipped 5 (slice D1), 3.9 s |
| AOT publish | `dotnet publish tests/AotSmoke -c Release -r osx-arm64 -p:TrimmerSingleWarn=false -m:1` | 0 | published |
| AOT run | `./AotSmoke` with the dylib beside it | 0 | `OK: stream echo over loopback` and `OK: wrong pin refused with a resource message` |
| TUnit, Homebrew denied | the same host under `sandbox-exec` denying reads of `/opt/homebrew` and `/usr/local/lib` | 0 | `Passed!` total 13, failed 0, succeeded 8, skipped 5 |
| AOT, Homebrew denied | the same under that sandbox | 0 | the same two `OK:` lines |

Before the fix (`results/mac/2026-11-30.md`) the same library gave 2 failed tests and an AOT exit 134; the two earlier failures are gone and the 5 skipped tests are the slice D1 datagram tests, unchanged. Homebrew's `libmsquic` 2.6.4 exists on this host and was not involved (the loader looks in the application directory only; the earlier no-dylib runs failed to load msquic although Homebrew's library was installed).

Rosetta / x64: **not done.** Rosetta is installed (`arch -x86_64 /usr/bin/true` runs), but it needs a separate x64 build of the library and an x64 test host, which is not trivial here.

Started and stopped (this re-run): one `dotnet build`, one `dotnet publish`, the test host and the AOT executable (plain and under `sandbox-exec`); all finished. Cleanup repeated: `dotnet build-server shutdown`, the clone's `bin`/`obj` deleted, scratch logs deleted.

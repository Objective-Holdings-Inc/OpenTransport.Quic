<!-- markdownlint-disable MD013 -->

# macOS functional suite (ported upstream tests), 2026-11-30 run

Host: Apple M4 Max laptop, macOS 27.2.1 (26B131), arm64, .NET SDK 11.0.100. Repo `main` at `132db2597b18302a18b9e94550f9b398073a5d42`. Library: the self-built, ad hoc signed `libmsquic.dylib` (msquic v2.6.4, quictls), sha256 `83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b`, copied beside the host; no `DYLD_*` variable, Homebrew not involved. The host reported at start: `MsQuic supported and using 'msquic 2.6.4.0 (4504c53564948c8075d6854a08c77e574c5cd3f9)' (OpenSSL).`

## Result

**total 483, failed 1, succeeded 474, skipped 8, duration 2 m 28 s** (single-threaded, `nice`, through the host's build lane, hard limit 40 min not reached). Host exit code 2 (one failure).

On Linux the owner expects 478 passed and 5 skipped; here 474 passed, 8 skipped and 1 failed (474 + 8 + 1 = 483).

## Steps

| Step | Command | Exit | Result |
| --- | --- | --- | --- |
| Build | `dotnet build tests/OpenTransport.Quic.FunctionalTests -c Release -m:1` | 0 | 0 Warning(s), 0 Error(s), 14.5 s |
| Library | copied beside `bin/Release/net11.0/OpenTransport.Quic.FunctionalTests` | | sha256 as above |
| Run | `TESTINGPLATFORM_TELEMETRY_OPTOUT=1 ./OpenTransport.Quic.FunctionalTests --parallel none --max-threads 1` | 2 | see above |

Parallelism switch: the host does **not** accept `--maximum-parallel-tests` (the word does not appear in `--help`). Its parallelism options are `--parallel` and `--max-threads`; I used `--parallel none --max-threads 1`. Help excerpt:

```text
    --max-threads
        Set maximum thread count for collection parallelization.
            default   - run with default (1 thread per CPU thread)
            unlimited - run with unbounded thread count
            (integer) - use exactly this many threads (e.g., '2' = 2 threads)
            (float)x  - use a multiple of CPU threads (e.g., '2.0x' = 2.0 * the number of CPU threads)

    --method-display
    --parallel
        Change test parallelization.
            none        - turn off parallelization
            collections - parallelize by collections [default]
            all         - parallelize all tests

    --parallel-algorithm
        Change the parallelization algorithm.
            conservative - start the minimum number of tests [default]
            aggressive   - start as many tests as possible

    --pre-enumerate-theories
```

Not run, as instructed: `OpenTransport.Quic.DifferentialTests` (framework `System.Net.Quic`, unusable on macOS) and `OpenTransport.Quic.HostNameTests` (compares both libraries).

## The failing test, verbatim

```text
failed System.Net.Quic.Tests.MsQuicTests.ConnectWithCertificateChain (42ms)
  Xunit.MicrosoftTestingPlatform.XunitException: System.Security.Authentication.AuthenticationException : The remote certificate was rejected by the provided RemoteCertificateValidationCallback.
    at OpenTransport.Quic.QuicConnection.SslConnectionOptions.ValidateCertificate(X509Certificate2 certificate, Span`1 certData, ReadOnlySpan`1 chainData) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.SslConnectionOptions.cs:240
    at OpenTransport.Quic.QuicConnection.SslConnectionOptions.StartAsyncCertificateValidation(IntPtr certificatePtr, IntPtr chainPtr)
    at OpenTransport.Quic.ValueTaskSource.System.Threading.Tasks.Sources.IValueTaskSource.GetResult(Int16 token) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/Internal/ValueTaskSource.cs:178
    at OpenTransport.Quic.QuicConnection.FinishConnectAsync(QuicClientConnectionOptions options, CancellationToken cancellationToken) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.cs:457
    at OpenTransport.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|31_0(QuicClientConnectionOptions options, CancellationToken cancellationToken) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.cs:88
    at OpenTransport.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|31_0(QuicClientConnectionOptions options, CancellationToken cancellationToken) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.cs:103
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:222
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:257
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:191
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:191
    at System.Net.Quic.Tests.MsQuicTests.ConnectWithCertificateChain() in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicTests.cs:236
    --- End of stack trace from previous location ---
  Standard output
    Certificate validation failed with RemoteCertificateChainErrors
    Chain has 5 elements
    Element subject CN=localhost, O=MsQuicTests and issuer CN=A Revocation Test CA 2, O=MsQuicTests
    Element status len 1
    Status:  RevocationStatusUnknown: An incomplete certificate revocation check occurred.
    Element subject CN=A Revocation Test CA 2, O=MsQuicTests and issuer CN=A Revocation Test CA 1, O=MsQuicTests
    Element status len 0
    Element subject CN=A Revocation Test CA 1, O=MsQuicTests and issuer CN=A Revocation Test CA 0, O=MsQuicTests
    Element status len 0
    Element subject CN=A Revocation Test CA 0, O=MsQuicTests and issuer CN=A Revocation Test Root, O=MsQuicTests
    Element status len 0
    Element subject CN=A Revocation Test Root, O=MsQuicTests and issuer CN=A Revocation Test Root, O=MsQuicTests
    Element status len 0
    Server failed with System.AggregateException: One or more errors occurred. (Authentication failed because the remote party sent a TLS alert: 'UserCanceled'.)
     ---> System.Security.Authentication.AuthenticationException: Authentication failed because the remote party sent a TLS alert: 'UserCanceled'.
       at OpenTransport.Quic.QuicConnection.HandleEventShutdownInitiatedByTransport(_SHUTDOWN_INITIATED_BY_TRANSPORT_e__Struct& data) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.cs:line 664
       at OpenTransport.Quic.QuicConnection.HandleConnectionEvent(QUIC_CONNECTION_EVENT& connectionEvent) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.cs:line 782
       at OpenTransport.Quic.QuicConnection.NativeCallback(QUIC_HANDLE* connection, Void* context, QUIC_CONNECTION_EVENT* connectionEvent) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicConnection.cs:line 826
    --- End of stack trace from previous location ---
       at OpenTransport.Quic.ValueTaskSource.System.Threading.Tasks.Sources.IValueTaskSource.GetResult(Int16 token) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/Internal/ValueTaskSource.cs:line 178
       at OpenTransport.Quic.QuicListener.StartConnectionHandshake(QuicConnection connection, SslClientHelloInfo clientHello) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicListener.cs:line 251
       at OpenTransport.Quic.QuicListener.AcceptConnectionAsync(CancellationToken cancellationToken) in ~/Repos/Personal/OpenTransport.Quic/src/OpenTransport.Quic/Quic/QuicListener.cs:line 195
       --- End of inner exception stack trace ---
    
```

Reading: the one failure is not the earlier "cannot be exported" error. A search of the whole log for `cannot be retrieved`, `does not permit` and `export` finds nothing. In `ConnectWithCertificateChain` the client's validation callback (in the library under test, `QuicConnection.SslConnectionOptions.ValidateCertificate`, line 240) rejected the server certificate because the chain built by the macOS Security framework reports `RevocationStatusUnknown: An incomplete certificate revocation check occurred.` on the leaf (`CN=localhost, O=MsQuicTests`, issued by `A Revocation Test CA 2`); the server side then sees the client's `UserCanceled` alert. That is a platform difference in chain building with a revocation test PKI, not a handshake or credential problem. I did not check whether the test expects revocation checking to be disabled or offline on non-Windows hosts.

## Skipped tests (8), with the host's reason

```text
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.UnsupportedPlatforms_ThrowsPlatformNotSupportedException (0ms)
  Condition MsQuicPlatformDetectionTests.IsQuicUnsupported is false
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.SupportedLinuxPlatformsWithMsQuic_IsSupportedIsTrue (0ms)
  Test is specific to Linux
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.SupportedLinuxPlatforms_IsSupportedIsTrue (0ms)
  Condition PlatformDetection.IsInHelix is false
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.SupportedWindowsPlatforms_IsSupportedIsTrue (0ms)
  Test is specific to Windows
skipped System.Net.Quic.Tests.MsQuicTests.CertificateCallbackThrowPropagates (0ms)
  Active issue https://github.com/dotnet/runtime/issues/114912
skipped System.Net.Quic.Tests.MsQuicTests.Server_CertificateWithEphemeralKey_Throws (0ms)
  Condition QuicTestCollection.IsUsingSchannelBackend is false
skipped System.Net.Quic.Tests.MsQuicTests.Client_CertificateWithEphemeralKey_Throws (0ms)
  Condition QuicTestCollection.IsUsingSchannelBackend is false
skipped System.Net.Quic.Tests.QuicListenerTests.ListenOnAlreadyUsedPort_Throws_AddressInUse (0ms)
  Active issue https://github.com/dotnet/runtime/issues/83012
```

The skip reasons are conditions of the ported tests (platform-specific tests, an active upstream issue, or the Schannel backend). Which five of these eight are skipped on Linux I cannot tell from here; the three that name Linux or Windows ("Test is specific to Linux", "Test is specific to Windows") and `IsInHelix` are the likeliest extras.

MsQuic counters printed at the end of the run: `CONN_CREATED 5256`, `CONN_HANDSHAKE_FAIL 1258`, `CONN_APP_REJECT 1234`, `CONN_LOAD_REJECT 0`. Unobserved exceptions: 0 different types.

## Started and stopped

Started: one `dotnet build` and one run of the test host (about 2.5 min), both through the host's build lane. Both finished. Cleanup: `dotnet build-server shutdown`, the clone's `bin`/`obj` and scratch logs deleted, nothing left running. Kept: the clone and the 3.5 MB library under `~/build/msquic-v2.6.4/out/osx-arm64/`.

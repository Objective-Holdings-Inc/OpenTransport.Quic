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

## Baseline: the framework `System.Net.Quic` on macOS (DifferentialTests), added 2026-11-30

Question from the owner: does the real `System.Net.Quic` fail `MsQuicTests.ConnectWithCertificateChain` on macOS too? Repo `main` at `19b054a4d2064460a3ddc2304cab1694f66e43b2`, project `tests/OpenTransport.Quic.DifferentialTests` (the same ported tests built against the framework's `System.Net.Quic`), same host and switches as above.

Setup (dev/test only, for this project and nothing else): `DYLD_FALLBACK_LIBRARY_PATH=/opt/homebrew/lib`, so the framework finds Homebrew's `libmsquic` 2.6.4 (`brew list --versions libmsquic` prints `libmsquic 2.6.4`). The self-built library was not beside the host, and the OpenTransport library does not read that variable. Command: `TESTINGPLATFORM_TELEMETRY_OPTOUT=1 DYLD_FALLBACK_LIBRARY_PATH=/opt/homebrew/lib nice -n 10 timeout 2400 ./OpenTransport.Quic.DifferentialTests --parallel none --max-threads 1`, through the host's build lane. Build `-m:1`: 0 warnings, 0 errors. Host first line: `MsQuic supported and using 'libmsquic.dylib 2.6.4.0 (Unknown)' (OpenSSL).` (Homebrew's build, not the self-built quictls one.)

Note: my first probe used a `--filter` expression in the wrong syntax and the host answered `Zero tests ran` (exit 8) with and without the variable; that says nothing about loading msquic. I did not separately measure whether the framework loads msquic without the variable.

### Baseline result

**total 483, failed 3, succeeded 472, skipped 8**, duration 2 m 24 s, host exit 2.

### Failures, verbatim

```text
failed System.Net.Quic.Tests.MsQuicTests.ConnectWithCertificateChain (41ms)
  Xunit.MicrosoftTestingPlatform.XunitException: System.Security.Authentication.AuthenticationException : The remote certificate was rejected by the provided RemoteCertificateValidationCallback.
    at System.Net.Quic.QuicConnection.SslConnectionOptions.ValidateCertificate(X509Certificate2 certificate, Span`1 certData, Span`1 chainData)
    at System.Net.Quic.QuicConnection.SslConnectionOptions.StartAsyncCertificateValidation(IntPtr certificatePtr, IntPtr chainPtr)
    at System.Net.Quic.ValueTaskSource.System.Threading.Tasks.Sources.IValueTaskSource.GetResult(Int16 token)
    at System.Net.Quic.QuicConnection.FinishConnectAsync(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|2_0(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|2_0(QuicClientConnectionOptions options, CancellationToken cancellationToken)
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
       at System.Net.Quic.QuicConnection.HandleEventShutdownInitiatedByTransport(_SHUTDOWN_INITIATED_BY_TRANSPORT_e__Struct& data)
       at System.Net.Quic.QuicConnection.HandleConnectionEvent(QUIC_CONNECTION_EVENT& connectionEvent)
       at System.Net.Quic.QuicConnection.NativeCallback(QUIC_HANDLE* connection, Void* context, QUIC_CONNECTION_EVENT* connectionEvent)
    --- End of stack trace from previous location ---
       at System.Net.Quic.ValueTaskSource.System.Threading.Tasks.Sources.IValueTaskSource.GetResult(Int16 token)
       at System.Net.Quic.QuicListener.StartConnectionHandshake(QuicConnection connection, SslClientHelloInfo clientHello)
       at System.Net.Quic.QuicListener.AcceptConnectionAsync(CancellationToken cancellationToken)
       at System.Runtime.CompilerServices.AsyncHelpers.RuntimeAsyncTask`1.DispatchContinuations()
       --- End of inner exception stack trace ---
    
failed System.Net.Quic.Tests.MsQuicTests.ClientSendsSniServerReceives_Ok(hostname: "żółćgęśląjaźń.红烧.照り焼き") (0ms)
  Xunit.MicrosoftTestingPlatform.XunitException: System.Security.Authentication.AuthenticationException : Authentication failed: Status code: QUIC_STATUS_TLS_ERROR.
    at System.Net.Quic.QuicConnection.HandleEventShutdownInitiatedByTransport(_SHUTDOWN_INITIATED_BY_TRANSPORT_e__Struct& data)
    at System.Net.Quic.QuicConnection.HandleConnectionEvent(QUIC_CONNECTION_EVENT& connectionEvent)
    at System.Net.Quic.QuicConnection.NativeCallback(QUIC_HANDLE* connection, Void* context, QUIC_CONNECTION_EVENT* connectionEvent)
    --- End of stack trace from previous location ---
    at System.Net.Quic.ValueTaskSource.System.Threading.Tasks.Sources.IValueTaskSource.GetResult(Int16 token)
    at System.Net.Quic.QuicConnection.FinishConnectAsync(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|2_0(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|2_0(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:222
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:257
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:191
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:191
    at System.Net.Quic.Tests.MsQuicTests.SniTestCore(String hostname, Boolean shouldSendSni) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicTests.cs:1455
    --- End of stack trace from previous location ---
failed System.Net.Quic.Tests.MsQuicTests.ClientSendsSniServerReceives_Ok(hostname: "a") (0ms)
  Xunit.MicrosoftTestingPlatform.XunitException: System.Security.Authentication.AuthenticationException : Authentication failed: Status code: QUIC_STATUS_TLS_ERROR.
    at System.Net.Quic.QuicConnection.HandleEventShutdownInitiatedByTransport(_SHUTDOWN_INITIATED_BY_TRANSPORT_e__Struct& data)
    at System.Net.Quic.QuicConnection.HandleConnectionEvent(QUIC_CONNECTION_EVENT& connectionEvent)
    at System.Net.Quic.QuicConnection.NativeCallback(QUIC_HANDLE* connection, Void* context, QUIC_CONNECTION_EVENT* connectionEvent)
    --- End of stack trace from previous location ---
    at System.Net.Quic.ValueTaskSource.System.Threading.Tasks.Sources.IValueTaskSource.GetResult(Int16 token)
    at System.Net.Quic.QuicConnection.FinishConnectAsync(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|2_0(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.QuicConnection.<ConnectAsync>g__StartConnectAsync|2_0(QuicClientConnectionOptions options, CancellationToken cancellationToken)
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:222
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:257
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:191
    at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:191
    at System.Net.Quic.Tests.MsQuicTests.SniTestCore(String hostname, Boolean shouldSendSni) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/MsQuicTests.cs:1455
    --- End of stack trace from previous location ---
```

### Skipped (8), verbatim

```text
skipped System.Net.Quic.Tests.QuicListenerTests.ListenOnAlreadyUsedPort_Throws_AddressInUse (0ms)
  Active issue https://github.com/dotnet/runtime/issues/83012
skipped System.Net.Quic.Tests.MsQuicTests.Client_CertificateWithEphemeralKey_Throws (0ms)
  Condition QuicTestCollection.IsUsingSchannelBackend is false
skipped System.Net.Quic.Tests.MsQuicTests.CertificateCallbackThrowPropagates (0ms)
  Active issue https://github.com/dotnet/runtime/issues/114912
skipped System.Net.Quic.Tests.MsQuicTests.Server_CertificateWithEphemeralKey_Throws (0ms)
  Condition QuicTestCollection.IsUsingSchannelBackend is false
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.SupportedLinuxPlatformsWithMsQuic_IsSupportedIsTrue (0ms)
  Test is specific to Linux
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.UnsupportedPlatforms_ThrowsPlatformNotSupportedException (0ms)
  Condition MsQuicPlatformDetectionTests.IsQuicUnsupported is false
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.SupportedWindowsPlatforms_IsSupportedIsTrue (0ms)
  Test is specific to Windows
skipped System.Net.Quic.Tests.MsQuicPlatformDetectionTests.SupportedLinuxPlatforms_IsSupportedIsTrue (0ms)
  Condition PlatformDetection.IsInHelix is false
```

### Counters and unobserved exceptions, verbatim

```text
MsQuic Counters:
    CONN_CREATED 5254
    CONN_HANDSHAKE_FAIL 1260
    CONN_APP_REJECT 1234
    CONN_LOAD_REJECT 0

Unobserved exceptions of 1 different types: 
Count 2: System.AggregateException: A Task's exception(s) were not observed either by Waiting on the Task or accessing its Exception property. As a result, the unobserved exception was rethrown by the finalizer thread. (Cannot access a disposed object.
Object name: 'System.Net.Quic.QuicListener'.)
 ---> System.ObjectDisposedException: Cannot access a disposed object.
Object name: 'System.Net.Quic.QuicListener'.
   at System.Net.Quic.QuicListener.DisposeAsync()
   at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListenerOptions listenerOptions) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:line 191
   at System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1.AsyncStateMachineBox`1.ExecutionContextCallback(Object s)
   at System.Threading.ExecutionContext.RunInternal(ExecutionContext executionContext, ContextCallback callback, Object state)
   at System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1.AsyncStateMachineBox`1.MoveNext(Thread threadPoolThread, Flags flags)
   at System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1.AsyncStateMachineBox`1.MoveNext(Thread threadPoolThread)
   at System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1.AsyncStateMachineBox`1.MoveNext()
   at System.Threading.Tasks.AwaitTaskContinuation.RunOrScheduleAction(IAsyncStateMachineBox box, Boolean allowInlining)
   at System.Threading.Tasks.Task.RunContinuations(Object continuationObject)
   at System.Threading.Tasks.Task.FinishStageTwo()
   at System.Threading.Tasks.Task.TrySetException(Object exceptionObject)
   at System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1.SetException(Exception exception, Task`1& taskField)
   at System.Net.Quic.Tests.QuicTestBase.CreateConnectedQuicConnection(QuicClientConnectionOptions clientOptions, QuicListener listener) in ~/Repos/Personal/OpenTransport.Quic/tests/ThirdParty/System.Net.Quic/tests/FunctionalTests/QuicTestBase.cs:line 257
   at System.Threading.ExecutionContext.RunInternal(ExecutionContext executionContext, ContextCallback callback, Object state)
   at System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1.AsyncStateMachineBox`1.MoveNext()
   at System.Threading.Tasks.AwaitTaskContinuation.RunOrScheduleAction(IAsyncStateMachineBox box, Boolean allowInlining)
   at System.Threading.Tasks.Task.RunContinuations(Object continuationObject)
   at System.Threading.Tasks.Task.FinishStageTwo()
   at System.Threading.Tasks.Task.TrySetException(Object exceptionObject)
   at System.Threading.ThreadPoolWorkQueue.Dispatch()
   at System.Threading.PortableThreadPool.WorkerThread.WorkerDoWork(PortableThreadPool threadPoolInstance)
   at System.Threading.PortableThreadPool.WorkerThread.WorkerThreadStart()
   at System.Threading.Thread.StartCallback(Thread* pThread)
--- End of stack trace from previous location ---
   at System.Net.Quic.QuicListener.AcceptConnectionAsync(CancellationToken cancellationToken)
   at System.Runtime.CompilerServices.AsyncHelpers.RuntimeAsyncTask`1.DispatchContinuations()
   --- End of inner exception stack trace ---
```

### Per-test comparison with the OpenTransport library (FunctionalTests: 474 passed, 1 failed, 8 skipped)

Both hosts run the same 483 tests. Passing tests are all those not listed in a table; failures and skips were compared by test name.

| Test | OpenTransport.Quic (self-built quictls dylib) | Framework `System.Net.Quic` (Homebrew dylib) |
| --- | --- | --- |
| `MsQuicTests.ConnectWithCertificateChain` | **failed**: `RemoteCertificateChainErrors`, leaf `RevocationStatusUnknown: An incomplete certificate revocation check occurred.` | **failed, identically**: same message, same 5-element chain, same status, same server-side `UserCanceled` |
| `MsQuicTests.ClientSendsSniServerReceives_Ok(hostname: "a")` | passed | **failed**: `AuthenticationException : Authentication failed: Status code: QUIC_STATUS_TLS_ERROR.` |
| `MsQuicTests.ClientSendsSniServerReceives_Ok(hostname: "żółćgęśląjaźń.红烧.照り焼き")` | passed | **failed**: the same `QUIC_STATUS_TLS_ERROR` |
| the 8 skipped tests | `UnsupportedPlatforms_ThrowsPlatformNotSupportedException`, `SupportedLinuxPlatformsWithMsQuic_IsSupportedIsTrue`, `SupportedLinuxPlatforms_IsSupportedIsTrue`, `SupportedWindowsPlatforms_IsSupportedIsTrue`, `CertificateCallbackThrowPropagates`, `Server_CertificateWithEphemeralKey_Throws`, `Client_CertificateWithEphemeralKey_Throws`, `ListenOnAlreadyUsedPort_Throws_AddressInUse` | the same 8 names, the same reasons |

Other differences between the two runs: the OpenTransport run reported `Unobserved exceptions of 0 different types`; the framework run reported 1 type, count 2 (`ObjectDisposedException` on `System.Net.Quic.QuicListener` surfacing from the two failed SNI tests' teardown). Counters: `CONN_CREATED` 5256 against 5254, `CONN_HANDSHAKE_FAIL` 1258 against 1260 (the two extra failed handshakes are the two SNI tests); `CONN_APP_REJECT` 1234 in both.

Reading: `ConnectWithCertificateChain` fails the same way with the framework's own `System.Net.Quic` on this Mac, so that failure comes from the platform (macOS chain building with the revocation test PKI) and not from the OpenTransport library. The only differences are two SNI tests that fail on the baseline and pass with OpenTransport. The baseline uses Homebrew's `libmsquic` (an OpenSSL-based build) while OpenTransport used the self-built quictls library, so the library build may be the reason; I did not investigate it.

Started and stopped: one `dotnet build`, three runs of the DifferentialTests host (two filtered probes, one full run), all finished. Cleanup: `dotnet build-server shutdown`, the clone's `bin`/`obj` and scratch logs deleted, nothing left running.

# Native AOT and trimming (D8)

Status: gate in place for linux-x64; Windows and macOS rows are for the hosts (commands below). Design lock D8: every library is
Native AOT and trim compatible, the analyzers are on, an AOT publish runs in CI, and there is no reflection-only path.
Contract rule 11 in [AGENTS.md](../../AGENTS.md) says the same. This page records what is verified and how to repeat it.

## 1. The gate: one command

```text
dotnet Scripts/AotCheck.cs                    # publish and run for the runtime identifier of the host
dotnet Scripts/AotCheck.cs --rid win-x64      # another identifier (the host must be able to link it)
dotnet Scripts/AotCheck.cs --only AotSmoke    # one project
dotnet Scripts/AotCheck.cs --keep             # keep the published trees after a PASS
OT_PUBLISH_ARGS="-m:1" dotnet Scripts/AotCheck.cs   # extra arguments for every `dotnet publish` (a small host)
```

On a shared machine set `OT_BUILD_RUNNER` to the build slot runner; every `dotnet clean` and `dotnet publish` of the script
then runs through it. `OT_PUBLISH_ARGS` adds space-separated arguments to every `dotnet publish` (an environment variable, because
`dotnet` takes arguments such as `-p:` before the script sees them). The script:

1. asks MSBuild (`-getProperty`) for `IsAotCompatible`, `IsTrimmable`, `EnableTrimAnalyzer`, `EnableAotAnalyzer` and
   `EnableSingleFileAnalyzer` of `src/OpenTransport.Quic`, `src/OpenTransport.Quic.Native` and `src/OpenTransport.WebTransport`
   and fails when one is not `true`;
2. for `tests/AotSmoke` (QUIC: stream echo, datagram echo, a refused pin), `tests/AotSmoke.WebTransport` (listener, session, stream
   echo, datagram echo, clean close) and `tests/BrowserInterop.Server` (the browser kit): runs `dotnet clean` (an up-to-date
   build prints no warnings, so every run compiles and links again), then `dotnet publish -c Release -r <rid> -p:PublishAot=true`;
3. fails on any output line that names a warning (compiler, trim and AOT analyzers, ILCompiler, linker, NuGet) and on a
   non-zero exit of the publish (the repository turns warnings into errors, so the publish fails first; the scan is the second
   net for the steps that do not honour that setting);
4. runs the two smokes (2 minutes each at most) and fails on a non-zero exit or on a warning line in their output.

Exit code 0 means everything passed; `1` a check failed; `2` a usage error, or a command that cannot be started or a file that cannot be read or
written (an `ERROR:` line names the exception and its message; nothing is swallowed). The published trees are removed after a PASS and kept after a FAIL, for
diagnosis; `--keep` keeps them after a PASS too. The standard output and error of the msbuild property query are read at the same time, so a full pipe cannot stall it. The script was proven to fail: with a call of
`Type.GetType(string)` injected into `tests/AotSmoke/Program.cs` the publish stopped with `IL2057` and the script exited 1
(the injected line was removed again).

`.github/workflows/ci.yml` publishes and runs only `tests/AotSmoke`. Replacing that step by this command, and adding the
macOS and Windows jobs, is the owner's (open point Q2-Q6, which this page does not close because workflows are not touched here).

## 2. Verified

| Row | Result |
| --- | --- |
| linux-x64 (this package, 2026-12-02, SDK 11.0.100, clang 21.1.8, msquic 2.6.4 from packages.microsoft.com) | `dotnet Scripts/AotCheck.cs` exit 0. All three projects publish with 0 warnings and 0 errors. `AotSmoke` prints three `OK:` lines (stream echo, datagram echo, wrong pin refused with a resource message), `AotSmoke.WebTransport` prints three (stream echo, datagram echoed, session closed); both exit 0. Property check: the five properties are `true` for the three library projects. |
| win-x64 | Last recorded by the host on 2026-11-30 ([results/win/2026-12-01.md](../../results/win/2026-12-01.md)): `AotSmoke` publishes and runs. The WebTransport smoke, the browser server and this script have not been run there. **Host to run** (section 3). |
| osx-arm64 | Last recorded on 2026-12-01 ([results/mac/2026-12-01-native-package.md](../../results/mac/2026-12-01-native-package.md)): `AotSmoke` published and ran with the packaged msquic library, exit 0. The WebTransport smoke, the browser server and this script have not been run there. **Host to run** (section 3). |
| win-arm64 | Not run: the ARM64 C++ build tools are not installed on the Windows host. |

Published sizes on linux-x64 (stripped of nothing, symbols beside): `AotSmoke` 6.6 MB, `AotSmoke.WebTransport` 7.1 MB,
`BrowserInterop.Server` 7.1 MB.

## 3. Commands for the Windows and macOS hosts

Run from the checkout, each in its own session, and paste the output into `results/<host>/<date>.md`.

```text
# Windows (Visual Studio C++ x64 build tools installed), PowerShell, one job at a time on a small host
$env:OT_PUBLISH_ARGS = "-m:1 -p:TrimmerSingleWarn=false"; dotnet Scripts/AotCheck.cs --rid win-x64

# macOS on Apple silicon (Xcode command line tools installed)
OT_PUBLISH_ARGS="-m:1 -p:TrimmerSingleWarn=false" dotnet Scripts/AotCheck.cs --rid osx-arm64
```

`-p:TrimmerSingleWarn=false` makes the linker report each trim warning on its own line instead of one summary line, so the scan
sees what an analyzer would; it changes nothing else.

## 4. Reflection and dynamic code in the libraries

The search over `src/OpenTransport.Quic`, `src/OpenTransport.Quic.Native` and `src/OpenTransport.WebTransport` (generated
code in `obj/` excluded):

```text
grep -rnE 'typeof\(|\.GetType\(\)|Activator|MakeGenericType|Assembly\.|Reflection' src --include=*.cs
grep -rnE 'GetMethod\(|GetProperty\(|GetField\(|GetCustomAttribute|GetDelegateForFunctionPointer|CreateDelegate|Expressions|DynamicallyAccessed|RequiresUnreferencedCode|RequiresDynamicCode|UnsafeAccessor|Enum\.GetValues|JsonSerializer' src --include=*.cs
```

The second search finds nothing. The first finds the following; none is a reflection-only path, and none looks a member up by name.

| Where | What | Why it is safe |
| --- | --- | --- |
| `Quic/Internal/MsQuicApi.cs:209,210` (library load) | `typeof(MsQuicApi).Assembly` as the argument of `NativeLibrary.TryLoad` | A type handle and the assembly of a type the code names: the loader needs the assembly to resolve the default search path. No member is looked up. |
| `Loading/MsQuicApi.PackagedLibrary.cs:98` | `typeof(MsQuicApi).Assembly.Location` | `Location` is empty in a single-file or Native AOT app, and the code then searches the application directory only. The `IL3000` suppression says so. It is one of the two trim or AOT suppressions of the three projects; the other is the `IL2026` of `NetEventSource.Common.cs:187`, in the row for that line below. |
| `Common/System/Net/Logging/NetEventSource.Common.cs:106,131,137,143,155` | `value.GetType().Name`, `GetType().GetElementType()` and `GetType().FullName` to format a tracing argument | Reads the name of the type of an object that exists; no member lookup, so no trimming or AOT warning. Runs only when tracing is on, and `EventSourceSupport` is off by default in Native AOT. |
| `Common/System/Net/Logging/NetEventSource.Common.cs:187` | `UnconditionalSuppressMessage("ReflectionAnalysis", "IL2026")` on `WriteEvent(int, string, string, int)` | Upstream's justification is kept: the overload writes the arguments through `EventData` pointers and `WriteEventCore`, which does not need the type information the analyzer warns about. |
| `Common/System/HexConverter.cs` | `[CompExactlyDependsOn(typeof(Ssse3))]` and the like, `typeof(TChar) == typeof(byte)` | Attribute arguments that tell the compiler which instruction sets a method needs, and generic specialisation tests the JIT and ILCompiler fold at compile time. |
| `Quic/QuicListener.cs:376`, `Quic/QuicStream.cs:717`, `Quic/QuicConnection.cs:802` | `[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]` | An attribute argument for the native callbacks; resolved at compile time. |
| `Quic/QuicConnection.cs:392` | `options.RemoteEndPoint.GetType()` in the text of an `ArgumentException` | Error path, name of the type only. |
| `WebTransportListener.cs:215,246`, `Http3/Http3Connection.cs:353` | `exception.GetType().Name` as the reason of a diagnostic event | Error path, name of the type only. |

There is no `DynamicDependency`, `RequiresUnreferencedCode`, `RequiresDynamicCode`, `UnsafeAccessor`, `DllImport` (native calls go
through `NativeLibrary` and function pointers, the Windows certificate calls through source-generated `LibraryImport`), `Activator`,
`MakeGenericType`, expression tree, `System.Reflection` or serializer use in the three projects. D2 forbids reflection into
`System.Net.Quic`, and the architecture test of D2 is its guard.

## 5. Analyzer state

`src/Directory.Build.props` sets `IsAotCompatible` (which implies `IsTrimmable` and turns on the trim and AOT analyzers),
`EnableTrimAnalyzer`, `EnableAotAnalyzer` and `EnableSingleFileAnalyzer`, and the repository turns warnings into errors, so a new
`IL2xxx` or `IL3xxx` is a build error of the library and not a log line. The script checks that these properties are still `true`
(section 1, step 1), so removing one is a failing check.

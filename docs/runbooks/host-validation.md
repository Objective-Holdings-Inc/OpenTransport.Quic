# Host validation runbook (macOS and Windows)

Run on a host the owner has lent for the job. Linux is validated by the agents directly; this
runbook covers the two hosts that cannot run here. The jobs are short and single-threaded. Nothing
may be left running afterwards, and nothing in this runbook changes the host's other work (no
restarts of unrelated apps, stacks or services).

Rules for the runner:

- Work in a clean clone or worktree of `Objective-Holdings-Inc/OpenTransport.Quic` outside any other
  project's folder. Do not enable GitHub Actions and do not create workflow runs.
- Set the repo-local identity before any commit: `git config user.email noreply@objective.holdings`
  (keep the existing name). No other address may appear in a commit or a file.
- Never push to `main`. Push results to a branch named `results/<host>-<yyyy-mm-dd>`.
- No secrets, no product or tenant names in anything you write.
- Single-threaded: pass `-m:1` to dotnet and `-j 2` at most to native builds; stop when the laptop
  or host gets busy.
- Report failures with the exact command, the full output of the failing step, and what you
  checked; do not work around a failure (no disabled checks, no skipped tests, no changed code).
  A failing step is a finding.

## 0. Prerequisites

```sh
dotnet --version      # must report a 11.0.100 SDK (global.json pins it); install it the normal way if absent
git --version
```

Record OS version, CPU architecture and the dotnet version in the result file.

## 1. Build and run the tests that need no native library (all hosts)

```sh
git clone https://github.com/Objective-Holdings-Inc/OpenTransport.Quic.git && cd OpenTransport.Quic
git config user.email noreply@objective.holdings
git checkout <branch or SHA the Orchestrator names; default main>
dotnet tool restore
dotnet build OpenTransport.Quic.slnx -c Release -m:1
./tests/OpenTransport.Quic.Tests/bin/Release/net11.0/OpenTransport.Quic.Tests     # Windows: the .exe
```

Expected on a host with no msquic library: the build succeeds with 0 warnings and 0 errors, and
the tests that do not need a native library pass (`SurfaceParityTests`, `LicenseTests`,
`ArchitectureTests`); the loopback tests fail with a clear "msquic could not be loaded" message.
Report the totals and every failure message verbatim.

## 2. Windows

The framework's `msquic.dll` is loaded from the .NET shared framework directory (decision 2).

```powershell
dotnet build OpenTransport.Quic.slnx -c Release -m:1
.\tests\OpenTransport.Quic.Tests\bin\Release\net11.0\OpenTransport.Quic.Tests.exe
dotnet publish tests/AotSmoke -c Release -r win-x64 -p:TrimmerSingleWarn=false
.\tests\AotSmoke\bin\Release\net11.0\win-x64\publish\AotSmoke.exe
```

The AOT publish needs the Visual Studio C++ build tools; if they are missing, report that and
stop (do not install a toolchain without asking). Report: totals, the msquic.dll version found
(file properties), and every failing test with its message (Schannel certificate validation and the
loader path are the parts never run before).

When the functional suite and the differential baseline exist (slice T1), also run both and report
the per-test outcome matrix.

## 3. macOS (slices N1 and N2)

The macOS native library is built from source. Follow
[native-build-and-packaging.md](../design/native-build-and-packaging.md) section 4 exactly, in a
folder outside `/tmp`, with these changes: build **one architecture at a time** (the host's own
first), run the build with at most two jobs, and sign **ad hoc only** (`codesign --force --sign -`).
The Developer ID path is not used on this host.

After each step in the recipe, record the check it names and its output. At the end:

1. Put the produced `libmsquic.dylib` beside the test host
   (`tests/OpenTransport.Quic.Tests/bin/Release/net11.0/`), then run the TUnit host. The loader looks
   in the application directory only on macOS.
2. Run `dotnet publish tests/AotSmoke -c Release -r osx-arm64 -p:TrimmerSingleWarn=false`, copy the
   dylib beside the published executable, run it with no `DYLD_*` variables set, and report the exit
   code and output.
3. Verify the library is self-contained: `otool -L` shows only system libraries (no `libssl` or
   `libcrypto`), `nm -gU` shows only `_MsQuicOpenVersion` and `_MsQuicClose`, `lipo -info` shows one
   architecture, and `shasum -a 256` of the file.
4. Check that no Homebrew library is needed: run the tests once with `brew list libmsquic` failing
   (or with Homebrew's lib folders absent from the search paths) and say how you set that up.

Fix nothing in the recipe silently: where a step needs a different path or flag (the recipe marks
three [unverified] items), write down exactly what you changed and why, so the recipe can be
corrected.

## 4. Result file

Write `results/<host>/<yyyy-mm-dd>.md` in the clone with: host and OS, architecture, dotnet
version, the commit SHA tested, each step with its command, exit code and the relevant output, test
totals (a run with no test count is a failure), the table of failing tests with messages, the
dylib or dll checks, and what you could not do. Commit it (and nothing else) on
`results/<host>-<yyyy-mm-dd>` and push that branch. Do not leave any process, build server or
temporary folder behind: run `dotnet build-server shutdown`, delete the clone's `artifacts`, and
list what you started and stopped in the result file.

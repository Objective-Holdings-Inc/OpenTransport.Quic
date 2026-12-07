<!-- markdownlint-disable MD013 -->

# macOS datagram validation (2026-11-30 run)

Host: Apple M4 Max laptop, macOS 27.2.1 (26B131), arm64, .NET SDK 11.0.100. Repo `main` at `fd0d6da92edcfc88b27aa000168f899b56ee1502` (contains the datagram core, merge `70b085a`). Library: the same self-built, ad hoc signed `libmsquic.dylib` (msquic v2.6.4, quictls) as in the earlier results, sha256 `83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b`, 3,520,944 bytes, copied beside each test host. No `DYLD_*` variable was set (`env | grep -c "^DYLD_"` printed 0). No trace build was made. The laptop was in use by other work (load average 13 to 30); jobs ran through the host's build lane, `nice -n 10`, `-m:1`.

## Steps

| Step | Command | Exit | Result |
| --- | --- | --- | --- |
| Build | `dotnet build OpenTransport.Quic.slnx -c Release -m:1` | 0 | 0 Warning(s), 0 Error(s), 10.9 s |
| TUnit host, run 1 | `./OpenTransport.Quic.Tests` | 0 | `Passed!` total 31, failed 0, succeeded 31, skipped 0, 26.2 s |
| TUnit host, run 2 | the same | 0 | `Passed!` total 31, failed 0, succeeded 31, skipped 0, 27.0 s |
| TUnit host, run 3 | the same | 0 | `Passed!` total 31, failed 0, succeeded 31, skipped 0, 24.1 s |
| AOT publish | `dotnet publish tests/AotSmoke -c Release -r osx-arm64 -p:TrimmerSingleWarn=false -m:1` | 0 | published |
| AotSmoke, runs 1 to 3 | `./AotSmoke` with the dylib beside it | 0, 0, 0 | each run printed the same three lines (below) |
| TUnit host, Homebrew denied | under `sandbox-exec` denying reads of `/opt/homebrew` and `/usr/local/lib` | 0 | total 31, failed 0, succeeded 31, skipped 0 |
| AotSmoke, Homebrew denied | the same sandbox | 0 | the same three lines |

AotSmoke output, verbatim, in all four runs:

```text
OK: stream echo over loopback
OK: datagram echoed
OK: wrong pin refused with a resource message
```

## Failures

None. Across the three TUnit runs (93 test executions) there was no failure, no skip and no flaky test; the five datagram tests that were skipped in the earlier results (slice D1) now run and pass. Homebrew's `libmsquic` 2.6.4 is installed on this host and was not involved (the loader looks in the application directory only; earlier runs without the dylib failed to load msquic).

## What this shows and does not show

msquic v2.6.4 built from source with quictls loads on macOS arm64 from the application directory, and the library's stream and datagram paths work over loopback in the TUnit host and in a Native AOT executable. Not done: x64 or Rosetta (needs a separate x64 library and host), runs under a loaded or slower machine beyond the three repetitions, and any cross-host traffic.

## Started and stopped

Started: one `dotnet build`, one `dotnet publish`, the TUnit host (3 plain runs, 1 sandboxed) and the AotSmoke executable (3 plain runs, 1 sandboxed). All finished. Cleanup: `dotnet build-server shutdown`, the clone's `bin`/`obj` and scratch logs deleted, nothing left running. Kept: the clone and the 3.5 MB library under `~/build/msquic-v2.6.4/out/osx-arm64/`.

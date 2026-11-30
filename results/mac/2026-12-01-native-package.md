<!-- markdownlint-disable MD013 -->

# macOS native packaging mechanics with the real dylib (2026-11-30 run)

Host: Apple M4 Max laptop, macOS 27.2.1 (26B131), arm64, .NET SDK 11.0.100. Repo `main` at `89a62b92be06e0cbd4a8f2b04e824242f577ba6c` (merge `89a62b9`: `Scripts/FetchNative.cs`, `eng/msquic.json`, `src/OpenTransport.Quic.Native`, `NativeAssetTests`). Library: the self-built, ad hoc signed `libmsquic.dylib` (msquic v2.6.4, quictls), sha256 `83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b`, 3,520,944 bytes. All build and publish commands ran single-threaded (`-m:1`, `nice`) through the host's build lane. The clone's `bin`/`obj`/`artifacts` had been deleted after the previous job, so nothing from earlier runs was present. I did not copy the dylib into any bin or publish folder by hand.

## Step 1: stage the dylib

```text
$ dotnet Scripts/FetchNative.cs --osx-dylib ~/build/msquic-v2.6.4/out/osx-arm64/libmsquic.dylib
staged: osx-arm64 artifacts/native/osx-arm64/libmsquic.dylib sha256 83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b size 3520944
exit=0
```

With `--osx-dylib` the script stages only the macOS file; it did not try the Windows download (no network was used). `artifacts/` then contained exactly one file, `artifacts/native/osx-arm64/libmsquic.dylib` (sha256 and size as pinned in `eng/msquic.json`).

## Step 2: build and the TUnit host

| Command | Exit | Result |
| --- | --- | --- |
| `dotnet build OpenTransport.Quic.slnx -c Release -m:1` | 0 | 0 Warning(s), 0 Error(s), 27.1 s |
| `./OpenTransport.Quic.Tests --output Detailed` (no `DYLD_*`) | 0 | `Passed!` total 36, failed 0, succeeded 35, skipped 1, 25.8 s |

The build itself placed `libmsquic.dylib` beside the test host (`tests/OpenTransport.Quic.Tests/bin/Release/net11.0/libmsquic.dylib`, via the Native project; sha256 `83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b`).

`NativeAssetTests`, verbatim from the detailed output:

```text
skipped WindowsAssetsMatchThePins (101ms)
  no Windows msquic.dll is staged under artifacts/native; run 'dotnet Scripts/FetchNative.cs'.
passed PinFileIsConsistent (168ms)
passed EveryListedPathExists (169ms)
passed MachOGuardAcceptsAndRefusesWhatItShould (172ms)
passed MacOsAssetIsSelfContained (177ms)
passed LiftedFilesAreListedInThirdPartyNotices (177ms)
passed PackagedMsQuicIsLoaded (217ms)
```

So `MacOsAssetIsSelfContained` ran and **passed** against the real Mach-O (not skipped), `MachOGuardAcceptsAndRefusesWhatItShould` **passed**, and `PackagedMsQuicIsLoaded` **passed** (not skipped). The only skip is `WindowsAssetsMatchThePins`, because no Windows `msquic.dll` was staged (the Windows part was not run: it needs the nuget.org download). The rest of the suite (loopback, datagram, `PublicSurface*`, `NoReflectionIntoSystemNetQuic`, `PublicSurfaceNamesNoEngine`) also passed.

## Step 3: Native AOT publish

```text
$ dotnet publish tests/AotSmoke -c Release -r osx-arm64 -p:TrimmerSingleWarn=false -m:1
publish exit=0
```

Publish folder (`tests/AotSmoke/bin/Release/net11.0/osx-arm64/publish/`), sizes in bytes: `AotSmoke` 4306488, `AotSmoke.dSYM`, `OpenTransport.Quic.Native.pdb` 11920, `OpenTransport.Quic.pdb` 71872, `OpenTransport.Quic.xml` 108226, **`libmsquic.dylib` 3520944**. The publish folder **contains `libmsquic.dylib` that came from the package, without any manual copy**: sha256 `83bf6bcf259ee9972459b62fe6f1f6f60f662a6cba325f84e81c73ebcbc78b6b`. The publish folder did not exist before this publish (the clone's `bin`/`obj` had been deleted), and I never ran a copy command; the file's modification time is 15:26, the time of the self-built source file, because the build and publish copy preserves it (the publish itself ran at about 16:07).

Run, no `DYLD_*` variable set (`env | grep -c "^DYLD_"` printed 0):

```text
$ ./AotSmoke
aot exit=0
OK: stream echo over loopback
OK: datagram echoed
OK: wrong pin refused with a resource message
```

## Not done

- The Windows half of `FetchNative` (nuget.org download, signature check) and the Windows asset test.
- x64 / Rosetta, and loading the dylib from a package folder on a consuming project (only the in-repo project reference path was exercised).

## Started and stopped

Started: `dotnet Scripts/FetchNative.cs` (twice, the second only to read its exit code), one `dotnet build`, one TUnit host run, one `dotnet publish`, one run of the AOT executable. All finished. Cleanup: `dotnet build-server shutdown`, the clone's `bin`/`obj`/`artifacts` and scratch logs deleted, nothing left running. Kept: the clone and the self-built `libmsquic.dylib` under `~/build/msquic-v2.6.4/out/osx-arm64/`.

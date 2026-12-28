# Native msquic: build, packaging and supply chain

Pins and evidence key: [README.md](README.md). msquic facts are from `msquic@v2.6.4` unless
stated.

## 1. How msquic is built

- Build system: CMake (3.16+, 3.20+ on Windows), wrapped by `scripts/build.ps1` (PowerShell),
  which msquic calls "the recommended way" and which its CI uses [verified: `docs/BUILD.md`
  L21, `.github/workflows/build-reuse-unix.yml` L111-L119].
- TLS provider, `QUIC_TLS_LIB` [verified: `CMakeLists.txt` L79-L84, L785-L860]:
  - `schannel`: Windows default; needs Windows 11 / Server 2022 for TLS 1.3; no 0-RTT
    [verified: `docs/Platforms.md`].
  - `quictls`: default everywhere else. Builds the `submodules/quictls` fork (pinned to
    `ff36838bb69801cad56823159a036977bcbe5c75`) statically from source; external OpenSSL is not
    allowed with this provider.
  - `openssl`: mainline OpenSSL 3.5+ through its QUIC TLS API, either the `submodules/openssl`
    checkout (branch `openssl-3.5`, pinned `453eaaa9e6bb1304730abacfbb73d51868cb6ab9`) or an
    external install (`QUIC_USE_EXTERNAL_OPENSSL`, `QUIC_OPENSSL_ROOT_DIR`, `find_package(OpenSSL
    3.5.0 REQUIRED)`).
  - `QUIC_USE_SYSTEM_LIBCRYPTO`: quictls libssl with the system libcrypto (how the Linux packages
    are built; the `libmsquic.so.2.6.4` installed on the Linux host on 2026-12-01 linked only `libcrypto.so.3`
    [verified: `ldd`]).
- Other options we set: `QUIC_BUILD_SHARED=ON` (default), `QUIC_ENABLE_LOGGING=OFF` (default;
    logging needs the CLOG toolchain), `QUIC_BUILD_TEST/TOOLS/PERF=OFF`, `QUIC_STATIC_LINK_CRT=ON`
    (default). The shared library gets `SOVERSION 2` and `VERSION` equal to the msquic version [verified:
    `src/bin/CMakeLists.txt` L19] and exports only the symbols in `src/bin/darwin/exports.txt` or
    `linux/exports.txt` [verified: L256-L264], so a statically linked quictls is not visible to
    the rest of the process.
- The bundled OpenSSL is configured `no-shared no-dso no-tests no-deprecated`, TLS 1.3 only, and
  its `--openssldir` is taken from `openssl version -d` on the build machine, else
  `/usr/local/ssl` [verified: `submodules/CMakeLists.txt` L30-L39, L173-L192]. Certificate
  validation is done by .NET, not OpenSSL (`NO_CERTIFICATE_VALIDATION` plus
  `INDICATE_CERTIFICATE_RECEIVED` [verified: `MsQuicConfiguration.cs`@runtime v11.0.0 L25-L26,
  L94-L95]), so the trust-store path is unused; the configured directory still decides where
  `openssl.cnf` is looked for, so the build must pin it to a root-owned path (§ 4).

## 2. Per-RID source of the native library

| RID | Source | Recommendation |
| --- | --- | --- |
| `win-x64`, `win-arm64` | Microsoft's signed nuget.org package `Microsoft.Native.Quic.MsQuic.Schannel` 2.6.5 (MIT), repackaged unmodified: `build/native/bin/{x64,arm64}/msquic.dll` becomes `runtimes/win-{x64,arm64}/native/opentransport-msquic.dll` in `OpenTransport.Quic.Native` (§ 3 says why the name differs) [verified: package listing]. (The package also carries x86; we do not ship it.) The shared framework's own copy is the loader's fallback | **Packaged**, decision 2 as changed on 2026-12-01 (§ 2a). Pins, hashes and the fetch script: § 6 |
| `linux-x64`, `linux-arm64` | (a) the distribution or packages.microsoft.com `libmsquic` (`libmsquic.so.2`), exactly what `System.Net.Quic` loads [verified: `MsQuicApi.cs` L115-L116]; (b) our own build bundled under `runtimes/linux-*/native` | **(a)**, open decision 3. Bundling means a second OpenSSL in the process; msquic's answer (`QUIC_OPENSSL_SYMBOL_PREFIX`) works only on Linux static builds today [verified: `CMakeLists.txt` L843-L862]. Revisit if runtime#137461 (no libmsquic for OpenSSL 4 / Ubuntu 26.10) is not fixed upstream before we need 26.10 |
| `osx-arm64`, `osx-x64` | our own build from source, `quictls` statically linked (§ 3), shipped in our package | Required by `DESIGN-LOCK.md` D3. Per-RID dylibs, not a universal binary (msquic can `lipo` with `scripts/merge-darwin.ps1` [verified: tree], but NuGet already selects per RID). Only `osx-arm64` is built and pinned so far |

macOS support caveats, all of which we accept knowingly:

- `docs/Platforms.md` lists only Windows and Linux; other configurations "are not to be
  considered officially supported" [verified]. (The same page still says Linux uses the quictls
  fork, so it lags the code.)
- msquic CI builds macOS (Debug/Release, x64/arm64, quictls/openssl, shared/static) but runs no
  tests on macOS: `test.yml` has Windows, Windows kernel and Linux jobs only [verified:
  `.github/workflows/build.yml` L199-L215, `test.yml`]. Our CI is therefore the only test of the
  build we ship.
- The datapath is `src/platform/datapath_kqueue.c`, certificates `certificates_darwin.c`
  [verified: tree]. No GSO/ECN claims are made for it [unverified: performance on macOS].
- dotnet/runtime disables QUIC tests on macOS (runtime#114912, open, milestone Future; commits
  "Disable QUIC test on OSX with mono runtime" on main and release/11.0 [verified: titles]).
- ngtcp2's README calls quictls "deprecated" (seen in an earlier summary of that README, not re-read) [unverified]; msquic
  already has the mainline `openssl` provider, so switching providers is a rebuild, not a port.

## 2a. Windows ships Microsoft's msquic (decision 2, changed 2026-12-01)

The owner thread reversed the earlier preference for the shared-framework copy on 2026-12-01.
Windows consumers get msquic from our package, which repackages the `msquic.dll` of Microsoft's signed,
MIT-licensed `Microsoft.Native.Quic.MsQuic.Schannel` 2.6.5 package without modifying a byte, under the file
name `opentransport-msquic.dll` (§ 3).

Reasons:

- **Native AOT and self-contained apps have no shared framework.** The Windows host run of
  2026-11-30 ([results/win/2026-11-30.md](../../results/win/2026-11-30.md)) published `AotSmoke`
  for `win-x64` and it failed as published (`msquic could not be loaded`, exit 2) because the
  publish folder had no `msquic.dll`; with the file beside the executable it exited 0 with all
  three OK lines.
- **One msquic version everywhere.** In the run of 2026-11-30 the framework copy on the Windows host was
  2.5.12 (file version `2.5.12.161031966`) and the 31 tests passed on it, when the Linux host had 2.6.4. The
  packaged copy removes the difference (and `MsQuicApi.MsQuicLibraryVersion` reports what loaded). The macOS
  and Windows pins are 2.6.5; Linux loads what the host has installed.
- **Microsoft-signed.** The nupkg carries Microsoft's NuGet author signature (verified, below),
  and the DLLs are Microsoft's, byte for byte against the pin. `win-x64` has an embedded
  Authenticode certificate table (security directory, 10,040 bytes); whether the signature
  validates is not checked on Linux [unverified: Windows, `Get-AuthenticodeSignature`]. We have no
  Windows binary of our own to build, sign or patch.
- **No Windows build burden.** Schannel needs no TLS library of ours.

Provenance of what we pin ([verified]: `Scripts/FetchNative.cs` and `dotnet nuget verify` run
on Linux, 2026-12-27):

- The nupkg SHA-256 from nuget.org equals the pin (`eng/msquic.json`), and `dotnet nuget verify
  --certificate-fingerprint <author certificate SHA-256>` accepts it: author
  `CN=Microsoft Corporation` (certificate SHA-256 `9A1B131B...B630`, valid until 2027-12-03) and the
  NuGet.org repository countersignature. With a wrong fingerprint the same command fails with
  `NU3034`, so the pin is enforced.
- Both DLLs have file version `2.6.5.166610886`, and the git hash embedded in them
  (`QUIC_PARAM_GLOBAL_LIBRARY_GIT_HASH`) is `a184457bfdc955bf06591583e8b95e0c84267bcb`, which is
  what the public tag `v2.6.5` resolves to (`git ls-remote`). The package's nuspec names a
  Microsoft-internal repository commit (`e1509993...`), which is not the public one.

Costs we accept: 1.17 MB for the two Windows DLLs in the package, and the two-copies caveat
below.

### Two msquic modules in one process

An app that uses OpenTransport.Quic and `System.Net.Quic` (Kestrel, `HttpClient` HTTP/3) on Windows has two
msquic modules loaded, because the two libraries load different files. The framework library loads
`<directory of System.Net.Quic.dll>\msquic.dll`, or `AppContext.BaseDirectory\msquic.dll` when the app sets
`System.Net.Quic.AppLocalMsQuic` or the assembly has no location (single-file) [verified: dotnet/runtime v11.0.0
`MsQuicApi.cs`]; this library loads `opentransport-msquic.dll` by the probe order of § 5. Each module has its own
registration, worker threads and global state, so one library's settings (the Retry memory limit among them) do not
reach the other's, and the two can be different versions [unverified: Windows; this is what `MsQuicModulesTests`
reports].

- A framework-dependent app: ours is the packaged file, the framework's is `<shared framework directory>\msquic.dll`.
- A self-contained app: ours is the packaged file, the framework's is the runtime pack's `msquic.dll` in the
  application directory.
- Measured on Windows with runtime 11.0.1 while the packaged file was still named `msquic.dll` (2026-12-27, commit
  `2c052fb`): as built, two modules (2.6.5 packaged, `2.5.12.163782066` framework); with
  `System.Net.Quic.AppLocalMsQuic` set, one module (2.6.5).
- `System.Net.Quic.AppLocalMsQuic` no longer unifies the two. While the packaged file was named `msquic.dll`, a
  framework-dependent app that set the switch had both libraries load `<app directory>\msquic.dll`; our package
  puts no file of that name there, so such an app's `System.Net.Quic` now finds none and reports that QUIC is not
  supported [unverified: Windows]. A self-contained app has the runtime pack's file there. The same holds without
  the switch wherever `System.Net.Quic` took the packaged `msquic.dll` from the application directory: a Native AOT
  or single-file app, and a self-contained app built on Windows, where the SDK preferred the higher version
  [unverified: Windows]. The README shows the copy that gives `System.Net.Quic` the packaged version again, as a
  second module.
- The one case with a single module: this library found no packaged file and fell back to the framework's copy,
  by the same full path as `System.Net.Quic`.
- Linux and macOS: Linux loads `libmsquic.so.2` through the same soname as `System.Net.Quic`, so there is one
  module; macOS has no `System.Net.Quic` msquic to collide with.

We do not try to unify the two ourselves: D2 forbids reaching into `System.Net.Quic`. The check for the Windows
lead is `MsQuicModulesTests.FrameworkAndPackagedQuicWorkInOneProcess`: it starts a listener and a connection with
each library in one process and prints `MSQUIC-MODULES:` lines with the path and file version of every
`msquic.dll` and `opentransport-msquic.dll` module. It asserts only that both libraries work and that this
library's loaded file is among the modules. On Linux it asserts the same and reports the system library.

## 3. Packages and RID assets

- `OpenTransport.Quic` (managed, `lib/net11.0/OpenTransport.Quic.dll`) depends on
  `OpenTransport.Quic.Native` (a `ProjectReference`, which pack turns into a package dependency
  with `exclude="Build,Analyzers"`; with `ReferenceOutputAssembly="false"` pack drops the
  dependency, so the reference keeps its default). The native assets flow because `Native` is not
  excluded.
- `OpenTransport.Quic.Native` has no managed code (`IncludeBuildOutput=false`, no dependency
  group) and carries `runtimes/win-x64/native/opentransport-msquic.dll`,
  `runtimes/win-arm64/native/opentransport-msquic.dll`,
  `runtimes/osx-arm64/native/libmsquic.dylib`, plus `LICENSE` and `THIRD-PARTY-NOTICES.md` (msquic
  MIT, quictls/OpenSSL Apache-2.0). `osx-x64` is not built yet, so it is not packed. Linux ships
  nothing (decision 3). The one warning a package without code cannot avoid, CS2008 (no source
  files), is suppressed in that project with a comment.
- The libraries are not built or committed (`*.dll` and `*.dylib` are git-ignored).
  `dotnet Scripts/FetchNative.cs` stages them under `artifacts/native/<rid>/` after checking them
  against `eng/msquic.json` (§ 6); the project packs what is staged, after `FetchNative.cs --verify-staged` has
  checked every staged file against the pin again, so a file left by an earlier pin fails the pack. A pack with a
  Windows file
  missing fails with an error that names the command. The macOS file is packed when staged and
  required only with `-p:RequireMacOsAsset=true` (a release build); otherwise the pack prints a
  message that the package has no macOS library.
- NuGet copies the matching `runtimes/<rid>/native` file into the output for RID-specific builds
  and publishes (next to the executable); for portable (RID-less) framework-dependent builds the
  file goes to `runtimes/<rid>/native` and `deps.json` lists it, which loader candidate 3
  finds (§ 5; the earlier by-name lookup found it [verified: Linux, with a scratch package]).
- In-repo consumers (tests, `AotSmoke`) reach `Native` through a `ProjectReference` chain, which
  carries neither `runtimes/` assets nor the consumer's `RuntimeIdentifier`. `Native` therefore
  copies the staged file for the host's RID (or `-p:NativeBuildRid=<rid>` for a cross-RID
  publish) into the consumer's output and publish folder, where a RID-specific restore of the
  package would put it.
- **SDK conflict resolution, and why the Windows file has its own name.** A self-contained app also has the
  framework's `msquic.dll` (the runtime pack), and a framework-dependent one has it in the platform manifest of the
  shared framework. The SDK resolves two files with the same name by file version, and the Linux SDK reads the PE
  file version of Microsoft's file as 0.0.0.0. Under the name `msquic.dll`, a Windows app published from Linux lost
  the packaged file: the self-contained publish held the runtime pack's file, and the framework-dependent and
  portable publishes held none, so the loader took the shared framework's copy
  [verified: Linux SDK 11.0.101, `PackagedPublishTests` before the rename]. The file is therefore shipped as
  `opentransport-msquic.dll`, which the SDK has nothing to resolve against, and the loader asks for that name. The
  SDK's resolution is not touched. `PackagedPublishTests` publishes a consumer of the packed package for
  `win-x64` and `win-arm64`, self-contained, framework-dependent and portable, and compares each published file
  with the pin.
- The dylib's install name is set to `@rpath/libmsquic.dylib` (it is loaded by path with
  `dlopen`, so this only matters for anything that links it at build time, such as the static
  AOT option in § 5).

## 4. macOS build recipe (to run on the Mac host)

Run as a normal user. The build writes its own directory into the library, so build in a neutral directory with no account
name in it, and copy the finished dylib somewhere that survives reboots. Each step states the check that must pass before the
next one.

```sh
# 0. Tools. Xcode command line tools, CMake >= 3.16, PowerShell 7 (msquic's build script).
xcode-select -p                      # prints a developer directory
cmake --version                      # >= 3.16
pwsh --version                       # >= 7
/usr/bin/openssl version -d          # note OPENSSLDIR; must be a root-owned system path

# 1. Pinned source.
export MSQUIC_TAG=v2.6.5
export MSQUIC_SHA=a184457bfdc955bf06591583e8b95e0c84267bcb
export QUICTLS_SHA=ff36838bb69801cad56823159a036977bcbe5c75
export WORK="/private/tmp/msquic-$MSQUIC_TAG"
mkdir -m 700 "$WORK" || exit 1   # fails when it exists: a directory another user created first stops the build
git clone --branch "$MSQUIC_TAG" --depth 1 https://github.com/microsoft/msquic.git "$WORK/src"
test "$(git -C "$WORK/src" rev-parse HEAD)" = "$MSQUIC_SHA" || exit 1
test "$(git -C "$WORK/src" ls-tree HEAD submodules/quictls | awk '{print $3}')" = "$QUICTLS_SHA" || exit 1
git -C "$WORK/src" submodule update --init --depth 1 submodules/quictls

# 2. Build each architecture with msquic's own script (same path as msquic CI).
#    PATH puts /usr/bin first so the OpenSSL configure step picks the system openssl's
#    OPENSSLDIR (see section 1), never a user-writable Homebrew prefix.
cd "$WORK/src"
for arch in arm64 x64; do
  PATH="/usr/bin:/bin:/usr/sbin:/sbin:$(dirname "$(command -v cmake)"):$(dirname "$(command -v pwsh)")" \
    pwsh ./scripts/build.ps1 -Config Release -Platform macos -Arch "$arch" -Tls quictls \
      -DisableTest -DisableTools -DisablePerf
done
# Equivalent plain CMake for one arch, if the script is not usable:
#   cmake -S . -B build/macos/arm64_quictls -DCMAKE_BUILD_TYPE=Release \
#     -DCMAKE_OSX_ARCHITECTURES=arm64 -DQUIC_TLS_LIB=quictls \
#     -DQUIC_BUILD_TEST=OFF -DQUIC_BUILD_TOOLS=OFF -DQUIC_BUILD_PERF=OFF
#   cmake --build build/macos/arm64_quictls --config Release

# 3. Collect, fix the install name, sign ad hoc, and inspect.
for pair in "arm64 osx-arm64" "x64 osx-x64"; do
  set -- $pair
  lib="$(ls artifacts/bin/macos/${1}_Release_quictls/libmsquic*.dylib | head -n1)"
  mkdir -p "$WORK/out/$2"
  cp -L "$lib" "$WORK/out/$2/libmsquic.dylib"
  install_name_tool -id @rpath/libmsquic.dylib "$WORK/out/$2/libmsquic.dylib"
  codesign --force --sign - "$WORK/out/$2/libmsquic.dylib"
  otool -L "$WORK/out/$2/libmsquic.dylib"      # only /usr/lib/* and CoreFoundation/Security
  nm -gU "$WORK/out/$2/libmsquic.dylib"        # only _MsQuicOpenVersion and _MsQuicClose
  lipo -info "$WORK/out/$2/libmsquic.dylib"    # one architecture, matching $1
  otool -l "$WORK/out/$2/libmsquic.dylib" | grep -A3 LC_BUILD_VERSION   # minos
  shasum -a 256 "$WORK/out/$2/libmsquic.dylib"
  if strings "$WORK/out/$2/libmsquic.dylib" | grep -q /Users/; then exit 1; fi   # no home directory in the file
done

# 4. Prove it: the datagram loopback test from the Q1 spike, with the asset beside the test
#    binary, on arm64 (and under Rosetta for x64 if the host is Apple Silicon).
```

Notes:

- The artifact path in step 3 follows msquic's `artifacts/bin/<platform>/<arch>_<config>_<tls>`
  layout [unverified on macOS: adjust after the first run and update this recipe].
- The deployment target (`minos`) must not exceed .NET 11's minimum supported macOS; set
  `CMAKE_OSX_DEPLOYMENT_TARGET` if the default is
  the build host's version [unverified: what msquic sets by default].
- The checks in step 3 become `NativeAssetTests.MacOsAssetIsSelfContained` (D3 guard): no
  `libssl`/`libcrypto` dependency, two exported symbols, one architecture.
- Signing: arm64 macOS refuses unsigned code, and the linker already ad-hoc signs; the explicit
  `codesign --sign -` reseals after `install_name_tool`. Hardened-runtime apps with library
  validation load a dylib only if it is signed by the same team or the app re-signs it, which is
  normal for embedded dylibs; notarisation needs every Mach-O signed with a Developer ID and a
  secure timestamp. Open decision 7: we sign with our Developer ID in CI, or ship ad hoc and
  document that apps re-sign.

## 5. Loading, single-file and Native AOT

- Loader (LIFT+ of `MsQuicApi.cs`, own code in `Loading/MsQuicApi.PackagedLibrary.cs`; **all of the
  Windows and macOS behaviour here is [unverified] until the host leads re-run
  [host-validation.md](../runbooks/host-validation.md)**). Linux is as upstream: `libmsquic.so.2`, then
  `libmsquic.so`, found by the system loader by name.
- Windows and macOS (`TryLoadPackagedMsQuic`): the packaged file is requested by the **absolute path**
  of the file, `NativeLibrary.TryLoad(fullPath, out handle)`, from the first of these that exists:
  1. `AppContext.BaseDirectory` (a RID-specific or self-contained app, and a Native AOT executable,
     which has no `deps.json`; for a single-file app the folder of the executable);
  2. the directory of the `OpenTransport.Quic` assembly (`Assembly.Location`; empty in a single-file or
     Native AOT app, then skipped), for an assembly loaded from somewhere else such as a plugin folder;
  3. `<AppContext.BaseDirectory>/runtimes/<rid>/native` (a portable, RID-less framework-dependent app,
     where NuGet puts the asset and `deps.json` lists it);
  4. each directory of the host's `NATIVE_DLL_SEARCH_DIRECTORIES` runtime property, in order (a single-file app
     with `IncludeNativeLibrariesForSelfExtract` has the file only in its extraction directory, which the host
     lists there). The shared framework directory is in that list too, which on Windows is harmless because only
     our package uses the file name `opentransport-msquic.dll`; on macOS the name is the generic `libmsquic.dylib`, and the
     .NET shared framework ships no file of that name.
  `<rid>` is `win-` or `osx-` plus the process architecture (`x64`, `arm64`, `x86`, `arm`), from
  `OperatingSystem` and `RuntimeInformation.ProcessArchitecture`. `RuntimeInformation.RuntimeIdentifier` is AOT-safe
  too (it printed `linux-x64` under JIT and under `PublishAot` on Linux [verified: Linux, 2026-12-01]), but it is the identifier the
  runtime or the app was built for, which a runtime built by someone else can make distribution- or version-specific; the pair
  names exactly the folders this package has. The candidate order is `MsQuicApi.FindPackagedLibrary`, pinned by
  `NativeAssetTests.LoaderProbesTheApplicationThenAssemblyThenRuntimesThenHostDirectories` (pure file-existence logic,
  runs on every OS). A packaged file that exists but fails to load is a failure: it does not fall back to another copy,
  because the version would change silently.
  - Windows: only when no packaged file exists in any candidate (an x86 process, for which the package has no
    asset, or a deployment that leaves the file out), `msquic.dll` in the .NET shared framework directory
    (`RuntimeEnvironment.GetRuntimeDirectory()`; in a self-contained app, the runtime pack's copy), by full path too, unless the `OpenTransport.Quic.AppLocalMsQuic`
    switch asks for the packaged file only.
  - macOS: no fallback. The OS library path (Homebrew, `DYLD_*`) is never consulted for a file name; the load by full path
    guarantees that and no more: `dlopen` of a path that contains a slash still consults `DYLD_LIBRARY_PATH` unless the
    process is protected by the hardened runtime ([macos-signing.md](../macos-signing.md), security review D1 finding m4). The
    candidate list also serves a RID-less framework-dependent macOS app, whose file sits under `runtimes/osx-*/native`
    (this was the open question of the earlier loader).
  - The loaded file is recorded in the internal `MsQuicApi.LoadedLibraryPath` and written in the EventSource trace line
    `Loaded MsQuic library '<name version (git hash)>' from '<full path>'` (source `Private.InternalDiagnostics.OpenTransport.Quic`).
    `NativeAssetTests.PackagedMsQuicIsLoaded` asserts that path equals the file beside the test binaries and that the version is the pin
    (on every OS where an asset is staged; skipped with a reason otherwise), and on Windows also the process module list.
- **Why not a search by name** (the earlier loader called `NativeLibrary.TryLoad("msquic", assembly,
  DllImportSearchPath.AssemblyDirectory, out handle)`, as a `DllImport` would). Evidence
  ([results/win/2026-12-01.md](../../results/win/2026-12-01.md)): on a framework-dependent test host the by-name load took the shared
  framework's `msquic.dll` (2.5.12) although the pinned 2.6.4 file sat beside the test binaries, so 476 Windows tests passed on the
  wrong version; the test host's `deps.json` has no `msquic` entry (the file arrives through a `ProjectReference` chain copy, not a NuGet
  asset), so the application directory was not among the host's native search directories. CoreCLR searches the host's native search directories
  first, then the assembly directory [verified: dotnet/runtime v11.0.0 `src/coreclr/vm/nativelibrary.cpp` `LoadNativeLibraryBySearch`,
  L541-L656], and the shared framework directory is among those directories [plausible: that is how the host finds the runtime's own
  natives; not checked on Windows], so a name search can prefer the framework's file even for a consumer whose `deps.json` lists the packaged
  one. An absolute path has no such ambiguity. The Native AOT executable has no `deps.json` and the by-name lookup there is
  `Path.Combine(AppContext.BaseDirectory, name)` [verified: `NativeLibrary.NativeAot.cs` `LoadBySearch`], which is candidate 1.
  Evidence on Linux for the older by-name lookup, where the same code runs with `lib*.so` names: a scratch package with
  `runtimes/linux-x64/native/libotprobe.so` was found by `TryLoad("otprobe", asm, AssemblyDirectory)` in a RID-less build (via
  `deps.json`), a `-r linux-x64` build, a `PublishAot` executable and a single-file publish [verified: Linux, 2026-12-01].
- Single-file publish (not AOT): native files stay next to the executable unless the app sets
  `IncludeNativeLibrariesForSelfExtract`. The first case is candidate 1 (`AppContext.BaseDirectory` is the
  folder of the executable). With self-extraction the file is extracted at start-up to a directory that is neither
  `AppContext.BaseDirectory` nor below it, and `Assembly.Location` is empty: candidate 4 finds it
  [verified: linux-x64, a probe package published self-contained and framework-dependent; unverified: Windows].
- Native AOT, dynamic (recommended for v1): `PublishAot` copies `runtimes/<rid>/native` files to
  the publish directory; the executable `dlopen`s `libmsquic.dylib` from there at first use.
  Nothing in the managed layer changes, because msquic is reached through
  `NativeLibrary.GetExport` and function pointers, not P/Invoke ([lift-inventory.md](lift-inventory.md)
  § 5a). The app bundle must ship and sign the dylib.
- Native AOT, static (later, opt-in): msquic CI already builds macOS `-Static` (a monolithic
  `libmsquic.a`) [verified: `build.yml` matrix `static: ['', '-Static']`]. Linking it needs
  `<NativeLibrary Include="libmsquic.a" />`, `<DirectPInvoke Include="libmsquic" />`,
  `-framework CoreFoundation -framework Security` (excluded from the archive [verified:
  `src/bin/CMakeLists.txt` L38-L39, L234-L235]), and a `[LibraryImport("libmsquic")]` declaration
  of `MsQuicOpenVersion`/`MsQuicClose`, because `DirectPInvoke` binds P/Invokes only, never
  `NativeLibrary.GetExport`. That is a second load path; add it only when a consumer needs a single
  binary.

## 6. Version pinning and supply chain

- One pin file, `eng/msquic.json`: the msquic tag and commit, for Windows the Microsoft package
  (id, version, nupkg SHA-256, author certificate SHA-256) and the SHA-256, file version and
  machine of each extracted `msquic.dll` (staged and shipped as `opentransport-msquic.dll`), for macOS the quictls commit and the SHA-256 and size of
  the dylib. (The minimum runtime version, 2.2.2, is upstream's own gate [verified:
  `MsQuicApi.cs` L23].) `NativeAssetTests.PinFileIsConsistent` cross-checks the file with
  `THIRD-PARTY-NOTICES.md`.
- `Scripts/FetchNative.cs` is the only way the libraries get staged. For Windows it downloads (or
  reuses the cached copy under `artifacts/cache`) the nupkg, compares its SHA-256 with the pin, runs
  `dotnet nuget verify --certificate-fingerprint <pinned author certificate>` (online: certificate
  chain, revocation and timestamp; if that cannot complete the script fails and stages nothing),
  extracts the two DLLs and compares their SHA-256. With `--osx-dylib <path>` it checks the size
  and SHA-256 of the dylib built on the Mac and stages it. Any mismatch exits non-zero and deletes
  the file that did not match. With `--verify-staged <directory>` it checks every staged file against the pin and
  stages nothing; the `OpenTransport.Quic.Native` pack runs it.
  It checks the staged files, not an existing `.nupkg`: packing the same version again into a folder that already holds one
  keeps that package, so a release packs into an empty folder.
- The macOS job checks the SHAs before building (recipe step 1), records `otool`/`nm` output,
  produces an SPDX SBOM and a build-provenance attestation, and fails if a hash differs from the
  pin file on a release build.
- Linux: the runtime check that the loaded library is at least the pinned minimum is upstream's
  own version gate; we log the loaded version through the lifted `MsQuicLibraryVersion`.
- Datagram floor: the library loads msquic 2.2.2 or later, but datagrams need **2.5.0** (older
  versions leak in-flight datagram memory at shutdown and ignore `DropIfBlocked`). Below 2.5.0 the
  datagram surface throws `PlatformNotSupportedException` and streams are unaffected, see
  [datagram-api.md § 3.4](datagram-api.md#34-msquic-version-floor). The Windows framework copy
  (2.5.10 at `runtime@v11.0.0`) and the macOS build meet it; a Linux host with an older
  `libmsquic.so.2` does not, and the package must say so.
- Updates: the upstream monitor ([upstream-monitor.md](upstream-monitor.md)) watches msquic
  releases; a bump is a PR that changes the pin file and re-runs the macOS build.

## 7. Licences and attribution

| Component | Licence | Where it appears |
| --- | --- | --- |
| dotnet/runtime managed sources | MIT (.NET Foundation) | Headers kept on each lifted file; `THIRD-PARTY-NOTICES.md` |
| msquic, including its C# interop files | MIT (Microsoft) | Native package `THIRD-PARTY-NOTICES.md`; `Interop/` headers |
| quictls (OpenSSL fork) statically linked into the macOS dylib | Apache-2.0 [verified: `LICENSE.txt` at quictls `ff36838bb6`] | Native package `THIRD-PARTY-NOTICES.md` with the full Apache-2.0 text, as Microsoft's own OpenSSL msquic package does (it ships a `THIRD-PARTY-NOTICES` file [verified: package listing]) |
| Microsoft's `msquic.dll` (Windows, decision 2; shipped as `opentransport-msquic.dll`) | MIT | Redistributed unmodified; the MIT text and the file's hash are in the Native package `THIRD-PARTY-NOTICES.md` |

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
    are built; the installed `libmsquic.so.2.6.4` here links only `libcrypto.so.3` [verified:
    `ldd`]).
- Other options we set: `QUIC_BUILD_SHARED=ON` (default), `QUIC_ENABLE_LOGGING=OFF` (default;
    logging needs the CLOG toolchain), `QUIC_BUILD_TEST/TOOLS/PERF=OFF`, `QUIC_STATIC_LINK_CRT=ON`
    (default). The shared library gets `SOVERSION 2` and `VERSION 2.6.4` [verified:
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
| `win-x64`, `win-arm64` | (a) the `msquic.dll` the shared framework ships next to `System.Net.Quic.dll` (runtime@v11.0.0 bin-places `Microsoft.Native.Quic.MsQuic.Schannel` 2.5.10 [verified: `System.Net.Quic.csproj` L163-L168, `eng/Versions.props` L167]); (b) Microsoft's signed nuget.org package `Microsoft.Native.Quic.MsQuic.Schannel` 2.6.4, which carries `build/native/bin/{x64,arm64,x86}/msquic.dll` [verified: package listing] | **(a)**, open decision 2. One msquic per process even when the app also uses `System.Net.Quic` (Kestrel, `HttpClient` HTTP/3); no binary of ours to sign; the version moves with .NET servicing. The directory is found through public API: `Path.GetDirectoryName(typeof(System.Net.Quic.QuicConnection).Assembly.Location)`, falling back to `AppContext.BaseDirectory` for single-file / AOT, where the SDK places the framework's native files next to the app [unverified for AOT; tested in slice A1]. (b) is the fallback if datagram fixes we need land only in a newer msquic |
| `linux-x64`, `linux-arm64` | (a) the distribution or packages.microsoft.com `libmsquic` (`libmsquic.so.2`), exactly what `System.Net.Quic` loads [verified: `MsQuicApi.cs` L115-L116]; (b) our own build bundled under `runtimes/linux-*/native` | **(a)**, open decision 3. Bundling means a second OpenSSL in the process; msquic's answer (`QUIC_OPENSSL_SYMBOL_PREFIX`) works only on Linux static builds today [verified: `CMakeLists.txt` L843-L862]. Revisit if runtime#137461 (no libmsquic for OpenSSL 4 / Ubuntu 26.10) is not fixed upstream before we need 26.10 |
| `osx-arm64`, `osx-x64` | our own build from source, `quictls` statically linked (§ 3), shipped in our package | Required by `DESIGN-LOCK.md` D3. Per-RID dylibs, not a universal binary (msquic can `lipo` with `scripts/merge-darwin.ps1` [verified: tree], but NuGet already selects per RID) |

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

## 3. Packages and RID assets

- `OpenTransport.Quic` (managed, `lib/net11.0/OpenTransport.Quic.dll`) depends on
  `OpenTransport.Quic.Native` for the platforms we ship binaries for.
- `OpenTransport.Quic.Native` carries `runtimes/osx-arm64/native/libmsquic.dylib` and
  `runtimes/osx-x64/native/libmsquic.dylib`, plus `LICENSE` and `THIRD-PARTY-NOTICES.md` (msquic
  MIT, quictls/OpenSSL Apache-2.0). If decision 2 or 3 picks bundling, it also gains
  `runtimes/win-*/native/msquic.dll` or `runtimes/linux-*/native/libmsquic.so`.
- NuGet copies the matching `runtimes/<rid>/native` file into the output for RID-specific builds
  and publishes; for portable (RID-less) framework-dependent builds the host resolves it from
  `deps.json` [unverified: probing details, covered by test N2].
- The dylib's install name is set to `@rpath/libmsquic.dylib` (it is loaded by path with
  `dlopen`, so this only matters for anything that links it at build time, such as the static
  AOT option in § 5).

## 4. macOS build recipe (to run on the Mac host)

Run as a normal user in a directory that survives reboots (not `/tmp`). Each step states the
check that must pass before the next one.

```sh
# 0. Tools. Xcode command line tools, CMake >= 3.16, PowerShell 7 (msquic's build script).
xcode-select -p                      # prints a developer directory
cmake --version                      # >= 3.16
pwsh --version                       # >= 7
/usr/bin/openssl version -d          # note OPENSSLDIR; must be a root-owned system path

# 1. Pinned source.
export MSQUIC_TAG=v2.6.4
export MSQUIC_SHA=4504c53564948c8075d6854a08c77e574c5cd3f9
export QUICTLS_SHA=ff36838bb69801cad56823159a036977bcbe5c75
export WORK="$HOME/build/msquic-$MSQUIC_TAG"
git clone --branch "$MSQUIC_TAG" --depth 1 https://github.com/microsoft/msquic.git "$WORK/src"
test "$(git -C "$WORK/src" rev-parse HEAD)" = "$MSQUIC_SHA"
test "$(git -C "$WORK/src" ls-tree HEAD submodules/quictls | awk '{print $3}')" = "$QUICTLS_SHA"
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

- Loader (LIFT+ of `MsQuicApi.cs`): keep upstream's order (`libmsquic.2`, then `libmsquic`), but
  on macOS load only our packaged asset: `NativeLibrary.TryLoad("libmsquic", typeof(MsQuicApi).Assembly,
  DllImportSearchPath.AssemblyDirectory, out handle)`, so a Homebrew `libmsquic` in
  `/usr/local/lib` or a `DYLD_*` variable cannot substitute a different build. Windows as
  decision 2; Linux as upstream. All public API; no `DYLD_FALLBACK_LIBRARY_PATH` needed.
- Single-file publish (not AOT): native files stay next to the executable unless the app sets
  `IncludeNativeLibrariesForSelfExtract`; both cases are resolved by the host's native search
  directories [unverified: covered by test A1 variant].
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

- One pin file, `eng/msquic.json`: tag, commit SHA, quictls and openssl submodule SHAs, minimum
  runtime version (2.2.2, as upstream [verified: `MsQuicApi.cs` L23]) and the SHA-256 of each
  shipped binary.
- The macOS job checks the SHAs before building (recipe step 1), records `otool`/`nm` output,
  produces an SPDX SBOM and a build-provenance attestation, and fails if a hash differs from the
  pin file on a release build.
- If decision 2 (b) is chosen: verify the Authenticode signature (Microsoft) of each
  `msquic.dll` and the NuGet package signature on restore (`dotnet nuget verify`).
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
| Microsoft's `msquic.dll` (only if decision 2 (b)) | MIT | Redistributed unmodified with its licence |

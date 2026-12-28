# macOS native library signing

Ruling (owner, 2026-11-30): the `osx-*` msquic library is signed **ad hoc** for now
(`codesign --force --sign - <dylib>`). An Apple Developer ID will be obtained later.

Claims marked [unverified] describe Apple behaviour I have not reproduced on a Mac. They are
checked on the Mac host and corrected here.

## Who signs

`Scripts/BuildMsQuic.cs` builds the library on a Mac (arm64), in the release pack for the published package and in a
source checkout for itself, and signs it ad hoc
(`codesign --force --sign - --identifier libmsquic`). There is no signing option, signing workflow or Apple secret in
this repository. A consumer who needs their own identity signs the copy in their application again (below), not
the staged file: the record beside that one holds the hash of the ad-hoc signed file.

## What ad hoc means for consumers

An ad-hoc signature has no identity: it satisfies the Apple Silicon rule that all executable code
carries a signature, and nothing else.

- **The published package (the normal path).** Package consumers get the library from `OpenTransport.Quic.Native`. A
  package restored by `dotnet restore` is not downloaded by a browser, so it carries no quarantine attribute, and the
  library loads [unverified].
- **A build of the source.** The library is built on the Mac that uses it, so it carries no quarantine attribute either
  [unverified].
- **A copy taken through a browser** or another tool that sets `com.apple.quarantine`. Gatekeeper may refuse to load a
  quarantined, non-notarised library [unverified]. Remove the attribute with
  `xattr -dr com.apple.quarantine <folder>` (a decision the person who downloaded it makes).
- **Apps that use the hardened runtime** (for example apps signed with a Developer ID and
  notarised) enforce library validation: the loaded library must be signed by the same team as the
  app, or the app needs the `com.apple.security.cs.disable-library-validation` entitlement
  [unverified]. The consumer's fix is to re-sign our library with their own identity as a build
  step, which they need to do for the App Store as well:

  ```text
  codesign --force --sign "<their identity>" --timestamp runtimes/osx-arm64/native/libmsquic.dylib
  ```

- **The loader and `DYLD_*` variables.** The library is requested by absolute path
  (`AppContext.BaseDirectory` plus `libmsquic.dylib`), so nothing is searched by file name and
  nothing is relative to the current directory. An absolute path does not make the load immune to
  the environment: `dlopen` of a path that contains a slash still looks in `DYLD_LIBRARY_PATH`
  (and `DYLD_FALLBACK_LIBRARY_PATH`) for the file name, and `dyld` ignores those variables only
  for a process under the hardened runtime or otherwise restricted [unverified: from `dlopen(3)`
  and `dyld(1)`, not run on a Mac]. This is not a privilege boundary: whoever controls the
  environment of the process can already use `DYLD_INSERT_LIBRARIES`. Do not rely on the loader to
  keep a different `libmsquic.dylib` out of a process that runs with an untrusted environment; run
  such a process under the hardened runtime.
- **Sandboxed (App Store) apps** must contain only code signed by the app's own team. They re-sign
  as above.
- **Development and CI** (the case that matters today: tests, benchmarks, local apps) are
  unaffected.

## What changes when a Developer ID exists

`Scripts/BuildMsQuic.cs` would take the identity to sign with, and this document would be updated in the same change.
The certificate and any notarisation key are the owner's to provide; agents never create them.

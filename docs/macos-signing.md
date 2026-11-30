# macOS native library signing

Ruling (owner, 2026-11-30): the `osx-*` msquic library is signed **ad hoc** for now
(`codesign --force --sign - <dylib>`). An Apple Developer ID will be obtained later; the CI signing
step then switches to it without a workflow rewrite.

Claims marked [unverified] describe Apple behaviour I have not reproduced on a Mac. They are
checked on the Mac host during slice N3 and corrected here.

## The signing step is a parameter

The macOS native build workflow (slice N3, `native-macos.yml`) has one input and one environment
switch, and nothing else changes when the identity changes:

| Input | Values | Default | Effect |
| --- | --- | --- | --- |
| `signing` | `adhoc`, `developer-id` | `adhoc` | `adhoc` runs `codesign --force --sign - <dylib>`. `developer-id` signs with the imported identity, enables the hardened runtime and a secure timestamp, then submits for notarisation and staples the result where the format allows it. |

`developer-id` is gated on repository secrets that the owner adds later. The workflow refuses to
run it when they are missing and says which are absent; it never falls back silently to ad hoc.

| Secret | Purpose |
| --- | --- |
| `APPLE_DEVELOPER_ID_P12` | base64 of the Developer ID Application certificate with its private key |
| `APPLE_DEVELOPER_ID_P12_PASSWORD` | password for the p12 |
| `APPLE_SIGNING_IDENTITY` | the identity name passed to `codesign --sign` |
| `APPLE_NOTARY_KEY`, `APPLE_NOTARY_KEY_ID`, `APPLE_NOTARY_ISSUER` | App Store Connect API key for `notarytool` |

Agents never create these. They are the owner's to add.

## What ad hoc means for consumers

An ad-hoc signature has no identity: it satisfies the Apple Silicon rule that all executable code
carries a signature, and nothing else.

- **NuGet restore (the normal path).** A package restored by `dotnet restore` is not downloaded by
  a browser, so it carries no quarantine attribute, and the library loads [unverified]. This is the
  supported way to consume it.
- **A browser or a download tool that sets quarantine.** A `libmsquic.dylib` taken from a GitHub
  Release zip through a browser carries `com.apple.quarantine`. Gatekeeper may refuse to load a
  quarantined, non-notarised library [unverified]. Remove it with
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

The `signing` default flips to `developer-id` in the release workflow, the library is notarised, and
the consumer's re-signing step is only needed for hardened-runtime apps from another team. This
document is updated in the same change, and the secrets above are listed in the registry setup
notes for the owner.

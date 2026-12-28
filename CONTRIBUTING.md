# Contributing to OpenTransport.Quic

1. Read `AGENTS.md` (the binding contract), `CONTEXT.md` (vocabulary) and `DESIGN-LOCK.md`
   (decisions that change only with the owner's say-so).
2. Before your first commit in a clone: `git config user.email noreply@git.objective.holdings`
   (author and committer email must be that address; CI checks it, and still accepts the address of the earlier commits).
3. Build and test: `dotnet tool restore`, `dotnet csharpier check .`, `dotnet build`, `dotnet test --max-parallel-test-modules 1`
   (one test process at a time; see `docs/listeners-and-ports.md`).
4. Public API changes update `PublicAPI.Unshipped.txt` in the same change.
5. Behaviour that two languages must share starts as a change to the `OpenTransport` spec repo.
6. Reviews are done by maintainers and their review agents; there is no automated review bot.
   A change merges after CI is green and the review ledger approves it; findings are fixed in the
   change (`AGENTS.md`, "Findings are fixed, not deferred").
7. Licence: MIT. By contributing you agree your contribution is MIT-licensed.
8. No commercial or community-licensed test dependencies (for example `FluentAssertions`) in any
   Objective-Holdings repository. `dotnet Scripts/BannedTerms.cs --packages` fails (exit 1, with file:line) on a package id
   that equals or starts with a banned one. It reads these tracked files: `*.csproj`, `*.fsproj`, `*.vbproj`, `*.vcxproj`,
   `*.wixproj`, `*.sqlproj`, `*.proj`, `*.projitems`, `*.props` and `*.targets`, parsed as XML (a `PackageReference`,
   `PackageVersion`, `GlobalPackageReference`, `PackageDownload` or `DotNetCliToolReference`, and the `Sdk` attribute or `Sdk` element
   of a project, whatever the layout; a `Remove` is not a dependency); `packages.config`; the keys of `packages.lock.json`,
   `dotnet-tools.json` and `global.json`; a `#:package` directive of a `*.cs` file; and a `#r "nuget:"` line of a `*.csx` or
   `*.fsx` script. What the gate cannot read fails (exit 1, the line of the parse error or of the item): a file that is not
   well-formed XML or JSON, a DTD, an id with a `$(Property)` that is not defined exactly once in that file outside a
   condition, or an `@(item)`, `%(metadata)` or `%XX` escape in an id. A property that another imported file redefines is not
   seen, and notebooks, `*.nuspec` files and scripts of other kinds are not read. Also banned (owner decision of 2026-12-06, spec issue
   OpenTransport-archive#87): `JsonSchema.Net`, `JsonPointer.Net` and `Json.More.Net`. It needs no secret, and CI runs it on every push;
   `dotnet Scripts/BannedTerms.cs --self-test` checks the matcher. Without `--packages` the script runs the package check
   first and then the term scan, which needs `OT_BANNED_TERMS` (exit 2 when it is not set and no package was found).
   To see it fail, reference the package in a scratch project, make git list it, and run the check:

   ```bash
   mkdir scratch && printf '<Project><ItemGroup><PackageReference\n Include="FluentAssertions" /></ItemGroup></Project>\n' > scratch/S.csproj
   git add -N scratch/S.csproj && dotnet Scripts/BannedTerms.cs --packages   # exit 1, scratch/S.csproj:1
   git rm -q --cached scratch/S.csproj && rm -r scratch
   ```

## Loopback aliases on macOS

Some tests play several hosts on one machine, with the sources `127.0.0.2`, `127.0.0.3`, and so on
(`HandshakeAdmissionTests` and `RetryAdmissionTests`; the most any of them needs is `127.0.0.33`). Linux and Windows answer for all
of `127.0.0.0/8`. macOS has only `127.0.0.1` on `lo0` until the others are added as aliases, and a test that cannot bind its
sources there is reported as skipped, with the addresses it needs as the reason (it never passes by returning early). To run them
on a macOS host, first see which of these addresses `lo0` already has (`ifconfig lo0 | grep 'inet 127\.'`), because the removal command
below removes every address of its range, including one that another tool added: leave those out of it. Then add the aliases before
the test run (needs `sudo`; no script in this repository runs it for you):

```bash
for i in $(seq 2 33); do sudo ifconfig lo0 alias 127.0.0.$i; done
```

and remove them afterwards (they also go at a reboot):

```bash
for i in $(seq 2 33); do sudo ifconfig lo0 -alias 127.0.0.$i; done
```

On Linux and Windows nothing is needed, and these tests are never skipped there: a failed bind is a failure.

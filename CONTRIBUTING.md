# Contributing to OpenTransport.Quic

1. Read `AGENTS.md` (the binding contract), `CONTEXT.md` (vocabulary) and `DESIGN-LOCK.md`
   (decisions that change only with the owner's say-so).
2. Before your first commit in a clone: `git config user.email noreply@objective.holdings`
   (author and committer email must be that address; CI checks it).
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

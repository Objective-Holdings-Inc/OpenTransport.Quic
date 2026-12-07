# Contributing to OpenTransport.Quic

1. Read `AGENTS.md` (the binding contract), `CONTEXT.md` (vocabulary) and `DESIGN-LOCK.md`
   (decisions that change only with the owner's say-so).
2. Before your first commit in a clone: `git config user.email noreply@objective.holdings`
   (author and committer email must be that address; CI checks it).
3. Build and test: `dotnet tool restore`, `dotnet csharpier check .`, `dotnet build`, `dotnet test`.
4. Public API changes update `PublicAPI.Unshipped.txt` in the same change.
5. Behaviour that two languages must share starts as a change to the `OpenTransport` spec repo.
6. Reviews are done by maintainers and their review agents; there is no automated review bot.
   A change merges after CI is green and the review ledger approves it.
7. Licence: MIT. By contributing you agree your contribution is MIT-licensed.
8. No commercial or community-licensed test dependencies (for example `FluentAssertions`) in any
   Objective-Holdings repository. `dotnet Scripts/BannedTerms.cs --packages` fails (exit 1, with file:line) on a package id
   that equals or starts with a banned one, in any tracked `*.csproj`, `*.props`, `*.targets`, `*.fsproj`, `*.vbproj`,
   `packages.lock.json` or `#:package` directive, whatever the layout. Also banned (owner decision of 2026-12-06, spec issue
   OpenTransport-archive#87): `JsonSchema.Net`, `JsonPointer.Net` and `Json.More.Net`. It needs no secret, and CI runs it on every push;
   `dotnet Scripts/BannedTerms.cs --self-test` checks the matcher. Without `--packages` the script runs the package check
   first and then the term scan, which needs `OT_BANNED_TERMS` (exit 2 when it is not set and no package was found).
   To see it fail, reference the package in a scratch project, make git list it, and run the check:

   ```bash
   mkdir scratch && printf '<Project><ItemGroup><PackageReference\n Include="FluentAssertions" /></ItemGroup></Project>\n' > scratch/S.csproj
   git add -N scratch/S.csproj && dotnet Scripts/BannedTerms.cs --packages   # exit 1, scratch/S.csproj:1
   git rm -q --cached scratch/S.csproj && rm -r scratch
   ```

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

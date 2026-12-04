# OpenTransport.Quic contract

This is the binding contract for everyone working in this repository, human or agent. Closer
files win on detail; nothing here is weakened by a child file.

## NO HACKS (binding, not negotiable)

Hacks are never allowed. If you cannot fix the actual problem, stop and report the full story to
your human: what you tried, the root cause (file:line, log line, command output), the evidence,
why you cannot fix it, the options you see, and ask for help. Never ship, run or leave behind a
workaround.

Examples of hacks: swallowed or ignored exceptions; disabling or relaxing a check, guard,
analyzer rule, test or certificate validation (a test certificate is pinned by thumbprint, never
trusted blindly); sleeps and retry loops that hide a race; hard-coded ids, ports or paths;
reflection or `UnsafeAccessor` into runtime internals; copies of third-party code without its
licence header and an entry in `THIRD-PARTY-NOTICES.md`; special cases for tests in product code;
killing processes you did not start.

## What this repository is

A library whose public API is identical to `System.Net.Quic` (same type names, shape and
semantics, namespace `OpenTransport.Quic`) plus datagrams, implemented on our own msquic binding
(lifted from dotnet/runtime where that is the smallest correct thing). Read `DESIGN-LOCK.md`
first. The goal that drives every choice: when Microsoft ships datagrams in `System.Net.Quic`,
we convert by changing a namespace, and a contribution to dotnet/runtime stays easy.

## Rules

1. **Match .NET's shapes and practices.** API names, parameter order, exceptions, `ValueTask`
   usage, XML docs, analyzers and test style follow dotnet/runtime. Deviate only where datagrams
   require it, and document the deviation in `docs/design/`.
2. **Anti-slop.** No filler layers, no helper whose only job is to forward a call with the same
   signature, no speculative abstraction. Put `[EnumeratorCancellation]` on the public iterator.
3. **Anti-complexity.** The smallest change that matches the existing pattern. Prefer deleting
   over adding an indirection.
4. **Evidence first.** Prove behaviour with a test that fails without the change. A test run
   that reports no test count is a failure.
5. **Native interop discipline.** Every handle has one owner and one release path (including
   cancellation and exceptions); every pinned buffer outlives its last native use; callbacks never
   let an exception cross the native boundary; received buffers are copied out of callbacks
   before they return.
6. **Public API visibility.** `PublicAPI.Shipped.txt` / `PublicAPI.Unshipped.txt` change in the
   same PR as the code that changes the surface.
7. **Naming and style follow dotnet/runtime** (design lock D5), for lifted and our own files alike:
   the adopted `.editorconfig` is the contract (PascalCase constants, `s_` statics, `_camelCase` private
   instance fields). Lifted trees keep upstream formatting (`.csharpierignore`); everything else is
   formatted with CSharpier.
8. **Formatting.** CSharpier (pinned in `.config/dotnet-tools.json`), then
   `dotnet build` with warnings as errors.
9. **No product, tenant or personal names** in files, tests or commit messages
   (`dotnet Scripts/BannedTerms.cs`; the pattern comes from `OT_BANNED_TERMS`).
10. **No secrets** in the repository, ever. Registry keys live in repository secrets that the
    owner adds; agents never create registry accounts or keys.
11. **Native AOT.** Every library project is AOT and trim compatible (`IsAotCompatible` is on for `src/`, warnings are errors). No reflection-only path: use source generators; native calls use source-generated `LibraryImport` or function pointers; generics used across the public API are AOT-safe. `tests/AotSmoke` is published with `PublishAot` and run in CI. Libraries expose extension-method setup so they can be built into other projects.

## Git identity (before the first commit in any new clone)

Run `git config user.email noreply@objective.holdings` in every clone and worktree you use
before your first commit. Keep the configured name. Every commit's author and committer email
must be that address; CI fails otherwise, and no personal email address belongs in any file.
Commits with this address are not attributed to a GitHub profile; that is intended.

## Commands

```text
dotnet tool restore
dotnet csharpier format .
dotnet build
dotnet test
dotnet Scripts/BannedTerms.cs
```

Large builds and test runs on a shared machine go through that machine's slot runner; never run
more than one heavy job per agent.

## Review

Internal and agent-driven: a quality review (`ot-review-quality`) and a security review
(`ot-review-security`, on a different and stronger model) per PR; ledgers are posted as COMMENT
reviews. No GitHub review bot, no Copilot review. Round 1 is a full review, round 2 re-checks the
fixes, after that only blockers hold a merge and everything else becomes an issue. A change
merges after green CI and an APPROVE ledger.

## Model routing

Planning, design, architecture and security review: strongest model. Implementation and tests:
mid-tier. Mechanical runs, formatting, triage: smallest model. Escalate a child that fails its
gate twice.

## Process hygiene

Keep a ledger of every process you start (PID, what, why); tear everything down when the task
ends and list what you started, stopped and left running in your report. Never stop a process
you did not start.

## Releases

`main` is development and never publishes. `beta` publishes `X.Y.Z-beta.N` automatically;
`production` is only ever fast-forwarded to a commit that already carries a beta tag. Publish
steps run only when the registry secret exists.

## Agent skills (process config — not coding MUSTS)

Matt Pocock–style process skills live under `docs/agents/` (`README.md` index). Specs and tickets
are GitHub issues (`issue-tracker.md`). After grilling, `/to-spec` publishes the issue and
`/to-tickets` creates tickets; title work `#N`. PR review: skills `ot-review-quality` and
`ot-review-security` (internal; never watch GitHub Actions; never assign `@copilot`, never
comment `@copilot`). Not a substitute for the coding MUSTS above.

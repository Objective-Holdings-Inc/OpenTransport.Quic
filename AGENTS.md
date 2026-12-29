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

## Findings are fixed, not deferred (binding)

1. Every finding from a review, test run or investigation (blocker, should, nit or task) is fixed
   inline in the change that surfaced it, before that change counts as done.
2. Filing an issue records a finding; it never defers one. Deferring an item needs the
   maintainer's express, quoted permission for that specific item. "Out of scope", "pre-existing",
   "nit" and "follow-up" are not reasons.
3. A feature, for the version being worked on, is done when no bugs and no outstanding tasks remain
   for it. A slice, milestone, beta or release is not reported done while issues against that
   version are open.
4. Review loop: round 1 is a full review and the author fixes all findings; round 2 re-reads the
   fixes only, and findings that surface in round 2 are fixed too (a security or wire-format fix
   gets a reviewer re-read). A change merges only when no finding is open. A reviewer gives each
   finding a concrete fix and never recommends filing an issue instead.
5. Issues are still opened to track work, with the issue type and labels this repository already
   uses (`docs/agents/issue-tracker.md`, `docs/agents/triage-labels.md`), and the change that fixes
   an issue closes it.

## Karpathy guidelines (binding)

YOU MUST follow the Karpathy guidelines: think before coding (state assumptions, ask when unsure), simplicity first
(the least code that solves the problem), surgical changes (touch only what the task needs) and goal-driven execution
(define the check that proves the work, then loop until it passes). They are not negotiable. A finding
under "Findings are fixed, not deferred" counts as asked for: the guidelines limit clean-ups nobody
requested, never the fixing of a finding.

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
3. **Anti-complexity.** The smallest change that matches the existing pattern. Fixes for findings
   are part of the change ("Findings are fixed, not deferred"). Prefer deleting over adding an
   indirection.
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
10. **No secrets** in the repository, ever. The registry key lives only in the protected
    environment of the release train of OpenTransport.NET, in no repository secret here; agents never
    create registry accounts or keys.
11. **Native AOT.** Every library project is AOT and trim compatible (`IsAotCompatible` is on for `src/`, warnings are errors). No reflection-only path: use source generators; native calls use source-generated `LibraryImport` or function pointers; generics used across the public API are AOT-safe. `tests/AotSmoke` is published with `PublishAot` and run in CI. Libraries expose extension-method setup so they can be built into other projects.

## Section F exceptions (recorded deviations from the organisation's shared standards)

The organisation's shared standards (one `.editorconfig`, `Directory.Build.props`, central package management, TUnit,
CSharpier, OpenTelemetry) apply here except for these recorded deviations:

1. **`.editorconfig`** is a copy of dotnet/runtime v11.0.0 (Decision 6 in `docs/design/README.md`), not the shared file,
   because this library follows dotnet/runtime's style (design lock D5).
2. **Naming** follows dotnet/runtime (D5): PascalCase constants, `s_` static fields, `_camelCase` instance fields; and
   locals follow the runtime `.editorconfig` (`var` only where the type is apparent), not "`var` for all locals" or
   SCREAMING_SNAKE constants. The skill `ot-csharp-coding-standards` is the shared C# standard with these overrides.
3. **The ported dotnet/runtime functional suite** runs on `xunit.v3.mtp-v2` (`tests/PortedSuite.props`): the upstream
   tests are lifted unchanged (D1, D9). First-party tests use TUnit.
4. **TUnit 1.90.0**, newer than the shared pin (1.76.45): the first-party suites are written and run against it;
   `Directory.Packages.props` is the one place of every package version.
5. **`ImplicitUsings` is off** at the root (the lifted runtime sources declare their usings; WebTransport turns it on for
   its lifted sources), and the app-level settings of the shared props (`InvariantGlobalization`, `TieredPGO`) are not
   set: these are libraries, and the host decides.
6. **Telemetry** is `System.Diagnostics.Metrics` meters and `EventSource` only, with no OpenTelemetry SDK reference: a
   library emits, the host exports (OpenTelemetry, `dotnet-counters` or a `MeterListener` read the meters as they are).
   Owner decision (2026-12-06, issue OpenTransport.Quic-archive#27): this library stays on `System.Diagnostics.Metrics`, with no
   OpenTelemetry SDK package; a host exports the meters through its own OpenTelemetry setup.

## Accepted defaults (design note, not a Section F exception)

The shipped defaults of the WebTransport layer are accepted for now and revisited with the benchmark (issue OpenTransport.Quic-archive#22): the
per-connection address limit (`MaxConnectionsPerAddress`, which counts an IPv4 address or the IPv6 /64) is off by default,
`HandshakeTimeout` is 10 s, and the QUIC receive windows taken from the WebTransport options stay the QUIC ones (16 MiB and 64 KiB).
Owner decision (2026-12-06, issues OpenTransport.Quic-archive#3 and OpenTransport.Quic-archive#4); see `docs/design/webtransport-lift.md` section 4.

Owner decision (2026-12-07, issue OpenTransport.Quic-archive#1), "Option 1: Retry + cap": every connection is answered with a
Retry packet by default (the AppContext switch `OpenTransport.Quic.AlwaysRetry`, on by default; `false` is the documented opt-out and
leaves the msquic parameter untouched), and a new option, `MaxHandshakesPerAddress`, holds one host (an IPv4 address or the IPv6 /64)
to 16 handshakes in progress by default (0 is no limit). `MaxConnectionsPerAddress` is not changed: it stays off by default. The
cap needs the Retry: a listener with the cap above 0 does not start when the switch is false, so a deployment that opts out sets the
cap to 0. What the default costs and where it must be turned off (one more round trip for every connection, a process-wide setting that also covers System.Net.Quic in
the same process, instances behind a balancer, shared addresses, a spoofed flood at the limit of msquic's stateless operations): see
`docs/design/webtransport-lift.md` section 4.4 and `DESIGN-LOCK.md` C5. Revisited with the benchmark (issue OpenTransport.Quic-archive#15).

## Git identity (before the first commit in any new clone)

Run `git config user.email noreply@git.objective.holdings` in every clone and worktree you use
before your first commit. Keep the configured name. Every new commit's author and committer email
must be that address. CI reads the whole history, so it also accepts `noreply@objective.holdings`, the
address of earlier commits, on any commit (it does not catch a new commit that uses it), and
`noreply@github.com` as committer of the merges GitHub makes. It fails for any other address, and no
personal email address belongs in any file.
Commits with this address are not attributed to a GitHub profile; that is intended.

## Commands

```text
dotnet tool restore
dotnet csharpier format .
dotnet build
dotnet test --max-parallel-test-modules 1
dotnet Scripts/BannedTerms.cs
```

`--max-parallel-test-modules 1` runs one test process at a time, as CI does: on Linux, msquic listeners on port 0 can share a port with
a listener of another process ([docs/listeners-and-ports.md](docs/listeners-and-ports.md)).

Large builds and test runs on a shared machine go through that machine's slot runner; never run
more than one heavy job per agent.

## Review

Internal and agent-driven: a quality review (`ot-review-quality`) and a security review
(`ot-review-security`, on a different and stronger model) per PR; ledgers are posted as COMMENT
reviews. No GitHub review bot, no Copilot review. Rounds and findings follow "Findings are fixed,
not deferred", and so do the reports of the vendored skills (`code-review`, `diagnosing-bugs`): a
label such as "scope creep", "judgement call" or "note it" never excuses leaving a finding unfixed.
A change merges after green CI and an APPROVE ledger.

## Model routing

Planning, design, architecture and security review: strongest model. Implementation and tests:
mid-tier. Mechanical runs, formatting, triage: smallest model. Escalate a child that fails its
gate twice.

## Process hygiene

Keep a ledger of every process you start (PID, what, why); tear everything down when the task
ends and list what you started, stopped and left running in your report. Never stop a process
you did not start.

**No registry credential on an agent host.** An agent host never holds a login or an API key for a package
registry (NuGet, pub.dev or any other) or a token that can create a release. Packages are published only by the
release workflow, in a protected environment that a human approves, or by the owner by hand. Reviewers and helper
agents are read-only: they never run a command that writes to a remote (publish, login, token, push, release,
workflow dispatch, a write through the GitHub API). Run any command that can publish only with its dry-run flag. A
brief that says so enforces nothing; the absence of the credential does (a read-only reviewer once published a
package with a stored login).

## Releases

`main` is development and never publishes. This repository has no release workflow and no tags: its
packages are packed, checked and published in lockstep with those of the other four repositories by the
release train of OpenTransport.NET (`docs/release.md` there), at the commit pinned in that repository's
`build/release-pins.txt`, behind an approval.

## Agent skills (process config — not coding MUSTS)

Matt Pocock–style process skills live under `docs/agents/` (`README.md` index). Specs and tickets
are GitHub issues (`issue-tracker.md`). After grilling, `/to-spec` publishes the issue and
`/to-tickets` creates tickets; title work `#N`. PR review: skills `ot-review-quality` and
`ot-review-security` (internal; never watch GitHub Actions; never assign `@copilot`, never
comment `@copilot`). Not a substitute for the coding MUSTS above.

Closed-loop live test & fix session (no PR/review until done): `/realtime-test` (`.agents/skills/realtime-test/SKILL.md`).

## Asking James questions (James, 2026-12-28)

Always ask properly. Never dump questions into chat, and never write them inline as vague lists. Ask in question-and-answer format, with the full context James needs to make an intelligent decision: what it is about, what you found, the choices, and what each choice means. Use, in this order:

1. The T3 Code MCP question tool, if the session has one.
2. Otherwise, whatever question tool the agent harness has.
3. Only if neither exists, standard grill-me questioning.

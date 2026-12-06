---
name: ot-csharp-coding-standards
description: C# standards for this repository, adapted from the organisation's shared C# coding standards with the dotnet/runtime overrides of design lock D5. Use for every .cs write or edit.
invocable: false
---

# C# coding standards (OpenTransport.Quic)

Adapted from the organisation's shared C# coding standards skill. The rules that are about one product (its database,
its hubs, its serializers, its solution file) are left out. Where this repository differs, `AGENTS.md` section
"Section F exceptions" wins: the `.editorconfig` is dotnet/runtime's and naming is dotnet/runtime's (design lock D5).

## Naming (D5 overrides the shared table)

| Kind | Style | Example |
| --- | --- | --- |
| Namespaces, types, methods, properties, events, enum members | PascalCase | `QuicListener`, `AcceptConnectionAsync` |
| Interfaces | `I` + PascalCase | `IAsyncDisposable` |
| Type parameters | `T` + PascalCase | `TState` |
| Locals, parameters | camelCase | `cancellationToken` |
| Private instance fields | `_camelCase` | `_handshakes` |
| Static fields | `s_camelCase` | `s_meter` |
| Constants (any accessibility) | PascalCase | `MaxCloseReasonLength` |
| Async methods | PascalCase + `Async` | `ConnectAsync` |

Never SCREAMING_SNAKE (the shared standard's rule for constants does not apply here), never Dart, Java or Python naming. If
two analyzer rules conflict, fix the `.editorconfig` addition, not the name.

## Locals

Follow the runtime `.editorconfig`: `var` where the type is apparent from the right-hand side, the type otherwise. Lifted
trees (`.csharpierignore`) keep their upstream form.

## Rules kept from the shared standard

1. **CancellationToken last**, declared on every async method (CA1068) and forwarded to every call that takes one
   (CA2016). In a call with optional parameters in the middle, use the named argument `cancellationToken:`.
2. **Zero warnings on your delta**: the build treats warnings as errors; "it was there before" is no excuse in a file you
   changed. Never silence a rule to get a build through (NO HACKS).
3. **Braces on every control structure** (IDE0011); expression bodies for one-line members; `[]` and target-typed `new()`.
4. **Static, sealed, readonly** where possible (CA1822, CA1852, IDE0044); remove members that are never read.
5. **Specific exceptions**: never throw or catch bare `Exception` except where the contract says so (a native callback,
   the accept loop), with the justification in a `SuppressMessage`.
6. **Records for data**: no public mutable fields on data carriers, test scenarios or DTOs.
7. **No premature abstractions and no single-caller wrappers**: a method whose only job is to forward a call with the same
   signature is deleted; `[EnumeratorCancellation]` goes on the public iterator (`AGENTS.md` rules 2 and 3).
8. **Raw or interpolated strings** for multi-line text, not `+` chains.
9. **Tests (TUnit)**: the test method takes the `CancellationToken` and passes it on; collections and byte arrays are
   compared with `IsEquivalentTo`; no `Assert.That(constant)`; a test waits for a state, never for a moment (no sleeps).
10. **Formatting**: `dotnet csharpier format .` then `dotnet build` (warnings are errors); Markdown passes
    `markdownlint` with the repository configuration.

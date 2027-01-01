# Rules for kern-contrib

These rules apply to people and coding agents working in `antosubash/kern-contrib`. They extend Kern's core rules with strict Core vs. Contrib and inter-module boundary invariants.

## Boundary Rules

1. **Public API only:** Every contrib package uses only the public API of `Kern.*` packages. Never rely on `InternalsVisibleTo`, reflection into non-public members, or duplicated framework plumbing.
2. **Push missing hooks upstream:** If a contrib module needs a general-purpose hook or primitive missing from `kern`, stop and add that primitive to `antosubash/kern` first—never work around it in `kern-contrib`.
3. **Strict module isolation:** Each module lives in its own independent NuGet package under `src/Kern.Contrib.<Module>/` with its own tests under `tests/Kern.Contrib.<Module>.Tests/` and docs under `docs/<module>.md`. Cross-module `ProjectReference`s are forbidden unless explicitly allowlisted in `tests/Kern.Contrib.Boundaries.Tests/ModuleBoundaryTests.cs`.
4. **Minimal `Kern.*` dependencies:** Each module references only the `Kern.*` packages it directly requires.
5. **Dual reference mode:** Every `.csproj` that depends on `Kern.*` must support both sibling local checkout (`UseLocalKern == 'true'` via `ProjectReference`) and published NuGet packages (`UseLocalKern != 'true'` via `PackageReference`).

## Design & Security Rules

6. **Multi-node safe by default:** Zero global or static mutable state. Every request, job, and test gets its own scope. Durable state belongs in shared backing storage behind pluggable drivers.
7. **Fail-closed defaults:** Sensitive UIs, control planes, and mutation endpoints must require explicit authorization policies (defaulting to `null` and failing startup with `KernStartupException` when omitted), explicit CSRF validation (`IAntiforgery.ValidateRequestAsync`), and unknown-field rejection.
8. **Secret & PII redaction (Rule 14):** Never expose raw job payloads, workflow outputs/tokens, session keys/hashes, API tokens, cache keys/values, rate-limit partition keys/IPs, or connection strings in HTML, JSON, logs, traces, error messages, or CLI output.
9. **Shared UI baseline (Rule 16):** Every UI module builds on `Kern.Core.UI` (`/vendor/kern-ui/kern-ui.css`, `KernUiTokens`, `KernUiContext`) and serves module-specific styles via `app.Assets(...)` under `/vendor/kern-<module>/` so apps can override them in `wwwroot/vendor/`.
10. **Aggregate startup validation:** Report all invalid options via `app.AddProblem(...)` inside `OnAfterRegister` so startup fails fast with every problem listed together.

## Code & Testing Rules

11. **Same compiler strictness as `kern`:** `net11.0`, nullable enabled, `AnalysisLevel=latest-all`, `EnforceCodeStyleInBuild=true`, `TreatWarningsAsErrors=true`, `BannedSymbols.txt`, and `dotnet format --verify-no-changes`.
12. **Hard 600-line file cap:** Every non-generated source file (`.cs`, `.razor`, `.ts`, `.tsx`, `.js`, `.jsx`, `.css`) must be `<= 600` lines, enforced at build time and by `scripts/check-file-lines.sh`.
13. **Test good and bad input:** Every endpoint and option must have tests covering blank, wrong-type, unknown-field, unauthenticated, forbidden, and missing-CSRF cases. Every bug fix includes a regression test.
14. **Changelog fragments:** Add one descriptive `.md` file in `changelog.d/` per user-facing change (no numeric prefixes).
15. **Record decisions:** Record architectural decisions, approved external NuGet packages, and rejected ideas in `docs/decisions.md`.

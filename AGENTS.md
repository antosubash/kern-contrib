# kern-contrib — Agent Instructions

`kern-contrib` ships official feature-specific and domain-specific `IKernPackage` modules for the [Kern](https://github.com/antosubash/kern) .NET 11 monolith framework as independent NuGet packages under `src/Kern.Contrib.<Module>/`.

Read [RULES.md](RULES.md), [REVIEW.md](REVIEW.md), and [docs/decisions.md](docs/decisions.md) before proposing or making changes.

## Core vs. Contrib

- **`antosubash/kern` is the framework:** spine, foundational web/infrastructure primitives, Rule 16 shared UI conventions (`Kern.Core.UI`), and general-purpose extension hooks.
- **`antosubash/kern-contrib` holds everything feature-specific or domain-specific:** opt-in `IKernPackage` modules (`Kern.Contrib.Admin` and future vertical modules such as `Teams`, `Monitor`, `Analytics`, `Content`, `Pages`, `Sharing`, `ML`) with their own opinionated UIs, routes, CSS, or domain tables.
- **When something is missing in `kern`:** never work around it with reflection, `InternalsVisibleTo`, or duplicated framework plumbing here. Open an issue on [`antosubash/kern`](https://github.com/antosubash/kern/issues) explaining what is missing and why it belongs in core, land the general-purpose hook in `kern` first, and then build the contrib feature on top of it.

## Project Layout

- `src/Kern.Contrib.<Module>/` — Each contrib package is an independent `.csproj` (typically `Microsoft.NET.Sdk.Razor` for UI packages) with its own `README.md`, `IKernPackage`, options, startup validator, and assets.
- `tests/Kern.Contrib.<Module>.Tests/` — Unit, security, integration, and Playwright UI tests for that module.
- `tests/Kern.Contrib.Boundaries.Tests/` — Automated architecture & boundary tests enforcing module isolation (`AllowedCrossModuleReferences`), zero `InternalsVisibleTo` coupling to `Kern.*`, and `IKernPackage` contract invariants (idempotent `Register()`, zero global mutable state, fail-closed startup validation).
- `docs/<module>.md` — User-facing documentation for each module.
- `docs/decisions.md` — Architecture decisions, package approvals, and rejected ideas.
- `changelog.d/` — One descriptive `.md` file per user-facing change.

## Module Boundaries

- Every module consumes **only** `Kern.*` public APIs and references only the `Kern.*` packages it actually needs.
- Cross-module `ProjectReference`s between `Kern.Contrib.*` packages are disallowed unless explicitly allowlisted in `tests/Kern.Contrib.Boundaries.Tests/ModuleBoundaryTests.cs`.
- All UI modules build on `Kern.Core.UI` (`/vendor/kern-ui/kern-ui.css`, `KernUiTokens`, `KernUiContext`) so theme, tokens, timezone/locale, expired logins, and conflict handling remain consistent across the ecosystem (Rule 16).
- Every `IKernPackage` must be idempotent across repeated `Register(KernPackageRegistrar)` calls, keep zero global/static mutable state, and report all startup validation errors via `app.AddProblem(...)` before the first request.

## Code Standards

`kern-contrib` enforces the exact same compiler, analyzer, and hygiene standards as `kern`:

- `net11.0` (C# 15), `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `EnableNETAnalyzers=true`, `AnalysisLevel=latest-all`, `EnforceCodeStyleInBuild=true`, `TreatWarningsAsErrors=true`, and `Microsoft.CodeAnalysis.BannedApiAnalyzers` (`BannedSymbols.txt`).
- Hard cap of **600 lines per non-generated source file** (`.cs`, `.razor`, `.ts`, `.tsx`, `.js`, `.jsx`, `.css`), enforced at build time (`Directory.Build.targets`) and in CI (`scripts/check-file-lines.sh`).
- Strict secret/PII redaction across every sink: HTML, JSON, logs, traces, error pages, and CLI output (Rule 14).
- Multi-node safe by default: no sticky sessions, no node-local mutable state, authoritative DB/Redis clocks in production (`TimeProvider` in tests).

## Commands

| Run | To |
| --- | --- |
| `dotnet restore Kern.Contrib.slnx` | Restore NuGet packages (auto-links sibling `../kern` if present) |
| `dotnet build Kern.Contrib.slnx --no-restore -warnaserror` | Compile with all analyzers and 600-line check |
| `dotnet format Kern.Contrib.slnx --no-restore --verify-no-changes` | Verify C# formatting |
| `bash scripts/check-file-lines.sh` | Verify 600-line cap across all source files |
| `dotnet test --solution Kern.Contrib.slnx --no-build` | Run all module and boundary tests |

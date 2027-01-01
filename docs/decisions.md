# Architecture & Package Decisions (`kern-contrib`)

Record every architectural decision, approved external package, and rejected idea for `kern-contrib` here with the reason.

## Architectural Decisions

### 1. Separate `antosubash/kern-contrib` repository with strict Core vs. Contrib boundary
- **Decision:** Host official feature-specific and domain-specific `IKernPackage` modules in `antosubash/kern-contrib` as independent NuGet packages (`Kern.Contrib.<Module>`), keeping `antosubash/kern` focused strictly on the framework spine, foundational infrastructure primitives, and Rule 16 shared UI primitives (`Kern.Core.UI`).
- **Reason:** Prevents domain UIs and vertical feature tables from bloating the core framework, enforces that every contrib module works cleanly against `Kern.*`'s public API alone, and allows vertical modules to evolve and ship independently.
- **Rejected ideas:**
  - *Single monolithic `Kern.Contrib` NuGet package pulling every module's dependencies:* Unlike Python's `pip`/`uv` optional extras (`karu-contrib[admin]`), NuGet does not support optional extras; independent `Kern.Contrib.<Module>` packages ensure apps only pull the dependencies they use.
  - *Granting `InternalsVisibleTo` from `Kern.*` to `Kern.Contrib.*`:* Hides missing public hooks and breaks parity with third-party `IKernPackage` authors.

### 2. Move `Kern.Admin` out of `kern` as `Kern.Contrib.Admin`
- **Decision:** Extract `src/Kern.Admin` from `antosubash/kern` into `src/Kern.Contrib.Admin` in `antosubash/kern-contrib`, keeping the namespace `Kern.Contrib.Admin` and preserving all public option/package types (`KernAdminPackage`, `KernAdminOptions`, `KernAdminSnapshotService`, `KernAdminRedactor`, etc.), fail-closed `AuthorizationPolicy`, CSRF protection, and Rule 14 redaction invariants.
- **Reason:** `Kern.Admin` is an opinionated Blazor SSR operational dashboard spanning 6 `Kern.*` packages (`Core`, `Auth`, `Cache`, `Jobs`, `RateLimiting`, `Verify`). Moving it out proves the Core vs. Contrib boundary end-to-end and keeps `kern` free of opinionated UI panels while retaining `Kern.Core.UI` in core.

### 3. Dual local-checkout and NuGet reference mode in `Directory.Build.props`
- **Decision:** Automatically detect a sibling `../kern` checkout (`KernLocalPath`) and switch `Kern.*` references to `ProjectReference` during local development and CI, while supporting `PackageReference` (`-p:UseLocalKern=false`) when building and packing against published NuGet packages.
- **Reason:** Enables frictionless cross-repo development before and between `Kern.*` NuGet releases without hardcoding local paths into `.csproj` files.

### 4. Automated module boundary & `IKernPackage` contract tests
- **Decision:** Ship `tests/Kern.Contrib.Boundaries.Tests` to parse all `src/Kern.Contrib.*/*.csproj` files and verify:
  1. Zero disallowed cross-module `ProjectReference`s (must be explicitly allowlisted).
  2. Dual `UseLocalKern` reference parity (every local `Kern.*` `ProjectReference` has a matching `PackageReference`).
  3. Every contrib `IKernPackage` satisfies idempotent `Register()`, zero global state, and fail-closed startup validation.
- **Reason:** Keeps module boundaries enforced mechanically on every PR rather than relying on manual code review.

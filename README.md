# kern-contrib

Official contrib packages for the [Kern](https://github.com/antosubash/kern) .NET 11 monolith framework, shipped as independent NuGet packages (`Kern.Contrib.*`) with strict module boundaries.

## Core vs. Contrib

- **[`antosubash/kern`](https://github.com/antosubash/kern)** is the framework: the spine (`Kern.Core`, `Kern.Cli`, `Kern.Generators`, `Kern.Testing`, `Kern.Verify`), foundational web/infrastructure primitives (`Kern.Data`, `Kern.Jobs`, `Kern.Auth`, `Kern.Realtime`, `Kern.Mail`, `Kern.Storage`, `Kern.Cache`, `Kern.RateLimiting`, `Kern.Inertia`, `Kern.Observability`, `Kern.AI`, `Kern.Redis`), and shared Rule 16 UI primitives (`Kern.Core.UI`).
- **`antosubash/kern-contrib`** holds official feature-specific and domain-specific `IKernPackage` modules—anything that ships its own opinionated UI pages, routes, CSS, or vertical domain tables—built strictly on `Kern.*` public APIs.

## Packages

| Package | Namespace | Purpose | Guide |
| --- | --- | --- | --- |
| `Kern.Contrib.Admin` | `Kern.Contrib.Admin` | Fail-closed zero-JS Blazor SSR operational dashboard and control plane (`/_kern/admin`) | [docs/admin.md](docs/admin.md) |
| `Kern.Contrib.Teams` | `Kern.Contrib.Teams` | Multi-node teams, memberships, team-scoped roles/permissions, hashed invitations, and Blazor SSR UI (`/teams`) | [docs/teams.md](docs/teams.md) |
| `Kern.Contrib.Sharing` | `Kern.Contrib.Sharing` | Generic row-level resource sharing with role hierarchies, expiration, and EF Core filtering | [docs/sharing.md](docs/sharing.md) |
| `Kern.Contrib.Monitor` | `Kern.Contrib.Monitor` | Correlated activity inspector and time-bucketed health monitor (`/_kern/monitor`) | [docs/monitor.md](docs/monitor.md) |
| `Kern.Contrib.Analytics` | `Kern.Contrib.Analytics` | Privacy-first, cookie-free page-visit and event analytics (`/_kern/analytics`) | [docs/analytics.md](docs/analytics.md) |
| `Kern.Contrib.ML` | `Kern.Contrib.ML` | Zero-runtime-dependency ML model serving spine (`InferencePool`, `MicroBatcher`, `ModelRegistry`, `ArtifactStager`) | [docs/ml.md](docs/ml.md) |
| `Kern.Contrib.Pages` | `Kern.Contrib.Pages` | Visual block page builder with safe SSR rendering, revision history, and fail-closed drag-and-drop studio (`/_kern/pages`) | [docs/pages.md](docs/pages.md) |
| `Kern.Contrib.Content` | `Kern.Contrib.Content` | Multi-type content collections, Markdown + frontmatter, inline Pages blocks, RSS/Atom feeds, and double-opt-in newsletters | [docs/content.md](docs/content.md) |

## Installation

Install only the contrib packages your application uses:

```bash
dotnet add package Kern.Contrib.Admin
```

Then register the package explicitly in `Bootstrap/AppOptions.cs`:

```csharp
using Kern.Contrib.Admin;

options.Packages.Add(new KernAdminPackage(static admin =>
{
    admin.AuthorizationPolicy = "KernAdmin";
    admin.Title = "My App Admin";
}));
```

## Developing from Source

Requires **.NET 11** (`11.0.x`). When a sibling `../kern` checkout exists, `Directory.Build.props` automatically links against local `Kern.*` project references (override with `-p:KernLocalPath=/path/to/kern`, or force NuGet packages with `-p:UseLocalKern=false`).

```bash
dotnet restore Kern.Contrib.slnx
dotnet build Kern.Contrib.slnx --no-restore -warnaserror
dotnet format Kern.Contrib.slnx --no-restore --verify-no-changes
bash scripts/check-file-lines.sh
dotnet test --solution Kern.Contrib.slnx --no-build
bash scripts/release-dry-run.sh --use-local-kern false
```

## Releases

Releases are tag-driven (`vX.Y.Z`) or manually dispatched via [`.github/workflows/release.yml`](.github/workflows/release.yml) with `dry_run`, `bump` (`patch`/`minor`/`major`), or explicit `version` inputs. The workflow builds, tests, and packs all `Kern.Contrib.*` packages against published `Kern.*` NuGet packages (`-p:UseLocalKern=false`), publishes to NuGet.org via OIDC Trusted Publishing (`NuGet/login@v1`), and creates a GitHub Release with assembled `changelog.d/` notes.

## Contributing

- Read [AGENTS.md](AGENTS.md), [RULES.md](RULES.md), [REVIEW.md](REVIEW.md), and [docs/decisions.md](docs/decisions.md) before proposing changes.
- Never work around a missing framework capability by importing private internals or duplicating `Kern.Core` plumbing here. Open a feature/hook issue on [`antosubash/kern`](https://github.com/antosubash/kern/issues), land the general-purpose hook in `kern` first, and build on it here.

## License

MIT

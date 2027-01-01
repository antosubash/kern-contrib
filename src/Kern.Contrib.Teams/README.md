# Kern.Contrib.Teams

Official `kern-contrib` package providing multi-node teams, team memberships, team-scoped roles & permissions, SHA-256 hashed invitations, active team request context, CLI commands, and a fail-closed zero-JS Blazor SSR UI built on `Kern.Core.UI`.

## Quick Start

```csharp
using Kern.Contrib.Teams;

options.Packages.Add(new KernTeamsPackage(static teams =>
{
    teams.AuthorizationPolicy = "Authenticated";
    teams.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
    teams.AddRole("owner", "*", "members:manage", "team:delete");
    teams.AddRole("admin", "members:manage", "projects:edit");
    teams.AddRole("member", "projects:edit");
    teams.AddRole("viewer");
}));
```

See [docs/teams.md](https://github.com/antosubash/kern-contrib/blob/main/docs/teams.md) for full documentation.

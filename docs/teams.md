# Teams, Memberships & Team-Scoped Roles (`Kern.Contrib.Teams`)

`Kern.Contrib.Teams` is an official `kern-contrib` `IKernPackage` providing multi-node teams, team memberships, team-scoped roles and permissions, SHA-256 hashed invitations, active team request context, CLI commands, and a fail-closed zero-JS Blazor SSR UI built on `Kern.Core.UI`.

## Installation & Wiring

```bash
dotnet add package Kern.Contrib.Teams
```

Register `KernTeamsPackage` in `Bootstrap/AppOptions.cs`. When `EnableUi` is `true` (default), **`AuthorizationPolicy` is required and startup fails closed** (`KernStartupException`) if omitted.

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

## Team-Scoped Permissions

Every permission checked via `IKernTeamEvaluator.HasPermissionAsync` or `.RequireTeamPermission(...)` **must be declared on at least one configured role** (or `"*"` for wildcard). Checking an undeclared permission throws `InvalidOperationException` so typos never silently deny access.

```csharp
api.MapPost("/projects", (IKernTeamContextAccessor teams) =>
{
    TeamRecord team = teams.Current.CurrentTeam!;
    return Results.Ok(new { team = team.Slug, role = teams.Current.CurrentRole });
}).RequireTeamPermission("projects:edit");
```

## Invitations & Secret Redaction (Rule 14)

- `IKernTeamManager.CreateInvitationAsync` generates a 256-bit random token (`kern_tinv_<hex>`), persists only `SHA-256(token)` and `SHA-256(normalizedEmail)` + a redacted email (`a***@example.com`), and returns the plaintext token once.
- `IssuedTeamInvitation.ToString()` redacts `PlaintextToken`.
- `AcceptInvitationAsync` claims invitations atomically (`FOR UPDATE` + PostgreSQL `now()` clock) so each token is strictly single-use and expires accurately across nodes.
- All team mutations automatically record redacted events in `IKernAuditLog` when `KernAuditPackage` is installed.

## Endpoints

Under `RoutePrefix` (default `/teams`), every endpoint requires `AuthorizationPolicy` and sends `Cache-Control: no-store`. Every `POST` action validates antiforgery tokens and rejects unknown form fields (`400 Bad Request`).

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/teams` | List user's teams, switch active team, create team, accept invitation |
| `GET` | `/teams/{slug}` | Team members, role management, pending invitations |
| `POST` | `/teams/create` | Create a new team (sets active team cookie) |
| `POST` | `/teams/switch` | Switch active team cookie (verifies membership) |
| `POST` | `/teams/invitations/accept` | Accept an invitation token |
| `POST` | `/teams/{slug}/members/role` | Update a member's role (requires `ManageMembersPermission`, protects last owner) |
| `POST` | `/teams/{slug}/members/remove` | Remove a member or leave team (protects last owner) |
| `POST` | `/teams/{slug}/invitations/create` | Create a pending invitation |
| `POST` | `/teams/{slug}/invitations/revoke` | Revoke a pending invitation |

## CLI Commands

- `teams:list` — List teams with member counts.
- `teams:create <name> --owner <userId> [--slug <slug>]` — Create a new team.
- `teams:members <slug>` — List team members with redacted user IDs.

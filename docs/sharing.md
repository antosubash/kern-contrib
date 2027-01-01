# Row-Level Resource Sharing (`Kern.Contrib.Sharing`)

`Kern.Contrib.Sharing` is an official `kern-contrib` `IKernPackage` providing generic row-level resource sharing for Kern monoliths. Share any database row (documents, projects, dashboards, files) with users, teams, or custom subjects with role hierarchies, authoritative DB-clock expiration, single-query EF Core filtering, audit logging, and an `InMemoryShareStore` test fake.

## Installation & Wiring

```bash
dotnet add package Kern.Contrib.Sharing
```

```csharp
using Kern.Contrib.Sharing;

options.Packages.Add(new KernSharingPackage(static sharing =>
{
    sharing.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
    sharing.SetRoleHierarchy("viewer", "commenter", "editor", "admin");
}));
```

## Usage

```csharp
ShareResource doc = new("document", documentId);
await sharing.ShareAsync(doc, ShareSubject.Team(teamId), "editor", currentUserId, cancellationToken: ct);

// Highest-ranked non-expired role across all of a caller's subjects wins:
ShareSubject[] subjects = [ShareSubject.User(userId), .. teamIds.Select(ShareSubject.Team)];
bool canEdit = await sharing.CanAccessAsync(doc, subjects, "editor", ct);

// Single-query EF Core filtering:
IReadOnlyList<string> accessibleIds = await sharing.ListAccessibleResourceIdsAsync("document", subjects, "viewer", ct: ct);
List<Document> docs = await db.Documents.WhereSharedWith(accessibleIds, static d => d.Id).ToListAsync(ct);
```

## CLI Commands

- `sharing:prune` — Prunes expired share rows using the authoritative database clock.

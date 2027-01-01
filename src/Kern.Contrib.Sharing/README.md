# Kern.Contrib.Sharing

Official `kern-contrib` package providing generic row-level resource sharing for Kern monoliths: share any resource (documents, projects, dashboards, files) with users, teams, or custom subjects with role hierarchies, authoritative DB-clock expiration, EF Core `IQueryable` filtering, audit logging, and an `InMemoryShareStore` test fake.

## Quick Start

```csharp
using Kern.Contrib.Sharing;

options.Packages.Add(new KernSharingPackage(static sharing =>
{
    sharing.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
    sharing.SetRoleHierarchy("viewer", "commenter", "editor", "admin");
}));
```

See [docs/sharing.md](https://github.com/antosubash/kern-contrib/blob/main/docs/sharing.md) for full documentation.

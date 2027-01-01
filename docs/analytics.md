# Privacy-First Analytics (`Kern.Contrib.Analytics`)

`Kern.Contrib.Analytics` is an official `kern-contrib` `IKernPackage` providing self-hosted, cookie-free page-visit and custom event analytics with daily-salted anonymous visitor hashes, DNT support, bounded non-blocking ingestion, and a fail-closed zero-JS Blazor SSR dashboard.

## Installation & Wiring

```bash
dotnet add package Kern.Contrib.Analytics
```

```csharp
using Kern.Contrib.Analytics;

options.Packages.Add(new KernAnalyticsPackage(static analytics =>
{
    analytics.AuthorizationPolicy = "KernAdmin";
    analytics.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
}));
```

## Privacy Guarantees (Rule 14)

- Zero tracking cookies are ever set.
- Raw IP addresses, User-Agent strings, query parameters, and full referrer URLs are never persisted — only host-only referrers, query-stripped paths, and daily-salted HMAC-SHA256 visitor hashes.
- Respects `DNT: 1` by default (`RespectDnt = true`).

## Endpoints & CLI

- `GET /_kern/analytics?window=24h|7d|30d` — Fail-closed zero-JS Blazor SSR dashboard.
- `GET /_kern/analytics/api/summary?window=24h|7d|30d` — Redacted JSON summary.
- `analytics:prune` — Prunes events older than `KernAnalyticsOptions.Retention`.

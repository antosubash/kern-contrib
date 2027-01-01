# Kern.Contrib.Analytics

Official `kern-contrib` package providing privacy-first, cookie-free page-visit and custom event analytics for Kern monoliths. Zero tracking cookies, zero raw IP persistence (daily-salted SHA-256 visitor hashes), bounded non-blocking ingestion, and a fail-closed zero-JS Blazor SSR dashboard.

## Quick Start

```csharp
using Kern.Contrib.Analytics;

options.Packages.Add(new KernAnalyticsPackage(static analytics =>
{
    analytics.AuthorizationPolicy = "KernAdmin";
    analytics.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
}));
```

See [docs/analytics.md](https://github.com/antosubash/kern-contrib/blob/main/docs/analytics.md) for full documentation.

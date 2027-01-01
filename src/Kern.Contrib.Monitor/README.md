# Kern.Contrib.Monitor

Official `kern-contrib` package providing a correlated in-app activity inspector and time-bucketed health monitor (`1h`, `6h`, `24h`, `7d`) for Kern monoliths, built with bounded non-blocking ingestion, strict Rule 14 redaction, and a fail-closed zero-JS Blazor SSR UI.

## Quick Start

```csharp
using Kern.Contrib.Monitor;

options.Packages.Add(new KernMonitorPackage(static monitor =>
{
    monitor.AuthorizationPolicy = "KernAdmin";
    monitor.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
}));
```

See [docs/monitor.md](https://github.com/antosubash/kern-contrib/blob/main/docs/monitor.md) for full documentation.

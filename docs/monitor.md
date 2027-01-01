# Activity & Health Monitor (`Kern.Contrib.Monitor`)

`Kern.Contrib.Monitor` is an official `kern-contrib` `IKernPackage` providing a correlated in-app activity inspector and time-bucketed health monitor (`1h`, `6h`, `24h`, `7d`) with bounded non-blocking `Channel<T>` ingestion, strict Rule 14 redaction, and a fail-closed zero-JS Blazor SSR UI.

## Installation & Wiring

```bash
dotnet add package Kern.Contrib.Monitor
```

```csharp
using Kern.Contrib.Monitor;

options.Packages.Add(new KernMonitorPackage(static monitor =>
{
    monitor.AuthorizationPolicy = "KernAdmin";
    monitor.PostgresConnectionString = databaseUrl; // omit for in-memory local dev
}));
```

## Endpoints

- `GET /_kern/monitor?window=1h|6h|24h|7d` — Zero-JS Blazor SSR health & activity dashboard (`Cache-Control: no-store`, requires `AuthorizationPolicy`).
- `GET /_kern/monitor/api/summary?window=1h|6h|24h|7d` — Redacted JSON health summary.

## CLI Commands

- `monitor:prune` — Prunes monitor entries older than `KernMonitorOptions.Retention`.

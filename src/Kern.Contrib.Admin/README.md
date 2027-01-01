# Kern.Contrib.Admin

First-party operational dashboard package (`IKernPackage`) for Kern .NET 11 monoliths, built on shared Rule 16 UI primitives (`/vendor/kern-ui/kern-ui.css`) and `/vendor/kern-admin/kern-admin.css`.

## Features

- **Fail-closed authorization:** Refuses startup unless `AuthorizationPolicy` is explicitly set (Rules 10, 11, 14).
- **Zero-JS Blazor SSR dashboard** (`RazorComponentResult`) with semantic HTML, light/dark themes, keyboard-accessible scrollable tables, and responsive 360px/768px/1280px layout.
- **Asset overrides:** Serves `/vendor/kern-admin/kern-admin.css` and `/vendor/kern-ui/kern-ui.css` via `CompositeFileProvider`, allowing apps to override either file under `wwwroot/vendor/`.
- **Graceful subsystem inspection:**
  - Registered routes & health check status
  - Queues, pending/failed counts, and CSRF-protected retry actions (`Kern.Jobs`)
  - Workflows & run status inspection (`Kern.Jobs.Workflows`)
  - Active sessions & CSRF-protected revocation (`Kern.Auth` — never exposes session keys, hashes, or tickets)
  - Cache driver & active count only (`Kern.Cache` — never exposes keys or values)
  - Redacted rate-limit windows (`Kern.RateLimiting` — never exposes partition keys or IP addresses)
  - Latest `Kern.Verify` verification summary

## Quick Start

```csharp
options.ConfigureServices = static services =>
{
    services.AddAuthorizationBuilder()
        .AddPolicy("KernAdmin", static policy => policy.RequireRole("Admin"));
};

options.Packages.Add(new KernAdminPackage(static admin =>
{
    admin.AuthorizationPolicy = "KernAdmin";
}));
```

See `docs/kern/admin.md` and `docs/kern/ui-conventions.md` for full documentation.

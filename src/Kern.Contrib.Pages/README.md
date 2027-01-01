# Kern.Contrib.Pages

Visual block page builder for [Kern](https://github.com/antosubash/kern) monoliths:

- **Typed block architecture** with built-in safe blocks (`hero`, `text`, `callout`, `image`, `cta`, `divider`) and extensible `IPageBlockRenderer` custom blocks.
- **Strict XSS & URL sanitization**: HTML-encodes all text/attributes and rejects unsafe `javascript:`/`data:`/`vbscript:`/`//` URLs.
- **Fail-closed SSR studio** (`/_kern/pages`) requiring an explicit `AuthorizationPolicy`, CSRF antiforgery tokens, and unknown-field rejection on every POST action, paired with zero-build-step vanilla JS drag-and-drop reordering.
- **Multi-node safe persistence**: `PostgresPageStore` (JSONB blocks, authoritative `NOW()`, advisory lock `739182705`, revision history) and `InMemoryPageStore` for tests.
- **CLI command**: `pages:list` lists pages and publish status.

```csharp
options.Packages.Add(new KernPagesPackage(pages =>
{
    pages.AuthorizationPolicy = "EditorOnly";
    pages.PostgresConnectionString = connectionString;
}));
```

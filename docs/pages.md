# Kern.Contrib.Pages

Visual block page builder for Kern monoliths with typed blocks, safe SSR rendering, revision history, and a fail-closed drag-and-drop studio.

## Registration

```csharp
options.Packages.Add(new KernPagesPackage(pages =>
{
    pages.AuthorizationPolicy = "EditorOnly"; // Required (fail closed)
    pages.RoutePrefix = "/pages";
    pages.StudioRoutePrefix = "/_kern/pages";
    pages.PostgresConnectionString = connectionString; // Omit for InMemoryPageStore in tests
}));
```

## Built-in Blocks

| Block Type | Allowed Props | Notes |
| --- | --- | --- |
| `hero` | `heading`, `subheading` | HTML-encoded hero section |
| `text` | `body` | HTML-encoded paragraph block |
| `callout` | `title`, `body` | Highlighted aside block |
| `image` | `src`, `alt` | `src` validated as `http(s)://` or site-relative `/` |
| `cta` | `label`, `href` | `href` validated as `http(s)://` or site-relative `/` |
| `divider` | _(none)_ | Horizontal rule |

Add custom blocks via `pages.CustomBlocks.Add(new MyBlockRenderer())`.

## Security & Multi-Node Persistence

- Studio UI (`GET /_kern/pages`), JSON API (`GET /_kern/pages/api/pages`), and all mutation actions (`save`, `reorder`, `publish`, `delete`) require `AuthorizationPolicy` (fail closed at startup).
- Every POST action validates ASP.NET Core antiforgery tokens and rejects unknown form fields with HTTP 400.
- `PostgresPageStore` persists pages and revisions in `kern_pages` / `kern_page_revisions` using JSONB blocks, authoritative `NOW()`, and advisory lock `739182705`.

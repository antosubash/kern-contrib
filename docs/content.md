# Kern.Contrib.Content

Content collections, Markdown + frontmatter, inline `Kern.Contrib.Pages` blocks, RSS 2.0 / Atom 1.0 feeds, and self-hosted double-opt-in newsletters for Kern monoliths.

## Registration

```csharp
options.Packages.Add(new KernPagesPackage(pages => pages.AuthorizationPolicy = "EditorOnly"));
options.Packages.Add(new KernContentPackage(content =>
{
    content.AuthorizationPolicy = "EditorOnly"; // Required (fail closed)
    content.SiteTitle = "Acme Engineering";
    content.SiteBaseUri = new Uri("https://acme.example.com");
    content.PostgresConnectionString = connectionString; // Omit for InMemoryContentStore
    content.Collections.Add(new ContentCollectionConfig("blog", "Blog"));
}));
```

## Endpoints

- `GET /content/{collection}` — SSR collection index of published entries.
- `GET /content/{collection}/{slug}` — SSR entry page rendering safe HTML-encoded Markdown + inline `Kern.Contrib.Pages` blocks.
- `GET /content/{collection}/feed.xml` — RSS 2.0 XML feed.
- `GET /content/{collection}/atom.xml` — Atom 1.0 XML feed.
- `POST /content/newsletter/subscribe` — CSRF-validated double opt-in subscription (sends confirmation email via `IKernMailer`).
- `GET /content/newsletter/confirm?token=...` & `GET /content/newsletter/unsubscribe?token=...` — verified against SHA-256 token hashes.
- `GET /_kern/content` — Fail-closed Studio UI (subscriber emails redacted per Rule 14) with CSRF-protected `save`, `publish`, and `campaign` actions.

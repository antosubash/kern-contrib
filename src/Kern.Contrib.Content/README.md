# Kern.Contrib.Content

Content collections, Markdown + frontmatter, inline `Kern.Contrib.Pages` blocks, RSS/Atom feeds, and self-hosted double-opt-in newsletters for [Kern](https://github.com/antosubash/kern) monoliths:

- **Typed content collections** (blog posts, changelogs, docs) with safe HTML-encoded Markdown + YAML-like frontmatter parsing and inline `Kern.Contrib.Pages` `PageBlock` sections.
- **Valid RSS 2.0 (`/feed.xml`) & Atom 1.0 (`/atom.xml`) feeds** generated via `XDocument`.
- **Self-hosted double-opt-in newsletters**: confirmation & unsubscribe tokens are stored strictly as SHA-256 hashes (never raw), emails are redacted in studio views/logs (Rule 14), and campaigns dispatch via `IKernMailer` (`Kern.Mail` + `Kern.Jobs`).
- **Fail-closed studio** (`/_kern/content`) with explicit `AuthorizationPolicy`, CSRF protection, and unknown-field rejection.
- **Multi-node persistence**: `PostgresContentStore` (advisory lock `739182706`, JSONB blocks/tags, authoritative `NOW()`) and `InMemoryContentStore`.

using Kern.Contrib.Pages;

namespace Kern.Contrib.Content;

public interface IContentStore
{
    Task<ContentEntry?> GetEntryAsync(string collection, string slug, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ContentEntry>> ListEntriesAsync(string? collection = null, ContentStatus? status = null, int limit = 100, CancellationToken cancellationToken = default);

    Task<ContentEntry> SaveEntryAsync(ContentUpsertInput input, CancellationToken cancellationToken = default);

    Task<ContentEntry?> PublishEntryAsync(Guid entryId, CancellationToken cancellationToken = default);

    Task<bool> DeleteEntryAsync(Guid entryId, CancellationToken cancellationToken = default);

    Task<NewsletterSubscribeResult> SubscribeAsync(string email, CancellationToken cancellationToken = default);

    Task<bool> ConfirmSubscriptionAsync(string rawConfirmToken, CancellationToken cancellationToken = default);

    Task<bool> UnsubscribeAsync(string rawUnsubscribeToken, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<NewsletterSubscriber>> ListSubscribersAsync(NewsletterSubscriberStatus? status = null, int limit = 500, CancellationToken cancellationToken = default);
}

public sealed class InMemoryContentStore(
    KernContentOptions options,
    TimeProvider timeProvider,
    KernBlockRegistry? blockRegistry = null) : IContentStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ContentEntry> _entriesById = [];
    private readonly Dictionary<string, Guid> _entryKeyToId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SubscriberRow> _subscribersByEmail = new(StringComparer.OrdinalIgnoreCase);

    private sealed record SubscriberRow(
        NewsletterSubscriber Record,
        string ConfirmTokenHash,
        string UnsubscribeTokenHash);

    public Task<ContentEntry?> GetEntryAsync(string collection, string slug, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            string key = MakeKey(collection, slug);
            return Task.FromResult(_entryKeyToId.TryGetValue(key, out Guid id) && _entriesById.TryGetValue(id, out ContentEntry? entry)
                ? entry
                : null);
        }
    }

    public Task<IReadOnlyList<ContentEntry>> ListEntriesAsync(
        string? collection = null,
        ContentStatus? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int capped = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            IEnumerable<ContentEntry> query = _entriesById.Values;
            if (!string.IsNullOrWhiteSpace(collection))
            {
                query = query.Where(e => string.Equals(e.Collection, collection, StringComparison.Ordinal));
            }

            if (status.HasValue)
            {
                query = query.Where(e => e.Status == status.Value);
            }

            IReadOnlyList<ContentEntry> result = query
                .OrderByDescending(static e => e.PublishedAt ?? e.UpdatedAt)
                .Take(capped)
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<ContentEntry> SaveEntryAsync(ContentUpsertInput input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        ValidateEntryInput(input, options, blockRegistry);

        DateTimeOffset now = timeProvider.GetUtcNow();
        string key = MakeKey(input.Collection, input.Slug);
        string[] tags = input.Tags.Select(static t => t.Trim()).Where(static t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        lock (_gate)
        {
            ContentEntry saved;
            if (_entryKeyToId.TryGetValue(key, out Guid existingId) && _entriesById.TryGetValue(existingId, out ContentEntry? existing))
            {
                saved = existing with
                {
                    Title = input.Title.Trim(),
                    Summary = string.IsNullOrWhiteSpace(input.Summary) ? null : input.Summary.Trim(),
                    MarkdownBody = input.MarkdownBody,
                    Blocks = input.Blocks.ToArray(),
                    Tags = tags,
                    UpdatedAt = now,
                };
            }
            else
            {
                saved = new ContentEntry(
                    Guid.NewGuid(),
                    input.Collection,
                    input.Slug,
                    input.Title.Trim(),
                    string.IsNullOrWhiteSpace(input.Summary) ? null : input.Summary.Trim(),
                    input.MarkdownBody,
                    input.Blocks.ToArray(),
                    tags,
                    ContentStatus.Draft,
                    now,
                    now,
                    null);
                _entryKeyToId[key] = saved.Id;
            }

            _entriesById[saved.Id] = saved;
            return Task.FromResult(saved);
        }
    }

    public Task<ContentEntry?> PublishEntryAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_entriesById.TryGetValue(entryId, out ContentEntry? existing))
            {
                return Task.FromResult<ContentEntry?>(null);
            }

            ContentEntry published = existing with
            {
                Status = ContentStatus.Published,
                PublishedAt = existing.PublishedAt ?? now,
                UpdatedAt = now,
            };
            _entriesById[entryId] = published;
            return Task.FromResult<ContentEntry?>(published);
        }
    }

    public Task<bool> DeleteEntryAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_entriesById.Remove(entryId, out ContentEntry? removed))
            {
                return Task.FromResult(false);
            }

            _entryKeyToId.Remove(MakeKey(removed.Collection, removed.Slug));
            return Task.FromResult(true);
        }
    }

    public Task<NewsletterSubscribeResult> SubscribeAsync(string email, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ContentSecurity.IsValidEmail(email))
        {
            throw new ArgumentException("Invalid email address.", nameof(email));
        }

        string trimmed = email.Trim();
        string confirmToken = ContentSecurity.GenerateToken();
        string unsubToken = ContentSecurity.GenerateToken();
        string confirmHash = ContentSecurity.HashToken(confirmToken);
        string unsubHash = ContentSecurity.HashToken(unsubToken);
        DateTimeOffset now = timeProvider.GetUtcNow();

        lock (_gate)
        {
            NewsletterSubscriber record;
            if (_subscribersByEmail.TryGetValue(trimmed, out SubscriberRow? existing))
            {
                record = existing.Record with
                {
                    Status = existing.Record.Status == NewsletterSubscriberStatus.Confirmed
                        ? NewsletterSubscriberStatus.Confirmed
                        : NewsletterSubscriberStatus.Pending,
                    UnsubscribedAt = null,
                };
            }
            else
            {
                record = new NewsletterSubscriber(
                    Guid.NewGuid(),
                    trimmed,
                    NewsletterSubscriberStatus.Pending,
                    now,
                    null,
                    null);
            }

            _subscribersByEmail[trimmed] = new SubscriberRow(record, confirmHash, unsubHash);
            return Task.FromResult(new NewsletterSubscribeResult(record, confirmToken, unsubToken));
        }
    }

    public Task<bool> ConfirmSubscriptionAsync(string rawConfirmToken, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawConfirmToken))
        {
            return Task.FromResult(false);
        }

        string hash = ContentSecurity.HashToken(rawConfirmToken.Trim());
        DateTimeOffset now = timeProvider.GetUtcNow();

        lock (_gate)
        {
            foreach (KeyValuePair<string, SubscriberRow> kv in _subscribersByEmail)
            {
                if (string.Equals(kv.Value.ConfirmTokenHash, hash, StringComparison.Ordinal))
                {
                    NewsletterSubscriber confirmed = kv.Value.Record with
                    {
                        Status = NewsletterSubscriberStatus.Confirmed,
                        ConfirmedAt = kv.Value.Record.ConfirmedAt ?? now,
                        UnsubscribedAt = null,
                    };
                    _subscribersByEmail[kv.Key] = kv.Value with { Record = confirmed };
                    return Task.FromResult(true);
                }
            }

            return Task.FromResult(false);
        }
    }

    public Task<bool> UnsubscribeAsync(string rawUnsubscribeToken, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(rawUnsubscribeToken))
        {
            return Task.FromResult(false);
        }

        string hash = ContentSecurity.HashToken(rawUnsubscribeToken.Trim());
        DateTimeOffset now = timeProvider.GetUtcNow();

        lock (_gate)
        {
            foreach (KeyValuePair<string, SubscriberRow> kv in _subscribersByEmail)
            {
                if (string.Equals(kv.Value.UnsubscribeTokenHash, hash, StringComparison.Ordinal))
                {
                    NewsletterSubscriber updated = kv.Value.Record with
                    {
                        Status = NewsletterSubscriberStatus.Unsubscribed,
                        UnsubscribedAt = now,
                    };
                    _subscribersByEmail[kv.Key] = kv.Value with { Record = updated };
                    return Task.FromResult(true);
                }
            }

            return Task.FromResult(false);
        }
    }

    public Task<IReadOnlyList<NewsletterSubscriber>> ListSubscribersAsync(
        NewsletterSubscriberStatus? status = null,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int capped = Math.Clamp(limit, 1, 5000);
        lock (_gate)
        {
            IEnumerable<NewsletterSubscriber> query = _subscribersByEmail.Values.Select(static r => r.Record);
            if (status.HasValue)
            {
                query = query.Where(s => s.Status == status.Value);
            }

            return Task.FromResult<IReadOnlyList<NewsletterSubscriber>>(
                query.OrderByDescending(static s => s.CreatedAt).Take(capped).ToList());
        }
    }

    internal static void ValidateEntryInput(ContentUpsertInput input, KernContentOptions options, KernBlockRegistry? blockRegistry)
    {
        if (!PageSlugValidator.IsValidSlug(input.Collection))
        {
            throw new ArgumentException("Collection slug must be lowercase ASCII [a-z0-9-].", nameof(input));
        }

        if (options.Collections.Count > 0
            && !options.Collections.Any(c => string.Equals(c.Slug, input.Collection, StringComparison.Ordinal)))
        {
            throw new ArgumentException($"Unknown content collection '{input.Collection}'.", nameof(input));
        }

        if (!PageSlugValidator.IsValidSlug(input.Slug))
        {
            throw new ArgumentException("Entry slug must be lowercase ASCII [a-z0-9-].", nameof(input));
        }

        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > PageSlugValidator.MaxTitleLength)
        {
            throw new ArgumentException($"Entry title must be 1..{PageSlugValidator.MaxTitleLength} characters.", nameof(input));
        }

        if (input.MarkdownBody.Length > options.MaxBodyLength)
        {
            throw new ArgumentException($"Entry body cannot exceed {options.MaxBodyLength} characters.", nameof(input));
        }

        if (input.Blocks.Count > 0 && blockRegistry is not null)
        {
            blockRegistry.ValidateBlocks(input.Blocks);
        }
    }

    private static string MakeKey(string collection, string slug) => $"{collection}/{slug}";
}

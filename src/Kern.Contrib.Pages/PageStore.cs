namespace Kern.Contrib.Pages;

public interface IPageStore
{
    Task<PageRecord?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default);

    Task<PageRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PageRecord>> ListAsync(PageStatus? status = null, int limit = 100, CancellationToken cancellationToken = default);

    Task<PageRecord> SaveDraftAsync(PageUpsertInput input, CancellationToken cancellationToken = default);

    Task<PageRecord?> ReorderBlocksAsync(Guid pageId, IReadOnlyList<string> blockIds, string? savedBy = null, CancellationToken cancellationToken = default);

    Task<PageRecord?> PublishAsync(Guid pageId, CancellationToken cancellationToken = default);

    Task<PageRecord?> UnpublishAsync(Guid pageId, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid pageId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PageRevision>> GetRevisionsAsync(Guid pageId, CancellationToken cancellationToken = default);
}

public sealed class InMemoryPageStore(
    KernBlockRegistry registry,
    KernPagesOptions options,
    TimeProvider timeProvider) : IPageStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, PageRecord> _byId = [];
    private readonly Dictionary<string, Guid> _slugToId = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, List<PageRevision>> _revisions = [];

    public Task<PageRecord?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_slugToId.TryGetValue(slug, out Guid id) && _byId.TryGetValue(id, out PageRecord? page)
                ? page
                : null);
        }
    }

    public Task<PageRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(_byId.TryGetValue(id, out PageRecord? page) ? page : null);
        }
    }

    public Task<IReadOnlyList<PageRecord>> ListAsync(PageStatus? status = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int capped = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            IEnumerable<PageRecord> query = _byId.Values;
            if (status.HasValue)
            {
                query = query.Where(p => p.Status == status.Value);
            }

            IReadOnlyList<PageRecord> result = query
                .OrderByDescending(static p => p.UpdatedAt)
                .Take(capped)
                .ToList();
            return Task.FromResult(result);
        }
    }

    public Task<PageRecord> SaveDraftAsync(PageUpsertInput input, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(input);
        ValidateUpsert(input, registry);

        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            PageRecord updated;
            if (_slugToId.TryGetValue(input.Slug, out Guid existingId) && _byId.TryGetValue(existingId, out PageRecord? existing))
            {
                updated = existing with
                {
                    Title = input.Title.Trim(),
                    Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
                    Blocks = input.Blocks.ToArray(),
                    Revision = existing.Revision + 1,
                    UpdatedAt = now,
                };
            }
            else
            {
                updated = new PageRecord(
                    Guid.NewGuid(),
                    input.Slug,
                    input.Title.Trim(),
                    string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
                    PageStatus.Draft,
                    input.Blocks.ToArray(),
                    1,
                    now,
                    now,
                    null);
                _slugToId[updated.Slug] = updated.Id;
            }

            _byId[updated.Id] = updated;
            RecordRevisionLocked(updated, input.SavedBy, now);
            return Task.FromResult(updated);
        }
    }

    public Task<PageRecord?> ReorderBlocksAsync(Guid pageId, IReadOnlyList<string> blockIds, string? savedBy = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(blockIds);

        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_byId.TryGetValue(pageId, out PageRecord? existing))
            {
                return Task.FromResult<PageRecord?>(null);
            }

            IReadOnlyList<PageBlock> reordered = ReorderBlocks(existing.Blocks, blockIds);
            PageRecord updated = existing with
            {
                Blocks = reordered,
                Revision = existing.Revision + 1,
                UpdatedAt = now,
            };
            _byId[pageId] = updated;
            RecordRevisionLocked(updated, savedBy, now);
            return Task.FromResult<PageRecord?>(updated);
        }
    }

    public Task<PageRecord?> PublishAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_byId.TryGetValue(pageId, out PageRecord? existing))
            {
                return Task.FromResult<PageRecord?>(null);
            }

            PageRecord updated = existing with
            {
                Status = PageStatus.Published,
                PublishedAt = existing.PublishedAt ?? now,
                UpdatedAt = now,
            };
            _byId[pageId] = updated;
            return Task.FromResult<PageRecord?>(updated);
        }
    }

    public Task<PageRecord?> UnpublishAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (!_byId.TryGetValue(pageId, out PageRecord? existing))
            {
                return Task.FromResult<PageRecord?>(null);
            }

            PageRecord updated = existing with
            {
                Status = PageStatus.Draft,
                UpdatedAt = now,
            };
            _byId[pageId] = updated;
            return Task.FromResult<PageRecord?>(updated);
        }
    }

    public Task<bool> DeleteAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_byId.Remove(pageId, out PageRecord? removed))
            {
                return Task.FromResult(false);
            }

            _slugToId.Remove(removed.Slug);
            _revisions.Remove(pageId);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<PageRevision>> GetRevisionsAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_revisions.TryGetValue(pageId, out List<PageRevision>? list))
            {
                return Task.FromResult<IReadOnlyList<PageRevision>>([]);
            }

            return Task.FromResult<IReadOnlyList<PageRevision>>(list.OrderByDescending(static r => r.Revision).ToList());
        }
    }

    private void RecordRevisionLocked(PageRecord page, string? savedBy, DateTimeOffset savedAt)
    {
        if (!_revisions.TryGetValue(page.Id, out List<PageRevision>? list))
        {
            list = [];
            _revisions[page.Id] = list;
        }

        list.Add(new PageRevision(page.Id, page.Revision, page.Title, page.Blocks, savedAt, savedBy));
        while (list.Count > options.MaxRevisionsPerPage)
        {
            list.RemoveAt(0);
        }
    }

    internal static void ValidateUpsert(PageUpsertInput input, KernBlockRegistry registry)
    {
        if (!PageSlugValidator.IsValidSlug(input.Slug))
        {
            throw new ArgumentException("Page slug must be lowercase ASCII [a-z0-9-] (1..120 chars).", nameof(input));
        }

        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > PageSlugValidator.MaxTitleLength)
        {
            throw new ArgumentException($"Page title must be 1..{PageSlugValidator.MaxTitleLength} characters.", nameof(input));
        }

        if (input.Description is not null && input.Description.Length > PageSlugValidator.MaxDescriptionLength)
        {
            throw new ArgumentException($"Page description cannot exceed {PageSlugValidator.MaxDescriptionLength} characters.", nameof(input));
        }

        registry.ValidateBlocks(input.Blocks);
    }

    internal static IReadOnlyList<PageBlock> ReorderBlocks(IReadOnlyList<PageBlock> existing, IReadOnlyList<string> blockIds)
    {
        if (blockIds.Count != existing.Count)
        {
            throw new ArgumentException("Reorder blockIds must contain every existing block ID exactly once.", nameof(blockIds));
        }

        Dictionary<string, PageBlock> map = existing.ToDictionary(static b => b.Id, StringComparer.Ordinal);
        List<PageBlock> ordered = new(existing.Count);
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (string id in blockIds)
        {
            if (!seen.Add(id) || !map.TryGetValue(id, out PageBlock? block))
            {
                throw new ArgumentException($"Invalid or duplicate block ID '{id}' in reorder request.", nameof(blockIds));
            }

            ordered.Add(block);
        }

        return ordered;
    }
}

namespace Kern.Contrib.Sharing;

public sealed class InMemoryShareStore(TimeProvider timeProvider) : IShareStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ShareKey, ResourceShareRecord> _shares = [];

    public string DriverName => "in-memory";

    public Task<ResourceShareRecord> UpsertShareAsync(
        ShareResource resource,
        ShareSubject subject,
        string role,
        string grantedByUserId,
        DateTimeOffset? expiresAt,
        int maxSharesPerResource,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        ShareKey key = new(resource.Type, resource.Id, subject.Type, subject.Id);

        lock (_gate)
        {
            if (_shares.TryGetValue(key, out ResourceShareRecord? existing))
            {
                ResourceShareRecord updated = existing with
                {
                    Role = role,
                    GrantedByUserId = grantedByUserId,
                    UpdatedAt = now,
                    ExpiresAt = expiresAt,
                };
                _shares[key] = updated;
                return Task.FromResult(updated);
            }

            int activeCount = _shares.Values.Count(s =>
                string.Equals(s.ResourceType, resource.Type, StringComparison.Ordinal) &&
                string.Equals(s.ResourceId, resource.Id, StringComparison.Ordinal) &&
                (s.ExpiresAt is null || s.ExpiresAt > now));
            if (activeCount >= maxSharesPerResource)
            {
                throw new InvalidOperationException($"Resource '{resource.Type}:{resource.Id}' has reached the maximum of {maxSharesPerResource} shares.");
            }

            ResourceShareRecord created = new(
                Guid.CreateVersion7(),
                resource.Type,
                resource.Id,
                subject.Type,
                subject.Id,
                role,
                grantedByUserId,
                now,
                now,
                expiresAt);
            _shares[key] = created;
            return Task.FromResult(created);
        }
    }

    public Task<bool> RevokeShareAsync(
        ShareResource resource,
        ShareSubject subject,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ShareKey key = new(resource.Type, resource.Id, subject.Type, subject.Id);
        lock (_gate)
        {
            return Task.FromResult(_shares.Remove(key));
        }
    }

    public Task<int> RevokeAllForResourceAsync(
        ShareResource resource,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            List<ShareKey> toRemove = _shares.Keys
                .Where(k => string.Equals(k.ResourceType, resource.Type, StringComparison.Ordinal) &&
                            string.Equals(k.ResourceId, resource.Id, StringComparison.Ordinal))
                .ToList();
            foreach (ShareKey key in toRemove)
            {
                _shares.Remove(key);
            }

            return Task.FromResult(toRemove.Count);
        }
    }

    public Task<ResourceShareRecord?> GetShareAsync(
        ShareResource resource,
        ShareSubject subject,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        ShareKey key = new(resource.Type, resource.Id, subject.Type, subject.Id);
        lock (_gate)
        {
            if (_shares.TryGetValue(key, out ResourceShareRecord? share) &&
                (share.ExpiresAt is null || share.ExpiresAt > now))
            {
                return Task.FromResult<ResourceShareRecord?>(share);
            }

            return Task.FromResult<ResourceShareRecord?>(null);
        }
    }

    public Task<IReadOnlyList<ResourceShareRecord>> ListSharesForResourceAsync(
        ShareResource resource,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        int bounded = Math.Clamp(limit, 1, 1000);
        lock (_gate)
        {
            List<ResourceShareRecord> results = _shares.Values
                .Where(s => string.Equals(s.ResourceType, resource.Type, StringComparison.Ordinal) &&
                            string.Equals(s.ResourceId, resource.Id, StringComparison.Ordinal) &&
                            (s.ExpiresAt is null || s.ExpiresAt > now))
                .OrderByDescending(static s => s.UpdatedAt)
                .Take(bounded)
                .ToList();
            return Task.FromResult<IReadOnlyList<ResourceShareRecord>>(results);
        }
    }

    public Task<IReadOnlyList<ResourceShareRecord>> ListSharesForSubjectsAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (subjects.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<ResourceShareRecord>>([]);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            List<ResourceShareRecord> results = [];
            foreach (ShareSubject subject in subjects)
            {
                ShareKey key = new(resource.Type, resource.Id, subject.Type, subject.Id);
                if (_shares.TryGetValue(key, out ResourceShareRecord? share) &&
                    (share.ExpiresAt is null || share.ExpiresAt > now))
                {
                    results.Add(share);
                }
            }

            return Task.FromResult<IReadOnlyList<ResourceShareRecord>>(results);
        }
    }

    public Task<IReadOnlyList<string>> ListAccessibleResourceIdsAsync(
        string resourceType,
        IReadOnlyList<ShareSubject> subjects,
        IReadOnlyCollection<string>? allowedRoles,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (subjects.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        int bounded = Math.Clamp(limit, 1, 5000);
        HashSet<(string Type, string Id)> subjectSet = subjects.Select(static s => (s.Type, s.Id)).ToHashSet();
        HashSet<string>? roleSet = allowedRoles is null ? null : new HashSet<string>(allowedRoles, StringComparer.Ordinal);

        lock (_gate)
        {
            HashSet<string> ids = new(StringComparer.Ordinal);
            foreach (ResourceShareRecord share in _shares.Values)
            {
                if (!string.Equals(share.ResourceType, resourceType, StringComparison.Ordinal))
                {
                    continue;
                }

                if (share.ExpiresAt is not null && share.ExpiresAt <= now)
                {
                    continue;
                }

                if (!subjectSet.Contains((share.SubjectType, share.SubjectId)))
                {
                    continue;
                }

                if (roleSet is not null && !roleSet.Contains(share.Role))
                {
                    continue;
                }

                ids.Add(share.ResourceId);
                if (ids.Count >= bounded)
                {
                    break;
                }
            }

            return Task.FromResult<IReadOnlyList<string>>(ids.ToList());
        }
    }

    public Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DateTimeOffset now = timeProvider.GetUtcNow();
        lock (_gate)
        {
            List<ShareKey> expired = _shares
                .Where(kv => kv.Value.ExpiresAt is not null && kv.Value.ExpiresAt <= now)
                .Select(static kv => kv.Key)
                .ToList();
            foreach (ShareKey key in expired)
            {
                _shares.Remove(key);
            }

            return Task.FromResult(expired.Count);
        }
    }

    private readonly record struct ShareKey(string ResourceType, string ResourceId, string SubjectType, string SubjectId);
}

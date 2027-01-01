using System.Linq.Expressions;
using Kern.Core.Audit;

namespace Kern.Contrib.Sharing;

public interface IKernSharingService
{
    Task<ResourceShareRecord> ShareAsync(
        ShareResource resource,
        ShareSubject subject,
        string role,
        string grantedByUserId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default);

    Task<bool> RevokeAsync(
        ShareResource resource,
        ShareSubject subject,
        string actorUserId,
        CancellationToken cancellationToken = default);

    Task<int> RevokeAllAsync(
        ShareResource resource,
        string actorUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ResourceShareRecord>> ListSharesAsync(
        ShareResource resource,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<string?> GetEffectiveRoleAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        CancellationToken cancellationToken = default);

    Task<bool> CanAccessAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        string requiredRole,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListAccessibleResourceIdsAsync(
        string resourceType,
        IReadOnlyList<ShareSubject> subjects,
        string? minimumRole = null,
        int limit = 500,
        CancellationToken cancellationToken = default);

    Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default);
}

public sealed class KernSharingService : IKernSharingService
{
    private readonly IShareStore _store;
    private readonly KernSharingOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly IKernAuditLog? _auditLog;
    private readonly Dictionary<string, int> _roleRanks;

    public KernSharingService(
        IShareStore store,
        KernSharingOptions options,
        TimeProvider? timeProvider = null,
        IKernAuditLog? auditLog = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        _store = store;
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _auditLog = auditLog;
        _roleRanks = options.BuildRoleRanks();
    }

    public async Task<ResourceShareRecord> ShareAsync(
        ShareResource resource,
        ShareSubject subject,
        string role,
        string grantedByUserId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        ValidateResource(resource);
        ValidateSubject(subject);
        ValidateRole(role);
        string actor = ValidateNonBlankId(grantedByUserId, nameof(grantedByUserId));

        DateTimeOffset? effectiveExpiry = expiresAt ?? (_options.DefaultExpiration is { } def ? _timeProvider.GetUtcNow().Add(def) : null);
        ResourceShareRecord share = await _store.UpsertShareAsync(
            resource,
            subject,
            role,
            actor,
            effectiveExpiry,
            _options.MaxSharesPerResource,
            cancellationToken);

        await RecordAuditAsync(
            "sharing.grant",
            actor,
            resource,
            cancellationToken,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["role"] = role,
                ["subject_type"] = subject.Type,
            });
        return share;
    }

    public async Task<bool> RevokeAsync(
        ShareResource resource,
        ShareSubject subject,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        ValidateResource(resource);
        ValidateSubject(subject);
        string actor = ValidateNonBlankId(actorUserId, nameof(actorUserId));

        bool revoked = await _store.RevokeShareAsync(resource, subject, cancellationToken);
        if (revoked)
        {
            await RecordAuditAsync("sharing.revoke", actor, resource, cancellationToken);
        }

        return revoked;
    }

    public async Task<int> RevokeAllAsync(
        ShareResource resource,
        string actorUserId,
        CancellationToken cancellationToken = default)
    {
        ValidateResource(resource);
        string actor = ValidateNonBlankId(actorUserId, nameof(actorUserId));

        int count = await _store.RevokeAllForResourceAsync(resource, cancellationToken);
        if (count > 0)
        {
            await RecordAuditAsync("sharing.revoke_all", actor, resource, cancellationToken);
        }

        return count;
    }

    public Task<IReadOnlyList<ResourceShareRecord>> ListSharesAsync(
        ShareResource resource,
        int limit = 200,
        CancellationToken cancellationToken = default)
    {
        ValidateResource(resource);
        return _store.ListSharesForResourceAsync(resource, limit, cancellationToken);
    }

    public async Task<string?> GetEffectiveRoleAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        CancellationToken cancellationToken = default)
    {
        ValidateResource(resource);
        ArgumentNullException.ThrowIfNull(subjects);
        if (subjects.Count == 0)
        {
            return null;
        }

        IReadOnlyList<ResourceShareRecord> shares = await _store.ListSharesForSubjectsAsync(resource, subjects, cancellationToken);
        string? bestRole = null;
        int bestRank = -1;

        foreach (ResourceShareRecord share in shares)
        {
            if (_roleRanks.TryGetValue(share.Role, out int rank) && rank > bestRank)
            {
                bestRank = rank;
                bestRole = share.Role;
            }
        }

        return bestRole;
    }

    public async Task<bool> CanAccessAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        string requiredRole,
        CancellationToken cancellationToken = default)
    {
        ValidateRole(requiredRole);
        string? effective = await GetEffectiveRoleAsync(resource, subjects, cancellationToken);
        if (effective is null)
        {
            return false;
        }

        return _roleRanks[effective] >= _roleRanks[requiredRole];
    }

    public Task<IReadOnlyList<string>> ListAccessibleResourceIdsAsync(
        string resourceType,
        IReadOnlyList<ShareSubject> subjects,
        string? minimumRole = null,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        if (!KernSharingValidator.IsValidToken(resourceType))
        {
            throw new ArgumentException($"Invalid resourceType '{resourceType}'.", nameof(resourceType));
        }

        ArgumentNullException.ThrowIfNull(subjects);

        string[]? allowedRoles = null;
        if (minimumRole is not null)
        {
            ValidateRole(minimumRole);
            int minRank = _roleRanks[minimumRole];
            allowedRoles = _roleRanks
                .Where(kv => kv.Value >= minRank)
                .Select(static kv => kv.Key)
                .ToArray();
        }

        return _store.ListAccessibleResourceIdsAsync(resourceType, subjects, allowedRoles, limit, cancellationToken);
    }

    public Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default)
        => _store.PruneExpiredAsync(cancellationToken);

    private void ValidateRole(string role)
    {
        if (string.IsNullOrWhiteSpace(role) || !_roleRanks.ContainsKey(role))
        {
            throw new InvalidOperationException($"Sharing role '{role}' is not declared in KernSharingOptions.RoleHierarchy.");
        }
    }

    private static void ValidateResource(ShareResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (!KernSharingValidator.IsValidToken(resource.Type))
        {
            throw new ArgumentException($"Invalid resource type '{resource.Type}'.", nameof(resource));
        }

        _ = ValidateNonBlankId(resource.Id, nameof(resource));
    }

    private static void ValidateSubject(ShareSubject subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        if (!KernSharingValidator.IsValidToken(subject.Type))
        {
            throw new ArgumentException($"Invalid subject type '{subject.Type}'.", nameof(subject));
        }

        _ = ValidateNonBlankId(subject.Id, nameof(subject));
    }

    private static string ValidateNonBlankId(string value, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl))
        {
            throw new ArgumentException("Identifier must be non-whitespace, at most 256 characters, and contain no control characters.", paramName);
        }

        return value.Trim();
    }

    private async Task RecordAuditAsync(
        string action,
        string actorUserId,
        ShareResource resource,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        if (_auditLog is null)
        {
            return;
        }

        await _auditLog.RecordAsync(
            new AuditEventInput
            {
                Action = action,
                ActorType = AuditActorType.User,
                ActorId = actorUserId,
                ResourceType = resource.Type,
                ResourceId = resource.Id,
                Outcome = AuditOutcome.Success,
                Metadata = metadata,
            },
            cancellationToken);
    }
}

public static class SharingQueryableExtensions
{
    public static IQueryable<TEntity> WhereSharedWith<TEntity>(
        this IQueryable<TEntity> query,
        IReadOnlyCollection<string> accessibleResourceIds,
        Expression<Func<TEntity, string>> idSelector)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(accessibleResourceIds);
        ArgumentNullException.ThrowIfNull(idSelector);

        if (accessibleResourceIds.Count == 0)
        {
            return query.Where(static _ => false);
        }

        ParameterExpression param = idSelector.Parameters[0];
        MethodCallExpression containsCall = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Contains),
            [typeof(string)],
            Expression.Constant(accessibleResourceIds),
            idSelector.Body);
        Expression<Func<TEntity, bool>> predicate = Expression.Lambda<Func<TEntity, bool>>(containsCall, param);
        return query.Where(predicate);
    }
}

namespace Kern.Contrib.Sharing;

public interface IShareStore
{
    string DriverName { get; }

    Task<ResourceShareRecord> UpsertShareAsync(
        ShareResource resource,
        ShareSubject subject,
        string role,
        string grantedByUserId,
        DateTimeOffset? expiresAt,
        int maxSharesPerResource,
        CancellationToken cancellationToken = default);

    Task<bool> RevokeShareAsync(
        ShareResource resource,
        ShareSubject subject,
        CancellationToken cancellationToken = default);

    Task<int> RevokeAllForResourceAsync(
        ShareResource resource,
        CancellationToken cancellationToken = default);

    Task<ResourceShareRecord?> GetShareAsync(
        ShareResource resource,
        ShareSubject subject,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ResourceShareRecord>> ListSharesForResourceAsync(
        ShareResource resource,
        int limit = 200,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ResourceShareRecord>> ListSharesForSubjectsAsync(
        ShareResource resource,
        IReadOnlyList<ShareSubject> subjects,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListAccessibleResourceIdsAsync(
        string resourceType,
        IReadOnlyList<ShareSubject> subjects,
        IReadOnlyCollection<string>? allowedRoles,
        int limit = 500,
        CancellationToken cancellationToken = default);

    Task<int> PruneExpiredAsync(CancellationToken cancellationToken = default);
}

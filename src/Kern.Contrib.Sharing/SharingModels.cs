namespace Kern.Contrib.Sharing;

public sealed record ShareResource(string Type, string Id);

public sealed record ShareSubject(string Type, string Id)
{
    public static ShareSubject User(string userId) => new("user", userId);

    public static ShareSubject Team(string teamId) => new("team", teamId);

    public static ShareSubject Team(Guid teamId) => new("team", teamId.ToString("D"));
}

public sealed record ResourceShareRecord(
    Guid Id,
    string ResourceType,
    string ResourceId,
    string SubjectType,
    string SubjectId,
    string Role,
    string GrantedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt);

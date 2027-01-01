using System.Text.Json;
using Kern.Contrib.Pages;
using Npgsql;
using NpgsqlTypes;

namespace Kern.Contrib.Content;

public sealed class PostgresContentStore : IContentStore, IAsyncDisposable
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly NpgsqlDataSource _dataSource;
    private readonly KernContentOptions _options;
    private readonly KernBlockRegistry? _blockRegistry;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public PostgresContentStore(KernContentOptions options, KernBlockRegistry? blockRegistry = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            throw new InvalidOperationException("PostgresContentStore requires PostgresConnectionString.");
        }

        _options = options;
        _blockRegistry = blockRegistry;
        _dataSource = NpgsqlDataSource.Create(options.PostgresConnectionString);
    }

    public async Task<ContentEntry?> GetEntryAsync(string collection, string slug, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
            FROM kern_content_entries
            WHERE collection = @collection AND slug = @slug
            """;
        cmd.Parameters.AddWithValue("collection", collection);
        cmd.Parameters.AddWithValue("slug", slug);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadEntryAsync(reader, cancellationToken) : null;
    }

    public async Task<IReadOnlyList<ContentEntry>> ListEntriesAsync(
        string? collection = null,
        ContentStatus? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        int capped = Math.Clamp(limit, 1, 500);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();

        if (!string.IsNullOrWhiteSpace(collection) && status.HasValue)
        {
            cmd.CommandText = """
                SELECT id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
                FROM kern_content_entries
                WHERE collection = @collection AND status = @status
                ORDER BY COALESCE(published_at, updated_at) DESC
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("collection", collection);
            cmd.Parameters.AddWithValue("status", (int)status.Value);
        }
        else if (!string.IsNullOrWhiteSpace(collection))
        {
            cmd.CommandText = """
                SELECT id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
                FROM kern_content_entries
                WHERE collection = @collection
                ORDER BY COALESCE(published_at, updated_at) DESC
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("collection", collection);
        }
        else if (status.HasValue)
        {
            cmd.CommandText = """
                SELECT id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
                FROM kern_content_entries
                WHERE status = @status
                ORDER BY COALESCE(published_at, updated_at) DESC
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("status", (int)status.Value);
        }
        else
        {
            cmd.CommandText = """
                SELECT id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
                FROM kern_content_entries
                ORDER BY COALESCE(published_at, updated_at) DESC
                LIMIT @limit
                """;
        }

        cmd.Parameters.AddWithValue("limit", capped);
        List<ContentEntry> list = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(await ReadEntryAsync(reader, cancellationToken));
        }

        return list;
    }

    public async Task<ContentEntry> SaveEntryAsync(ContentUpsertInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        InMemoryContentStore.ValidateEntryInput(input, _options, _blockRegistry);
        await EnsureSchemaAsync(cancellationToken);

        string blocksJson = JsonSerializer.Serialize(input.Blocks, _jsonOptions);
        string[] tags = input.Tags.Select(static t => t.Trim()).Where(static t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string tagsJson = JsonSerializer.Serialize(tags, _jsonOptions);
        string? summary = string.IsNullOrWhiteSpace(input.Summary) ? null : input.Summary.Trim();

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO kern_content_entries (id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at)
            VALUES (@id, @collection, @slug, @title, @summary, @body, @blocks, @tags, 0, NOW(), NOW())
            ON CONFLICT (collection, slug) DO UPDATE
            SET title = EXCLUDED.title,
                summary = EXCLUDED.summary,
                markdown_body = EXCLUDED.markdown_body,
                blocks = EXCLUDED.blocks,
                tags = EXCLUDED.tags,
                updated_at = NOW()
            RETURNING id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
            """;
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("collection", input.Collection);
        cmd.Parameters.AddWithValue("slug", input.Slug);
        cmd.Parameters.AddWithValue("title", input.Title.Trim());
        cmd.Parameters.AddWithValue("summary", (object?)summary ?? DBNull.Value);
        cmd.Parameters.AddWithValue("body", input.MarkdownBody);
        cmd.Parameters.AddWithValue("blocks", NpgsqlDbType.Jsonb, blocksJson);
        cmd.Parameters.AddWithValue("tags", NpgsqlDbType.Jsonb, tagsJson);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return await ReadEntryAsync(reader, cancellationToken);
    }

    public async Task<ContentEntry?> PublishEntryAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE kern_content_entries
            SET status = 1, published_at = COALESCE(published_at, NOW()), updated_at = NOW()
            WHERE id = @id
            RETURNING id, collection, slug, title, summary, markdown_body, blocks, tags, status, created_at, updated_at, published_at
            """;
        cmd.Parameters.AddWithValue("id", entryId);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadEntryAsync(reader, cancellationToken) : null;
    }

    public async Task<bool> DeleteEntryAsync(Guid entryId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_content_entries WHERE id = @id";
        cmd.Parameters.AddWithValue("id", entryId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<NewsletterSubscribeResult> SubscribeAsync(string email, CancellationToken cancellationToken = default)
    {
        if (!ContentSecurity.IsValidEmail(email))
        {
            throw new ArgumentException("Invalid email address.", nameof(email));
        }

        await EnsureSchemaAsync(cancellationToken);
        string trimmed = email.Trim();
        string confirmToken = ContentSecurity.GenerateToken();
        string unsubToken = ContentSecurity.GenerateToken();
        string confirmHash = ContentSecurity.HashToken(confirmToken);
        string unsubHash = ContentSecurity.HashToken(unsubToken);

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO kern_newsletter_subscribers (id, email, status, confirm_token_hash, unsubscribe_token_hash, created_at)
            VALUES (@id, @email, 0, @confirm_hash, @unsub_hash, NOW())
            ON CONFLICT (email) DO UPDATE
            SET status = CASE WHEN kern_newsletter_subscribers.status = 1 THEN 1 ELSE 0 END,
                confirm_token_hash = EXCLUDED.confirm_token_hash,
                unsubscribe_token_hash = EXCLUDED.unsubscribe_token_hash,
                unsubscribed_at = NULL
            RETURNING id, email, status, created_at, confirmed_at, unsubscribed_at
            """;
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("email", trimmed);
        cmd.Parameters.AddWithValue("confirm_hash", confirmHash);
        cmd.Parameters.AddWithValue("unsub_hash", unsubHash);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        NewsletterSubscriber sub = await ReadSubscriberAsync(reader, cancellationToken);
        return new NewsletterSubscribeResult(sub, confirmToken, unsubToken);
    }

    public async Task<bool> ConfirmSubscriptionAsync(string rawConfirmToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawConfirmToken))
        {
            return false;
        }

        await EnsureSchemaAsync(cancellationToken);
        string hash = ContentSecurity.HashToken(rawConfirmToken.Trim());
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE kern_newsletter_subscribers
            SET status = 1, confirmed_at = COALESCE(confirmed_at, NOW()), unsubscribed_at = NULL
            WHERE confirm_token_hash = @hash
            """;
        cmd.Parameters.AddWithValue("hash", hash);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<bool> UnsubscribeAsync(string rawUnsubscribeToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawUnsubscribeToken))
        {
            return false;
        }

        await EnsureSchemaAsync(cancellationToken);
        string hash = ContentSecurity.HashToken(rawUnsubscribeToken.Trim());
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE kern_newsletter_subscribers
            SET status = 2, unsubscribed_at = NOW()
            WHERE unsubscribe_token_hash = @hash
            """;
        cmd.Parameters.AddWithValue("hash", hash);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<NewsletterSubscriber>> ListSubscribersAsync(
        NewsletterSubscriberStatus? status = null,
        int limit = 500,
        CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        int capped = Math.Clamp(limit, 1, 5000);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();

        if (status.HasValue)
        {
            cmd.CommandText = """
                SELECT id, email, status, created_at, confirmed_at, unsubscribed_at
                FROM kern_newsletter_subscribers
                WHERE status = @status
                ORDER BY created_at DESC
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("status", (int)status.Value);
        }
        else
        {
            cmd.CommandText = """
                SELECT id, email, status, created_at, confirmed_at, unsubscribed_at
                FROM kern_newsletter_subscribers
                ORDER BY created_at DESC
                LIMIT @limit
                """;
        }

        cmd.Parameters.AddWithValue("limit", capped);
        List<NewsletterSubscriber> list = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(await ReadSubscriberAsync(reader, cancellationToken));
        }

        return list;
    }

    public async ValueTask DisposeAsync()
    {
        _schemaGate.Dispose();
        await _dataSource.DisposeAsync();
    }

    private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        if (_schemaReady)
        {
            return;
        }

        await _schemaGate.WaitAsync(cancellationToken);
        try
        {
            if (_schemaReady)
            {
                return;
            }

            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);
            await using NpgsqlCommand cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT pg_advisory_xact_lock(739182706);
                CREATE TABLE IF NOT EXISTS kern_content_entries (
                    id UUID PRIMARY KEY,
                    collection TEXT NOT NULL,
                    slug TEXT NOT NULL,
                    title TEXT NOT NULL,
                    summary TEXT NULL,
                    markdown_body TEXT NOT NULL,
                    blocks JSONB NOT NULL DEFAULT '[]'::jsonb,
                    tags JSONB NOT NULL DEFAULT '[]'::jsonb,
                    status INT NOT NULL DEFAULT 0,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    published_at TIMESTAMPTZ NULL,
                    UNIQUE (collection, slug)
                );
                CREATE INDEX IF NOT EXISTS ix_kern_content_col_status ON kern_content_entries (collection, status, published_at DESC);
                CREATE TABLE IF NOT EXISTS kern_newsletter_subscribers (
                    id UUID PRIMARY KEY,
                    email TEXT NOT NULL UNIQUE,
                    status INT NOT NULL DEFAULT 0,
                    confirm_token_hash TEXT NOT NULL,
                    unsubscribe_token_hash TEXT NOT NULL,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    confirmed_at TIMESTAMPTZ NULL,
                    unsubscribed_at TIMESTAMPTZ NULL
                );
                CREATE INDEX IF NOT EXISTS ix_kern_newsletter_confirm ON kern_newsletter_subscribers (confirm_token_hash);
                CREATE INDEX IF NOT EXISTS ix_kern_newsletter_unsub ON kern_newsletter_subscribers (unsubscribe_token_hash);
                """;
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            _schemaReady = true;
        }
        finally
        {
            _schemaGate.Release();
        }
    }

    private static async Task<ContentEntry> ReadEntryAsync(NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        string? summary = await reader.IsDBNullAsync(4, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<string>(4, cancellationToken);
        string blocksJson = await reader.GetFieldValueAsync<string>(6, cancellationToken);
        string tagsJson = await reader.GetFieldValueAsync<string>(7, cancellationToken);
        DateTimeOffset? publishedAt = await reader.IsDBNullAsync(11, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<DateTimeOffset>(11, cancellationToken);

        return new ContentEntry(
            await reader.GetFieldValueAsync<Guid>(0, cancellationToken),
            await reader.GetFieldValueAsync<string>(1, cancellationToken),
            await reader.GetFieldValueAsync<string>(2, cancellationToken),
            await reader.GetFieldValueAsync<string>(3, cancellationToken),
            summary,
            await reader.GetFieldValueAsync<string>(5, cancellationToken),
            JsonSerializer.Deserialize<PageBlock[]>(blocksJson, _jsonOptions) ?? [],
            JsonSerializer.Deserialize<string[]>(tagsJson, _jsonOptions) ?? [],
            (ContentStatus)await reader.GetFieldValueAsync<int>(8, cancellationToken),
            await reader.GetFieldValueAsync<DateTimeOffset>(9, cancellationToken),
            await reader.GetFieldValueAsync<DateTimeOffset>(10, cancellationToken),
            publishedAt);
    }

    private static async Task<NewsletterSubscriber> ReadSubscriberAsync(NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        DateTimeOffset? confirmedAt = await reader.IsDBNullAsync(4, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<DateTimeOffset>(4, cancellationToken);
        DateTimeOffset? unsubscribedAt = await reader.IsDBNullAsync(5, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<DateTimeOffset>(5, cancellationToken);

        return new NewsletterSubscriber(
            await reader.GetFieldValueAsync<Guid>(0, cancellationToken),
            await reader.GetFieldValueAsync<string>(1, cancellationToken),
            (NewsletterSubscriberStatus)await reader.GetFieldValueAsync<int>(2, cancellationToken),
            await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken),
            confirmedAt,
            unsubscribedAt);
    }
}

using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Kern.Contrib.Pages;

public sealed class PostgresPageStore : IPageStore, IAsyncDisposable
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    private readonly NpgsqlDataSource _dataSource;
    private readonly KernBlockRegistry _registry;
    private readonly KernPagesOptions _options;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private volatile bool _schemaReady;

    public PostgresPageStore(KernBlockRegistry registry, KernPagesOptions options)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.PostgresConnectionString))
        {
            throw new InvalidOperationException("PostgresPageStore requires PostgresConnectionString.");
        }

        _registry = registry;
        _options = options;
        _dataSource = NpgsqlDataSource.Create(options.PostgresConnectionString);
    }

    public async Task<PageRecord?> GetBySlugAsync(string slug, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
            FROM kern_pages
            WHERE slug = @slug
            """;
        cmd.Parameters.AddWithValue("slug", slug);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadPageAsync(reader, cancellationToken) : null;
    }

    public async Task<PageRecord?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
            FROM kern_pages
            WHERE id = @id
            """;
        cmd.Parameters.AddWithValue("id", id);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadPageAsync(reader, cancellationToken) : null;
    }

    public async Task<IReadOnlyList<PageRecord>> ListAsync(PageStatus? status = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        int capped = Math.Clamp(limit, 1, 500);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        if (status.HasValue)
        {
            cmd.CommandText = """
                SELECT id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
                FROM kern_pages
                WHERE status = @status
                ORDER BY updated_at DESC
                LIMIT @limit
                """;
            cmd.Parameters.AddWithValue("status", (int)status.Value);
        }
        else
        {
            cmd.CommandText = """
                SELECT id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
                FROM kern_pages
                ORDER BY updated_at DESC
                LIMIT @limit
                """;
        }

        cmd.Parameters.AddWithValue("limit", capped);
        List<PageRecord> list = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            list.Add(await ReadPageAsync(reader, cancellationToken));
        }

        return list;
    }

    public async Task<PageRecord> SaveDraftAsync(PageUpsertInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        InMemoryPageStore.ValidateUpsert(input, _registry);
        await EnsureSchemaAsync(cancellationToken);

        string blocksJson = JsonSerializer.Serialize(input.Blocks, _jsonOptions);
        string title = input.Title.Trim();
        string? description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        PageRecord saved;
        await using (NpgsqlCommand cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO kern_pages (id, slug, title, description, status, blocks, revision, created_at, updated_at)
                VALUES (@id, @slug, @title, @description, 0, @blocks, 1, NOW(), NOW())
                ON CONFLICT (slug) DO UPDATE
                SET title = EXCLUDED.title,
                    description = EXCLUDED.description,
                    blocks = EXCLUDED.blocks,
                    revision = kern_pages.revision + 1,
                    updated_at = NOW()
                RETURNING id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
                """;
            cmd.Parameters.AddWithValue("id", Guid.NewGuid());
            cmd.Parameters.AddWithValue("slug", input.Slug);
            cmd.Parameters.AddWithValue("title", title);
            cmd.Parameters.AddWithValue("description", (object?)description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("blocks", NpgsqlDbType.Jsonb, blocksJson);
            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            saved = await ReadPageAsync(reader, cancellationToken);
        }

        await InsertRevisionAsync(conn, tx, saved, blocksJson, input.SavedBy, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return saved;
    }

    public async Task<PageRecord?> ReorderBlocksAsync(Guid pageId, IReadOnlyList<string> blockIds, string? savedBy = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(blockIds);
        await EnsureSchemaAsync(cancellationToken);

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken);

        PageRecord? existing;
        await using (NpgsqlCommand selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
                FROM kern_pages
                WHERE id = @id
                FOR UPDATE
                """;
            selectCmd.Parameters.AddWithValue("id", pageId);
            await using NpgsqlDataReader reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
            existing = await reader.ReadAsync(cancellationToken) ? await ReadPageAsync(reader, cancellationToken) : null;
        }

        if (existing is null)
        {
            await tx.RollbackAsync(cancellationToken);
            return null;
        }

        IReadOnlyList<PageBlock> reordered = InMemoryPageStore.ReorderBlocks(existing.Blocks, blockIds);
        string blocksJson = JsonSerializer.Serialize(reordered, _jsonOptions);

        PageRecord saved;
        await using (NpgsqlCommand updateCmd = conn.CreateCommand())
        {
            updateCmd.Transaction = tx;
            updateCmd.CommandText = """
                UPDATE kern_pages
                SET blocks = @blocks, revision = revision + 1, updated_at = NOW()
                WHERE id = @id
                RETURNING id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
                """;
            updateCmd.Parameters.AddWithValue("id", pageId);
            updateCmd.Parameters.AddWithValue("blocks", NpgsqlDbType.Jsonb, blocksJson);
            await using NpgsqlDataReader reader = await updateCmd.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            saved = await ReadPageAsync(reader, cancellationToken);
        }

        await InsertRevisionAsync(conn, tx, saved, blocksJson, savedBy, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return saved;
    }

    public async Task<PageRecord?> PublishAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE kern_pages
            SET status = 1, published_at = COALESCE(published_at, NOW()), updated_at = NOW()
            WHERE id = @id
            RETURNING id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
            """;
        cmd.Parameters.AddWithValue("id", pageId);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadPageAsync(reader, cancellationToken) : null;
    }

    public async Task<PageRecord?> UnpublishAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE kern_pages
            SET status = 0, updated_at = NOW()
            WHERE id = @id
            RETURNING id, slug, title, description, status, blocks, revision, created_at, updated_at, published_at
            """;
        cmd.Parameters.AddWithValue("id", pageId);
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? await ReadPageAsync(reader, cancellationToken) : null;
    }

    public async Task<bool> DeleteAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM kern_pages WHERE id = @id";
        cmd.Parameters.AddWithValue("id", pageId);
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<PageRevision>> GetRevisionsAsync(Guid pageId, CancellationToken cancellationToken = default)
    {
        await EnsureSchemaAsync(cancellationToken);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT page_id, revision, title, blocks, saved_at, saved_by
            FROM kern_page_revisions
            WHERE page_id = @page_id
            ORDER BY revision DESC
            LIMIT @limit
            """;
        cmd.Parameters.AddWithValue("page_id", pageId);
        cmd.Parameters.AddWithValue("limit", _options.MaxRevisionsPerPage);

        List<PageRevision> revisions = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            string blocksJson = await reader.GetFieldValueAsync<string>(3, cancellationToken);
            PageBlock[] blocks = JsonSerializer.Deserialize<PageBlock[]>(blocksJson, _jsonOptions) ?? [];
            string? savedBy = await reader.IsDBNullAsync(5, cancellationToken)
                ? null
                : await reader.GetFieldValueAsync<string>(5, cancellationToken);
            revisions.Add(new PageRevision(
                await reader.GetFieldValueAsync<Guid>(0, cancellationToken),
                await reader.GetFieldValueAsync<int>(1, cancellationToken),
                await reader.GetFieldValueAsync<string>(2, cancellationToken),
                blocks,
                await reader.GetFieldValueAsync<DateTimeOffset>(4, cancellationToken),
                savedBy));
        }

        return revisions;
    }

    public async ValueTask DisposeAsync()
    {
        _schemaGate.Dispose();
        await _dataSource.DisposeAsync();
    }

    private static async Task InsertRevisionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        PageRecord saved,
        string blocksJson,
        string? savedBy,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO kern_page_revisions (page_id, revision, title, blocks, saved_at, saved_by)
            VALUES (@page_id, @revision, @title, @blocks, NOW(), @saved_by)
            """;
        cmd.Parameters.AddWithValue("page_id", saved.Id);
        cmd.Parameters.AddWithValue("revision", saved.Revision);
        cmd.Parameters.AddWithValue("title", saved.Title);
        cmd.Parameters.AddWithValue("blocks", NpgsqlDbType.Jsonb, blocksJson);
        cmd.Parameters.AddWithValue("saved_by", (object?)savedBy ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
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
                SELECT pg_advisory_xact_lock(739182705);
                CREATE TABLE IF NOT EXISTS kern_pages (
                    id UUID PRIMARY KEY,
                    slug TEXT NOT NULL UNIQUE,
                    title TEXT NOT NULL,
                    description TEXT NULL,
                    status INT NOT NULL DEFAULT 0,
                    blocks JSONB NOT NULL DEFAULT '[]'::jsonb,
                    revision INT NOT NULL DEFAULT 1,
                    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    published_at TIMESTAMPTZ NULL
                );
                CREATE INDEX IF NOT EXISTS ix_kern_pages_status_updated ON kern_pages (status, updated_at DESC);
                CREATE TABLE IF NOT EXISTS kern_page_revisions (
                    page_id UUID NOT NULL REFERENCES kern_pages(id) ON DELETE CASCADE,
                    revision INT NOT NULL,
                    title TEXT NOT NULL,
                    blocks JSONB NOT NULL,
                    saved_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                    saved_by TEXT NULL,
                    PRIMARY KEY (page_id, revision)
                );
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

    private static async Task<PageRecord> ReadPageAsync(NpgsqlDataReader reader, CancellationToken cancellationToken)
    {
        string? description = await reader.IsDBNullAsync(3, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<string>(3, cancellationToken);
        string blocksJson = await reader.GetFieldValueAsync<string>(5, cancellationToken);
        PageBlock[] blocks = JsonSerializer.Deserialize<PageBlock[]>(blocksJson, _jsonOptions) ?? [];
        DateTimeOffset? publishedAt = await reader.IsDBNullAsync(9, cancellationToken)
            ? null
            : await reader.GetFieldValueAsync<DateTimeOffset>(9, cancellationToken);

        return new PageRecord(
            await reader.GetFieldValueAsync<Guid>(0, cancellationToken),
            await reader.GetFieldValueAsync<string>(1, cancellationToken),
            await reader.GetFieldValueAsync<string>(2, cancellationToken),
            description,
            (PageStatus)await reader.GetFieldValueAsync<int>(4, cancellationToken),
            blocks,
            await reader.GetFieldValueAsync<int>(6, cancellationToken),
            await reader.GetFieldValueAsync<DateTimeOffset>(7, cancellationToken),
            await reader.GetFieldValueAsync<DateTimeOffset>(8, cancellationToken),
            publishedAt);
    }
}

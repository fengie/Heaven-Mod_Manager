using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MhwModManager.Core;

namespace MhwModManager.Storage;

public sealed class CatalogRepository(ManagerDatabase db)
{
    private const int MaxSearchResults = 1000;
    private const int FileHydrationBatchSize = 400;
    private const string ItemColumns = """
        i.canonical_id,i.provider_id,i.provider_mod_id,i.game_id,i.name,i.summary,i.description,i.author,
        i.version,i.category,i.tags_json,i.screenshots_json,i.thumbnail,i.created_at,i.updated_at,
        i.downloads,i.endorsements,i.rating,i.dependencies_json,i.source_url,
        i.fetched_at,i.expires_at,i.etag,i.last_modified,i.source_fingerprint
        """;

    public async Task UpsertSourceAsync(
        string displayName,
        CatalogProviderCompliance compliance,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(compliance);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(compliance.ProviderId);
        CatalogProviderComplianceValidator.EnsureUsable(compliance, DateOnly.FromDateTime(DateTime.UtcNow));

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO catalog_sources(
                provider_id,display_name,source_kind,documentation_url,terms_url,terms_reviewed_on,review_interval_days,
                allows_catalog_discovery,allows_direct_download,allows_html_parsing,attribution_required,
                robots_url,robots_reviewed_on,attribution_text,disabled_reason,updated_at)
            VALUES(
                $provider,$display,$kind,$docs,$terms,$termsReviewed,$reviewDays,
                $discovery,$direct,$html,$attributionRequired,
                $robots,$robotsReviewed,$attribution,$disabled,$updated)
            ON CONFLICT(provider_id) DO UPDATE SET
                display_name=excluded.display_name,
                source_kind=excluded.source_kind,
                documentation_url=excluded.documentation_url,
                terms_url=excluded.terms_url,
                terms_reviewed_on=excluded.terms_reviewed_on,
                review_interval_days=excluded.review_interval_days,
                allows_catalog_discovery=excluded.allows_catalog_discovery,
                allows_direct_download=excluded.allows_direct_download,
                allows_html_parsing=excluded.allows_html_parsing,
                attribution_required=excluded.attribution_required,
                robots_url=excluded.robots_url,
                robots_reviewed_on=excluded.robots_reviewed_on,
                attribution_text=excluded.attribution_text,
                disabled_reason=excluded.disabled_reason,
                updated_at=excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$provider", compliance.ProviderId);
        cmd.Parameters.AddWithValue("$display", displayName);
        cmd.Parameters.AddWithValue("$kind", compliance.SourceKind.ToString());
        cmd.Parameters.AddWithValue("$docs", compliance.DocumentationUri.AbsoluteUri);
        cmd.Parameters.AddWithValue("$terms", compliance.TermsUri.AbsoluteUri);
        cmd.Parameters.AddWithValue("$termsReviewed", compliance.TermsReviewedOn.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$reviewDays", compliance.ReviewIntervalDays);
        cmd.Parameters.AddWithValue("$discovery", compliance.AllowsCatalogDiscovery ? 1 : 0);
        cmd.Parameters.AddWithValue("$direct", compliance.AllowsDirectDownload ? 1 : 0);
        cmd.Parameters.AddWithValue("$html", compliance.AllowsHtmlParsing ? 1 : 0);
        cmd.Parameters.AddWithValue("$attributionRequired", compliance.AttributionRequired ? 1 : 0);
        cmd.Parameters.AddWithValue("$robots", DbValue(compliance.RobotsUri?.AbsoluteUri));
        cmd.Parameters.AddWithValue("$robotsReviewed", DbValue(compliance.RobotsReviewedOn?.ToString("O", CultureInfo.InvariantCulture)));
        cmd.Parameters.AddWithValue("$attribution", DbValue(compliance.AttributionText));
        cmd.Parameters.AddWithValue("$disabled", DbValue(compliance.DisabledReason));
        cmd.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public Task UpsertAsync(CachedCatalogMod cached, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return UpsertAsync(cached, replaceFiles: true, ct);
    }

    public async Task UpsertAsync(
        CachedCatalogMod cached,
        bool replaceFiles,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(cached);
        ValidateCachedMod(cached);

        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct);

        await EnsureSourceExistsAsync(c, tx, cached.Mod.ProviderId, ct);
        await UpsertItemAsync(c, tx, cached, ct);
        if (replaceFiles)
            await ReplaceFilesAsync(c, tx, cached.Mod, ct);
        await UpsertProvenanceAsync(c, tx, cached, ct);
        await ReindexAsync(c, tx, cached.Mod, ct);

        await tx.CommitAsync(ct);
    }

    public Task UpsertBatchAsync(
        IReadOnlyList<(CachedCatalogMod Cached, bool ReplaceFiles)> batch,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return WriteBatchAsync(batch, null, null, null, null, ct);
    }

    internal Task PublishPageAsync(
        IReadOnlyList<(CachedCatalogMod Cached, bool ReplaceFiles)> batch,
        CatalogSyncState state,
        string? requestedCursor,
        string? expectedStamp,
        CatalogRateState? rate,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return WriteBatchAsync(batch, state, requestedCursor, expectedStamp, rate, ct);
    }

    private async Task WriteBatchAsync(
        IReadOnlyList<(CachedCatalogMod Cached, bool ReplaceFiles)> batch,
        CatalogSyncState? state,
        string? requestedCursor,
        string? expectedStamp,
        CatalogRateState? rate,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod($"count={batch?.Count ?? 0}");
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Count == 0 && state is null) return;

        foreach (var entry in batch)
        {
            ArgumentNullException.ThrowIfNull(entry.Cached);
            ValidateCachedMod(entry.Cached);
        }

        await using var c = await db.OpenAsync(ct);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct);
        if (state is not null)
        {
            var currentStamp = await ReadSyncWriteStampAsync(c, tx, state.ProviderId, state.ScopeKey, ct);
            if (currentStamp != expectedStamp)
                throw new InvalidOperationException("The catalog scope changed while the page was loading.");
            await RecordPageCursorAsync(c, tx, state, requestedCursor, ct);
        }
        foreach (var entry in batch)
        {
            ct.ThrowIfCancellationRequested();
            await EnsureSourceExistsAsync(c, tx, entry.Cached.Mod.ProviderId, ct);
            await UpsertItemAsync(c, tx, entry.Cached, ct);
            if (entry.ReplaceFiles)
                await ReplaceFilesAsync(c, tx, entry.Cached.Mod, ct);
            await UpsertProvenanceAsync(c, tx, entry.Cached, ct);
            await ReindexAsync(c, tx, entry.Cached.Mod, ct);
        }
        if (state is not null)
            await WriteSyncStateAsync(c, tx, state, expectedStamp, failureOnly: false, ct);
        if (rate is not null)
            await WriteRateStateAsync(c, tx, rate, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task RecordPageCursorAsync(
        SqliteConnection c, SqliteTransaction tx, CatalogSyncState state, string? requestedCursor, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$provider", state.ProviderId);
        cmd.Parameters.AddWithValue("$scope", state.ScopeKey);
        if (requestedCursor is null)
        {
            cmd.CommandText = "DELETE FROM catalog_visited_cursors WHERE provider_id=$provider AND scope_key=$scope";
            await cmd.ExecuteNonQueryAsync(ct);
            return;
        }

        cmd.CommandText = "SELECT cursor FROM catalog_sync_state WHERE provider_id=$provider AND scope_key=$scope";
        var currentCursor = await cmd.ExecuteScalarAsync(ct) as string;
        if (!string.Equals(currentCursor, requestedCursor, StringComparison.Ordinal))
            throw new InvalidOperationException("The catalog continuation changed while the page was loading.");

        cmd.Parameters.AddWithValue("$requested", requestedCursor);
        cmd.CommandText = "INSERT OR IGNORE INTO catalog_visited_cursors(provider_id,scope_key,cursor) VALUES($provider,$scope,$requested)";
        await cmd.ExecuteNonQueryAsync(ct);
        if (state.Cursor is null) return;

        cmd.Parameters.AddWithValue("$next", state.Cursor);
        cmd.CommandText = "SELECT 1 FROM catalog_visited_cursors WHERE provider_id=$provider AND scope_key=$scope AND cursor=$next";
        if (await cmd.ExecuteScalarAsync(ct) is not null)
            throw new InvalidDataException($"Catalog provider '{state.ProviderId}' repeated a continuation cursor.");
    }

    public async Task OptimizeSearchIndexAsync(CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO catalog_items_fts(catalog_items_fts) VALUES('optimize')";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<CachedCatalogMod?> GetAsync(string canonicalId, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalId);

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {ItemColumns} FROM catalog_items i WHERE i.canonical_id=$id";
        cmd.Parameters.AddWithValue("$id", canonicalId);
        var rows = await ReadRowsAsync(cmd, ct);
        if (rows.Count == 0) return null;

        return await MaterializeAsync(c, rows[0], ct);
    }

    public async Task<IReadOnlyList<CachedCatalogMod>> SearchAsync(
        string? query,
        string? providerId = null,
        string? gameId = null,
        bool includeStale = true,
        int limit = 100,
        DateTimeOffset? now = null,
        CatalogSortOrder sort = CatalogSortOrder.Default,
        string? category = null,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return await SearchPageAsync(
            query, providerId, gameId, includeStale, limit, now,
            offset: 0, ct: ct, sort: sort, category: category);
    }

    /// <summary>
    /// Fetch a bounded window of already indexed local catalog entries.
    /// The per-query hydration cap is unchanged; pagination never accesses
    /// external providers or skips compliance validation for ingestion.
    /// </summary>
    public async Task<IReadOnlyList<CachedCatalogMod>> SearchPageAsync(
        string? query,
        string? providerId = null,
        string? gameId = null,
        bool includeStale = true,
        int limit = 100,
        DateTimeOffset? now = null,
        int offset = 0,
        CatalogSortOrder sort = CatalogSortOrder.Default,
        string? category = null,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var boundedLimit = Math.Clamp(limit, 1, MaxSearchResults);
        var ftsQuery = BuildFtsQuery(query);
        // A nonblank query containing only FTS separators has no search terms.
        // Never let it fall through to the unfiltered local catalog browse.
        if (ftsQuery is { Length: 0 })
        {
            ct.ThrowIfCancellationRequested();
            return Array.Empty<CachedCatalogMod>();
        }

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();

        var where = new List<string>();
        AddBrowseFilters(cmd, where, providerId, category);
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            where.Add("i.game_id=$game");
            cmd.Parameters.AddWithValue("$game", gameId);
        }
        if (!includeStale)
        {
            where.Add("(i.expires_at IS NULL OR i.expires_at>$now)");
            cmd.Parameters.AddWithValue("$now", Format(now ?? DateTimeOffset.UtcNow)!);
        }

        const string nameOrder = "i.name COLLATE NOCASE,i.canonical_id COLLATE BINARY ASC";
        var order = sort switch
        {
            CatalogSortOrder.Default when ftsQuery is not null =>
                "bm25(catalog_items_fts),COALESCE(i.updated_at,i.fetched_at) DESC,i.canonical_id COLLATE BINARY ASC",
            CatalogSortOrder.Default => "COALESCE(i.updated_at,i.fetched_at) DESC," + nameOrder,
            CatalogSortOrder.Updated => "i.updated_at DESC," + nameOrder,
            CatalogSortOrder.Downloads => "i.downloads DESC," + nameOrder,
            CatalogSortOrder.Endorsements => "i.endorsements DESC," + nameOrder,
            CatalogSortOrder.Name => nameOrder,
            _ => throw new ArgumentOutOfRangeException(nameof(sort))
        };
        var suffix = where.Count == 0 ? string.Empty : " AND " + string.Join(" AND ", where);
        if (ftsQuery is null)
        {
            var plainWhere = where.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", where);
            cmd.CommandText = $"""
                SELECT {ItemColumns}
                FROM catalog_items i
                {plainWhere}
                ORDER BY {order}
                LIMIT $limit OFFSET $offset
                """;
        }
        else
        {
            cmd.CommandText = $"""
                SELECT {ItemColumns}
                FROM catalog_items_fts
                JOIN catalog_items i ON i.canonical_id=catalog_items_fts.canonical_id
                WHERE catalog_items_fts MATCH $query{suffix}
                ORDER BY {order}
                LIMIT $limit OFFSET $offset
                """;
            cmd.Parameters.AddWithValue("$query", ftsQuery);
        }
        cmd.Parameters.AddWithValue("$limit", boundedLimit);
        cmd.Parameters.AddWithValue("$offset", offset);

        var rows = await ReadRowsAsync(cmd, ct);
        var filesByCanonicalId = await LoadFilesBatchAsync(
            c,
            rows.Select(row => row.CanonicalId).ToArray(),
            ct);

        var result = new List<CachedCatalogMod>(rows.Count);
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            var files = filesByCanonicalId.TryGetValue(row.CanonicalId, out var hydratedFiles)
                ? hydratedFiles
                : Array.Empty<CatalogModFile>();
            result.Add(Materialize(row, files));
        }
        return result;
    }

    /// <summary>
    /// Detects whether more cached matches exist after a displayed row count,
    /// including counts beyond one page. Only probes existence; the bounded
    /// SearchAsync hydration cap still applies independently to every page.
    /// Mirrors Browse Mods filtering, including stale cache entries.
    /// </summary>
    public async Task<bool> HasAdditionalMatchesAsync(
        string? query,
        string gameId,
        int visibleLimit,
        string? providerId = null,
        string? category = null,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentOutOfRangeException.ThrowIfNegative(visibleLimit);

        var ftsQuery = BuildFtsQuery(query);
        if (ftsQuery is { Length: 0 })
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
        await using var connection = await db.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        var where = new List<string> { "i.game_id=$game" };
        AddBrowseFilters(command, where, providerId, category);
        var predicate = string.Join(" AND ", where);
        command.CommandText = ftsQuery is null
            ? $"""
                SELECT 1
                FROM catalog_items i
                WHERE {predicate}
                LIMIT 1 OFFSET $offset
                """
            : $"""
                SELECT 1
                FROM catalog_items_fts
                JOIN catalog_items i ON i.canonical_id = catalog_items_fts.canonical_id
                WHERE catalog_items_fts MATCH $query AND {predicate}
                LIMIT 1 OFFSET $offset
                """;
        command.Parameters.AddWithValue("$game", gameId);
        command.Parameters.AddWithValue("$offset", visibleLimit);
        if (ftsQuery is not null)
            command.Parameters.AddWithValue("$query", ftsQuery);
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private static void AddBrowseFilters(
        SqliteCommand command, List<string> where, string? providerId, string? category)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (!string.IsNullOrWhiteSpace(providerId))
        {
            where.Add("i.provider_id=$provider");
            command.Parameters.AddWithValue("$provider", providerId);
        }
        if (!string.IsNullOrWhiteSpace(category))
        {
            where.Add("instr(lower(i.category),lower($category)) > 0");
            command.Parameters.AddWithValue("$category", category.Trim());
        }
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> GetBrowseProvidersAsync(CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var connection = await db.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider_id,display_name
            FROM catalog_sources
            ORDER BY display_name COLLATE NOCASE,provider_id
            """;
        await using var reader = await command.ExecuteReaderAsync(ct);
        var providers = new List<KeyValuePair<string, string>>();
        while (await reader.ReadAsync(ct))
            providers.Add(new(reader.GetString(0), reader.GetString(1)));
        return providers;
    }

    public async Task UpsertSyncStateAsync(CatalogSyncState state, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(state.ProviderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(state.ScopeKey);

        await using var c = await db.OpenAsync(ct);
        await using var tx = c.BeginTransaction(deferred: false);
        var stamp = await ReadSyncWriteStampAsync(c, tx, state.ProviderId, state.ScopeKey, ct);
        await WriteSyncStateAsync(c, tx, state, stamp, failureOnly: false, ct);
        await tx.CommitAsync(ct);
    }

    internal async Task RecordSyncFailureAsync(
        CatalogSyncState state, string? expectedStamp, CatalogRateState? rate, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var c = await db.OpenAsync(ct);
        await using var tx = c.BeginTransaction(deferred: false);
        var stamp = await ReadSyncWriteStampAsync(c, tx, state.ProviderId, state.ScopeKey, ct);
        if (stamp != expectedStamp) return;

        await WriteSyncStateAsync(c, tx, state, stamp, failureOnly: true, ct);
        if (rate is not null)
            await WriteRateStateAsync(c, tx, rate, ct);
        await tx.CommitAsync(ct);
    }

    internal async Task<string?> GetSyncWriteStampAsync(string providerId, string scopeKey, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var c = await db.OpenAsync(ct);
        return await ReadSyncWriteStampAsync(c, null, providerId, scopeKey, ct);
    }

    private static async Task<string?> ReadSyncWriteStampAsync(
        SqliteConnection c, SqliteTransaction? tx, string providerId, string scopeKey, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT updated_at FROM catalog_sync_state WHERE provider_id=$provider AND scope_key=$scope";
        cmd.Parameters.AddWithValue("$provider", providerId);
        cmd.Parameters.AddWithValue("$scope", scopeKey);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    private static async Task WriteSyncStateAsync(
        SqliteConnection c, SqliteTransaction tx, CatalogSyncState state, string? previousStamp,
        bool failureOnly, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO catalog_sync_state(provider_id,scope_key,cursor,last_success_at,last_attempt_at,last_failure_kind,updated_at)
            VALUES($provider,$scope,$cursor,$success,$attempt,$failureKind,$updated)
            ON CONFLICT(provider_id,scope_key) DO UPDATE SET
                cursor=CASE WHEN $failureOnly THEN catalog_sync_state.cursor ELSE excluded.cursor END,
                last_success_at=CASE WHEN $failureOnly THEN catalog_sync_state.last_success_at ELSE excluded.last_success_at END,
                last_attempt_at=excluded.last_attempt_at,
                last_failure_kind=excluded.last_failure_kind,
                updated_at=excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$provider", state.ProviderId);
        cmd.Parameters.AddWithValue("$failureOnly", failureOnly);
        cmd.Parameters.AddWithValue("$scope", state.ScopeKey);
        cmd.Parameters.AddWithValue("$cursor", DbValue(state.Cursor));
        cmd.Parameters.AddWithValue("$success", DbValue(Format(state.LastSuccessAt)));
        cmd.Parameters.AddWithValue("$attempt", DbValue(Format(state.LastAttemptAt)));
        cmd.Parameters.AddWithValue("$failureKind", state.LastFailureKind.ToString());
        // The existing timestamp also identifies this committed scope version.
        // Advance it even when concurrent requests share a clock tick.
        var updated = DateTimeOffset.UtcNow;
        if (ParseDate(previousStamp) is { } previous && previous >= updated)
            updated = previous.AddTicks(1);
        cmd.Parameters.AddWithValue("$updated", Format(updated)!);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<CatalogSyncState?> GetSyncStateAsync(
        string providerId,
        string scopeKey,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT provider_id,scope_key,cursor,last_success_at,last_attempt_at,last_failure_kind
            FROM catalog_sync_state
            WHERE provider_id=$provider AND scope_key=$scope
            """;
        cmd.Parameters.AddWithValue("$provider", providerId);
        cmd.Parameters.AddWithValue("$scope", scopeKey);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var failureValue = reader.GetString(5);
        if (!Enum.TryParse<CatalogSyncFailureKind>(failureValue, ignoreCase: true, out var failureKind)
            || !Enum.IsDefined(failureKind))
        {
            throw new InvalidDataException($"Catalog sync state contains unsupported failure classification '{failureValue}'.");
        }

        return new(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : ParseDate(reader.GetString(3)),
            reader.IsDBNull(4) ? null : ParseDate(reader.GetString(4)),
            failureKind);
    }

    public async Task UpsertRateStateAsync(CatalogRateState state, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(state.ProviderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(state.ScopeKey);

        await using var c = await db.OpenAsync(ct);
        await WriteRateStateAsync(c, null, state, ct);
    }

    private static async Task WriteRateStateAsync(
        SqliteConnection c, SqliteTransaction? tx, CatalogRateState state, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO catalog_rate_state(
                provider_id,scope_key,hourly_limit,hourly_remaining,daily_limit,daily_remaining,retry_after,observed_at)
            VALUES($provider,$scope,$hl,$hr,$dl,$dr,$retry,$observed)
            ON CONFLICT(provider_id,scope_key) DO UPDATE SET
                hourly_limit=excluded.hourly_limit,
                hourly_remaining=excluded.hourly_remaining,
                daily_limit=excluded.daily_limit,
                daily_remaining=excluded.daily_remaining,
                retry_after=excluded.retry_after,
                observed_at=excluded.observed_at
            """;
        cmd.Parameters.AddWithValue("$provider", state.ProviderId);
        cmd.Parameters.AddWithValue("$scope", state.ScopeKey);
        cmd.Parameters.AddWithValue("$hl", DbValue(state.RateLimit.HourlyLimit));
        cmd.Parameters.AddWithValue("$hr", DbValue(state.RateLimit.HourlyRemaining));
        cmd.Parameters.AddWithValue("$dl", DbValue(state.RateLimit.DailyLimit));
        cmd.Parameters.AddWithValue("$dr", DbValue(state.RateLimit.DailyRemaining));
        cmd.Parameters.AddWithValue("$retry", DbValue(Format(state.RateLimit.RetryAfter)));
        cmd.Parameters.AddWithValue("$observed", DbValue(Format(state.RateLimit.ObservedAt)));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<CatalogRateState?> GetRateStateAsync(
        string providerId,
        string scopeKey,
        CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeKey);

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT provider_id,scope_key,hourly_limit,hourly_remaining,daily_limit,daily_remaining,retry_after,observed_at
            FROM catalog_rate_state
            WHERE provider_id=$provider AND scope_key=$scope
            """;
        cmd.Parameters.AddWithValue("$provider", providerId);
        cmd.Parameters.AddWithValue("$scope", scopeKey);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new(
            reader.GetString(0),
            reader.GetString(1),
            new CatalogRateLimit(
                reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : ParseDate(reader.GetString(6)),
                reader.IsDBNull(7) ? null : ParseDate(reader.GetString(7))));
    }

    public async Task UpsertLinkAsync(CatalogLink link, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentNullException.ThrowIfNull(link);
        ArgumentException.ThrowIfNullOrWhiteSpace(link.LeftCanonicalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(link.RightCanonicalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(link.EvidenceValue);
        if (StringComparer.OrdinalIgnoreCase.Equals(link.LeftCanonicalId, link.RightCanonicalId))
            throw new ArgumentException("A catalog item cannot link to itself.", nameof(link));

        var ordered = string.Compare(link.LeftCanonicalId, link.RightCanonicalId, StringComparison.OrdinalIgnoreCase) <= 0
            ? (left: link.LeftCanonicalId, right: link.RightCanonicalId)
            : (left: link.RightCanonicalId, right: link.LeftCanonicalId);

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            INSERT INTO catalog_links(left_canonical_id,right_canonical_id,evidence_kind,evidence_value,created_at)
            VALUES($left,$right,$kind,$value,$created)
            ON CONFLICT(left_canonical_id,right_canonical_id,evidence_kind,evidence_value)
            DO UPDATE SET created_at=excluded.created_at
            """;
        cmd.Parameters.AddWithValue("$left", ordered.left);
        cmd.Parameters.AddWithValue("$right", ordered.right);
        cmd.Parameters.AddWithValue("$kind", link.EvidenceKind.ToString());
        cmd.Parameters.AddWithValue("$value", link.EvidenceValue);
        cmd.Parameters.AddWithValue("$created", Format(link.ObservedAt)!);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<CatalogLink>> GetLinksAsync(string canonicalId, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalId);

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT left_canonical_id,right_canonical_id,evidence_kind,evidence_value,created_at
            FROM catalog_links
            WHERE left_canonical_id=$id OR right_canonical_id=$id
            ORDER BY created_at DESC
            """;
        cmd.Parameters.AddWithValue("$id", canonicalId);
        var result = new List<CatalogLink>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                Enum.Parse<CatalogLinkEvidenceKind>(reader.GetString(2), true),
                reader.GetString(3),
                ParseRequiredDate(reader.GetString(4))));
        }
        return result;
    }

    public async Task<CatalogProvenance?> GetProvenanceAsync(string canonicalId, CancellationToken ct = default)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        ArgumentException.ThrowIfNullOrWhiteSpace(canonicalId);

        await using var c = await db.OpenAsync(ct);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT canonical_id,provider_id,source_url,fetched_at,etag,last_modified,source_fingerprint
            FROM catalog_provenance
            WHERE canonical_id=$id
            ORDER BY fetched_at DESC
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$id", canonicalId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            ParseRequiredDate(reader.GetString(3)),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : ParseDate(reader.GetString(5)),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    private static async Task EnsureSourceExistsAsync(
        SqliteConnection c,
        SqliteTransaction tx,
        string providerId,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM catalog_sources WHERE provider_id=$provider LIMIT 1";
        cmd.Parameters.AddWithValue("$provider", providerId);
        if (await cmd.ExecuteScalarAsync(ct) is null)
            throw new InvalidOperationException($"Catalog source '{providerId}' must be registered before catalog items are persisted.");
    }

    private static async Task UpsertItemAsync(
        SqliteConnection c,
        SqliteTransaction tx,
        CachedCatalogMod cached,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var mod = cached.Mod;
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO catalog_items(
                canonical_id,provider_id,provider_mod_id,game_id,name,summary,description,author,version,category,
                tags_json,screenshots_json,thumbnail,created_at,updated_at,downloads,endorsements,rating,dependencies_json,
                source_url,fetched_at,expires_at,etag,last_modified,source_fingerprint)
            VALUES(
                $canonical,$provider,$providerMod,$game,$name,$summary,$description,$author,$version,$category,
                $tags,$screenshots,$thumbnail,$created,$updated,$downloads,$endorsements,$rating,$dependencies,
                $sourceUrl,$fetched,$expires,$etag,$lastModified,$fingerprint)
            ON CONFLICT(canonical_id) DO UPDATE SET
                provider_id=excluded.provider_id,
                provider_mod_id=excluded.provider_mod_id,
                game_id=excluded.game_id,
                name=excluded.name,
                summary=excluded.summary,
                description=excluded.description,
                author=excluded.author,
                version=excluded.version,
                category=excluded.category,
                tags_json=excluded.tags_json,
                screenshots_json=excluded.screenshots_json,
                thumbnail=excluded.thumbnail,
                created_at=excluded.created_at,
                updated_at=excluded.updated_at,
                downloads=excluded.downloads,
                endorsements=excluded.endorsements,
                rating=excluded.rating,
                dependencies_json=excluded.dependencies_json,
                source_url=excluded.source_url,
                fetched_at=excluded.fetched_at,
                expires_at=excluded.expires_at,
                etag=excluded.etag,
                last_modified=excluded.last_modified,
                source_fingerprint=excluded.source_fingerprint
            """;
        cmd.Parameters.AddWithValue("$canonical", mod.CanonicalId);
        cmd.Parameters.AddWithValue("$provider", mod.ProviderId);
        cmd.Parameters.AddWithValue("$providerMod", mod.ProviderModId);
        cmd.Parameters.AddWithValue("$game", mod.GameId);
        cmd.Parameters.AddWithValue("$name", mod.Name);
        cmd.Parameters.AddWithValue("$summary", mod.Summary);
        cmd.Parameters.AddWithValue("$description", mod.Description);
        cmd.Parameters.AddWithValue("$author", mod.Author);
        cmd.Parameters.AddWithValue("$version", DbValue(mod.Version));
        cmd.Parameters.AddWithValue("$category", DbValue(mod.Category));
        cmd.Parameters.AddWithValue("$tags", JsonSerializer.Serialize(mod.Tags));
        cmd.Parameters.AddWithValue("$screenshots", JsonSerializer.Serialize(SanitizeImages(mod.Screenshots)));
        cmd.Parameters.AddWithValue("$thumbnail", DbValue(TryGetDurableUrl(mod.Thumbnail)));
        cmd.Parameters.AddWithValue("$created", DbValue(Format(mod.CreatedAt)));
        cmd.Parameters.AddWithValue("$updated", DbValue(Format(mod.UpdatedAt)));
        cmd.Parameters.AddWithValue("$downloads", DbValue(mod.Downloads));
        cmd.Parameters.AddWithValue("$endorsements", DbValue(mod.Endorsements));
        cmd.Parameters.AddWithValue("$rating", DbValue(mod.Rating));
        cmd.Parameters.AddWithValue("$dependencies", JsonSerializer.Serialize(SanitizeDependencies(mod.Dependencies)));
        cmd.Parameters.AddWithValue("$sourceUrl", EnsureDurableUrl(mod.SourceUrl, nameof(mod.SourceUrl)));
        cmd.Parameters.AddWithValue("$fetched", Format(cached.Cache.FetchedAt)!);
        cmd.Parameters.AddWithValue("$expires", DbValue(Format(cached.Cache.ExpiresAt)));
        cmd.Parameters.AddWithValue("$etag", DbValue(cached.Cache.ETag));
        cmd.Parameters.AddWithValue("$lastModified", DbValue(Format(cached.Cache.LastModified)));
        cmd.Parameters.AddWithValue("$fingerprint", DbValue(cached.Cache.SourceFingerprint));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ReplaceFilesAsync(
        SqliteConnection c,
        SqliteTransaction tx,
        CatalogMod mod,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using (var delete = c.CreateCommand())
        {
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM catalog_files WHERE canonical_id=$canonical";
            delete.Parameters.AddWithValue("$canonical", mod.CanonicalId);
            await delete.ExecuteNonQueryAsync(ct);
        }

        if (mod.Files.Count == 0) return;

        await using var insert = c.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO catalog_files(
                provider_id,provider_mod_id,provider_file_id,canonical_id,name,file_name,category,version,size_bytes,
                description,uploaded_at,required,recommended,dependencies_json)
            VALUES(
                $provider,$providerMod,$providerFile,$canonical,$name,$fileName,$category,$version,$size,
                $description,$uploaded,$required,$recommended,$dependencies)
            """;
        var pProvider = insert.Parameters.Add("$provider", SqliteType.Text);
        var pProviderMod = insert.Parameters.Add("$providerMod", SqliteType.Text);
        var pProviderFile = insert.Parameters.Add("$providerFile", SqliteType.Text);
        var pCanonical = insert.Parameters.Add("$canonical", SqliteType.Text);
        var pName = insert.Parameters.Add("$name", SqliteType.Text);
        var pFileName = insert.Parameters.Add("$fileName", SqliteType.Text);
        var pCategory = insert.Parameters.Add("$category", SqliteType.Text);
        var pVersion = insert.Parameters.Add("$version", SqliteType.Text);
        var pSize = insert.Parameters.Add("$size", SqliteType.Integer);
        var pDescription = insert.Parameters.Add("$description", SqliteType.Text);
        var pUploaded = insert.Parameters.Add("$uploaded", SqliteType.Text);
        var pRequired = insert.Parameters.Add("$required", SqliteType.Integer);
        var pRecommended = insert.Parameters.Add("$recommended", SqliteType.Integer);
        var pDependencies = insert.Parameters.Add("$dependencies", SqliteType.Text);
        insert.Prepare();

        foreach (var file in mod.Files)
        {
            ct.ThrowIfCancellationRequested();
            pProvider.Value = file.ProviderId;
            pProviderMod.Value = file.ProviderModId;
            pProviderFile.Value = file.ProviderFileId;
            pCanonical.Value = mod.CanonicalId;
            pName.Value = file.Name;
            pFileName.Value = file.FileName;
            pCategory.Value = file.Category.ToString();
            pVersion.Value = DbValue(file.Version);
            pSize.Value = DbValue(file.SizeBytes);
            pDescription.Value = DbValue(file.Description);
            pUploaded.Value = DbValue(Format(file.UploadedAt));
            pRequired.Value = file.Required ? 1 : 0;
            pRecommended.Value = file.Recommended ? 1 : 0;
            pDependencies.Value = JsonSerializer.Serialize(SanitizeDependencies(file.Dependencies ?? Array.Empty<CatalogDependency>()));
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task UpsertProvenanceAsync(
        SqliteConnection c,
        SqliteTransaction tx,
        CachedCatalogMod cached,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO catalog_provenance(
                canonical_id,provider_id,source_url,fetched_at,etag,last_modified,source_fingerprint)
            VALUES($canonical,$provider,$source,$fetched,$etag,$lastModified,$fingerprint)
            ON CONFLICT(canonical_id,provider_id) DO UPDATE SET
                source_url=excluded.source_url,
                fetched_at=excluded.fetched_at,
                etag=excluded.etag,
                last_modified=excluded.last_modified,
                source_fingerprint=excluded.source_fingerprint
            """;
        cmd.Parameters.AddWithValue("$canonical", cached.Mod.CanonicalId);
        cmd.Parameters.AddWithValue("$provider", cached.Mod.ProviderId);
        cmd.Parameters.AddWithValue("$source", EnsureDurableUrl(cached.Mod.SourceUrl, nameof(cached.Mod.SourceUrl)));
        cmd.Parameters.AddWithValue("$fetched", Format(cached.Cache.FetchedAt)!);
        cmd.Parameters.AddWithValue("$etag", DbValue(cached.Cache.ETag));
        cmd.Parameters.AddWithValue("$lastModified", DbValue(Format(cached.Cache.LastModified)));
        cmd.Parameters.AddWithValue("$fingerprint", DbValue(cached.Cache.SourceFingerprint));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ReindexAsync(
        SqliteConnection c,
        SqliteTransaction tx,
        CatalogMod mod,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        await using (var delete = c.CreateCommand())
        {
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM catalog_items_fts WHERE canonical_id=$canonical";
            delete.Parameters.AddWithValue("$canonical", mod.CanonicalId);
            await delete.ExecuteNonQueryAsync(ct);
        }

        await using var insert = c.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO catalog_items_fts(canonical_id,name,author,summary,tags,category,description)
            VALUES($canonical,$name,$author,$summary,$tags,$category,$description)
            """;
        insert.Parameters.AddWithValue("$canonical", mod.CanonicalId);
        insert.Parameters.AddWithValue("$name", mod.Name);
        insert.Parameters.AddWithValue("$author", mod.Author);
        insert.Parameters.AddWithValue("$summary", mod.Summary);
        insert.Parameters.AddWithValue("$tags", string.Join(" ", mod.Tags));
        insert.Parameters.AddWithValue("$category", mod.Category ?? string.Empty);
        insert.Parameters.AddWithValue("$description", mod.Description);
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<StoredItem>> ReadRowsAsync(SqliteCommand cmd, CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var rows = new List<StoredItem>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new StoredItem(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10),
                reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetInt64(15),
                reader.IsDBNull(16) ? null : reader.GetInt64(16),
                reader.IsDBNull(17) ? null : reader.GetDouble(17),
                reader.GetString(18),
                reader.GetString(19),
                reader.GetString(20),
                reader.IsDBNull(21) ? null : reader.GetString(21),
                reader.IsDBNull(22) ? null : reader.GetString(22),
                reader.IsDBNull(23) ? null : reader.GetString(23),
                reader.IsDBNull(24) ? null : reader.GetString(24)));
        }
        return rows;
    }

    private static async Task<CachedCatalogMod> MaterializeAsync(
        SqliteConnection c,
        StoredItem row,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var files = await LoadFilesAsync(c, row.CanonicalId, ct);
        return Materialize(row, files);
    }

    private static CachedCatalogMod Materialize(
        StoredItem row,
        IReadOnlyList<CatalogModFile> files)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var mod = new CatalogMod(
            row.CanonicalId,
            row.ProviderId,
            row.ProviderModId,
            row.GameId,
            row.Name,
            row.Summary,
            row.Description,
            row.Author,
            row.Version,
            row.Category,
            Deserialize<IReadOnlyList<string>>(row.TagsJson),
            row.Thumbnail,
            Deserialize<IReadOnlyList<CatalogImage>>(row.ScreenshotsJson),
            ParseDate(row.CreatedAt),
            ParseDate(row.UpdatedAt),
            row.Downloads,
            row.Endorsements,
            row.Rating,
            Deserialize<IReadOnlyList<CatalogDependency>>(row.DependenciesJson),
            row.SourceUrl,
            files,
            ProviderMetadata: null);

        var cache = new CatalogCacheMetadata(
            ParseRequiredDate(row.FetchedAt),
            ParseDate(row.ExpiresAt),
            row.ETag,
            ParseDate(row.LastModified),
            row.SourceFingerprint);
        return new CachedCatalogMod(mod, cache);
    }

    private static async Task<IReadOnlyList<CatalogModFile>> LoadFilesAsync(
        SqliteConnection c,
        string canonicalId,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var files = new List<CatalogModFile>();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT provider_id,provider_mod_id,provider_file_id,name,file_name,category,version,size_bytes,
                   description,uploaded_at,required,recommended,dependencies_json
            FROM catalog_files
            WHERE canonical_id=$canonical
            ORDER BY rowid
            """;
        cmd.Parameters.AddWithValue("$canonical", canonicalId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            files.Add(ReadCatalogModFile(reader, columnOffset: 0));

        return files;
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyList<CatalogModFile>>> LoadFilesBatchAsync(
        SqliteConnection c,
        IReadOnlyList<string> canonicalIds,
        CancellationToken ct)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var distinctIds = canonicalIds
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (distinctIds.Length == 0)
            return new Dictionary<string, IReadOnlyList<CatalogModFile>>(StringComparer.Ordinal);

        var filesByCanonicalId = new Dictionary<string, List<CatalogModFile>>(StringComparer.Ordinal);
        foreach (var batch in distinctIds.Chunk(FileHydrationBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            await using var cmd = c.CreateCommand();
            var parameterNames = new string[batch.Length];
            for (var i = 0; i < batch.Length; i++)
            {
                parameterNames[i] = $"$canonical{i}";
                cmd.Parameters.AddWithValue(parameterNames[i], batch[i]);
            }

            cmd.CommandText = $"""
                SELECT canonical_id,provider_id,provider_mod_id,provider_file_id,name,file_name,category,version,size_bytes,
                       description,uploaded_at,required,recommended,dependencies_json
                FROM catalog_files
                WHERE canonical_id IN ({string.Join(",", parameterNames)})
                ORDER BY canonical_id,rowid
                """;

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var canonicalId = reader.GetString(0);
                if (!filesByCanonicalId.TryGetValue(canonicalId, out var files))
                {
                    files = [];
                    filesByCanonicalId.Add(canonicalId, files);
                }
                files.Add(ReadCatalogModFile(reader, columnOffset: 1));
            }
        }

        return filesByCanonicalId.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<CatalogModFile>)pair.Value,
            StringComparer.Ordinal);
    }

    private static CatalogModFile ReadCatalogModFile(SqliteDataReader reader, int columnOffset)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var categoryText = reader.GetString(columnOffset + 5);
        var category = Enum.TryParse<CatalogFileCategory>(categoryText, true, out var parsed)
            ? parsed
            : CatalogFileCategory.Unknown;
        return new CatalogModFile(
            reader.GetString(columnOffset),
            reader.GetString(columnOffset + 1),
            reader.GetString(columnOffset + 2),
            reader.GetString(columnOffset + 3),
            reader.GetString(columnOffset + 4),
            category,
            reader.IsDBNull(columnOffset + 6) ? null : reader.GetString(columnOffset + 6),
            reader.IsDBNull(columnOffset + 7) ? null : reader.GetInt64(columnOffset + 7),
            reader.IsDBNull(columnOffset + 8) ? null : reader.GetString(columnOffset + 8),
            reader.IsDBNull(columnOffset + 9) ? null : ParseDate(reader.GetString(columnOffset + 9)),
            reader.GetInt64(columnOffset + 10) != 0,
            reader.GetInt64(columnOffset + 11) != 0,
            Deserialize<IReadOnlyList<CatalogDependency>>(reader.GetString(columnOffset + 12)),
            ProviderMetadata: null);
    }

    private static string? BuildFtsQuery(string? query)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(query)) return null;
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // SQLite FTS5's default unicode61 tokenizer treats punctuation/symbols
        // as separators. Exclude strings that cannot produce a searchable term,
        // while retaining the tokenizer's private-use character category.
        // Enumerate full Unicode scalar values: UTF-16 surrogate halves are
        // not letters, but FTS5 unicode61 indexes supplementary-plane L/N/Co.
        var searchable = tokens.Where(token => token.EnumerateRunes().Any(rune =>
            Rune.IsLetter(rune) || Rune.IsNumber(rune) ||
            Rune.GetUnicodeCategory(rune) == UnicodeCategory.PrivateUse)).ToArray();
        if (searchable.Length == 0) return string.Empty;
        return string.Join(" AND ", searchable.Select(token => $"\"{token.Replace("\"", "\"\"", StringComparison.Ordinal)}\""));
    }

    private static T Deserialize<T>(string json)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        try
        {
            return JsonSerializer.Deserialize<T>(json)
                ?? throw new InvalidDataException("Catalog cache JSON field was null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Catalog cache JSON field is malformed.", ex);
        }
    }

    private static void ValidateCachedMod(CachedCatalogMod cached)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        var mod = cached.Mod;
        ArgumentException.ThrowIfNullOrWhiteSpace(mod.CanonicalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mod.ProviderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mod.ProviderModId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mod.GameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mod.Name);
        ArgumentException.ThrowIfNullOrWhiteSpace(mod.SourceUrl);
        _ = EnsureDurableUrl(mod.SourceUrl, nameof(mod.SourceUrl));

        var fileIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in mod.Files)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(file.ProviderId, mod.ProviderId)
                || !StringComparer.OrdinalIgnoreCase.Equals(file.ProviderModId, mod.ProviderModId))
            {
                throw new InvalidDataException("Catalog file provider identity does not match its parent mod.");
            }
            if (!fileIds.Add(file.ProviderFileId))
                throw new InvalidDataException($"Catalog mod contains duplicate provider file id '{file.ProviderFileId}'.");
        }
    }

    private static CatalogImage[] SanitizeImages(IReadOnlyList<CatalogImage> images)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return images
            .Select(image => (image, url: TryGetDurableUrl(image.Url)))
            .Where(pair => pair.url is not null)
            .Select(pair => pair.image with { Url = pair.url! })
            .ToArray();
    }

    private static CatalogDependency[] SanitizeDependencies(IReadOnlyList<CatalogDependency> dependencies)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return dependencies
            .Select(dependency => dependency with { Url = TryGetDurableUrl(dependency.Url) })
            .ToArray();
    }

    private static string EnsureDurableUrl(string value, string parameterName)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return TryGetDurableUrl(value)
            ?? throw new InvalidDataException($"{parameterName} must be a durable non-secret HTTP(S) URL.");
    }

    private static string? TryGetDurableUrl(string? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.UserInfo))
            return null;

        var lower = uri.Query.ToLowerInvariant();
        string[] forbidden =
        [
            "token=", "access_token=", "apikey=", "api_key=", "signature=", "sig=", "expires=",
            "x-amz-", "x-goog-", "authorization=", "auth=", "jwt="
        ];
        return forbidden.Any(token => lower.Contains(token, StringComparison.Ordinal))
            ? null
            : uri.AbsoluteUri;
    }

    private static string? Format(DateTimeOffset? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset? ParseDate(string? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return value is null ? null : DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.None);
    }

    private static DateTimeOffset ParseRequiredDate(string value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.None);
    }

    private static object DbValue(object? value)
    {
        using var __mhwTrace = MasterDebugLog.BeginMethod();
        return value ?? DBNull.Value;
    }

    private sealed record StoredItem(
        string CanonicalId,
        string ProviderId,
        string ProviderModId,
        string GameId,
        string Name,
        string Summary,
        string Description,
        string Author,
        string? Version,
        string? Category,
        string TagsJson,
        string ScreenshotsJson,
        string? Thumbnail,
        string? CreatedAt,
        string? UpdatedAt,
        long? Downloads,
        long? Endorsements,
        double? Rating,
        string DependenciesJson,
        string SourceUrl,
        string FetchedAt,
        string? ExpiresAt,
        string? ETag,
        string? LastModified,
        string? SourceFingerprint);
}

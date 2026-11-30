using System.Globalization;
using Dapper;
using SmiteData.Api.Smite;

namespace SmiteData.Api.Data;

public class MatchInfoRow
{
    public long ID { get; set; }
    public int? Account_Level { get; set; }
    public long? ActivePlayerId { get; set; }
    public int GodId { get; set; }
    public int? ItemId1 { get; set; }
    public int? ItemId2 { get; set; }
    public int? ItemId3 { get; set; }
    public int? ItemId4 { get; set; }
    public int? ItemId5 { get; set; }
    public int? ItemId6 { get; set; }
    public int? ActiveId1 { get; set; }
    public int? ActiveId2 { get; set; }
    public int? ActiveId3 { get; set; }
    public int? ActiveId4 { get; set; }

    public int Win_Status { get; set; }
}

public class GodRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public record DbStats(long MatchIds, long MatchesWithDetails, long PlayerRows, long PendingInWindow, int? NewestMatchDate);

public class CollectionRunRow
{
    public long Id { get; set; }
    public string Trigger { get; set; } = "";
    public string StartedAt { get; set; } = "";
    public string? FinishedAt { get; set; }
    public string? Outcome { get; set; }
    public long? RequestsUsed { get; set; }
    public long? SlicesFetched { get; set; }
    public long? IdsDiscovered { get; set; }
    public long? MatchesSaved { get; set; }
    public long? PlayersSaved { get; set; }
    public long? MatchesEmpty { get; set; }
    public long? BatchesFailed { get; set; }
}

internal static class DbTime
{
    public static string Now(TimeProvider time) => time.GetUtcNow().ToString("o", CultureInfo.InvariantCulture);
    public static int DateInt(DateOnly d) => d.Year * 10000 + d.Month * 100 + d.Day;
}

public class StaticDataRepository(SmiteDb db)
{
    public Task<int> UpsertGodsAsync(IEnumerable<SmiteGod> gods, CancellationToken ct) =>
        db.WriteAsync((c, tx) => c.ExecuteAsync(
            "INSERT INTO gods (id, name) VALUES (@Id, @Name) ON CONFLICT(id) DO UPDATE SET name = excluded.name",
            gods.Where(g => g.Id > 0).Select(g => new { g.Id, Name = g.Slug() }), tx), ct);

    public Task<int> UpsertItemsAsync(IEnumerable<SmiteItem> items, CancellationToken ct) =>
        db.WriteAsync((c, tx) => c.ExecuteAsync("""
            INSERT OR REPLACE INTO items (ActiveFlag, ChildItemId, DeviceName, Glyph, IconId, ItemId, ItemTier, Price,
                RootItemId, StartingItem, Type, itemIcon_URL, ret_msg)
            VALUES (@ActiveFlag, @ChildItemId, @DeviceName, @Glyph, @IconId, @ItemId, @ItemTier, @Price,
                @RootItemId, @StartingItem, @Type, @itemIcon_URL, @ret_msg)
            """, items.Where(i => i.ItemId > 0), tx), ct);

    public async Task<IReadOnlyList<GodRow>> GetGodsAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<GodRow>("SELECT id AS Id, name AS Name FROM gods ORDER BY name")).AsList();
    }

    public async Task<GodRow?> GetGodAsync(int id, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<GodRow>("SELECT id AS Id, name AS Name FROM gods WHERE id = @id", new { id });
    }

    private const string ItemColumns = "ActiveFlag, ChildItemId, DeviceName, Glyph, IconId, ItemId, ItemTier, Price, RootItemId, StartingItem, Type, itemIcon_URL, ret_msg";

    public async Task<IReadOnlyList<SmiteItem>> GetItemsAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<SmiteItem>($"SELECT {ItemColumns} FROM items ORDER BY ItemId")).AsList();
    }

    public async Task<SmiteItem?> GetItemAsync(int itemId, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<SmiteItem>($"SELECT {ItemColumns} FROM items WHERE ItemId = @itemId", new { itemId });
    }

    public async Task<IReadOnlyList<SmiteItem>> GetItemsByIconAsync(int iconId, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<SmiteItem>($"SELECT {ItemColumns} FROM items WHERE IconId = @iconId", new { iconId })).AsList();
    }
}

public class UsageRepository(SmiteDb db, TimeProvider time)
{
    public Task SaveAsync(BudgetSnapshot s, CancellationToken ct) =>
        db.WriteAsync((c, tx) => c.ExecuteAsync("""
            INSERT INTO api_usage (day, requests_used, request_limit, updated_at) VALUES (@day, @used, @limit, @now)
            ON CONFLICT(day) DO UPDATE SET requests_used = excluded.requests_used,
                request_limit = excluded.request_limit, updated_at = excluded.updated_at
            """, new { day = s.Day.ToString("yyyy-MM-dd"), used = s.Used, limit = s.Limit, now = DbTime.Now(time) }, tx), ct);

    public async Task<int?> LoadAsync(DateOnly day, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<int?>(
            "SELECT requests_used FROM api_usage WHERE day = @day", new { day = day.ToString("yyyy-MM-dd") });
    }
}

public class MatchRepository(SmiteDb db, TimeProvider time)
{
    public async Task<HashSet<(int Date, int Hour)>> GetFetchedSlicesAsync(int queue, int minDate, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var rows = await c.QueryAsync<(long Date, long Hour)>(
            "SELECT date, hour FROM match_id_slices WHERE queueID = @queue AND date >= @minDate", new { queue, minDate });
        return rows.Select(r => ((int)r.Date, (int)r.Hour)).ToHashSet();
    }

    public Task<int> SaveSliceAsync(int queue, DateOnly date, int hour, IReadOnlyCollection<long> matchIds, CancellationToken ct) =>
        db.WriteAsync(async (c, tx) =>
        {
            var dateInt = DbTime.DateInt(date);
            var inserted = await c.ExecuteAsync(
                "INSERT OR IGNORE INTO matchIds (ID, date, queueID) VALUES (@id, @dateInt, @queue)",
                matchIds.Select(id => new { id, dateInt, queue }), tx);
            await c.ExecuteAsync("""
                INSERT OR REPLACE INTO match_id_slices (queueID, date, hour, match_count, fetched_at)
                VALUES (@queue, @dateInt, @hour, @count, @now)
                """, new { queue, dateInt, hour, count = matchIds.Count, now = DbTime.Now(time) }, tx);
            return inserted;
        }, ct);

    public async Task<List<long>> GetPendingAsync(int minDate, int maxAttempts, DateTimeOffset notTriedSince, int limit, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var ids = await c.QueryAsync<long>("""
            SELECT m.ID FROM matchIds m
            WHERE m.date >= @minDate
              AND NOT EXISTS (SELECT 1 FROM matchInfo i WHERE i.ID = m.ID)
              AND NOT EXISTS (SELECT 1 FROM match_fetch_status f
                              WHERE f.ID = m.ID AND (f.attempts >= @maxAttempts OR f.last_attempt >= @since))
            ORDER BY m.date DESC, m.ID DESC
            LIMIT @limit
            """, new { minDate, maxAttempts, since = notTriedSince.ToString("o", CultureInfo.InvariantCulture), limit });
        return ids.AsList();
    }

    public Task<int> SaveBatchAsync(IReadOnlyList<MatchInfoRow> rows, IReadOnlyCollection<long> emptyIds, CancellationToken ct) =>
        db.WriteAsync(async (c, tx) =>
        {
            var inserted = await c.ExecuteAsync("""
                INSERT OR IGNORE INTO matchInfo (ID, Account_Level, ActivePlayerId, GodId, ItemId1, ItemId2, ItemId3,
                    ItemId4, ItemId5, ItemId6, ActiveId1, ActiveId2, ActiveId3, ActiveId4, Win_Status)
                VALUES (@ID, @Account_Level, @ActivePlayerId, @GodId, @ItemId1, @ItemId2, @ItemId3,
                    @ItemId4, @ItemId5, @ItemId6, @ActiveId1, @ActiveId2, @ActiveId3, @ActiveId4, @Win_Status)
                """, rows, tx);
            await RecordAttemptAsync(c, tx, emptyIds, "empty");
            return inserted;
        }, ct);

    public Task MarkErrorAsync(IReadOnlyCollection<long> ids, CancellationToken ct) =>
        db.WriteAsync((c, tx) => RecordAttemptAsync(c, tx, ids, "error"), ct);

    private Task RecordAttemptAsync(Microsoft.Data.Sqlite.SqliteConnection c, Microsoft.Data.Sqlite.SqliteTransaction tx,
        IReadOnlyCollection<long> ids, string result)
    {
        if (ids.Count == 0) return Task.CompletedTask;
        var now = DbTime.Now(time);
        return c.ExecuteAsync("""
            INSERT INTO match_fetch_status (ID, attempts, last_result, last_attempt) VALUES (@id, 1, @result, @now)
            ON CONFLICT(ID) DO UPDATE SET attempts = attempts + 1, last_result = excluded.last_result,
                last_attempt = excluded.last_attempt
            """, ids.Select(id => new { id, result, now }), tx);
    }

    public async Task<IReadOnlyList<MatchInfoRow>> GetMatchAsync(long matchId, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<MatchInfoRow>("""
            SELECT ID, Account_Level, ActivePlayerId, GodId, ItemId1, ItemId2, ItemId3, ItemId4, ItemId5, ItemId6,
                   ActiveId1, ActiveId2, ActiveId3, ActiveId4, Win_Status
            FROM matchInfo WHERE ID = @matchId ORDER BY Win_Status DESC, GodId
            """, new { matchId })).AsList();
    }

    public async Task<DbStats> GetStatsAsync(int minDate, int maxAttempts, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var matchIds = await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM matchIds");
        var playerRows = await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM matchInfo");
        var matches = await c.ExecuteScalarAsync<long>("SELECT COUNT(DISTINCT ID) FROM matchInfo");
        var pending = await c.ExecuteScalarAsync<long>("""
            SELECT COUNT(*) FROM matchIds m
            WHERE m.date >= @minDate
              AND NOT EXISTS (SELECT 1 FROM matchInfo i WHERE i.ID = m.ID)
              AND NOT EXISTS (SELECT 1 FROM match_fetch_status f WHERE f.ID = m.ID AND f.attempts >= @maxAttempts)
            """, new { minDate, maxAttempts });
        var newest = await c.ExecuteScalarAsync<int?>("SELECT MAX(date) FROM matchIds");
        return new DbStats(matchIds, matches, playerRows, pending, newest);
    }

    public Task<long> StartRunAsync(string trigger, CancellationToken ct) =>
        db.WriteAsync((c, tx) => c.ExecuteScalarAsync<long>(
            "INSERT INTO collection_runs (trigger, started_at) VALUES (@trigger, @now) RETURNING id",
            new { trigger, now = DbTime.Now(time) }, tx), ct);

    public Task FinishRunAsync(long id, Collection.CollectionRunSummary s, CancellationToken ct) =>
        db.WriteAsync((c, tx) => c.ExecuteAsync("""
            UPDATE collection_runs SET finished_at = @now, outcome = @Outcome, requests_used = @RequestsUsed,
                slices_fetched = @SlicesFetched, ids_discovered = @IdsDiscovered, matches_saved = @MatchesSaved,
                players_saved = @PlayersSaved, matches_empty = @MatchesEmpty, batches_failed = @BatchesFailed
            WHERE id = @id
            """, new { id, now = DbTime.Now(time), s.Outcome, s.RequestsUsed, s.SlicesFetched, s.IdsDiscovered,
                s.MatchesSaved, s.PlayersSaved, s.MatchesEmpty, s.BatchesFailed }, tx), ct);

    public async Task<IReadOnlyList<CollectionRunRow>> GetRecentRunsAsync(int limit, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<CollectionRunRow>("""
            SELECT id AS Id, trigger AS Trigger, started_at AS StartedAt, finished_at AS FinishedAt, outcome AS Outcome,
                   requests_used AS RequestsUsed, slices_fetched AS SlicesFetched, ids_discovered AS IdsDiscovered,
                   matches_saved AS MatchesSaved, players_saved AS PlayersSaved, matches_empty AS MatchesEmpty,
                   batches_failed AS BatchesFailed
            FROM collection_runs ORDER BY id DESC LIMIT @limit
            """, new { limit })).AsList();
    }
}

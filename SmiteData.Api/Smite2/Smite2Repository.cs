using Dapper;
using Microsoft.Data.Sqlite;
using SmiteData.Api.Data;

namespace SmiteData.Api.Smite2;

public class Smite2PlayerRow
{
    public string MatchId { get; set; } = "";
    public int Slot { get; set; }
    public int Team { get; set; }
    public string GodId { get; set; } = "";
    public bool? Won { get; set; }
    public string? PlayerName { get; set; }
    public int? Kills { get; set; }
    public int? Deaths { get; set; }
    public int? Assists { get; set; }
    public List<string> Items { get; set; } = [];
    public List<string> Relics { get; set; } = [];
}

public class Smite2MatchRow
{
    public string MatchId { get; set; } = "";
    public string Source { get; set; } = "";
    public string? Mode { get; set; }
    public string? StartedAt { get; set; }
    public int? DurationSeconds { get; set; }
    public int? WinningTeam { get; set; }
    public string InsertedAt { get; set; } = "";
    public List<Smite2PlayerRow> Players { get; set; } = [];
}

public record Smite2Stats(long Gods, long Items, long Matches, long Players, string? Cursor);

public class Smite2Repository(SmiteDb db, TimeProvider time)
{
    private const string CursorKey = "match_cursor";

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct);
        await c.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS smite2_gods (id TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL, role TEXT,
                image_url TEXT, updated_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS smite2_items (id TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL, cost INT,
                tier INT, category TEXT, image_url TEXT, updated_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS smite2_matches (match_id TEXT NOT NULL PRIMARY KEY, source TEXT NOT NULL,
                mode TEXT, started_at TEXT, duration_seconds INT, winning_team INT, inserted_at TEXT NOT NULL,
                raw_json TEXT);
            CREATE TABLE IF NOT EXISTS smite2_match_players (match_id TEXT NOT NULL, slot INT NOT NULL, team INT NOT NULL,
                god_id TEXT NOT NULL, won BOOLEAN, player_name TEXT, kills INT, deaths INT, assists INT,
                PRIMARY KEY (match_id, slot));
            -- one row per item slot, kind is item or relic
            CREATE TABLE IF NOT EXISTS smite2_match_player_items (match_id TEXT NOT NULL, slot INT NOT NULL,
                kind TEXT NOT NULL, item_index INT NOT NULL, item_id TEXT NOT NULL,
                PRIMARY KEY (match_id, slot, kind, item_index));
            CREATE TABLE IF NOT EXISTS smite2_sync_state (key TEXT NOT NULL PRIMARY KEY, value TEXT);
            """);
    }

    public Task<int> UpsertGodsAsync(IEnumerable<Smite2God> gods, CancellationToken ct)
    {
        var now = DbTime.Now(time);
        return db.WriteAsync((c, tx) => c.ExecuteAsync("""
            INSERT OR REPLACE INTO smite2_gods (id, name, role, image_url, updated_at)
            VALUES (@Id, @Name, @Role, @ImageUrl, @now)
            """, gods.Select(g => new { g.Id, g.Name, g.Role, g.ImageUrl, now }), tx), ct);
    }

    public Task<int> UpsertItemsAsync(IEnumerable<Smite2Item> items, CancellationToken ct)
    {
        var now = DbTime.Now(time);
        return db.WriteAsync((c, tx) => c.ExecuteAsync("""
            INSERT OR REPLACE INTO smite2_items (id, name, cost, tier, category, image_url, updated_at)
            VALUES (@Id, @Name, @Cost, @Tier, @Category, @ImageUrl, @now)
            """, items.Select(i => new { i.Id, i.Name, i.Cost, i.Tier, i.Category, i.ImageUrl, now }), tx), ct);
    }

    public Task<int> SaveMatchesAsync(IReadOnlyList<Smite2Match> matches, string source, CancellationToken ct) =>
        db.WriteAsync(async (c, tx) =>
        {
            var now = DbTime.Now(time);
            foreach (var m in matches)
            {
                await c.ExecuteAsync("DELETE FROM smite2_match_player_items WHERE match_id = @MatchId; DELETE FROM smite2_match_players WHERE match_id = @MatchId;", new { m.MatchId }, tx);
                await c.ExecuteAsync("""
                    INSERT OR REPLACE INTO smite2_matches (match_id, source, mode, started_at, duration_seconds,
                        winning_team, inserted_at, raw_json)
                    VALUES (@MatchId, @source, @Mode, @startedAt, @DurationSeconds, @WinningTeam, @now, @RawJson)
                    """, new { m.MatchId, source, m.Mode, startedAt = m.StartedAt?.ToString("o"), m.DurationSeconds,
                        m.WinningTeam, now, m.RawJson }, tx);

                for (var slot = 0; slot < m.Players.Count; slot++)
                {
                    var p = m.Players[slot];
                    // if we only got the winning team work out won/lost from it
                    var won = p.Won ?? (m.WinningTeam is int w ? p.Team == w : null);
                    await c.ExecuteAsync("""
                        INSERT INTO smite2_match_players (match_id, slot, team, god_id, won, player_name, kills, deaths, assists)
                        VALUES (@MatchId, @slot, @Team, @GodId, @won, @PlayerName, @Kills, @Deaths, @Assists)
                        """, new { m.MatchId, slot, p.Team, p.GodId, won, p.PlayerName, p.Kills, p.Deaths, p.Assists }, tx);

                    var builds = p.ItemIds.Select((id, i) => (kind: "item", i, id))
                        .Concat((p.RelicIds ?? []).Select((id, i) => (kind: "relic", i, id)))
                        .Where(x => !string.IsNullOrEmpty(x.id))
                        .Select(x => new { m.MatchId, slot, x.kind, item_index = x.i, item_id = x.id });
                    await c.ExecuteAsync("""
                        INSERT INTO smite2_match_player_items (match_id, slot, kind, item_index, item_id)
                        VALUES (@MatchId, @slot, @kind, @item_index, @item_id)
                        """, builds, tx);
                }
            }
            return matches.Count;
        }, ct);

    public async Task<HashSet<string>> GetExistingMatchIdsAsync(IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<string>("SELECT match_id FROM smite2_matches WHERE match_id IN @ids", new { ids })).ToHashSet();
    }

    public async Task<string?> GetCursorAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return await c.QuerySingleOrDefaultAsync<string?>("SELECT value FROM smite2_sync_state WHERE key = @CursorKey", new { CursorKey });
    }

    public Task SetCursorAsync(string? cursor, CancellationToken ct) =>
        db.WriteAsync((c, tx) => c.ExecuteAsync(
            "INSERT OR REPLACE INTO smite2_sync_state (key, value) VALUES (@CursorKey, @cursor)", new { CursorKey, cursor }, tx), ct);

    public async Task<IReadOnlyList<Smite2God>> GetGodsAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return (await c.QueryAsync<Smite2God>(
            "SELECT id AS Id, name AS Name, role AS Role, image_url AS ImageUrl FROM smite2_gods ORDER BY name")).AsList();
    }

    public async Task<IReadOnlyList<Smite2Item>> GetItemsAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        // sqlite gives back longs and dapper won't put those in the record's int? so this is kinda a hack
        var rows = await c.QueryAsync<ItemRow>("""
            SELECT id AS Id, name AS Name, cost AS Cost, tier AS Tier, category AS Category, image_url AS ImageUrl
            FROM smite2_items ORDER BY name
            """);
        return rows.Select(r => new Smite2Item(r.Id, r.Name, (int?)r.Cost, (int?)r.Tier, r.Category, r.ImageUrl)).ToList();
    }

    private sealed class ItemRow
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public long? Cost { get; set; }
        public long? Tier { get; set; }
        public string? Category { get; set; }
        public string? ImageUrl { get; set; }
    }

    public async Task<Smite2MatchRow?> GetMatchAsync(string matchId, CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        var match = await c.QuerySingleOrDefaultAsync<Smite2MatchRow>("""
            SELECT match_id AS MatchId, source AS Source, mode AS Mode, started_at AS StartedAt,
                   duration_seconds AS DurationSeconds, winning_team AS WinningTeam, inserted_at AS InsertedAt
            FROM smite2_matches WHERE match_id = @matchId
            """, new { matchId });
        if (match is null) return null;

        var players = (await c.QueryAsync<Smite2PlayerRow>("""
            SELECT match_id AS MatchId, slot AS Slot, team AS Team, god_id AS GodId, won AS Won,
                   player_name AS PlayerName, kills AS Kills, deaths AS Deaths, assists AS Assists
            FROM smite2_match_players WHERE match_id = @matchId ORDER BY slot
            """, new { matchId })).ToDictionary(p => p.Slot);
        foreach (var it in await c.QueryAsync<(long Slot, string Kind, string ItemId)>(
                     "SELECT slot, kind, item_id FROM smite2_match_player_items WHERE match_id = @matchId ORDER BY slot, kind, item_index",
                     new { matchId }))
        {
            if (!players.TryGetValue((int)it.Slot, out var p)) continue;
            (it.Kind == "relic" ? p.Relics : p.Items).Add(it.ItemId);
        }
        match.Players = players.Values.ToList();
        return match;
    }

    public async Task<Smite2Stats> GetStatsAsync(CancellationToken ct)
    {
        await using var c = await db.OpenAsync(ct);
        return new Smite2Stats(
            await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_gods"),
            await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_items"),
            await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_matches"),
            await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_match_players"),
            await c.QuerySingleOrDefaultAsync<string?>("SELECT value FROM smite2_sync_state WHERE key = @CursorKey", new { CursorKey }));
    }
}

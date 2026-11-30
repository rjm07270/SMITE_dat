using Dapper;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmiteData.Api.Data;
using SmiteData.Api.Smite2;

namespace SmiteData.Tests;

public sealed class Smite2Tests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"smite2-test-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    private async Task<(Smite2Collector Collector, Smite2Repository Repo, SmiteDb Db)> Setup(ISmite2DataSource source, int pageSize = 4)
    {
        var db = new SmiteDb(_dbPath);
        await db.InitializeAsync();
        var repo = new Smite2Repository(db, TimeProvider.System);
        await repo.InitializeAsync();
        var options = Options.Create(new Smite2Options { PageSize = pageSize, MatchesPerRequest = 2, MinDelayBetweenRequestsMs = 0 });
        return (new Smite2Collector(source, repo, options, TimeProvider.System, NullLogger<Smite2Collector>.Instance), repo, db);
    }

    [Fact]
    public async Task Sync_pages_through_new_matches_and_resumes_from_the_cursor()
    {
        var source = new FakeSource(totalMatches: 10);
        var (collector, repo, db) = await Setup(source);

        var first = await collector.SyncAsync(maxMatches: 6, CancellationToken.None);
        Assert.Equal(6, first.MatchesSaved);
        Assert.Equal(0, first.FailedRequests);
        Assert.Equal(2, first.Gods);

        var second = await collector.SyncAsync(null, CancellationToken.None);
        Assert.Equal("done: no new matches", second.Outcome);

        await using var c = await db.OpenAsync();
        Assert.Equal(10, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_matches"));
        Assert.Equal(100, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_match_players"));
        Assert.Equal(10 * 10 * 6, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_match_player_items WHERE kind = 'item'"));
        Assert.Equal(source.DetailRequests.Distinct().Count(), source.DetailRequests.Count); // nothing fetched twice

        var m = await repo.GetMatchAsync("m3", CancellationToken.None);
        Assert.NotNull(m);
        Assert.Equal(10, m.Players.Count);
        Assert.Equal(6, m.Players[0].Items.Count);
        Assert.Equal(["r1"], m.Players[0].Relics);
        // won wasn't sent so it comes from WinningTeam = 1
        Assert.All(m.Players, p => Assert.Equal(p.Team == 1, p.Won));
    }

    [Fact]
    public async Task Unconfigured_source_skips_without_calling_anything()
    {
        var (collector, _, _) = await Setup(new UnconfiguredSmite2Source());
        var result = await collector.SyncAsync(null, CancellationToken.None);
        Assert.StartsWith("skipped", result.Outcome);
    }

    [Fact]
    public async Task Resaving_a_match_replaces_its_players()
    {
        var (_, repo, db) = await Setup(new UnconfiguredSmite2Source());
        await repo.SaveMatchesAsync([FakeSource.Match("x", players: 10)], "overlay", CancellationToken.None);
        await repo.SaveMatchesAsync([FakeSource.Match("x", players: 6)], "overlay", CancellationToken.None);

        await using var c = await db.OpenAsync();
        Assert.Equal(6, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM smite2_match_players WHERE match_id = 'x'"));
    }

    [Fact]
    public void Ingest_validation_rejects_bad_matches()
    {
        var errors = Smite2Endpoints.Validate([
            FakeSource.Match("ok", 10),
            new Smite2Match("", []),
            new Smite2Match("nogod", [new Smite2MatchPlayer(1, "", [])]),
        ]);
        Assert.False(errors.ContainsKey("[0]"));
        Assert.Contains("matchId is required", errors["[1]"]);
        Assert.Contains("every player needs a godId", errors["[2]"]);
    }

    private sealed class FakeSource(int totalMatches) : ISmite2DataSource
    {
        public List<string> DetailRequests { get; } = [];
        public string Name => "fake";
        public bool IsConfigured => true;

        public Task<IReadOnlyList<Smite2God>> GetGodsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Smite2God>>([new("g1", "Zeus"), new("g2", "Ymir", "Guardian")]);

        public Task<IReadOnlyList<Smite2Item>> GetItemsAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Smite2Item>>([new("i1", "Book", 500, 1)]);

        // cursor is just the index of the next match
        public Task<Smite2MatchPage> GetMatchIdsAsync(string? cursor, int max, CancellationToken ct)
        {
            var from = int.Parse(cursor ?? "0");
            var ids = Enumerable.Range(from, Math.Max(0, Math.Min(max, totalMatches - from))).Select(i => $"m{i}").ToList();
            return Task.FromResult(new Smite2MatchPage(ids, (from + ids.Count).ToString()));
        }

        public Task<IReadOnlyList<Smite2Match>> GetMatchesAsync(IReadOnlyList<string> matchIds, CancellationToken ct)
        {
            lock (DetailRequests) DetailRequests.AddRange(matchIds);
            return Task.FromResult<IReadOnlyList<Smite2Match>>(matchIds.Select(id => Match(id, 10)).ToList());
        }

        public static Smite2Match Match(string id, int players) => new(
            id,
            Enumerable.Range(0, players).Select(p => new Smite2MatchPlayer(
                Team: p < players / 2 ? 1 : 2,
                GodId: $"g{p}",
                ItemIds: Enumerable.Range(1, 6).Select(i => $"i{i}").ToList(),
                RelicIds: ["r1"])).ToList(),
            WinningTeam: 1);
    }
}

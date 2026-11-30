using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using SmiteData.Api;
using SmiteData.Api.Collection;
using SmiteData.Api.Data;
using SmiteData.Api.Smite;

namespace SmiteData.Tests;

public sealed class CollectorTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"smite-test-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
            if (File.Exists(f)) File.Delete(f);
    }

    [Fact]
    public async Task Collects_ids_and_details_and_recovers_from_an_expired_session()
    {
        var api = new FakeSmiteApi();
        await using var sp = BuildServices(api, c => { });
        await sp.GetRequiredService<SmiteDb>().InitializeAsync();

        var summary = new CollectionRunSummary("test", DateTimeOffset.UtcNow);
        await sp.GetRequiredService<MatchCollector>().RunAsync(summary, null, refreshStatic: true,
            DateTimeOffset.UtcNow.AddMinutes(5), CancellationToken.None);

        Assert.Equal("done: no pending matches left", summary.Outcome);
        Assert.Equal(0, summary.BatchesFailed);
        Assert.Equal(2, api.SessionsCreated); // first details call gets "Invalid session id."

        await using var c = await sp.GetRequiredService<SmiteDb>().OpenAsync();
        var slices = await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM match_id_slices");
        Assert.True(slices >= 24, $"expected at least yesterday's 24 slices, got {slices}");
        Assert.Equal(slices * 2, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM matchIds"));          // skips in progress ones
        Assert.Equal(slices * 10, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM matchInfo"));        // 10 players a match
        Assert.Equal(slices, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM match_fetch_status WHERE last_result = 'empty'"));
        Assert.Equal(5 * slices, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM matchInfo WHERE Win_Status = 1"));
        Assert.Equal(2, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM items"));
        Assert.Equal("ah-muzen-cab", await c.ExecuteScalarAsync<string>("SELECT name FROM gods WHERE id = 1956"));
        Assert.Equal(1, await c.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM collection_runs WHERE finished_at IS NOT NULL"));
        Assert.True(api.MaxConcurrent <= 3, $"saw {api.MaxConcurrent} concurrent calls");
    }

    [Fact]
    public async Task Stops_at_the_run_cap_and_keeps_the_reserve()
    {
        var api = new FakeSmiteApi { UsedToday = 7400 };
        // 3 queues = at least 72 slices which is more than the 49 allowed so the cap is what stops it
        await using var sp = BuildServices(api, c => { c.KeepInReserve = 50; c.Queues = [426, 435, 448]; });
        await sp.GetRequiredService<SmiteDb>().InitializeAsync();

        var summary = new CollectionRunSummary("test", DateTimeOffset.UtcNow);
        await sp.GetRequiredService<MatchCollector>().RunAsync(summary, maxRequests: null, refreshStatic: false,
            DateTimeOffset.UtcNow.AddMinutes(5), CancellationToken.None);

        // 7500 - 7401 (after getdataused) - 50 reserve = 49 left
        Assert.Equal(49, summary.RequestBudget);
        Assert.Equal(1 + 49, api.DataCalls);
        Assert.Equal(7450, sp.GetRequiredService<RequestBudget>().Snapshot().Used);
    }

    private ServiceProvider BuildServices(FakeSmiteApi api, Action<CollectionOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.Configure<SmiteOptions>(o =>
        {
            o.DevId = "1004";
            o.AuthKey = "KEY";
            o.MinDelayBetweenRequestsMs = 0;
            o.MaxConcurrentRequests = 3;
        });
        services.Configure<CollectionOptions>(o =>
        {
            o.Queues = [426];
            o.LookbackDays = 1;
            o.SliceSettleMinutes = 0;
            o.KeepInReserve = 0;
            o.MaxDiscoveryShare = 1;
            configure(o);
        });
        services.AddHttpClient(SmiteSessionManager.HttpClientName, h => h.BaseAddress = new Uri("https://fake.test/smiteapi.svc/"))
            .ConfigurePrimaryHttpMessageHandler(() => api);
        services.AddSingleton(new SmiteDb(_dbPath));
        services.AddSingleton<StaticDataRepository>();
        services.AddSingleton<UsageRepository>();
        services.AddSingleton<MatchRepository>();
        services.AddSingleton<RequestBudget>();
        services.AddSingleton<RequestGate>();
        services.AddSingleton<SmiteSessionManager>();
        services.AddSingleton<SmiteClient>();
        services.AddSingleton<MatchCollector>();
        return services.BuildServiceProvider();
    }

    private sealed class FakeSmiteApi : HttpMessageHandler
    {
        private int _sessions, _inFlight, _maxInFlight, _dataCalls, _rejectedOnce;
        public int UsedToday { get; init; } = 100;
        public int SessionsCreated => _sessions;
        public int MaxConcurrent => _maxInFlight;
        public int DataCalls => _dataCalls;
        public ConcurrentBag<string> Paths { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var parts = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[1..]; // skip smiteapi.svc
            var method = parts[0];
            Paths.Add(request.RequestUri.AbsolutePath);

            if (method == "createsessionjson")
                return Json($$"""{"ret_msg":"Approved","session_id":"S{{Interlocked.Increment(ref _sessions)}}"}""");

            var now = Interlocked.Increment(ref _inFlight);
            InterlockedMax(ref _maxInFlight, now);
            try
            {
                await Task.Delay(5, ct);
                Interlocked.Increment(ref _dataCalls);
                var args = parts[5..];
                return method switch
                {
                    "getdatausedjson" => Json($$"""[{"Request_Limit_Daily":7500,"Total_Requests_Today":{{UsedToday + 1}},"ret_msg":null}]"""),
                    "getgodsjson" => Json("""[{"id":1956,"Name":"Ah Muzen Cab","godCard_URL":"https://x/god-cards/ah-muzen-cab.jpg","ret_msg":null}]"""),
                    "getitemsjson" => Json("""[{"ItemId":1,"DeviceName":"A","IconId":5,"StartingItem":false},{"ItemId":2,"DeviceName":"B's","IconId":5,"StartingItem":true}]"""),
                    "getmatchidsbyqueuejson" => MatchIds(long.Parse(args[1]), int.Parse(args[2])),
                    "getmatchdetailsbatchjson" => Interlocked.Exchange(ref _rejectedOnce, 1) == 0
                        ? Json("""[{"ret_msg":"Invalid session id."}]""")
                        : Details(args[0].Split(',').Select(long.Parse)),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                };
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private static HttpResponseMessage MatchIds(long date, int hour)
        {
            var b = date * 1000 + hour * 10;
            return Json($$"""[{"Match":"{{b + 1}}","Active_Flag":"n"},{"Match":"{{b + 2}}","Active_Flag":"n"},{"Match":"{{b + 3}}","Active_Flag":"y"}]""");
        }

        private static HttpResponseMessage Details(IEnumerable<long> ids)
        {
            var rows = new List<string>();
            foreach (var id in ids.Where(i => i % 10 == 1))
                for (var p = 0; p < 10; p++)
                    rows.Add($$"""{"Match":{{id}},"GodId":{{p + 1}},"Win_Status":"{{(p < 5 ? "Winner" : "Loser")}}","ActivePlayerId":"{{(p == 3 ? 0 : 500 + p)}}","ItemId1":7,"ret_msg":null}""");
            return Json("[" + string.Join(',', rows) + "]");
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        private static void InterlockedMax(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, current) != current) { }
        }
    }
}

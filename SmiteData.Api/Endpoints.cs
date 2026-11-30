using System.Text.Json;
using Microsoft.Extensions.Options;
using SmiteData.Api.Collection;
using SmiteData.Api.Data;
using SmiteData.Api.Smite;

namespace SmiteData.Api;

public static class Endpoints
{
    public static void MapSmiteEndpoints(this WebApplication app)
    {
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        // status
        app.MapGet("/api/status", (RequestBudget budget, SmiteSessionManager sessions, CollectionRunner runner,
            IOptions<SmiteOptions> smite, SmiteDb db) => Results.Ok(new
        {
            credentialsConfigured = smite.Value.HasCredentials,
            database = db.FullPath,
            budget = budget.Snapshot(),
            session = sessions.Info(),
            collection = new { running = runner.Current, last = runner.Last, nextScheduledRun = runner.NextScheduledRun },
        }));

        app.MapGet("/api/stats", async (MatchRepository repo, IOptions<CollectionOptions> o, TimeProvider time, CancellationToken ct) =>
        {
            var minDate = DbTime.DateInt(DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-o.Value.MaxMatchAgeDays));
            return Results.Ok(await repo.GetStatsAsync(minDate, o.Value.MaxAttemptsPerMatch, ct));
        });

        // straight from the DB, these don't use any requests
        app.MapGet("/api/gods", (StaticDataRepository repo, CancellationToken ct) => repo.GetGodsAsync(ct));
        app.MapGet("/api/gods/{id:int}", async (int id, StaticDataRepository repo, CancellationToken ct) =>
            await repo.GetGodAsync(id, ct) is { } god ? Results.Ok(god) : Results.NotFound());

        app.MapGet("/api/items", (StaticDataRepository repo, CancellationToken ct) => repo.GetItemsAsync(ct));
        app.MapGet("/api/items/{itemId:int}", async (int itemId, StaticDataRepository repo, CancellationToken ct) =>
            await repo.GetItemAsync(itemId, ct) is { } item ? Results.Ok(item) : Results.NotFound());
        app.MapGet("/api/items/by-icon/{iconId:int}", (int iconId, StaticDataRepository repo, CancellationToken ct) =>
            repo.GetItemsByIconAsync(iconId, ct));

        app.MapGet("/api/matches/{matchId:long}", async (long matchId, MatchRepository repo, CancellationToken ct) =>
        {
            var rows = await repo.GetMatchAsync(matchId, ct);
            return rows.Count > 0 ? Results.Ok(rows) : Results.NotFound();
        });

        // collection stuff
        var admin = app.MapGroup("/api/collection");

        // kick off a run now instead of waiting for 23:00. use maxRequests when testing or it will burn everything
        admin.MapPost("/run", (int? maxRequests, bool? refreshStatic, CollectionRunner runner, IHostApplicationLifetime life) =>
        {
            var started = runner.TryStart("manual", maxRequests, refreshStatic ?? false, runner.DefaultDeadline(),
                life.ApplicationStopping, out _);
            return started
                ? Results.Accepted("/api/status", new { started = true, maxRequests })
                : Results.Conflict(new { started = false, reason = "a run is already in progress", running = runner.Current });
        });

        admin.MapGet("/runs", (int? limit, MatchRepository repo, CancellationToken ct) =>
            repo.GetRecentRunsAsync(Math.Clamp(limit ?? 20, 1, 200), ct));

        // 2 requests
        admin.MapPost("/refresh-static", async (MatchCollector collector, CancellationToken ct) =>
            await Guard(async () => { var (g, i) = await collector.RefreshStaticDataAsync(ct); return new { gods = g, items = i }; }));

        // 1 request
        admin.MapPost("/sync-usage", async (SmiteClient client, CancellationToken ct) =>
            await Guard(() => client.SyncUsageAsync(ct)));

        // live calls straight to Hi-Rez, 1 request each. Just passes their json back
        var live = app.MapGroup("/api/live");
        live.MapGet("/ping", async (SmiteClient client, CancellationToken ct) => await Guard(() => client.PingAsync(ct)));
        live.MapGet("/players/search/{name}", (string name, SmiteClient c, CancellationToken ct) => Call(c, "searchplayers", ct, name));
        live.MapGet("/players/{player}", (string player, SmiteClient c, CancellationToken ct) => Call(c, "getplayer", ct, player));
        live.MapGet("/players/{playerId:long}/status", (long playerId, SmiteClient c, CancellationToken ct) => Call(c, "getplayerstatus", ct, playerId.ToString()));
        live.MapGet("/players/{playerId:long}/match-history", (long playerId, SmiteClient c, CancellationToken ct) => Call(c, "getmatchhistory", ct, playerId.ToString()));
        live.MapGet("/players/{playerId:long}/god-ranks", (long playerId, SmiteClient c, CancellationToken ct) => Call(c, "getgodranks", ct, playerId.ToString()));
        // match that's still being played
        live.MapGet("/matches/{matchId:long}/players", (long matchId, SmiteClient c, CancellationToken ct) => Call(c, "getmatchplayerdetails", ct, matchId.ToString()));
        live.MapGet("/matches/{matchId:long}", (long matchId, SmiteClient c, CancellationToken ct) => Call(c, "getmatchdetails", ct, matchId.ToString()));
        live.MapGet("/gods/{godId:int}/recommended-items", (int godId, SmiteClient c, CancellationToken ct) => Call(c, "getgodrecommendeditems", ct, godId.ToString(), c.Lang));
        live.MapGet("/patch", (SmiteClient c, CancellationToken ct) => Call(c, "getpatchinfo", ct));
        live.MapGet("/server-status", (SmiteClient c, CancellationToken ct) => Call(c, "gethirezserverstatus", ct));
    }

    private static Task<IResult> Call(SmiteClient client, string method, CancellationToken ct, params string[] args) =>
        Guard(() => client.CallAsync(method, args, keepInReserve: 0, ct));

    private static async Task<IResult> Guard<T>(Func<Task<T>> call)
    {
        try
        {
            return Results.Ok(await call());
        }
        catch (RequestBudgetExhaustedException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status429TooManyRequests);
        }
        catch (SmiteApiException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway, title: "SMITE API error");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status504GatewayTimeout, title: "SMITE API unreachable");
        }
    }
}

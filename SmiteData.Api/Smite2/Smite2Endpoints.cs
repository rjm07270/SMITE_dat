namespace SmiteData.Api.Smite2;

public static class Smite2Endpoints
{
    public static void MapSmite2Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/smite2");

        g.MapGet("/status", async (ISmite2DataSource source, Smite2Collector collector, Smite2Repository repo, CancellationToken ct) =>
            Results.Ok(new
            {
                source = source.Name,
                sourceConfigured = source.IsConfigured,
                syncRunning = collector.IsRunning,
                lastSync = collector.Last,
                stored = await repo.GetStatsAsync(ct),
            }));

        g.MapGet("/gods", (Smite2Repository repo, CancellationToken ct) => repo.GetGodsAsync(ct));
        g.MapGet("/items", (Smite2Repository repo, CancellationToken ct) => repo.GetItemsAsync(ct));
        g.MapGet("/matches/{matchId}", async (string matchId, Smite2Repository repo, CancellationToken ct) =>
            await repo.GetMatchAsync(matchId, ct) is { } m ? Results.Ok(m) : Results.NotFound());

        // pull new matches from the source now
        g.MapPost("/sync", async (int? maxMatches, Smite2Collector collector, ISmite2DataSource source, CancellationToken ct) =>
            source.IsConfigured
                ? Results.Ok(await collector.SyncAsync(maxMatches, ct))
                : Results.Problem("No SMITE 2 data source is configured yet (Smite2:Source).", statusCode: StatusCodes.Status503ServiceUnavailable));

        // push matches in yourself (overlay scoreboard reader, data dumps etc). Sending the same match again replaces it
        g.MapPost("/matches", async (List<Smite2Match> matches, string? source, Smite2Repository repo, CancellationToken ct) =>
        {
            var errors = Validate(matches);
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            var saved = await repo.SaveMatchesAsync(matches, string.IsNullOrWhiteSpace(source) ? "manual" : source, ct);
            return Results.Ok(new { saved });
        });

        g.MapPost("/gods", async (List<Smite2God> gods, Smite2Repository repo, CancellationToken ct) =>
            gods.Any(x => string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.Name))
                ? Results.BadRequest("every god needs an id and a name")
                : Results.Ok(new { saved = await repo.UpsertGodsAsync(gods, ct) }));

        g.MapPost("/items", async (List<Smite2Item> items, Smite2Repository repo, CancellationToken ct) =>
            items.Any(x => string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.Name))
                ? Results.BadRequest("every item needs an id and a name")
                : Results.Ok(new { saved = await repo.UpsertItemsAsync(items, ct) }));
    }

    internal static Dictionary<string, string[]> Validate(IReadOnlyList<Smite2Match> matches)
    {
        var errors = new Dictionary<string, string[]>();
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            var problems = new List<string>();
            if (string.IsNullOrWhiteSpace(m.MatchId)) problems.Add("matchId is required");
            if (m.Players is null || m.Players.Count == 0) problems.Add("players is empty");
            else
            {
                if (m.Players.Count > 12) problems.Add("more than 12 players");
                if (m.Players.Any(p => string.IsNullOrWhiteSpace(p.GodId))) problems.Add("every player needs a godId");
                if (m.Players.Any(p => p.ItemIds is null)) problems.Add("every player needs itemIds (can be empty)");
            }
            if (problems.Count > 0) errors[$"[{i}]"] = problems.ToArray();
        }
        return errors;
    }
}

using Microsoft.Extensions.Options;
using SmiteData.Api.Smite;

namespace SmiteData.Api.Smite2;

public record Smite2SyncSummary(
    string Source, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome,
    int Gods, int Items, int IdsSeen, int MatchesSaved, int Requests, int FailedRequests);

public sealed class Smite2Collector(
    ISmite2DataSource source,
    Smite2Repository repo,
    IOptions<Smite2Options> options,
    TimeProvider time,
    ILogger<Smite2Collector> log)
{
    private readonly RequestGate _gate = new(options.Value.MaxConcurrentRequests, options.Value.MinDelayBetweenRequestsMs, time);
    private int _running;

    public bool IsRunning => Volatile.Read(ref _running) == 1;
    public Smite2SyncSummary? Last { get; private set; }

    public async Task<Smite2SyncSummary> SyncAsync(int? maxMatches, CancellationToken ct)
    {
        var started = time.GetUtcNow();
        if (!source.IsConfigured)
            return Finish(new Smite2SyncSummary(source.Name, started, time.GetUtcNow(), "skipped: no SMITE 2 source configured", 0, 0, 0, 0, 0, 0));
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            return new Smite2SyncSummary(source.Name, started, started, "skipped: a sync is already running", 0, 0, 0, 0, 0, 0);

        var o = options.Value;
        var limit = Math.Max(0, maxMatches ?? o.MaxMatchesPerSync);
        int gods = 0, items = 0, seen = 0, saved = 0, requests = 0, failed = 0;
        string outcome;

        try
        {
            if (o.RefreshStaticData)
            {
                gods = await repo.UpsertGodsAsync(await Call(() => source.GetGodsAsync(ct)), ct);
                items = await repo.UpsertItemsAsync(await Call(() => source.GetItemsAsync(ct)), ct);
            }

            var cursor = await repo.GetCursorAsync(ct);
            outcome = "done: limit reached";
            while (saved < limit)
            {
                var page = await Call(() => source.GetMatchIdsAsync(cursor, Math.Max(1, o.PageSize), ct));
                seen += page.MatchIds.Count;

                var existing = await repo.GetExistingMatchIdsAsync(page.MatchIds, ct);
                var newIds = page.MatchIds.Where(id => !existing.Contains(id)).Distinct().ToList();
                var todo = newIds.Take(limit - saved).ToList();
                var pageCutShort = todo.Count < newIds.Count;

                await Parallel.ForEachAsync(todo.Chunk(Math.Max(1, o.MatchesPerRequest)),
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, o.MaxConcurrentRequests), CancellationToken = ct },
                    async (chunk, t) =>
                    {
                        try
                        {
                            var matches = await Call(() => source.GetMatchesAsync(chunk, t));
                            var valid = matches.Where(m => m.Players.Count > 0).ToList();
                            Interlocked.Add(ref saved, await repo.SaveMatchesAsync(valid, source.Name, CancellationToken.None));
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !t.IsCancellationRequested)
                        {
                            Interlocked.Increment(ref failed);
                            log.LogWarning("SMITE 2 match fetch failed for {Count} ids: {Message}", chunk.Length, ex.Message);
                        }
                    });

                // hit the limit in the middle of a page. Don't move the cursor or we skip the rest of the page,
                // next sync reads it again and skips the ones we already have
                if (pageCutShort) break;

                // only move the cursor after the page is done. Failed matches don't get retried, they show up in the log
                var advanced = page.NextCursor != cursor;
                cursor = page.NextCursor;
                await repo.SetCursorAsync(cursor, ct);

                if (page.MatchIds.Count == 0 || !advanced)
                {
                    outcome = "done: no new matches";
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            outcome = "stopped: app shutting down";
        }
        catch (Exception ex)
        {
            log.LogError(ex, "SMITE 2 sync failed");
            outcome = "failed: " + ex.Message;
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }

        var summary = new Smite2SyncSummary(source.Name, started, time.GetUtcNow(), outcome, gods, items, seen, saved, requests, failed);
        log.LogInformation("SMITE 2 sync from {Source}: {Outcome}. saved={Saved} seen={Seen} requests={Requests} failed={Failed}",
            source.Name, outcome, saved, seen, requests, failed);
        return Finish(summary);

        async Task<T> Call<T>(Func<Task<T>> call)
        {
            using (await _gate.EnterAsync(ct))
            {
                Interlocked.Increment(ref requests);
                return await call();
            }
        }
    }

    private Smite2SyncSummary Finish(Smite2SyncSummary s)
    {
        Last = s;
        return s;
    }
}

public sealed class Smite2SyncScheduler(
    Smite2Collector collector,
    ISmite2DataSource source,
    IOptions<Smite2Options> options,
    TimeProvider time,
    ILogger<Smite2SyncScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = options.Value.SyncIntervalMinutes;
        if (minutes <= 0 || !source.IsConfigured)
        {
            log.LogInformation("Automatic SMITE 2 sync is off (source: {Source}, interval: {Minutes} min)", source.Name, minutes);
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes), time);
        do
        {
            await collector.SyncAsync(null, stoppingToken);
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

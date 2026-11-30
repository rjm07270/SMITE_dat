using Microsoft.Extensions.Options;
using SmiteData.Api.Data;
using SmiteData.Api.Smite;

namespace SmiteData.Api.Collection;

public class CollectionRunSummary(string trigger, DateTimeOffset startedAt)
{
    private int _requests, _slices, _ids, _matches, _players, _empty, _failed;

    public string Trigger { get; } = trigger;
    public DateTimeOffset StartedAt { get; } = startedAt;
    public DateTimeOffset? FinishedAt { get; internal set; }
    public string Outcome { get; internal set; } = "running";
    public int RequestBudget { get; internal set; }
    public int RequestsUsed => _requests;
    public int SlicesFetched => _slices;
    public int IdsDiscovered => _ids;
    public int MatchesSaved => _matches;
    public int PlayersSaved => _players;
    public int MatchesEmpty => _empty;
    public int BatchesFailed => _failed;

    internal void Request() => Interlocked.Increment(ref _requests);
    internal void Slice(int newIds) { Interlocked.Increment(ref _slices); Interlocked.Add(ref _ids, newIds); }
    internal void Batch(int matches, int players, int empty)
    {
        Interlocked.Add(ref _matches, matches);
        Interlocked.Add(ref _players, players);
        Interlocked.Add(ref _empty, empty);
    }
    internal void Failed() => Interlocked.Increment(ref _failed);
}

// One run: check usage with the server, refresh gods/items, find new match ids by queue and hour,
// then spend whatever is left on match details newest first
public sealed class MatchCollector(
    SmiteClient client,
    RequestBudget budget,
    MatchRepository matches,
    StaticDataRepository staticData,
    UsageRepository usage,
    IOptions<CollectionOptions> collectionOptions,
    IOptions<SmiteOptions> smiteOptions,
    TimeProvider time,
    ILogger<MatchCollector> log)
{
    private CollectionOptions Opt => collectionOptions.Value;

    public async Task<(int Gods, int Items)> RefreshStaticDataAsync(CancellationToken ct)
    {
        var gods = await client.GetGodsAsync(ct);
        var items = await client.GetItemsAsync(ct);
        var g = await staticData.UpsertGodsAsync(gods, ct);
        var i = await staticData.UpsertItemsAsync(items, ct);
        log.LogInformation("Refreshed {Gods} gods and {Items} items", g, i);
        return (g, i);
    }

    public async Task RunAsync(CollectionRunSummary summary, int? maxRequests, bool refreshStatic, DateTimeOffset deadline, CancellationToken ct)
    {
        var o = Opt;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var untilDeadline = deadline - time.GetUtcNow();
        if (untilDeadline <= TimeSpan.Zero)
        {
            summary.Outcome = "skipped: deadline already passed";
            summary.FinishedAt = time.GetUtcNow();
            return;
        }
        cts.CancelAfter(untilDeadline);
        var token = cts.Token;

        var run = new RunState(summary, cts, o.MaxConsecutiveFailures, log);
        var runId = await matches.StartRunAsync(summary.Trigger, CancellationToken.None);
        log.LogInformation("Collection run {RunId} ({Trigger}) started, deadline {Deadline:u}", runId, summary.Trigger, deadline);

        try
        {
            var used = await client.SyncUsageAsync(token);
            summary.Request();
            var snap = budget.Snapshot();
            var available = snap.Remaining - o.KeepInReserve;
            if (maxRequests is int cap) available = Math.Min(available, cap);
            summary.RequestBudget = Math.Max(0, available);
            run.Allow(available);
            log.LogInformation("Server says {Used}/{Limit} requests used today, this run may spend {Available}",
                used?.TotalRequestsToday, snap.Limit, available);

            if (available <= 0)
            {
                summary.Outcome = "nothing to do: no requests left today";
                return;
            }

            if (refreshStatic && run.Remaining >= 2 && run.TryTake() && run.TryTake()) // gods + items
                await RefreshStaticDataAsync(token);

            await DiscoverMatchIdsAsync(run, (int)(available * o.MaxDiscoveryShare), token);
            var drained = await FetchMatchDetailsAsync(run, token);
            summary.Outcome = drained ? "done: no pending matches left" : "done: run budget used";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            summary.Outcome = run.AbortReason ?? "stopped: reached the deadline before the daily reset";
        }
        catch (OperationCanceledException)
        {
            summary.Outcome = "stopped: app shutting down";
        }
        catch (RequestBudgetExhaustedException)
        {
            summary.Outcome = "done: daily request limit reached";
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Collection run {RunId} failed", runId);
            summary.Outcome = "failed: " + ex.Message;
        }
        finally
        {
            summary.FinishedAt = time.GetUtcNow();
            try
            {
                await usage.SaveAsync(budget.Snapshot(), CancellationToken.None);
                await matches.FinishRunAsync(runId, summary, CancellationToken.None);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Could not record the end of run {RunId}", runId);
            }
            log.LogInformation(
                "Collection run {RunId} finished: {Outcome}. requests={Requests} slices={Slices} newIds={Ids} matches={Matches} players={Players} empty={Empty} failedBatches={Failed}",
                runId, summary.Outcome, summary.RequestsUsed, summary.SlicesFetched, summary.IdsDiscovered,
                summary.MatchesSaved, summary.PlayersSaved, summary.MatchesEmpty, summary.BatchesFailed);
        }
    }

    private async Task DiscoverMatchIdsAsync(RunState run, int cap, CancellationToken ct)
    {
        var o = Opt;
        if (o.Queues.Length == 0 || cap <= 0) return;

        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var oldest = today.AddDays(-o.LookbackDays);
        var settle = TimeSpan.FromMinutes(o.SliceSettleMinutes);

        var todo = new List<(int Queue, DateOnly Date, int Hour)>();
        foreach (var queue in o.Queues)
        {
            var done = await matches.GetFetchedSlicesAsync(queue, DbTime.DateInt(oldest), ct);
            for (var d = today; d >= oldest; d = d.AddDays(-1))
                for (var h = 23; h >= 0; h--)
                {
                    var sliceEnd = new DateTimeOffset(d.ToDateTime(new TimeOnly(h, 0)), TimeSpan.Zero).AddHours(1);
                    if (sliceEnd + settle > now) continue;
                    if (done.Contains((DbTime.DateInt(d), h))) continue;
                    todo.Add((queue, d, h));
                }
        }

        // newest hours first so if we run low on requests we still get the fresh matches
        var slices = todo.OrderByDescending(s => s.Date).ThenByDescending(s => s.Hour).Take(cap).ToList();
        log.LogInformation("Discovering match ids: {Count} hour slices to fetch ({Missing} missing in total)", slices.Count, todo.Count);

        await Parallel.ForEachAsync(slices, ParallelOpts(ct), async (s, t) =>
        {
            if (!run.TryTake()) return;
            try
            {
                var entries = await client.GetMatchIdsByQueueAsync(s.Queue, s.Date, s.Hour.ToString(), Opt.KeepInReserve, t);
                var ids = entries.Where(e => e.Match > 0 && e.ActiveFlag == "n").Select(e => e.Match!.Value).Distinct().ToList();

                if (ids.Count == 0 && entries.FirstOrDefault()?.RetMsg is { } msg)
                {
                    // could be no matches or the server acting up, don't save the slice so the next run tries again
                    log.LogDebug("Queue {Queue} {Date} hour {Hour}: {Msg}", s.Queue, s.Date, s.Hour, msg);
                    run.Success();
                    return;
                }

                var added = await matches.SaveSliceAsync(s.Queue, s.Date, s.Hour, ids, t);
                run.Summary.Slice(added);
                run.Success();
            }
            catch (Exception ex) when (IsTransient(ex, t))
            {
                run.Failure($"getmatchidsbyqueue {s.Queue}/{s.Date:yyyyMMdd}/{s.Hour}", ex);
            }
        });
    }

    private async Task<bool> FetchMatchDetailsAsync(RunState run, CancellationToken ct)
    {
        var o = Opt;
        var batchSize = Math.Clamp(o.MatchesPerBatch, 1, 10);
        var runStart = time.GetUtcNow();
        var minDate = DbTime.DateInt(DateOnly.FromDateTime(runStart.UtcDateTime).AddDays(-o.MaxMatchAgeDays));

        while (run.Remaining > 0)
        {
            ct.ThrowIfCancellationRequested();
            var page = await matches.GetPendingAsync(minDate, o.MaxAttemptsPerMatch, runStart,
                Math.Min(run.Remaining, 50) * batchSize, ct);
            if (page.Count == 0) return true;

            await Parallel.ForEachAsync(page.Chunk(batchSize), ParallelOpts(ct), async (chunk, t) =>
            {
                if (!run.TryTake()) return;
                try
                {
                    var players = await client.GetMatchDetailsBatchAsync(chunk, Opt.KeepInReserve, t);
                    var parsed = MatchBatchParser.Parse(chunk, players);
                    if (parsed.IsError)
                    {
                        await matches.MarkErrorAsync(chunk, CancellationToken.None);
                        run.Failure("getmatchdetailsbatch", new SmiteApiException(parsed.Error!));
                        return;
                    }

                    var inserted = await matches.SaveBatchAsync(parsed.Rows, parsed.EmptyIds, CancellationToken.None);
                    run.Summary.Batch(parsed.Rows.Select(r => r.ID).Distinct().Count(), inserted, parsed.EmptyIds.Count);
                    run.Success();
                }
                catch (Exception ex) when (IsTransient(ex, t))
                {
                    await matches.MarkErrorAsync(chunk, CancellationToken.None);
                    run.Failure("getmatchdetailsbatch", ex);
                }
            });
        }
        return false;
    }

    private ParallelOptions ParallelOpts(CancellationToken ct) => new()
    {
        MaxDegreeOfParallelism = Math.Max(1, smiteOptions.Value.MaxConcurrentRequests),
        CancellationToken = ct,
    };

    private static bool IsTransient(Exception ex, CancellationToken ct) => ex switch
    {
        SmiteApiException or HttpRequestException or System.Text.Json.JsonException => true,
        TaskCanceledException when !ct.IsCancellationRequested => true, // http timeout
        _ => false,
    };

    private sealed class RunState(CollectionRunSummary summary, CancellationTokenSource cts, int maxFailures, ILogger log)
    {
        private int _remaining;
        private int _consecutiveFailures;

        public CollectionRunSummary Summary { get; } = summary;
        public string? AbortReason { get; private set; }
        public int Remaining => Volatile.Read(ref _remaining);

        public void Allow(int requests) => _remaining = Math.Max(0, requests);

        public bool TryTake()
        {
            while (true)
            {
                var current = Volatile.Read(ref _remaining);
                if (current <= 0) return false;
                if (Interlocked.CompareExchange(ref _remaining, current - 1, current) == current)
                {
                    Summary.Request();
                    return true;
                }
            }
        }

        public void Success() => Interlocked.Exchange(ref _consecutiveFailures, 0);

        public void Failure(string what, Exception ex)
        {
            Summary.Failed();
            var n = Interlocked.Increment(ref _consecutiveFailures);
            log.LogWarning("{What} failed ({N} in a row): {Message}", what, n, ex.Message);
            if (n >= maxFailures && AbortReason is null)
            {
                AbortReason = $"aborted: {n} failed calls in a row (last: {ex.Message})";
                cts.Cancel();
            }
        }
    }
}

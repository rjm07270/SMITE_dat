using Microsoft.Extensions.Options;
using SmiteData.Api.Smite;

namespace SmiteData.Api.Collection;

// only one run at a time, manual or scheduled
public sealed class CollectionRunner(
    IServiceProvider services,
    IOptions<SmiteOptions> smiteOptions,
    IOptions<CollectionOptions> collectionOptions,
    TimeProvider time)
{
    private int _running;

    public CollectionRunSummary? Current { get; private set; }
    public CollectionRunSummary? Last { get; internal set; }
    public DateTimeOffset? NextScheduledRun { get; internal set; }

    public DateTimeOffset DefaultDeadline() =>
        RequestBudget.NextReset(time.GetUtcNow(), smiteOptions.Value.ResetTime)
        - TimeSpan.FromMinutes(collectionOptions.Value.StopBeforeResetMinutes);

    // returns false and hands back the run that's already going if there is one
    public bool TryStart(string trigger, int? maxRequests, bool refreshStatic, DateTimeOffset deadline,
        CancellationToken ct, out Task<CollectionRunSummary> run)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            run = Task.FromResult(Current!);
            return false;
        }

        var summary = new CollectionRunSummary(trigger, time.GetUtcNow());
        Current = summary;
        // CancellationToken.None so the finally always runs and frees the lock
        run = Task.Run(async () =>
        {
            try
            {
                var collector = services.GetRequiredService<MatchCollector>();
                await collector.RunAsync(summary, maxRequests, refreshStatic, deadline, ct);
                return summary;
            }
            finally
            {
                Last = summary;
                Current = null;
                Volatile.Write(ref _running, 0);
            }
        }, CancellationToken.None);
        return true;
    }
}

// sleeps until RunAtUtc then burns the leftover requests until a couple min before the reset.
// if the app starts up inside the window it just goes right away
public sealed class CollectionScheduler(
    CollectionRunner runner,
    IOptions<CollectionOptions> collectionOptions,
    IOptions<SmiteOptions> smiteOptions,
    TimeProvider time,
    ILogger<CollectionScheduler> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = collectionOptions.Value;
        if (!options.Enabled)
        {
            log.LogInformation("Scheduled collection is disabled (Collection:Enabled = false)");
            return;
        }
        if (!smiteOptions.Value.HasCredentials)
        {
            log.LogWarning("Smite:DevId / Smite:AuthKey are not set, scheduled runs will fail until they are set");
        }

        var runAt = options.RunAtTime;
        var reset = smiteOptions.Value.ResetTime;
        var margin = TimeSpan.FromMinutes(options.StopBeforeResetMinutes);
        DateTimeOffset? lastWindowRun = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = time.GetUtcNow();
            var window = CollectionSchedule.Current(now, runAt, reset, margin);

            // outside the window, or already ran tonight
            if (!window.Contains(now) || lastWindowRun == window.Start)
            {
                var next = CollectionSchedule.Next(now, runAt, reset, margin);
                runner.NextScheduledRun = next.Start;
                log.LogInformation("Next collection run at {Start:u} (until {End:u})", next.Start, next.End);
                await Task.Delay(next.Start - now, time, stoppingToken);
                continue;
            }

            lastWindowRun = window.Start;
            runner.NextScheduledRun = CollectionSchedule.Next(now, runAt, reset, margin).Start;

            if (runner.TryStart("scheduled", null, options.RefreshStaticData, window.End, stoppingToken, out var run))
            {
                await run;
            }
            else
            {
                log.LogInformation("A manual run is already in progress, letting it use tonight's window");
                await run;
            }
        }
    }
}

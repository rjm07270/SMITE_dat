namespace SmiteData.Api.Collection;

public static class CollectionSchedule
{
    public record Window(DateTimeOffset Start, DateTimeOffset End)
    {
        public bool Contains(DateTimeOffset t) => t >= Start && t < End;
    }

    public static Window Current(DateTimeOffset now, TimeOnly runAt, TimeOnly reset, TimeSpan stopBeforeReset)
    {
        var utc = now.ToUniversalTime();
        var start = new DateTimeOffset(DateOnly.FromDateTime(utc.UtcDateTime).ToDateTime(runAt), TimeSpan.Zero);
        if (start > utc) start = start.AddDays(-1);
        return Build(start, reset, stopBeforeReset);
    }

    public static Window Next(DateTimeOffset now, TimeOnly runAt, TimeOnly reset, TimeSpan stopBeforeReset)
    {
        var current = Current(now, runAt, reset, stopBeforeReset);
        return Build(current.Start.AddDays(1), reset, stopBeforeReset);
    }

    private static Window Build(DateTimeOffset start, TimeOnly reset, TimeSpan stopBeforeReset)
    {
        // window ends at the next reset minus a couple minutes so we never run past it
        var resetAt = new DateTimeOffset(DateOnly.FromDateTime(start.UtcDateTime).ToDateTime(reset), TimeSpan.Zero);
        if (resetAt <= start) resetAt = resetAt.AddDays(1);
        return new Window(start, resetAt - stopBeforeReset);
    }
}

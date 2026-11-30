using Microsoft.Extensions.Options;

namespace SmiteData.Api.Smite;

public record BudgetSnapshot(DateOnly Day, int Used, int Limit, DateTimeOffset? LastServerSync, DateTimeOffset NextReset)
{
    public int Remaining => Math.Max(0, Limit - Used);
}

// keeps count of today's requests. The server number from getdataused always wins,
// in between we count here so the threads can't go over
public sealed class RequestBudget
{
    private readonly TimeProvider _time;
    private readonly TimeOnly _resetTime;
    private readonly Lock _lock = new();
    private DateOnly _day;
    private int _used;
    private int _limit;
    private DateTimeOffset? _lastSync;

    public RequestBudget(IOptions<SmiteOptions> options, TimeProvider time)
    {
        _time = time;
        _resetTime = options.Value.ResetTime;
        _limit = options.Value.DailyRequestLimit;
        _day = BudgetDay(_time.GetUtcNow(), _resetTime);
    }

    public static DateOnly BudgetDay(DateTimeOffset now, TimeOnly resetUtc) =>
        DateOnly.FromDateTime(now.UtcDateTime - resetUtc.ToTimeSpan());

    public static DateTimeOffset NextReset(DateTimeOffset now, TimeOnly resetUtc)
    {
        var day = BudgetDay(now, resetUtc).AddDays(1);
        return new DateTimeOffset(day.ToDateTime(resetUtc), TimeSpan.Zero);
    }

    public bool TryConsume(int keepInReserve = 0)
    {
        lock (_lock)
        {
            RollOver();
            if (_used + 1 + keepInReserve > _limit)
                return false;
            _used++;
            return true;
        }
    }

    public void Refund()
    {
        lock (_lock)
        {
            if (_used > 0) _used--;
        }
    }

    public void SyncFromServer(int usedToday, int limit)
    {
        lock (_lock)
        {
            RollOver();
            _used = usedToday;
            if (limit > 0) _limit = limit;
            _lastSync = _time.GetUtcNow();
        }
    }

    public void MarkExhausted()
    {
        lock (_lock)
        {
            RollOver();
            _used = _limit;
        }
    }

    public void Restore(DateOnly day, int used)
    {
        lock (_lock)
        {
            RollOver();
            if (day == _day && used > _used) _used = used;
        }
    }

    public BudgetSnapshot Snapshot()
    {
        lock (_lock)
        {
            RollOver();
            return new BudgetSnapshot(_day, _used, _limit, _lastSync, NextReset(_time.GetUtcNow(), _resetTime));
        }
    }

    private void RollOver()
    {
        var today = BudgetDay(_time.GetUtcNow(), _resetTime);
        if (today == _day) return;
        _day = today;
        _used = 0;
        _lastSync = null;
    }
}

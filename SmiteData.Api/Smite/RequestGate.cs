using Microsoft.Extensions.Options;

namespace SmiteData.Api.Smite;

// limits how many calls run at once and spaces them out so the threads don't hammer the API
public sealed class RequestGate
{
    private readonly SemaphoreSlim _concurrency;
    private readonly TimeSpan _spacing;
    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private DateTimeOffset _nextSlot = DateTimeOffset.MinValue;

    public RequestGate(IOptions<SmiteOptions> options, TimeProvider time)
        : this(options.Value.MaxConcurrentRequests, options.Value.MinDelayBetweenRequestsMs, time)
    {
    }

    public RequestGate(int maxConcurrent, int minDelayMs, TimeProvider time)
    {
        _concurrency = new SemaphoreSlim(Math.Max(1, maxConcurrent));
        _spacing = TimeSpan.FromMilliseconds(Math.Max(0, minDelayMs));
        _time = time;
    }

    public async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await _concurrency.WaitAsync(ct);
        try
        {
            TimeSpan wait;
            lock (_lock)
            {
                var now = _time.GetUtcNow();
                var slot = _nextSlot > now ? _nextSlot : now;
                _nextSlot = slot + _spacing;
                wait = slot - now;
            }
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, _time, ct);
            return new Releaser(_concurrency);
        }
        catch
        {
            _concurrency.Release();
            throw;
        }
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                semaphore.Release();
        }
    }
}

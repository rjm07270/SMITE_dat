using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SmiteData.Api.Smite;

public record SessionInfo(bool Active, DateTimeOffset? CreatedAt, DateTimeOffset? ExpiresAt, int CreatedThisProcess);

// one session shared by every thread. Only one thread makes a new one, the rest wait for it
public sealed class SmiteSessionManager(
    IHttpClientFactory httpFactory,
    IOptions<SmiteOptions> options,
    TimeProvider time,
    ILogger<SmiteSessionManager> log)
{
    public const string HttpClientName = "smite";

    private readonly SemaphoreSlim _createLock = new(1, 1);
    private readonly TimeSpan _lifetime = TimeSpan.FromMinutes(options.Value.SessionLifetimeMinutes);
    private volatile Session? _current;
    private int _created;

    private record Session(string Id, DateTimeOffset CreatedAt);

    public async Task<string> GetSessionIdAsync(CancellationToken ct)
    {
        if (TryGetValid(out var id)) return id;

        await _createLock.WaitAsync(ct);
        try
        {
            if (TryGetValid(out id)) return id;
            var session = await CreateAsync(ct);
            _current = session;
            return session.Id;
        }
        finally
        {
            _createLock.Release();
        }
    }

    public void Invalidate(string sessionId)
    {
        var current = _current;
        if (current?.Id == sessionId)
            Interlocked.CompareExchange(ref _current, null, current);
    }

    public SessionInfo Info()
    {
        var s = _current;
        return s is null
            ? new SessionInfo(false, null, null, _created)
            : new SessionInfo(time.GetUtcNow() < s.CreatedAt + _lifetime, s.CreatedAt, s.CreatedAt + _lifetime, _created);
    }

    private bool TryGetValid(out string id)
    {
        var s = _current;
        if (s is not null && time.GetUtcNow() < s.CreatedAt + _lifetime)
        {
            id = s.Id;
            return true;
        }
        id = "";
        return false;
    }

    private async Task<Session> CreateAsync(CancellationToken ct)
    {
        var o = options.Value;
        if (!o.HasCredentials)
            throw new SmiteApiException("Smite:DevId / Smite:AuthKey are not configured. See SmiteData.Api/README.md.");

        var now = time.GetUtcNow();
        var ts = SmiteSignature.Timestamp(now);
        var sig = SmiteSignature.Create(o.DevId, "createsession", o.AuthKey, ts);
        var http = httpFactory.CreateClient(HttpClientName);

        using var response = await http.GetAsync($"createsessionjson/{o.DevId}/{sig}/{ts}", ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new SmiteApiException($"createsession failed: HTTP {(int)response.StatusCode}", (int)response.StatusCode);

        var parsed = JsonSerializer.Deserialize<SessionResponse>(body, SmiteJson.Options);
        if (parsed?.RetMsg != "Approved" || string.IsNullOrEmpty(parsed.SessionId))
            throw new SmiteApiException($"createsession was not approved: {parsed?.RetMsg ?? body}");

        Interlocked.Increment(ref _created);
        log.LogInformation("Created SMITE API session (#{Count} this run)", _created);
        return new Session(parsed.SessionId, now);
    }
}

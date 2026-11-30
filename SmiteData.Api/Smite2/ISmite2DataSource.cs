namespace SmiteData.Api.Smite2;

// TODO this is the only thing to write when the smite2.live API is ready. Map their json into the
// Smite2 types and add it in Program.cs, nothing else has to change
public interface ISmite2DataSource
{
    string Name { get; }

    bool IsConfigured { get; }

    Task<IReadOnlyList<Smite2God>> GetGodsAsync(CancellationToken ct);

    Task<IReadOnlyList<Smite2Item>> GetItemsAsync(CancellationToken ct);

    // cursor is whatever they use to page (timestamp, token, last id). Null means start from the beginning
    Task<Smite2MatchPage> GetMatchIdsAsync(string? cursor, int max, CancellationToken ct);

    Task<IReadOnlyList<Smite2Match>> GetMatchesAsync(IReadOnlyList<string> matchIds, CancellationToken ct);
}

public sealed class UnconfiguredSmite2Source : ISmite2DataSource
{
    public string Name => "none";
    public bool IsConfigured => false;
    public Task<IReadOnlyList<Smite2God>> GetGodsAsync(CancellationToken ct) => throw new Smite2SourceNotConfiguredException();
    public Task<IReadOnlyList<Smite2Item>> GetItemsAsync(CancellationToken ct) => throw new Smite2SourceNotConfiguredException();
    public Task<Smite2MatchPage> GetMatchIdsAsync(string? cursor, int max, CancellationToken ct) => throw new Smite2SourceNotConfiguredException();
    public Task<IReadOnlyList<Smite2Match>> GetMatchesAsync(IReadOnlyList<string> matchIds, CancellationToken ct) => throw new Smite2SourceNotConfiguredException();
}

public class Smite2Options
{
    public const string Section = "Smite2";

    public string Source { get; set; } = "none";

    public int SyncIntervalMinutes { get; set; } = 0;

    public int MaxMatchesPerSync { get; set; } = 1000;

    public int PageSize { get; set; } = 100;
    public int MatchesPerRequest { get; set; } = 10;

    public int MaxConcurrentRequests { get; set; } = 2;
    public int MinDelayBetweenRequestsMs { get; set; } = 500;

    public bool RefreshStaticData { get; set; } = true;
}

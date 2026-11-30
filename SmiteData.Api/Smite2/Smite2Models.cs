namespace SmiteData.Api.Smite2;

// our own SMITE 2 types, whatever source we end up using gets mapped into these.
// ids are strings for now since I don't know what format their API uses yet

public record Smite2God(string Id, string Name, string? Role = null, string? ImageUrl = null);

public record Smite2Item(string Id, string Name, int? Cost = null, int? Tier = null, string? Category = null,
    string? ImageUrl = null);

public record Smite2MatchPlayer(
    int Team,
    string GodId,
    IReadOnlyList<string> ItemIds,
    IReadOnlyList<string>? RelicIds = null,
    bool? Won = null,
    string? PlayerName = null,
    int? Kills = null,
    int? Deaths = null,
    int? Assists = null);

public record Smite2Match(
    string MatchId,
    IReadOnlyList<Smite2MatchPlayer> Players,
    int? WinningTeam = null,
    string? Mode = null,
    DateTimeOffset? StartedAt = null,
    int? DurationSeconds = null,
    string? RawJson = null);

public record Smite2MatchPage(IReadOnlyList<string> MatchIds, string? NextCursor);

public sealed class Smite2SourceNotConfiguredException()
    : Exception("No SMITE 2 data source is configured yet (Smite2:Source = \"none\"). See SmiteData.Api/README.md.");

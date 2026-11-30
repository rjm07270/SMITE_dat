namespace SmiteData.Api;

public class SmiteOptions
{
    public const string Section = "Smite";

    public string BaseUrl { get; set; } = "https://api.smitegame.com/smiteapi.svc/";

    // put these in user secrets, NOT appsettings.json
    public string DevId { get; set; } = "";
    public string AuthKey { get; set; } = "";

    public int LanguageCode { get; set; } = 1;

    // gets overwritten with the real number from getdataused
    public int DailyRequestLimit { get; set; } = 7500;
    public string DailyResetUtc { get; set; } = "00:00";

    // sessions die after 15 min so renew a bit early
    public int SessionLifetimeMinutes { get; set; } = 14;

    // how many calls can be going at once and the gap between them, so we don't spam their servers
    public int MaxConcurrentRequests { get; set; } = 3;
    public int MinDelayBetweenRequestsMs { get; set; } = 250;

    public int RequestTimeoutSeconds { get; set; } = 90;

    public bool HasCredentials => !string.IsNullOrWhiteSpace(DevId) && !string.IsNullOrWhiteSpace(AuthKey);

    public TimeOnly ResetTime => TimeOnly.ParseExact(DailyResetUtc, "HH:mm");
}

public class DatabaseOptions
{
    public const string Section = "Database";

    // point this at D:\SMIT_DB\SMITE.db to use the old data
    public string Path { get; set; } = "db/SMITE.db";
}

public class CollectionOptions
{
    public const string Section = "Collection";

    public bool Enabled { get; set; } = true;

    // starts at this time (UTC) and uses up whatever requests are left before the reset
    public string RunAtUtc { get; set; } = "23:00";
    public int StopBeforeResetMinutes { get; set; } = 2;

    // always leave a few requests for the overlay / testing
    public int KeepInReserve { get; set; } = 50;

    // queue ids live in appsettings.json
    public int[] Queues { get; set; } = [];

    public int LookbackDays { get; set; } = 2;

    // wait this long after an hour ends before pulling its match ids so the games are done
    public int SliceSettleMinutes { get; set; } = 60;

    // Hi-Rez stops giving details for old matches so don't bother past this
    public int MaxMatchAgeDays { get; set; } = 30;

    // the guide says keep getmatchdetailsbatch at 5-10
    public int MatchesPerBatch { get; set; } = 10;

    public int MaxAttemptsPerMatch { get; set; } = 3;

    // most of the requests should go to match details, not finding ids
    public double MaxDiscoveryShare { get; set; } = 0.3;

    // stop the run if this many calls fail in a row (API down, bad keys etc)
    public int MaxConsecutiveFailures { get; set; } = 10;

    public bool RefreshStaticData { get; set; } = true;

    public TimeOnly RunAtTime => TimeOnly.ParseExact(RunAtUtc, "HH:mm");
}

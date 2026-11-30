using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmiteData.Api.Smite;

public static class SmiteJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}

public class SessionResponse
{
    [JsonPropertyName("ret_msg")] public string? RetMsg { get; set; }
    [JsonPropertyName("session_id")] public string? SessionId { get; set; }
    [JsonPropertyName("timestamp")] public string? Timestamp { get; set; }
}

public class DataUsed
{
    [JsonPropertyName("Active_Sessions")] public int ActiveSessions { get; set; }
    [JsonPropertyName("Concurrent_Sessions")] public int ConcurrentSessions { get; set; }
    [JsonPropertyName("Request_Limit_Daily")] public int RequestLimitDaily { get; set; }
    [JsonPropertyName("Session_Cap")] public int SessionCap { get; set; }
    [JsonPropertyName("Session_Time_Limit")] public int SessionTimeLimit { get; set; }
    [JsonPropertyName("Total_Requests_Today")] public int TotalRequestsToday { get; set; }
    [JsonPropertyName("Total_Sessions_Today")] public int TotalSessionsToday { get; set; }
    [JsonPropertyName("ret_msg")] public string? RetMsg { get; set; }
}

public class MatchIdEntry
{
    [JsonPropertyName("Active_Flag")] public string? ActiveFlag { get; set; }
    [JsonPropertyName("Match")] public long? Match { get; set; }
    [JsonPropertyName("ret_msg")] public string? RetMsg { get; set; }
}

public class MatchPlayerDetail
{
    public long? Match { get; set; }
    [JsonPropertyName("Account_Level")] public int? AccountLevel { get; set; }
    public long? ActivePlayerId { get; set; }
    public int? GodId { get; set; }
    public int? ItemId1 { get; set; }
    public int? ItemId2 { get; set; }
    public int? ItemId3 { get; set; }
    public int? ItemId4 { get; set; }
    public int? ItemId5 { get; set; }
    public int? ItemId6 { get; set; }
    public int? ActiveId1 { get; set; }
    public int? ActiveId2 { get; set; }
    public int? ActiveId3 { get; set; }
    public int? ActiveId4 { get; set; }
    public int? TaskForce { get; set; }
    [JsonPropertyName("Win_Status")] public string? WinStatus { get; set; }
    [JsonPropertyName("ret_msg")] public string? RetMsg { get; set; }
}

public class SmiteItem
{
    public string? ActiveFlag { get; set; }
    public int? ChildItemId { get; set; }
    public string? DeviceName { get; set; }
    public string? Glyph { get; set; }
    public int? IconId { get; set; }
    public int ItemId { get; set; }
    public int? ItemTier { get; set; }
    public int? Price { get; set; }
    public int? RootItemId { get; set; }
    public bool? StartingItem { get; set; }
    public string? Type { get; set; }
    [JsonPropertyName("itemIcon_URL")] public string? itemIcon_URL { get; set; }
    [JsonPropertyName("ret_msg")] public string? ret_msg { get; set; }
}

public class SmiteGod
{
    public int Id { get; set; }
    public string? Name { get; set; }
    [JsonPropertyName("godCard_URL")] public string? GodCardUrl { get; set; }
    [JsonPropertyName("ret_msg")] public string? RetMsg { get; set; }

    public string Slug()
    {
        if (!string.IsNullOrEmpty(GodCardUrl))
        {
            var file = GodCardUrl.Split('/')[^1];
            var dot = file.LastIndexOf('.');
            return dot > 0 ? file[..dot] : file;
        }
        return (Name ?? Id.ToString()).ToLowerInvariant().Replace(' ', '-').Replace("'", "");
    }
}

public sealed class SmiteApiException(string message, int? statusCode = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
}

public sealed class RequestBudgetExhaustedException() : Exception("Daily SMITE API request budget is used up.");

using System.Text.Json;
using Microsoft.Extensions.Options;
using SmiteData.Api.Data;

namespace SmiteData.Api.Smite;

public sealed class SmiteClient(
    IHttpClientFactory httpFactory,
    SmiteSessionManager sessions,
    RequestGate gate,
    RequestBudget budget,
    UsageRepository usage,
    IOptions<SmiteOptions> options,
    TimeProvider time,
    ILogger<SmiteClient> log)
{
    private int _sinceSave;

    public string Lang => options.Value.LanguageCode.ToString();

    public Task<JsonElement> PingAsync(CancellationToken ct) =>
        SendRawAsync("pingjson", ct);

    public async Task<DataUsed?> SyncUsageAsync(CancellationToken ct)
    {
        var root = await CallAsync("getdataused", [], keepInReserve: 0, ct);
        var data = root.Deserialize<List<DataUsed>>(SmiteJson.Options)?.FirstOrDefault();
        if (data is not null && data.RequestLimitDaily > 0)
        {
            budget.SyncFromServer(data.TotalRequestsToday, data.RequestLimitDaily);
            await SaveUsageAsync(ct);
        }
        return data;
    }

    public async Task<List<SmiteGod>> GetGodsAsync(CancellationToken ct) =>
        (await CallAsync("getgods", [Lang], 0, ct)).Deserialize<List<SmiteGod>>(SmiteJson.Options) ?? [];

    public async Task<List<SmiteItem>> GetItemsAsync(CancellationToken ct) =>
        (await CallAsync("getitems", [Lang], 0, ct)).Deserialize<List<SmiteItem>>(SmiteJson.Options) ?? [];

    public async Task<List<MatchIdEntry>> GetMatchIdsByQueueAsync(int queue, DateOnly date, string hour, int keepInReserve, CancellationToken ct) =>
        (await CallAsync("getmatchidsbyqueue", [queue.ToString(), date.ToString("yyyyMMdd"), hour], keepInReserve, ct))
            .Deserialize<List<MatchIdEntry>>(SmiteJson.Options) ?? [];

    public async Task<List<MatchPlayerDetail>> GetMatchDetailsBatchAsync(IReadOnlyCollection<long> matchIds, int keepInReserve, CancellationToken ct) =>
        (await CallAsync("getmatchdetailsbatch", [string.Join(',', matchIds)], keepInReserve, ct))
            .Deserialize<List<MatchPlayerDetail>>(SmiteJson.Options) ?? [];

    // every call goes through here. Checks the budget, grabs the session, waits its turn, signs it,
    // and if the session expired it makes a new one and tries once more
    public async Task<JsonElement> CallAsync(string method, IReadOnlyList<string> args, int keepInReserve, CancellationToken ct)
    {
        var o = options.Value;
        for (var attempt = 0; ; attempt++)
        {
            if (!budget.TryConsume(keepInReserve))
                throw new RequestBudgetExhaustedException();

            string sessionId;
            HttpResponseMessage response;
            try
            {
                sessionId = await sessions.GetSessionIdAsync(ct);
                using (await gate.EnterAsync(ct))
                {
                    var ts = SmiteSignature.Timestamp(time.GetUtcNow());
                    var sig = SmiteSignature.Create(o.DevId, method, o.AuthKey, ts);
                    var path = $"{method}json/{o.DevId}/{sig}/{sessionId}/{ts}";
                    if (args.Count > 0)
                        path += "/" + string.Join('/', args.Select(EscapeArg));

                    response = await httpFactory.CreateClient(SmiteSessionManager.HttpClientName).GetAsync(path, ct);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or SmiteApiException)
            {
                // never actually hit the server so give the request back
                budget.Refund();
                throw;
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                await CountAsync(ct);

                if (!response.IsSuccessStatusCode)
                    throw new SmiteApiException($"{method}: HTTP {(int)response.StatusCode} {Truncate(body)}", (int)response.StatusCode);

                JsonElement root;
                try
                {
                    root = JsonDocument.Parse(body).RootElement.Clone();
                }
                catch (JsonException)
                {
                    throw new SmiteApiException($"{method}: response was not JSON: {Truncate(body)}");
                }

                var retMsg = FirstRetMsg(root);
                if (retMsg is not null)
                {
                    if (retMsg.Contains("invalid session", StringComparison.OrdinalIgnoreCase) && attempt == 0)
                    {
                        log.LogInformation("Session rejected by API, creating a new one");
                        sessions.Invalidate(sessionId);
                        continue;
                    }
                    if (retMsg.Contains("request limit", StringComparison.OrdinalIgnoreCase))
                    {
                        budget.MarkExhausted();
                        await SaveUsageAsync(ct);
                        throw new RequestBudgetExhaustedException();
                    }
                    if (retMsg.Contains("invalid signature", StringComparison.OrdinalIgnoreCase)
                        || retMsg.Contains("timestamp", StringComparison.OrdinalIgnoreCase)
                        || retMsg.Contains("invalid session", StringComparison.OrdinalIgnoreCase))
                        throw new SmiteApiException($"{method}: {retMsg}");
                }
                return root;
            }
        }
    }

    private async Task<JsonElement> SendRawAsync(string path, CancellationToken ct)
    {
        using var response = await httpFactory.CreateClient(SmiteSessionManager.HttpClientName).GetAsync(path, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    internal static string? FirstRetMsg(JsonElement root)
    {
        var obj = root.ValueKind switch
        {
            JsonValueKind.Object => root,
            JsonValueKind.Array when root.GetArrayLength() > 0 => root[0],
            _ => default,
        };
        return obj.ValueKind == JsonValueKind.Object
               && obj.TryGetProperty("ret_msg", out var msg)
               && msg.ValueKind == JsonValueKind.String
            ? msg.GetString()
            : null;
    }

    private async Task CountAsync(CancellationToken ct)
    {
        // save the count every 25 requests
        if (Interlocked.Increment(ref _sinceSave) % 25 == 0)
            await SaveUsageAsync(ct);
    }

    private Task SaveUsageAsync(CancellationToken ct) => usage.SaveAsync(budget.Snapshot(), ct);

    internal static string EscapeArg(string arg) => Uri.EscapeDataString(arg).Replace("%2C", ",");

    private static string Truncate(string s) => s.Length <= 300 ? s : s[..300] + "...";
}

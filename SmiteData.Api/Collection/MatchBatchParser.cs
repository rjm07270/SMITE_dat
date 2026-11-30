using SmiteData.Api.Data;
using SmiteData.Api.Smite;

namespace SmiteData.Api.Collection;

public static class MatchBatchParser
{
    public record Result(List<MatchInfoRow> Rows, List<long> EmptyIds, string? Error)
    {
        public bool IsError => Error is not null;
    }

    public static Result Parse(IReadOnlyCollection<long> requested, IReadOnlyList<MatchPlayerDetail> players)
    {
        var wanted = requested.ToHashSet();
        var rows = new List<MatchInfoRow>();

        foreach (var p in players)
        {
            if (p.Match is not long match || !wanted.Contains(match)) continue;
            if (p.GodId is not > 0) continue;
            if (WinFlag(p.WinStatus) is not int win) continue;

            // keeping private players now (ActivePlayerId 0). Their gods and items are still real and the old
            // python code dropped them which left teams with less than 5 players
            rows.Add(new MatchInfoRow
            {
                ID = match,
                Account_Level = p.AccountLevel,
                ActivePlayerId = p.ActivePlayerId,
                GodId = p.GodId.Value,
                ItemId1 = p.ItemId1, ItemId2 = p.ItemId2, ItemId3 = p.ItemId3,
                ItemId4 = p.ItemId4, ItemId5 = p.ItemId5, ItemId6 = p.ItemId6,
                ActiveId1 = p.ActiveId1, ActiveId2 = p.ActiveId2, ActiveId3 = p.ActiveId3, ActiveId4 = p.ActiveId4,
                Win_Status = win,
            });
        }

        // if none of the rows even have a match id the API errored out (bad session etc) so don't mark
        // the ids as empty or we lose them
        if (rows.Count == 0 && players.Count > 0 && players.All(p => p.Match is null or 0))
            return new Result([], [], players[0].RetMsg ?? "response had no match rows");

        var found = rows.Select(r => r.ID).ToHashSet();
        return new Result(rows, requested.Where(id => !found.Contains(id)).Distinct().ToList(), null);
    }

    public static int? WinFlag(string? winStatus) => winStatus switch
    {
        "Winner" => 1,
        "Loser" => 0,
        _ => null,
    };
}

using System.Text.Json;
using Microsoft.Extensions.Options;
using SmiteData.Api;
using SmiteData.Api.Collection;
using SmiteData.Api.Smite;

namespace SmiteData.Tests;

public class SignatureTests
{
    [Fact]
    public void Matches_the_example_in_the_developer_guide()
    {
        // this is the example from the API guide pdf
        var sig = SmiteSignature.Create("1004", "createsession", "23DF3C7E9BD14D84BF892AD206B6755C", "20120927183145");
        Assert.Equal("8f53249be0922c94720834771ad43f0f", sig);
    }

    [Fact]
    public void Timestamp_is_utc_yyyyMMddHHmmss()
    {
        var t = new DateTimeOffset(2012, 9, 27, 13, 31, 45, TimeSpan.FromHours(-5));
        Assert.Equal("20120927183145", SmiteSignature.Timestamp(t));
    }
}

public class BudgetTests
{
    private static RequestBudget Make(int limit, TimeProvider time) =>
        new(Options.Create(new SmiteOptions { DailyRequestLimit = limit }), time);

    [Fact]
    public void Respects_the_reserve()
    {
        var b = Make(5, TimeProvider.System);
        Assert.True(b.TryConsume(keepInReserve: 2));
        Assert.True(b.TryConsume(keepInReserve: 2));
        Assert.True(b.TryConsume(keepInReserve: 2));
        Assert.False(b.TryConsume(keepInReserve: 2)); // would only leave 1
        Assert.True(b.TryConsume());
        Assert.True(b.TryConsume());
        Assert.False(b.TryConsume());
    }

    [Fact]
    public void Server_sync_overrides_local_count()
    {
        var b = Make(7500, TimeProvider.System);
        b.SyncFromServer(7000, 7500);
        Assert.Equal(500, b.Snapshot().Remaining);
    }

    [Fact]
    public void Next_reset_is_the_coming_midnight_utc()
    {
        var now = new DateTimeOffset(2026, 11, 11, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 11, 12, 0, 0, 0, TimeSpan.Zero), RequestBudget.NextReset(now, new TimeOnly(0, 0)));
        Assert.Equal(new DateOnly(2026, 11, 11), RequestBudget.BudgetDay(now, new TimeOnly(0, 0)));
    }
}

public class ScheduleTests
{
    private static readonly TimeOnly RunAt = new(23, 0);
    private static readonly TimeOnly Reset = new(0, 0);
    private static readonly TimeSpan Margin = TimeSpan.FromMinutes(2);
    private static DateTimeOffset Utc(int d, int h, int m) => new(2026, 11, d, h, m, 0, TimeSpan.Zero);

    [Fact]
    public void Before_run_time_waits_for_tonight()
    {
        var now = Utc(11, 20, 0);
        Assert.False(CollectionSchedule.Current(now, RunAt, Reset, Margin).Contains(now));
        var next = CollectionSchedule.Next(now, RunAt, Reset, Margin);
        Assert.Equal(Utc(11, 23, 0), next.Start);
        Assert.Equal(Utc(11, 23, 58), next.End);
    }

    [Fact]
    public void Starting_inside_the_window_runs_now_until_just_before_reset()
    {
        var now = Utc(11, 23, 20);
        var w = CollectionSchedule.Current(now, RunAt, Reset, Margin);
        Assert.True(w.Contains(now));
        Assert.Equal(Utc(11, 23, 58), w.End);
    }

    [Fact]
    public void After_reset_the_window_is_closed()
    {
        var now = Utc(12, 0, 30);
        Assert.False(CollectionSchedule.Current(now, RunAt, Reset, Margin).Contains(now));
        Assert.Equal(Utc(12, 23, 0), CollectionSchedule.Next(now, RunAt, Reset, Margin).Start);
    }
}

public class ParserTests
{
    private static MatchPlayerDetail P(long match, int god, string win, long playerId = 1) =>
        new() { Match = match, GodId = god, WinStatus = win, ActivePlayerId = playerId, ItemId1 = 100 };

    [Fact]
    public void Keeps_private_players_and_flags_missing_matches_as_empty()
    {
        var result = MatchBatchParser.Parse([1, 2], [P(1, 10, "Winner"), P(1, 11, "Loser", playerId: 0)]);
        Assert.False(result.IsError);
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal([1, 0], result.Rows.Select(r => r.Win_Status));
        Assert.Equal([2L], result.EmptyIds);
    }

    [Fact]
    public void Error_rows_are_not_treated_as_empty_matches()
    {
        var result = MatchBatchParser.Parse([1, 2], [new MatchPlayerDetail { RetMsg = "Invalid session id." }]);
        Assert.True(result.IsError);
        Assert.Empty(result.EmptyIds);
    }

    [Fact]
    public void Numeric_strings_from_the_api_deserialize()
    {
        var json = """[{"Match":"1342722749","GodId":1956,"Win_Status":"Winner","ActivePlayerId":"704744153","Account_Level":100,"ret_msg":null}]""";
        var rows = JsonSerializer.Deserialize<List<MatchPlayerDetail>>(json, SmiteJson.Options)!;
        Assert.Equal(1342722749L, rows[0].Match);
        Assert.Equal(704744153L, rows[0].ActivePlayerId);
    }

    [Fact]
    public void Finds_ret_msg_in_arrays_and_objects()
    {
        Assert.Equal("Invalid session id.", SmiteClient.FirstRetMsg(JsonDocument.Parse("""[{"ret_msg":"Invalid session id."}]""").RootElement));
        Assert.Null(SmiteClient.FirstRetMsg(JsonDocument.Parse("""[{"ret_msg":null,"Match":1}]""").RootElement));
        Assert.Null(SmiteClient.FirstRetMsg(JsonDocument.Parse("[]").RootElement));
    }
}

public class GodSlugTests
{
    [Fact]
    public void Uses_the_card_url_file_name_like_the_python_version()
    {
        var god = new SmiteGod { Id = 1, Name = "Ah Muzen Cab", GodCardUrl = "https://webcdn.hirezstudios.com/smite/god-cards/ah-muzen-cab.jpg" };
        Assert.Equal("ah-muzen-cab", god.Slug());
    }
}

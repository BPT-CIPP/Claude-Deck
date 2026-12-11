using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class UsageTests
{
    public UsageTests() => Box.Use();

    // Shape returned by /api/oauth/usage (claude.exe 2.1.281), trimmed.
    private static JsonNode Sample() => JsonNode.Parse("""
        {
          "five_hour": { "utilization": 29.0, "resets_at": "2026-09-24T17:50:00-04:00" },
          "seven_day": { "utilization": 53.0, "resets_at": "2026-09-26T07:00:00-04:00" },
          "limits": [
            { "kind": "session", "group": "session", "percent": 29, "severity": "normal", "resets_at": "2026-09-24T17:50:00-04:00", "scope": null, "is_active": false },
            { "kind": "weekly_all", "group": "weekly", "percent": 53, "severity": "normal", "resets_at": "2026-09-26T07:00:00-04:00", "scope": null, "is_active": true },
            { "kind": "weekly_model", "group": "weekly", "percent": 91, "severity": "warning", "resets_at": "2026-09-26T07:00:00-04:00", "scope": { "model": { "display_name": "Opus" } }, "is_active": false }
          ]
        }
        """)!;

    private static long Ms(string iso) => DateTimeOffset.Parse(iso).ToUnixTimeMilliseconds();

    [Fact]
    public void Normalizes_the_limits_list()
    {
        var limits = Usage.Normalize(Sample());
        Assert.Equal([("Session", 29, "normal"), ("Week", 53, "normal"), ("Week (Opus)", 91, "warning")], limits.Select(l => (l.Name, l.Percent, l.Severity)));
        Assert.Equal(Ms("2026-09-24T17:50:00-04:00"), limits[0].ResetsAt);
        Assert.True(limits[1].Active);
        Assert.Equal("This week, Opus", limits[2].Long);
    }

    [Fact]
    public void Falls_back_to_five_hour_and_seven_day_when_there_is_no_limits_list()
    {
        var json = new JsonObject
        {
            ["five_hour"] = Sample()["five_hour"]!.DeepClone(),
            ["seven_day"] = JsonNode.Parse("""{ "utilization": 100, "resets_at": null }"""),
        };
        var limits = Usage.Normalize(json);
        Assert.Equal([("Session", 29, "normal"), ("Week", 100, "critical")], limits.Select(l => (l.Name, l.Percent, l.Severity)));
        Assert.Null(limits[1].ResetsAt);
    }

    [Fact]
    public void Reads_with_the_token_and_keeps_the_last_reading_when_a_later_check_fails()
    {
        long t = 1000;
        var fail = false;
        var tokens = new List<string>();
        var monitor = new UsageMonitor(
            now: () => t,
            credentials: () => new Credentials("tok", 10_000_000),
            fetcher: token =>
            {
                tokens.Add(token);
                if (fail) throw new InvalidOperationException("offline");
                return Sample();
            });
        var seen = new List<UsageState>();
        monitor.Changed += seen.Add;

        var state = monitor.Refresh(force: true);
        Assert.Equal("ok", state.Status);
        Assert.Equal(3, state.Limits.Count);
        Assert.Equal(["tok"], tokens);

        t += 1000;
        monitor.Refresh();
        Assert.Single(tokens); // checks are spaced at least a minute apart unless forced

        fail = true;
        state = monitor.Refresh(force: true);
        Assert.Equal("stale", state.Status);
        Assert.Equal(3, state.Limits.Count); // last reading kept
        Assert.Contains("offline", state.Message);
        Assert.Equal(2, seen.Count);
        Assert.Same(state, monitor.State);
    }

    [Fact]
    public void An_expired_token_is_not_sent_and_no_sign_in_means_unavailable()
    {
        var called = false;
        var expired = new UsageMonitor(now: () => 5000, credentials: () => new Credentials("old", 4000), fetcher: _ =>
        {
            called = true;
            return Sample();
        });
        var state = expired.Refresh(force: true);
        Assert.False(called);
        Assert.Equal("unavailable", state.Status);
        Assert.Contains("expired", state.Message);

        var none = new UsageMonitor(credentials: () => null, fetcher: _ => throw new InvalidOperationException("should not be called"));
        state = none.Refresh(force: true);
        Assert.Equal("unavailable", state.Status);
        Assert.Contains("sign-in", state.Message);
    }

    [Fact]
    public void Reads_the_sign_in_from_Claude_Codes_credentials_file_and_leaves_the_file_as_it_was()
    {
        var file = Path.Combine(Box.ClaudeDir, ".credentials.json");
        const string text = """{"claudeAiOauth":{"accessToken":"sk-ant-oat-test","refreshToken":"r","expiresAt":1790000000000,"subscriptionType":"max"}}""";
        File.WriteAllText(file, text);
        var written = File.GetLastWriteTimeUtc(file);
        try
        {
            Assert.Equal(new Credentials("sk-ant-oat-test", 1790000000000, "max"), Usage.ReadCredentials());
            Assert.Equal(text, File.ReadAllText(file));
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
            File.WriteAllText(file, """{"claudeAiOauth":{"refreshToken":"r"}}""");
            Assert.Null(Usage.ReadCredentials()); // no access token: an API-key setup
            File.WriteAllText(file, "not json");
            Assert.Null(Usage.ReadCredentials());
        }
        finally
        {
            File.Delete(file);
        }
        Assert.Null(Usage.ReadCredentials());
    }
}

public class MostTokensTests
{
    private static readonly System.Globalization.CultureInfo En = System.Globalization.CultureInfo.InvariantCulture;
    private static long Utc(string iso) => DateTimeOffset.Parse(iso, En, System.Globalization.DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();

    private static UsageState State(params UsageLimit[] limits) => new("ok", limits, 0, null);
    private static UsageLimit Weekly(string name, string kind, string reset) => new(kind, name, name, 10, "normal", Utc(reset), false);

    [Fact]
    public void Starts_at_the_latest_weekly_reset_when_the_plan_gives_one()
    {
        // Monday 2026-12-07 14:00 is the reset that began this week; the next is a week on.
        var state = State(new UsageLimit("session", "Session", "5h", 5, "normal", Utc("2026-12-11T15:00:00Z"), false), Weekly("Week", "weekly_all", "2026-12-14T14:00:00Z"));
        var window = MostTokens.Window(state, Utc("2026-12-11T10:00:00Z"), En, TimeZoneInfo.Utc);
        Assert.True(window.FromReset);
        Assert.Equal(Utc("2026-12-07T14:00:00Z"), window.Since);
        Assert.Equal("Since Mon 14:00", window.Caption);
    }

    [Fact]
    public void Steps_a_week_at_a_time_from_a_reading_that_is_out_of_date()
    {
        var state = State(Weekly("Week", "weekly_all", "2026-11-30T14:00:00Z"));
        var window = MostTokens.Window(state, Utc("2026-12-11T10:00:00Z"), En, TimeZoneInfo.Utc);
        Assert.Equal(Utc("2026-12-07T14:00:00Z"), window.Since);
        Assert.True(window.FromReset);
    }

    [Fact]
    public void Prefers_the_all_models_weekly_limit_and_shows_the_time_where_the_person_is()
    {
        var state = State(Weekly("Week (Opus)", "weekly_model", "2026-12-12T09:00:00Z"), Weekly("Week", "weekly_all", "2026-12-14T14:00:00Z"));
        var zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(-5), "test", "test");
        var window = MostTokens.Window(state, Utc("2026-12-11T10:00:00Z"), En, zone);
        Assert.Equal(Utc("2026-12-07T14:00:00Z"), window.Since);
        Assert.Equal("Since Mon 09:00", window.Caption);
        Assert.Equal(Utc("2026-12-05T09:00:00Z"), MostTokens.Window(State(Weekly("Week (Opus)", "weekly_model", "2026-12-12T09:00:00Z")), Utc("2026-12-11T10:00:00Z"), En, zone).Since);
    }

    [Fact]
    public void Falls_back_to_the_last_seven_days_without_a_weekly_reset()
    {
        var now = Utc("2026-12-11T10:00:00Z");
        var week = 7L * 24 * 3600 * 1000;
        foreach (var state in new[]
        {
            new UsageState("loading", [], null, null),
            State(new UsageLimit("session", "Session", "5h", 5, "normal", Utc("2026-12-11T15:00:00Z"), false)),
            State(new UsageLimit("weekly_all", "Week", "Week", 5, "normal", null, false)),
            // A reset more than a week away can't be the end of the week that is running.
            State(Weekly("Week", "weekly_all", "2026-12-25T14:00:00Z")),
        })
        {
            var window = MostTokens.Window(state, now, En, TimeZoneInfo.Utc);
            Assert.False(window.FromReset);
            Assert.Equal(now - week, window.Since);
            Assert.Equal("Last 7 days", window.Caption);
        }
    }

    private static (Conversation, long) Used(string id, string? title, string? cwd, long tokens) =>
        (new Conversation { SessionId = id, CustomTitle = title, Cwd = cwd }, tokens);

    private static List<TokenRow> Sample() => MostTokens.Rows(
    [
        Used("a", "Fix the VPN", @"C:\clients\Contoso\", 900),
        Used("b", "Audit GPOs", @"C:\clients\Fabrikam", 500),
        Used("c", null, @"D:\work\contoso", 300),
        Used("d", "Scratch", null, 10),
    ]);

    [Fact]
    public void Rows_carry_the_title_the_folder_name_and_the_tokens_in_the_order_given()
    {
        var rows = Sample();
        Assert.Equal(["a", "b", "c", "d"], rows.Select(r => r.SessionId));
        Assert.Equal(["Contoso", "Fabrikam", "contoso", ""], rows.Select(r => r.Folder));
        Assert.Equal("Untitled conversation", rows[2].Title);
        Assert.Equal(900, rows[0].Tokens);
    }

    [Fact]
    public void Lists_each_folder_name_once_for_the_filter()
    {
        Assert.Equal(["Contoso", "Fabrikam"], MostTokens.Folders(Sample()));
    }

    [Fact]
    public void Filters_by_words_in_the_title_or_folder_and_by_folder()
    {
        var rows = Sample();
        Assert.Equal(4, MostTokens.Filter(rows, null, null).Count);
        Assert.Equal(["a"], MostTokens.Filter(rows, "vpn", null).Select(r => r.SessionId));
        Assert.Equal(["a", "c"], MostTokens.Filter(rows, "contoso", null).Select(r => r.SessionId));
        Assert.Equal(["a", "c"], MostTokens.Filter(rows, null, "CONTOSO").Select(r => r.SessionId));
        Assert.Equal(["a"], MostTokens.Filter(rows, "fix", "Contoso").Select(r => r.SessionId));
        Assert.Empty(MostTokens.Filter(rows, "audit", "Contoso"));
    }
}

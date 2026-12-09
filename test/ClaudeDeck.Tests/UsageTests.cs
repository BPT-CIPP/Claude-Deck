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

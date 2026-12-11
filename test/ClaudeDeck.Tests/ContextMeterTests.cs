using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class ContextMeterTests
{
    private static ModelInfo Entry(string value, string resolved, string name = "Model") => new(value, resolved, name, "");

    [Fact]
    public void The_launched_model_is_read_from_the_command_line()
    {
        Assert.Equal("opus[1m]", ContextMeter.LaunchedModel("claude --model opus[1m] --session-id 1234"));
        Assert.Equal("claude-fable-5-1[1m]", ContextMeter.LaunchedModel("claude --model \"claude-fable-5-1[1m]\" --effort high"));
        Assert.Equal("sonnet", ContextMeter.LaunchedModel("claude --model=sonnet"));
        Assert.Null(ContextMeter.LaunchedModel("claude --session-id 1234"));
        Assert.Null(ContextMeter.LaunchedModel(""));
        Assert.Null(ContextMeter.LaunchedModel(null));
    }

    [Fact]
    public void A_one_million_variant_in_the_launch_or_the_model_gives_the_one_million_window()
    {
        Assert.Equal(1_000_000, ContextMeter.WindowFor("opus[1m]", "claude-opus-5-5", [], 5000));
        Assert.Equal(1_000_000, ContextMeter.WindowFor(null, "claude-fable-5-1[1m]", [], 5000));
    }

    [Fact]
    public void The_list_Claude_Code_offers_decides_when_every_entry_for_the_model_is_a_1M_variant()
    {
        var only1M = new[] { Entry("claude-fable-5-1[1m]", "claude-fable-5-1", "Fable 5.1 (1M context)") };
        Assert.Equal(1_000_000, ContextMeter.WindowFor(null, "claude-fable-5-1", only1M, 1000));

        var both = new[] { Entry("opus", "claude-opus-5-5", "Opus 5.5"), Entry("opus[1m]", "claude-opus-5-5", "Opus 5.5 (1M context)") };
        Assert.Null(ContextMeter.WindowFor(null, "claude-opus-5-5", both, 1000)); // which variant it is can't be told
    }

    [Fact]
    public void A_context_larger_than_the_standard_window_shows_the_session_has_the_larger_one()
    {
        Assert.Equal(1_000_000, ContextMeter.WindowFor("opus", "claude-opus-5-5", [], 300_000));
        Assert.Null(ContextMeter.WindowFor("opus", "claude-opus-5-5", [], ContextMeter.StandardWindow));
    }

    [Fact]
    public void An_alias_alone_or_no_model_leaves_the_window_unknown()
    {
        Assert.Null(ContextMeter.WindowFor("opus", "claude-opus-5-5", [], 1000));
        Assert.Null(ContextMeter.WindowFor(null, null, [], null));
        Assert.Null(ContextMeter.WindowFor(null, "claude-unknown-1", [Entry("sonnet", "claude-sonnet-5-5")], 10));
    }

    [Fact]
    public void Percent_rounds_to_whole_numbers_and_holds_to_0_through_100()
    {
        Assert.Equal(12, ContextMeter.Percent(124_000, 1_000_000));
        Assert.Equal(70, ContextMeter.Percent(139_500, 200_000)); // 69.75 rounds up
        Assert.Equal(0, ContextMeter.Percent(0, 1_000_000));
        Assert.Equal(100, ContextMeter.Percent(1_200_000, 1_000_000));
        Assert.Equal(0, ContextMeter.Percent(5, 0));
    }

    [Fact]
    public void The_bar_is_amber_from_70_and_red_from_90()
    {
        Assert.Equal(["ok", "ok", "warn", "warn", "danger", "danger"], new[] { 0, 69, 70, 89, 90, 100 }.Select(ContextMeter.Level));
    }

    [Fact]
    public void Compact_shows_from_70_percent_while_idle()
    {
        Assert.True(ContextMeter.ShowCompact(70, idle: true));
        Assert.True(ContextMeter.ShowCompact(100, idle: true));
        Assert.False(ContextMeter.ShowCompact(69, idle: true));
        Assert.False(ContextMeter.ShowCompact(95, idle: false));
        Assert.False(ContextMeter.ShowCompact(null, idle: true));
    }

    [Fact]
    public void The_reading_is_written_as_count_window_and_percent()
    {
        Assert.Equal("124k / 1M (12%)", ContextMeter.Describe(124_000, 1_000_000));
        Assert.Equal("150k / 200k (75%)", ContextMeter.Describe(150_000, 200_000));
        Assert.Equal("124k", ContextMeter.Describe(124_000, null));
        Assert.Equal("950", ContextMeter.Count(950));
        Assert.Equal("12.4k", ContextMeter.Count(12_400));
        Assert.Equal("1.5M", ContextMeter.Count(1_500_000));
    }

    [Fact]
    public void The_token_breakdown_adds_up_to_the_total()
    {
        var all = new Tokens { Input = 100, Output = 50, CacheRead = 1000, CacheWrite = 200 };
        var sub = new Tokens { Input = 10, Output = 5, CacheRead = 300, CacheWrite = 20 };
        var rows = TokenBreakdown.Rows(all, sub);
        Assert.Equal(["Input", "Output", "Cache read", "Cache write", "Subagents", "Total"], rows.Select(r => r.Label));
        Assert.Equal([90L, 45, 700, 180, 335, 1350], rows.Select(r => r.Count));
        Assert.Equal(all.Total, rows[^1].Count);
        Assert.Equal(all.Total, rows.Where(r => !r.IsTotal).Sum(r => r.Count));
        Assert.True(rows[^1].IsTotal);
    }

    [Fact]
    public void The_token_breakdown_without_subagents_puts_everything_on_the_main_rows()
    {
        var rows = TokenBreakdown.Rows(new Tokens { Input = 1, Output = 2, CacheRead = 3, CacheWrite = 4 }, null);
        Assert.Equal([1L, 2, 3, 4, 0, 10], rows.Select(r => r.Count));
    }

    [Fact]
    public void The_token_breakdown_never_shows_a_negative_count()
    {
        var rows = TokenBreakdown.Rows(new Tokens { Input = 5 }, new Tokens { Input = 50 });
        Assert.All(rows, r => Assert.True(r.Count >= 0));
        Assert.Equal(5, rows[^1].Count);
    }
}

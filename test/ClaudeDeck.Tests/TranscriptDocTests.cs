using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class TranscriptDocTests
{
    private static TranscriptDoc Doc() => new(
    [
        new TranscriptItem("user", "Why does the Billing check fail?"),
        new TranscriptItem("assistant", "## Cause\n\nThe **billing** guard reads `ANTHROPIC_API_KEY`.\n\n| Key | Meaning |\n|--|--|\n| billing | blocks |"),
        new TranscriptItem("tool", Name: "Read", Detail: "src/Billing.cs"),
        new TranscriptItem("assistant", "Fixed."),
    ]);

    [Fact]
    public void Entries_keep_their_order_and_index()
    {
        var doc = Doc();
        Assert.Equal([0, 1, 2, 3], doc.Entries.Select(e => e.Index));
        Assert.Equal(["user", "assistant", "tool", "assistant"], doc.Entries.Select(e => e.Kind));
    }

    [Fact]
    public void Units_are_a_prompts_text_Claudes_parts_and_a_tool_line()
    {
        var doc = Doc();
        Assert.Equal(["Why does the Billing check fail?"], doc.Entries[0].Units);
        Assert.Equal(["Cause", "The billing guard reads ANTHROPIC_API_KEY.", "Key", "Meaning", "billing", "blocks"], doc.Entries[1].Units);
        Assert.Equal(["Read src/Billing.cs"], doc.Entries[2].Units);
        Assert.Equal("Read", new TranscriptEntry(new TranscriptItem("tool", Name: "Read", Detail: ""), 0).ToolHeader);
    }

    [Fact]
    public void Find_ignores_case_and_reports_each_place()
    {
        var found = Doc().Find("billing");
        Assert.Equal(
        [
            new TranscriptMatch(0, 0, 13, 7),
            new TranscriptMatch(1, 1, 4, 7),
            new TranscriptMatch(1, 4, 0, 7),
            new TranscriptMatch(2, 0, 9, 7),
        ], found);
    }

    [Fact]
    public void Find_counts_matches_that_touch_but_not_ones_that_overlap()
    {
        var doc = new TranscriptDoc([new TranscriptItem("user", "aaaa")]);
        Assert.Equal(2, doc.Find("aa").Count);
        Assert.Equal([new TranscriptMatch(0, 0, 0, 2), new TranscriptMatch(0, 0, 2, 2)], doc.Find("AA"));
    }

    [Fact]
    public void An_empty_query_or_no_hit_finds_nothing()
    {
        Assert.Empty(Doc().Find(""));
        Assert.Empty(Doc().Find(null));
        Assert.Empty(Doc().Find("zzz"));
        Assert.Empty(new TranscriptDoc([]).Find("a"));
    }

    [Fact]
    public void Find_stops_at_the_most_it_reports()
    {
        var doc = new TranscriptDoc([new TranscriptItem("user", new string('a', TranscriptDoc.MaxMatches + 100))]);
        Assert.Equal(TranscriptDoc.MaxMatches, doc.Find("a").Count);
    }

    [Fact]
    public void Markup_is_not_searched_only_what_is_shown()
    {
        Assert.Empty(Doc().Find("**"));
        Assert.Empty(Doc().Find("`"));
        Assert.Single(Doc().Find("ANTHROPIC_API_KEY"));
    }
}

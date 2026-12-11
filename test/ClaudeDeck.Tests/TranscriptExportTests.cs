using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class TranscriptExportTests
{
    private static readonly long At = new DateTimeOffset(2026, 12, 11, 14, 3, 9, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static List<TranscriptItem> Items() =>
    [
        new("user", "Fix the build", 2, Ts: At),
        new("assistant", "Looking now.", Ts: At + 1000),
        new("tool", Name: "Read", Detail: "src/Billing.cs"),
        new("tool", Name: "Bash", Detail: "echo `date`"),
        new("assistant", "Done.\n\n- one\n- two", Ts: At + 60000),
    ];

    [Fact]
    public void Markdown_has_a_title_headings_times_and_tool_lines()
    {
        var text = TranscriptExport.ToMarkdown("Build fix", Items(), TimeZoneInfo.Utc);
        Assert.Equal(
            "# Build fix\n\n## You\n\n_2026-12-11 14:03:09_\n\nFix the build\n\n[2 images]\n\n## Claude\n\n_2026-12-11 14:03:10_\n\nLooking now.\n\n"
            + "- **Read** `src/Billing.cs`\n- **Bash** `` echo `date` ``\n\n## Claude\n\n_2026-12-11 14:04:09_\n\nDone.\n\n- one\n- two\n",
            text);
    }

    [Fact]
    public void Plain_text_has_a_title_names_times_and_indented_tool_lines()
    {
        var text = TranscriptExport.ToPlainText("Build fix", Items(), TimeZoneInfo.Utc);
        Assert.Equal(
            "Build fix\n\nYou  2026-12-11 14:03:09\nFix the build\n\n[2 images]\n\nClaude  2026-12-11 14:03:10\nLooking now.\n\n"
            + "  Read src/Billing.cs\n  Bash echo `date`\n\nClaude  2026-12-11 14:04:09\nDone.\n\n- one\n- two\n",
            text);
    }

    [Fact]
    public void A_message_without_a_time_has_no_time_line()
    {
        var text = TranscriptExport.ToPlainText("t", [new TranscriptItem("user", "hi")]);
        Assert.Equal("t\n\nYou\nhi\n", text);
        Assert.Equal("# t\n\n## You\n\nhi\n", TranscriptExport.ToMarkdown("t", [new TranscriptItem("user", "hi")]));
    }

    [Fact]
    public void An_empty_conversation_is_only_its_title()
    {
        Assert.Equal("# Conversation\n", TranscriptExport.ToMarkdown(null, []));
        Assert.Equal("Conversation\n", TranscriptExport.ToPlainText("  ", []));
    }

    [Fact]
    public void A_title_with_line_breaks_stays_on_one_line()
    {
        Assert.StartsWith("# Two lines\n", TranscriptExport.ToMarkdown("Two\nlines", []));
    }

    [Fact]
    public void LastReply_is_the_newest_text_from_Claude()
    {
        Assert.Equal("Done.\n\n- one\n- two", TranscriptExport.LastReply(Items()));
        Assert.Equal("Looking now.", TranscriptExport.LastReply(Items().Take(3)));
    }

    [Fact]
    public void LastReply_is_null_when_Claude_has_not_replied()
    {
        Assert.Null(TranscriptExport.LastReply([]));
        Assert.Null(TranscriptExport.LastReply([new TranscriptItem("user", "hi"), new TranscriptItem("tool", Name: "Read")]));
        Assert.Null(TranscriptExport.LastReply([new TranscriptItem("assistant", "  ")]));
    }

    [Theory]
    [InlineData("Fix the build", "Fix the build")]
    [InlineData("a/b\\c:d*e?f\"g<h>i|j", "a b c d e f g h i j")]
    [InlineData("  ..name..  ", "name")]
    [InlineData("", "Conversation")]
    [InlineData(null, "Conversation")]
    [InlineData("???", "Conversation")]
    [InlineData("con", "con_")]
    [InlineData("line\nbreak\ttab", "line break tab")]
    public void FileName_is_a_name_Windows_accepts(string? title, string expected) => Assert.Equal(expected, TranscriptExport.FileName(title));

    [Fact]
    public void FileName_is_at_most_80_characters()
    {
        Assert.Equal(80, TranscriptExport.FileName(new string('x', 200)).Length);
    }

    [Fact]
    public void A_reply_left_inside_a_code_fence_is_closed_so_later_turns_stay_outside_it()
    {
        var text = TranscriptExport.ToMarkdown("t", [new TranscriptItem("assistant", "Here:\n```powershell\nGet-Item"), new TranscriptItem("user", "next")]);
        Assert.Equal("# t\n\n## Claude\n\nHere:\n```powershell\nGet-Item\n```\n\n## You\n\nnext\n", text);
        // A fence that was closed, and a longer fence holding a shorter one, are left as they are.
        var closed = "```\ncode\n```";
        var nested = "````md\n```\ninner\n```\n````";
        Assert.Equal($"# t\n\n## Claude\n\n{closed}\n", TranscriptExport.ToMarkdown("t", [new TranscriptItem("assistant", closed)]));
        Assert.Equal($"# t\n\n## Claude\n\n{nested}\n", TranscriptExport.ToMarkdown("t", [new TranscriptItem("assistant", nested)]));
    }
}

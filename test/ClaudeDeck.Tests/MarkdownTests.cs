using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class MarkdownTests
{
    private static string Text(IEnumerable<MdSpan> spans) => Markdown.PlainText(spans);

    [Fact]
    public void Nothing_to_parse_gives_no_blocks()
    {
        Assert.Empty(Markdown.Parse(null));
        Assert.Empty(Markdown.Parse(""));
        Assert.Empty(Markdown.Parse("  \n\n  "));
    }

    [Fact]
    public void Headings_have_their_level_and_text()
    {
        var blocks = Markdown.Parse("# One\n## Two ##\n###### Six\n#hashtag");
        Assert.Equal(1, Assert.IsType<MdHeading>(blocks[0]).Level);
        Assert.Equal("Two", Text(Assert.IsType<MdHeading>(blocks[1]).Spans));
        Assert.Equal(6, Assert.IsType<MdHeading>(blocks[2]).Level);
        Assert.Equal("#hashtag", Text(Assert.IsType<MdParagraph>(blocks[3]).Spans));
    }

    [Fact]
    public void Paragraphs_split_at_blank_lines_and_keep_soft_breaks()
    {
        var blocks = Markdown.Parse("first line\nsecond line\n\nnext");
        Assert.Equal(2, blocks.Count);
        Assert.Equal("first line\nsecond line", Text(Assert.IsType<MdParagraph>(blocks[0]).Spans));
        Assert.Equal("next", Text(Assert.IsType<MdParagraph>(blocks[1]).Spans));
    }

    [Fact]
    public void Inline_marks_make_spans()
    {
        var spans = Markdown.Inline("a **bold** and *italic* and ***both*** and ~~gone~~ and `code`");
        Assert.Equal("a bold and italic and both and gone and code", Text(spans));
        Assert.Contains(spans, s => s is { Text: "bold", Bold: true, Italic: false });
        Assert.Contains(spans, s => s is { Text: "italic", Italic: true, Bold: false });
        Assert.Contains(spans, s => s is { Text: "both", Bold: true, Italic: true });
        Assert.Contains(spans, s => s is { Text: "gone", Strike: true });
        Assert.Contains(spans, s => s is { Text: "code", Code: true });
    }

    [Fact]
    public void Marks_without_a_partner_stay_as_text()
    {
        Assert.Equal("2 * 3 * 4", Text(Markdown.Inline("2 * 3 * 4")));
        Assert.Equal("snake_case_name stays", Text(Markdown.Inline("snake_case_name stays")));
        Assert.All(Markdown.Inline("snake_case_name"), s => Assert.False(s.Italic));
        Assert.Equal("**open", Text(Markdown.Inline("**open")));
        Assert.Equal("a `b", Text(Markdown.Inline("a `b")));
    }

    [Fact]
    public void Inline_code_keeps_its_marks_and_nests_in_emphasis()
    {
        var spans = Markdown.Inline("run `a *b* c` now **and `x` too**");
        Assert.Contains(spans, s => s is { Text: "a *b* c", Code: true, Italic: false });
        Assert.Contains(spans, s => s is { Text: "x", Code: true, Bold: true });
        Assert.Contains(spans, s => s is { Text: " too", Bold: true });
    }

    [Fact]
    public void Links_carry_their_address_and_images_become_their_label()
    {
        var spans = Markdown.Inline("see [the docs](https://example.com/a_b \"title\") or <https://example.org/x> ![chart](x.png) and [a](b)(c)");
        Assert.Contains(spans, s => s is { Text: "the docs", Href: "https://example.com/a_b" });
        Assert.Contains(spans, s => s is { Text: "https://example.org/x", Href: "https://example.org/x" });
        Assert.Equal("see the docs or https://example.org/x chart and a(c)", Text(spans));
    }

    [Fact]
    public void Escapes_and_entities_are_decoded()
    {
        Assert.Equal("*not italic* & <tag>", Text(Markdown.Inline("\\*not italic\\* &amp; &lt;tag&gt;")));
    }

    [Fact]
    public void Fenced_code_keeps_its_text_and_language()
    {
        var blocks = Markdown.Parse("before\n```powershell\nGet-Date\n\n# not a heading\n```\nafter");
        Assert.Equal(3, blocks.Count);
        var code = Assert.IsType<MdCode>(blocks[1]);
        Assert.Equal("powershell", code.Language);
        Assert.Equal("Get-Date\n\n# not a heading", code.Text);
    }

    [Fact]
    public void An_unclosed_fence_runs_to_the_end_and_a_tilde_fence_works()
    {
        var open = Assert.IsType<MdCode>(Assert.Single(Markdown.Parse("```\nline 1\nline 2")));
        Assert.Null(open.Language);
        Assert.Equal("line 1\nline 2", open.Text);
        Assert.Equal("a ``` b", Assert.IsType<MdCode>(Assert.Single(Markdown.Parse("~~~\na ``` b\n~~~"))).Text);
    }

    [Fact]
    public void Bullet_and_numbered_lists_nest()
    {
        var blocks = Markdown.Parse("- one\n- two\n  - inner a\n  - inner b\n- three\n\n1. first\n2. second");
        var bullets = Assert.IsType<MdList>(blocks[0]);
        Assert.False(bullets.Ordered);
        Assert.Equal(3, bullets.Items.Count);
        var two = bullets.Items[1].Blocks;
        Assert.Equal("two", Text(Assert.IsType<MdParagraph>(two[0]).Spans));
        Assert.Equal(2, Assert.IsType<MdList>(two[1]).Items.Count);
        var numbers = Assert.IsType<MdList>(blocks[1]);
        Assert.True(numbers.Ordered);
        Assert.Equal(1, numbers.Start);
        Assert.Equal(2, numbers.Items.Count);
    }

    [Fact]
    public void A_numbered_list_starts_at_its_first_number_and_a_nested_bullet_may_be_indented_by_two()
    {
        var list = Assert.IsType<MdList>(Markdown.Parse("3. three\n  - nested\n4. four")[0]);
        Assert.Equal(3, list.Start);
        Assert.Equal(2, list.Items.Count);
        Assert.IsType<MdList>(list.Items[0].Blocks[1]);
    }

    [Fact]
    public void A_list_item_holds_a_code_block_and_a_list_may_follow_a_line_of_text()
    {
        var blocks = Markdown.Parse("Steps:\n1. Run this:\n   ```bash\n   dir\n   ```\n2. Done");
        Assert.Equal(2, blocks.Count);
        var list = Assert.IsType<MdList>(blocks[1]);
        Assert.Equal(2, list.Items.Count);
        Assert.Equal("dir", Assert.IsType<MdCode>(list.Items[0].Blocks[1]).Text);
    }

    [Fact]
    public void A_blank_line_between_items_keeps_one_list()
    {
        var list = Assert.IsType<MdList>(Assert.Single(Markdown.Parse("- a\n\n- b\n\n- c")));
        Assert.Equal(3, list.Items.Count);
    }

    [Fact]
    public void Task_items_know_if_they_are_done()
    {
        var list = Assert.IsType<MdList>(Markdown.Parse("- [x] shipped\n- [ ] pending\n- plain")[0]);
        Assert.Equal([true, false, null], list.Items.Select(i => i.Checked));
        Assert.Equal("shipped", Text(Assert.IsType<MdParagraph>(list.Items[0].Blocks[0]).Spans));
    }

    [Fact]
    public void A_bold_line_or_a_dash_in_the_middle_of_text_is_not_a_list()
    {
        Assert.IsType<MdParagraph>(Assert.Single(Markdown.Parse("**Note:** something")));
        Assert.IsType<MdParagraph>(Assert.Single(Markdown.Parse("-5 degrees")));
        Assert.IsType<MdParagraph>(Assert.Single(Markdown.Parse("see 1.5 GB of data")));
    }

    [Fact]
    public void Tables_have_a_header_alignment_and_rows()
    {
        var table = Assert.IsType<MdTable>(Assert.Single(Markdown.Parse("| Name | Size | Note |\n|:--|--:|:-:|\n| `a|b` | 1 | x \\| y |\n| c | 2 |")));
        Assert.Equal(["Name", "Size", "Note"], table.Header.Select(Text));
        Assert.Equal([MdAlign.Left, MdAlign.Right, MdAlign.Center], table.Align);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal(["a|b", "1", "x | y"], table.Rows[0].Select(Text));
        Assert.Equal(["c", "2", ""], table.Rows[1].Select(Text));
        Assert.True(table.Rows[0][0][0].Code);
    }

    [Fact]
    public void A_table_may_follow_text_without_a_blank_line_and_end_at_the_next_paragraph()
    {
        var blocks = Markdown.Parse("Results:\na | b\n--|--\n1 | 2\n\nDone");
        Assert.Equal(3, blocks.Count);
        Assert.IsType<MdTable>(blocks[1]);
        Assert.Equal("Done", Text(Assert.IsType<MdParagraph>(blocks[2]).Spans));
    }

    [Fact]
    public void A_pipe_in_ordinary_text_is_not_a_table()
    {
        Assert.IsType<MdParagraph>(Assert.Single(Markdown.Parse("run a | b | c\nthen stop")));
    }

    [Fact]
    public void Quotes_hold_blocks_and_rules_divide()
    {
        var blocks = Markdown.Parse("> quoted\n> - item\n\n---\n\nafter");
        var quote = Assert.IsType<MdQuote>(blocks[0]);
        Assert.IsType<MdParagraph>(quote.Blocks[0]);
        Assert.IsType<MdList>(quote.Blocks[1]);
        Assert.IsType<MdRule>(blocks[1]);
        Assert.IsType<MdParagraph>(blocks[2]);
    }

    [Fact]
    public void Units_follow_reading_order()
    {
        var blocks = Markdown.Parse("# Title\n\nSome **text**.\n\n- a\n- b\n\n| h1 | h2 |\n|--|--|\n| c1 | c2 |\n\n```\ncode\n```\n\n> quote");
        Assert.Equal(["Title", "Some text.", "a", "b", "h1", "h2", "c1", "c2", "code", "quote"], Markdown.Units(blocks));
    }

    [Fact]
    public void Very_deep_nesting_ends_instead_of_running_away()
    {
        var text = string.Concat(Enumerable.Range(0, 60).Select(i => new string(' ', i * 2) + "- item\n"));
        Assert.NotEmpty(Markdown.Parse(text));
        Assert.NotEmpty(Markdown.Parse(new string('>', 200) + " x"));
    }

    [Fact]
    public void Windows_line_endings_parse_like_unix_ones()
    {
        var blocks = Markdown.Parse("# T\r\n\r\ntext\r\nmore\r\n\r\n- a\r\n- b");
        Assert.Equal(3, blocks.Count);
        Assert.Equal("text\nmore", Text(Assert.IsType<MdParagraph>(blocks[1]).Spans));
    }
}

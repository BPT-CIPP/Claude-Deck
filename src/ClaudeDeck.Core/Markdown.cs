using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

public enum MdAlign { Left, Center, Right }

/// <summary>A run of text with one look. <see cref="Href"/> is set inside a link.</summary>
public readonly record struct MdSpan(string Text, bool Bold = false, bool Italic = false, bool Code = false, bool Strike = false, string? Href = null);

public abstract record MdBlock;
public sealed record MdHeading(int Level, IReadOnlyList<MdSpan> Spans) : MdBlock;
public sealed record MdParagraph(IReadOnlyList<MdSpan> Spans) : MdBlock;
public sealed record MdCode(string? Language, string Text) : MdBlock;
public sealed record MdQuote(IReadOnlyList<MdBlock> Blocks) : MdBlock;
/// <summary>One list item; <see cref="Checked"/> is set for a task item ("[ ]" or "[x]").</summary>
public sealed record MdListItem(IReadOnlyList<MdBlock> Blocks, bool? Checked);
public sealed record MdList(bool Ordered, int Start, IReadOnlyList<MdListItem> Items) : MdBlock;
public sealed record MdTable(IReadOnlyList<IReadOnlyList<MdSpan>> Header, IReadOnlyList<MdAlign> Align, IReadOnlyList<IReadOnlyList<IReadOnlyList<MdSpan>>> Rows) : MdBlock;
public sealed record MdRule : MdBlock;

/// <summary>
/// A small Markdown reader for what Claude writes: headings, paragraphs, bullet, numbered and task
/// lists (nested), tables, block quotes, fenced code, rules, and bold, italic, strikethrough,
/// inline code and links inside text. It turns text into blocks; showing them is up to the caller.
/// </summary>
public static partial class Markdown
{
    private const int MaxDepth = 8;

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})[ \t]*([^\s`]*)[^`]*$")]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"^ {0,3}(#{1,6})(?:[ \t]+(.*?))?(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^ {0,3}([-*_])(?:[ \t]*\1){2,}[ \t]*$")]
    private static partial Regex RuleLine();

    [GeneratedRegex(@"^ {0,3}>")]
    private static partial Regex QuoteLine();

    [GeneratedRegex(@"^( *)([-*+]|\d{1,9}[.)])( +|$)(.*)$")]
    private static partial Regex ListLine();

    [GeneratedRegex(@"^[ \t]*\|?[ \t]*:?-+:?[ \t]*(\|[ \t]*:?-+:?[ \t]*)*\|?[ \t]*$")]
    private static partial Regex DelimiterLine();

    [GeneratedRegex(@"^<(https?://[^\s<>]+)>")]
    private static partial Regex AutoLink();

    [GeneratedRegex(@"^\[([ xX])\][ \t]+")]
    private static partial Regex TaskMark();

    /// <summary>Text to blocks. Anything that isn't Markdown comes out as paragraphs.</summary>
    public static List<MdBlock> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Select(ExpandTabs).ToList();
        return Blocks(lines, 0);
    }

    /// <summary>The visible text of each text-bearing part, in reading order: a heading, a paragraph, a code block, a table cell (header first, then each row).</summary>
    public static List<string> Units(IReadOnlyList<MdBlock> blocks)
    {
        var units = new List<string>();
        Collect(blocks, units);
        return units;
    }

    private static void Collect(IReadOnlyList<MdBlock> blocks, List<string> units)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h: units.Add(PlainText(h.Spans)); break;
                case MdParagraph p: units.Add(PlainText(p.Spans)); break;
                case MdCode c: units.Add(c.Text); break;
                case MdQuote q: Collect(q.Blocks, units); break;
                case MdList l:
                    foreach (var item in l.Items) Collect(item.Blocks, units);
                    break;
                case MdTable t:
                    foreach (var cell in t.Header) units.Add(PlainText(cell));
                    foreach (var row in t.Rows)
                        foreach (var cell in row) units.Add(PlainText(cell));
                    break;
            }
        }
    }

    public static string PlainText(IEnumerable<MdSpan> spans) => string.Concat(spans.Select(s => s.Text));

    // ---- blocks --------------------------------------------------------------------------------
    private static string ExpandTabs(string line)
    {
        var n = 0;
        while (n < line.Length && (line[n] == ' ' || line[n] == '\t')) n++;
        return line.IndexOf('\t', 0, n) < 0 ? line : line[..n].Replace("\t", "    ") + line[n..];
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    private static int Lead(string line)
    {
        var n = 0;
        while (n < line.Length && line[n] == ' ') n++;
        return n;
    }

    private static List<MdBlock> Blocks(IReadOnlyList<string> lines, int depth)
    {
        var blocks = new List<MdBlock>();
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (IsBlank(line))
            {
                i++;
                continue;
            }
            if (FenceLine().Match(line) is { Success: true } fence)
            {
                i = Fenced(lines, i, fence, blocks);
                continue;
            }
            if (HeadingLine().Match(line) is { Success: true } heading)
            {
                blocks.Add(new MdHeading(heading.Groups[1].Length, Inline(heading.Groups[2].Value.Trim())));
                i++;
                continue;
            }
            if (RuleLine().IsMatch(line))
            {
                blocks.Add(new MdRule());
                i++;
                continue;
            }
            if (TableStarts(lines, i))
            {
                i = Table(lines, i, blocks);
                continue;
            }
            if (depth < MaxDepth && QuoteLine().IsMatch(line))
            {
                i = Quote(lines, i, depth, blocks);
                continue;
            }
            if (depth < MaxDepth && ListMarker(line) is not null)
            {
                i = ListBlock(lines, i, depth, blocks);
                continue;
            }
            i = Paragraph(lines, i, blocks);
        }
        return blocks;
    }

    private static int Fenced(IReadOnlyList<string> lines, int i, Match open, List<MdBlock> blocks)
    {
        var marker = open.Groups[1].Value;
        var close = new Regex("^ {0,3}" + Regex.Escape(marker[0].ToString()) + "{" + marker.Length + @",}[ \t]*$");
        var body = new List<string>();
        i++;
        while (i < lines.Count && !close.IsMatch(lines[i])) body.Add(lines[i++]);
        if (i < lines.Count) i++; // the closing fence
        var language = open.Groups[2].Value;
        blocks.Add(new MdCode(language == "" ? null : language, string.Join('\n', body)));
        return i;
    }

    private static int Quote(IReadOnlyList<string> lines, int i, int depth, List<MdBlock> blocks)
    {
        var inner = new List<string>();
        while (i < lines.Count && QuoteLine().IsMatch(lines[i]))
        {
            var line = lines[i++].TrimStart();
            line = line[1..];
            inner.Add(line.StartsWith(' ') ? line[1..] : line);
        }
        blocks.Add(new MdQuote(Blocks(inner, depth + 1)));
        return i;
    }

    private sealed record Marker(int Indent, bool Ordered, int Number, int Column, string Rest);

    private static Marker? ListMarker(string line)
    {
        if (ListLine().Match(line) is not { Success: true } m) return null;
        var indent = m.Groups[1].Length;
        var mark = m.Groups[2].Value;
        var spaces = m.Groups[3].Length;
        var rest = m.Groups[4].Value;
        // Five or more spaces after the marker is code inside the item: the content starts one space in.
        if (spaces > 4)
        {
            rest = new string(' ', spaces - 1) + rest;
            spaces = 1;
        }
        var ordered = char.IsDigit(mark[0]);
        var number = ordered ? int.Parse(mark[..^1]) : 0;
        return new Marker(indent, ordered, number, indent + mark.Length + Math.Max(spaces, 1), rest);
    }

    private static int ListBlock(IReadOnlyList<string> lines, int i, int depth, List<MdBlock> blocks)
    {
        var first = ListMarker(lines[i])!;
        var items = new List<MdListItem>();
        while (i < lines.Count)
        {
            var marker = ListMarker(lines[i]);
            if (marker is null || marker.Indent - first.Indent >= 2 || marker.Ordered != first.Ordered) break;
            var body = new List<string> { marker.Rest };
            i++;
            while (i < lines.Count)
            {
                var line = lines[i];
                if (IsBlank(line))
                {
                    var j = i;
                    while (j < lines.Count && IsBlank(lines[j])) j++;
                    if (j >= lines.Count)
                    {
                        i = j;
                        break;
                    }
                    // Blank lines belong to the item when what follows is indented under it; before another item of the list they only separate.
                    if (Lead(lines[j]) - first.Indent < 2)
                    {
                        if (ListMarker(lines[j]) is { } next && next.Ordered == first.Ordered) i = j;
                        break;
                    }
                    for (; i < j; i++) body.Add("");
                    continue;
                }
                var lead = Lead(line);
                if (lead - first.Indent >= 2)
                {
                    body.Add(line[Math.Min(marker.Column, lead)..]);
                    i++;
                    continue;
                }
                // A lazy continuation: a plain line right under the item's text.
                if (ListMarker(line) is null && !body[^1].Equals("") && !StartsBlock(lines, i))
                {
                    body.Add(line.TrimStart());
                    i++;
                    continue;
                }
                break;
            }
            bool? done = null;
            if (TaskMark().Match(body[0]) is { Success: true } task)
            {
                done = task.Groups[1].Value != " ";
                body[0] = body[0][task.Length..];
            }
            items.Add(new MdListItem(Blocks(body, depth + 1), done));
        }
        blocks.Add(new MdList(first.Ordered, first.Ordered ? first.Number : 1, items));
        return i;
    }

    private static bool StartsBlock(IReadOnlyList<string> lines, int i)
    {
        var line = lines[i];
        if (FenceLine().IsMatch(line) || HeadingLine().IsMatch(line) || RuleLine().IsMatch(line) || QuoteLine().IsMatch(line)) return true;
        if (ListMarker(line) is { } marker && marker.Rest.Trim() != "" && (!marker.Ordered || marker.Number == 1)) return true;
        return TableStarts(lines, i);
    }

    private static int Paragraph(IReadOnlyList<string> lines, int i, List<MdBlock> blocks)
    {
        var text = new List<string>();
        while (i < lines.Count && !IsBlank(lines[i]))
        {
            if (text.Count > 0 && StartsBlock(lines, i)) break;
            text.Add(lines[i].Trim());
            i++;
        }
        blocks.Add(new MdParagraph(Inline(string.Join('\n', text))));
        return i;
    }

    // ---- tables --------------------------------------------------------------------------------
    private static bool TableStarts(IReadOnlyList<string> lines, int i) =>
        i + 1 < lines.Count && lines[i].Contains('|') && DelimiterLine().IsMatch(lines[i + 1])
        && SplitRow(lines[i]).Count == SplitRow(lines[i + 1]).Count;

    private static int Table(IReadOnlyList<string> lines, int i, List<MdBlock> blocks)
    {
        var header = SplitRow(lines[i]);
        var align = SplitRow(lines[i + 1]).Select(cell =>
        {
            var left = cell.StartsWith(':');
            var right = cell.EndsWith(':');
            return left && right ? MdAlign.Center : right ? MdAlign.Right : MdAlign.Left;
        }).ToList();
        i += 2;
        var rows = new List<IReadOnlyList<IReadOnlyList<MdSpan>>>();
        while (i < lines.Count && !IsBlank(lines[i]) && lines[i].Contains('|') && !StartsBlockOtherThanTable(lines[i]))
        {
            var cells = SplitRow(lines[i++]);
            while (cells.Count < header.Count) cells.Add("");
            rows.Add(cells.Take(header.Count).Select(Inline).Cast<IReadOnlyList<MdSpan>>().ToList());
        }
        blocks.Add(new MdTable(header.Select(Inline).Cast<IReadOnlyList<MdSpan>>().ToList(), align, rows));
        return i;
    }

    private static bool StartsBlockOtherThanTable(string line) => FenceLine().IsMatch(line) || HeadingLine().IsMatch(line) || QuoteLine().IsMatch(line);

    /// <summary>A table row's cells: split at pipes that aren't escaped or inside inline code.</summary>
    private static List<string> SplitRow(string row)
    {
        row = row.Trim();
        if (row.StartsWith('|')) row = row[1..];
        if (row.EndsWith('|') && !row.EndsWith("\\|")) row = row[..^1];
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var i = 0; i < row.Length; i++)
        {
            var c = row[i];
            if (c == '\\' && i + 1 < row.Length && row[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (c == '`')
            {
                var run = 1;
                while (i + run < row.Length && row[i + run] == '`') run++;
                var close = row.IndexOf(new string('`', run), i + run, StringComparison.Ordinal);
                if (close < 0)
                {
                    cell.Append('`', run);
                    i += run - 1;
                }
                else
                {
                    cell.Append(row, i, close + run - i);
                    i = close + run - 1;
                }
            }
            else if (c == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else cell.Append(c);
        }
        cells.Add(cell.ToString().Trim());
        return cells;
    }

    // ---- inline --------------------------------------------------------------------------------
    private readonly record struct Look(bool Bold, bool Italic, bool Strike, string? Href);

    private static readonly Dictionary<string, string> Entities = new()
    {
        ["&amp;"] = "&", ["&lt;"] = "<", ["&gt;"] = ">", ["&quot;"] = "\"", ["&#39;"] = "'", ["&apos;"] = "'", ["&nbsp;"] = " ",
    };

    /// <summary>Text with Markdown marks, as runs. Marks without a partner stay as the characters they are.</summary>
    public static List<MdSpan> Inline(string text)
    {
        var spans = new List<MdSpan>();
        Walk(text, default, spans, 0);
        var merged = new List<MdSpan>();
        foreach (var span in spans)
        {
            if (merged.Count > 0 && SameLook(merged[^1], span)) merged[^1] = merged[^1] with { Text = merged[^1].Text + span.Text };
            else merged.Add(span);
        }
        return merged;
    }

    private static bool SameLook(MdSpan a, MdSpan b) =>
        a.Bold == b.Bold && a.Italic == b.Italic && a.Code == b.Code && a.Strike == b.Strike && a.Href == b.Href;

    private static void Walk(string s, Look look, List<MdSpan> output, int depth)
    {
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length == 0) return;
            output.Add(new MdSpan(plain.ToString(), look.Bold, look.Italic, false, look.Strike, look.Href));
            plain.Clear();
        }
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length && (char.IsPunctuation(s[i + 1]) || char.IsSymbol(s[i + 1])))
            {
                plain.Append(s[i + 1]);
                i += 2;
                continue;
            }
            if (c == '`')
            {
                var run = RunLength(s, i, '`');
                var close = FindBackticks(s, i + run, run);
                if (close < 0)
                {
                    plain.Append('`', run);
                    i += run;
                    continue;
                }
                var code = s[(i + run)..close].Replace('\n', ' ');
                if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && code.Trim().Length > 0) code = code[1..^1];
                Flush();
                output.Add(new MdSpan(code, look.Bold, look.Italic, true, look.Strike, look.Href));
                i = close + run;
                continue;
            }
            if ((c == '*' || c == '_') && depth < 6)
            {
                var run = Math.Min(RunLength(s, i, c), 3);
                var before = i > 0 ? s[i - 1] : ' ';
                var after = i + run < s.Length ? s[i + run] : ' ';
                var canOpen = !char.IsWhiteSpace(after) && (c == '*' || !char.IsLetterOrDigit(before));
                if (canOpen && FindEmphasisClose(s, i + run, c, run) is var close and >= 0)
                {
                    Flush();
                    var inner = s[(i + run)..close];
                    Walk(inner, look with { Bold = look.Bold || run >= 2, Italic = look.Italic || run is 1 or 3 }, output, depth + 1);
                    i = close + run;
                    continue;
                }
                plain.Append(c);
                i++;
                continue;
            }
            if (c == '~' && depth < 6 && i + 1 < s.Length && s[i + 1] == '~' && i + 2 < s.Length && !char.IsWhiteSpace(s[i + 2]))
            {
                var close = s.IndexOf("~~", i + 2, StringComparison.Ordinal);
                if (close > i + 2 && !char.IsWhiteSpace(s[close - 1]))
                {
                    Flush();
                    Walk(s[(i + 2)..close], look with { Strike = true }, output, depth + 1);
                    i = close + 2;
                    continue;
                }
            }
            if ((c == '[' || (c == '!' && i + 1 < s.Length && s[i + 1] == '[')) && depth < 6)
            {
                var image = c == '!';
                var open = image ? i + 1 : i;
                if (Bracketed(s, open) is { } link)
                {
                    Flush();
                    if (image) output.Add(new MdSpan(link.Label == "" ? "Image" : link.Label, look.Bold, look.Italic, false, look.Strike, look.Href));
                    else Walk(link.Label, look with { Href = link.Url }, output, depth + 1);
                    i = link.End;
                    continue;
                }
            }
            if (c == '<' && AutoLink().Match(s[i..]) is { Success: true } auto)
            {
                Flush();
                output.Add(new MdSpan(auto.Groups[1].Value, look.Bold, look.Italic, false, look.Strike, auto.Groups[1].Value));
                i += auto.Length;
                continue;
            }
            if (c == '&')
            {
                var semi = s.IndexOf(';', i, Math.Min(7, s.Length - i));
                if (semi > 0 && Entities.TryGetValue(s[i..(semi + 1)], out var decoded))
                {
                    plain.Append(decoded);
                    i = semi + 1;
                    continue;
                }
            }
            plain.Append(c);
            i++;
        }
        Flush();
    }

    private static int RunLength(string s, int at, char c)
    {
        var n = 0;
        while (at + n < s.Length && s[at + n] == c) n++;
        return n;
    }

    private static int FindBackticks(string s, int from, int run)
    {
        for (var j = from; j < s.Length;)
        {
            if (s[j] != '`')
            {
                j++;
                continue;
            }
            var n = RunLength(s, j, '`');
            if (n == run) return j;
            j += n;
        }
        return -1;
    }

    /// <summary>Where the mark that closes an emphasis opened just before <paramref name="from"/> starts, or -1.</summary>
    private static int FindEmphasisClose(string s, int from, char c, int run)
    {
        for (var j = from; j < s.Length;)
        {
            if (s[j] == '\\')
            {
                j += 2;
                continue;
            }
            if (s[j] == '`')
            {
                var n = RunLength(s, j, '`');
                var close = FindBackticks(s, j + n, n);
                j = close < 0 ? j + n : close + n;
                continue;
            }
            if (s[j] != c)
            {
                j++;
                continue;
            }
            var length = RunLength(s, j, c);
            var closes = length == run && j > from && !char.IsWhiteSpace(s[j - 1]) && (c == '*' || j + length >= s.Length || !char.IsLetterOrDigit(s[j + length]));
            if (closes) return j;
            j += length;
        }
        return -1;
    }

    private readonly record struct LinkAt(string Label, string Url, int End);

    /// <summary>"[label](url)" starting at the bracket at <paramref name="open"/>.</summary>
    private static LinkAt? Bracketed(string s, int open)
    {
        var depth = 0;
        var close = -1;
        for (var j = open; j < s.Length; j++)
        {
            if (s[j] == '\\') j++;
            else if (s[j] == '[') depth++;
            else if (s[j] == ']' && --depth == 0)
            {
                close = j;
                break;
            }
        }
        if (close < 0 || close + 1 >= s.Length || s[close + 1] != '(') return null;
        var level = 0;
        for (var j = close + 1; j < s.Length; j++)
        {
            if (s[j] == '\\') j++;
            else if (s[j] == '(') level++;
            else if (s[j] == ')' && --level == 0)
            {
                var target = s[(close + 2)..j].Trim();
                var space = target.IndexOfAny([' ', '\t', '\n']);
                var url = (space < 0 ? target : target[..space]).Trim('<', '>');
                return new LinkAt(s[(open + 1)..close], url, j + 1);
            }
        }
        return null;
    }
}

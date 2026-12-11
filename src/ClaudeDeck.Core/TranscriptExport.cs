using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>A transcript as a file's text (Markdown or plain), and the pieces of it that get copied.</summary>
public static partial class TranscriptExport
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>The conversation as Markdown: its title, then each message under "You" or "Claude" with its time, and tool calls as list lines.</summary>
    public static string ToMarkdown(string? title, IEnumerable<TranscriptItem> items, TimeZoneInfo? zone = null)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(OneLine(title) is { Length: > 0 } t ? t : "Conversation").Append("\n");
        var tools = false;
        foreach (var item in items)
        {
            if (item.Kind == "tool")
            {
                text.Append(tools ? "" : "\n").Append("- **").Append(OneLine(item.Name) is { Length: > 0 } n ? n : "Tool").Append("**");
                if (OneLine(item.Detail) is { Length: > 0 } detail) text.Append(' ').Append(InlineCode(detail));
                text.Append('\n');
                tools = true;
                continue;
            }
            tools = false;
            text.Append("\n## ").Append(item.Kind == "user" ? "You" : "Claude").Append('\n');
            if (Stamp(item.Ts, zone) is { } at) text.Append('\n').Append('_').Append(at).Append("_\n");
            text.Append('\n').Append(CloseFence(Body(item))).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>The conversation as plain text: the title, then each message under "You" or "Claude" with its time, and tool calls indented.</summary>
    public static string ToPlainText(string? title, IEnumerable<TranscriptItem> items, TimeZoneInfo? zone = null)
    {
        var text = new StringBuilder();
        text.Append(OneLine(title) is { Length: > 0 } t ? t : "Conversation").Append('\n');
        var tools = false;
        foreach (var item in items)
        {
            if (item.Kind == "tool")
            {
                text.Append(tools ? "" : "\n").Append("  ").Append(OneLine(item.Name) is { Length: > 0 } n ? n : "Tool");
                if (OneLine(item.Detail) is { Length: > 0 } detail) text.Append(' ').Append(detail);
                text.Append('\n');
                tools = true;
                continue;
            }
            tools = false;
            text.Append('\n').Append(item.Kind == "user" ? "You" : "Claude");
            if (Stamp(item.Ts, zone) is { } at) text.Append("  ").Append(at);
            text.Append('\n').Append(Body(item)).Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Claude's newest message of text, or null when it hasn't said anything yet.</summary>
    public static string? LastReply(IEnumerable<TranscriptItem> items) =>
        items.LastOrDefault(i => i.Kind == "assistant" && !string.IsNullOrWhiteSpace(i.Text))?.Text;

    /// <summary>A file name (without its extension) for a conversation, with what Windows doesn't allow in a name taken out.</summary>
    public static string FileName(string? title)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = Spaces().Replace(new string((title ?? "").Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray()), " ").Trim(' ', '.');
        if (name.Length > 80) name = name[..80].TrimEnd(' ', '.');
        if (name == "") return "Conversation";
        var reserved = new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
        return reserved.Contains(name, StringComparer.OrdinalIgnoreCase) ? name + "_" : name;
    }

    private static string Body(TranscriptItem item)
    {
        var body = (item.Text ?? "").Trim('\r', '\n');
        return item.Images > 0 ? $"{body}\n\n[{item.Images} image{(item.Images == 1 ? "" : "s")}]".Trim('\n') : body;
    }

    /// <summary>The text with its last code fence closed when it was left open, so what follows it in a file stays outside the code.</summary>
    private static string CloseFence(string text)
    {
        char mark = '\0';
        var length = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r').TrimStart(' ');
            if (raw.Length - raw.TrimStart(' ').Length > 3 || line.Length < 3 || (line[0] != '`' && line[0] != '~')) continue;
            var run = 0;
            while (run < line.Length && line[run] == line[0]) run++;
            if (run < 3) continue;
            if (length == 0) { mark = line[0]; length = run; }
            else if (line[0] == mark && run >= length && line[run..].Trim() == "") length = 0;
        }
        return length == 0 ? text : text + "\n" + new string(mark, length);
    }

    private static string? Stamp(long? ts, TimeZoneInfo? zone) =>
        ts is { } ms ? TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone ?? TimeZoneInfo.Local).ToString("yyyy-MM-dd HH:mm:ss") : null;

    private static string OneLine(string? text) => Spaces().Replace(text ?? "", " ").Trim();

    /// <summary>The text as inline code, with a fence longer than any run of backticks inside it.</summary>
    private static string InlineCode(string text)
    {
        var longest = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '`') continue;
            var run = 1;
            while (i + run < text.Length && text[i + run] == '`') run++;
            longest = Math.Max(longest, run);
            i += run - 1;
        }
        var fence = new string('`', longest + 1);
        return longest == 0 ? $"{fence}{text}{fence}" : $"{fence} {text} {fence}";
    }
}

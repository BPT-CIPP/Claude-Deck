namespace ClaudeDeck;

/// <summary>Where a find match is: the entry, the text unit inside it, and the characters.</summary>
public readonly record struct TranscriptMatch(int Entry, int Unit, int Start, int Length);

/// <summary>
/// One message or tool call of a transcript as it is read: Claude's text parsed as Markdown, a
/// prompt as the plain text it was, a tool call as one line. Parsing waits until it is first needed.
/// </summary>
public sealed class TranscriptEntry
{
    private readonly Lazy<IReadOnlyList<MdBlock>> blocks;
    private readonly Lazy<IReadOnlyList<string>> units;

    internal TranscriptEntry(TranscriptItem item, int index)
    {
        Item = item;
        Index = index;
        blocks = new Lazy<IReadOnlyList<MdBlock>>(() => item.Kind == "assistant" ? Markdown.Parse(item.Text) : []);
        units = new Lazy<IReadOnlyList<string>>(() => item.Kind switch
        {
            "assistant" => Markdown.Units(Blocks),
            "user" => [item.Text ?? ""],
            _ => [ToolHeader],
        });
    }

    public TranscriptItem Item { get; }
    public int Index { get; }
    /// <summary>"user", "assistant" or "tool".</summary>
    public string Kind => Item.Kind;
    /// <summary>The parsed text of one of Claude's messages (empty for a prompt or a tool call).</summary>
    public IReadOnlyList<MdBlock> Blocks => blocks.Value;
    /// <summary>The text parts that can be found, in reading order: one for a prompt or a tool call, one per heading, paragraph, code block or table cell of a reply.</summary>
    public IReadOnlyList<string> Units => units.Value;
    /// <summary>A tool call's one line: its name, then what it was given ("Read src/Billing.cs").</summary>
    public string ToolHeader => string.IsNullOrEmpty(Item.Detail) ? Item.Name ?? "Tool" : $"{Item.Name ?? "Tool"} {Item.Detail}";
}

/// <summary>A transcript ready to show and to search: its entries, in order.</summary>
public sealed class TranscriptDoc
{
    /// <summary>The most matches a search reports.</summary>
    public const int MaxMatches = 5000;

    public TranscriptDoc(IEnumerable<TranscriptItem> items) => Entries = items.Select((item, i) => new TranscriptEntry(item, i)).ToList();

    public IReadOnlyList<TranscriptEntry> Entries { get; }

    /// <summary>Every place the text occurs (ignoring case), in reading order. At most <see cref="MaxMatches"/>.</summary>
    public List<TranscriptMatch> Find(string? query)
    {
        var found = new List<TranscriptMatch>();
        if (string.IsNullOrEmpty(query)) return found;
        foreach (var entry in Entries)
        {
            var units = entry.Units;
            for (var u = 0; u < units.Count; u++)
            {
                var at = 0;
                while (at <= units[u].Length - query.Length && units[u].IndexOf(query, at, StringComparison.OrdinalIgnoreCase) is var hit and >= 0)
                {
                    found.Add(new TranscriptMatch(entry.Index, u, hit, query.Length));
                    if (found.Count >= MaxMatches) return found;
                    at = hit + query.Length;
                }
            }
        }
        return found;
    }
}

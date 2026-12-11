namespace ClaudeDeck;

/// <summary>One line of the token breakdown: its label and count, and whether it is the total.</summary>
public sealed record TokenLine(string Label, long Count, bool IsTotal = false);

/// <summary>
/// The Tokens fact's breakdown: Input, Output, Cache read, Cache write (the main conversation's),
/// Subagents (everything their transcripts used) and Total, which is the number the fact shows.
/// </summary>
public static class TokenBreakdown
{
    /// <param name="all">The conversation's tokens, subagents included (<see cref="SessionView.Tokens"/>).</param>
    /// <param name="subagents">The part of <paramref name="all"/> the subagents used, if any.</param>
    public static IReadOnlyList<TokenLine> Rows(Tokens all, Tokens? subagents)
    {
        var sub = subagents ?? new Tokens();
        // The subagents' share can't exceed the whole; a half-read cache shouldn't show negative counts.
        long Main(long whole, long part) => Math.Max(0, whole - part);
        return
        [
            new("Input", Main(all.Input, sub.Input)),
            new("Output", Main(all.Output, sub.Output)),
            new("Cache read", Main(all.CacheRead, sub.CacheRead)),
            new("Cache write", Main(all.CacheWrite, sub.CacheWrite)),
            new("Subagents", Math.Min(sub.Total, all.Total)),
            new("Total", all.Total, IsTotal: true),
        ];
    }
}

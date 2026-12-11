using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// How full a session's context window is: the window's size when it can be told, the share used,
/// the bar's color level and when the Compact button shows. Everything here is pure; the window
/// reads the numbers from the transcript (<see cref="SessionView.ContextTokens"/>) and the command
/// line the session was started with.
/// </summary>
public static partial class ContextMeter
{
    /// <summary>Claude Code's two window sizes: the standard one and the 1M-token one.</summary>
    public const long StandardWindow = 200_000, LongWindow = 1_000_000;

    /// <summary>The bar turns amber from this share, and red from <see cref="DangerPercent"/>.</summary>
    public const int WarnPercent = 70, DangerPercent = 90;

    [GeneratedRegex("""--model(?:\s+|=)(?:"([^"]+)"|(\S+))""")]
    private static partial Regex ModelFlag();

    /// <summary>The model a session was started with (<c>--model</c> in its command line), or null when none was given.</summary>
    public static string? LaunchedModel(string? command)
    {
        if (string.IsNullOrEmpty(command)) return null;
        var hit = ModelFlag().Match(command);
        if (!hit.Success) return null;
        var value = hit.Groups[1].Success ? hit.Groups[1].Value : hit.Groups[2].Value;
        return value == "" ? null : value;
    }

    private static bool IsLong(string? model) => model is not null && model.EndsWith("[1m]", StringComparison.OrdinalIgnoreCase);

    private static string WithoutLong(string model) => IsLong(model) ? model[..^4] : model;

    private static bool IsLong(ModelInfo m) =>
        IsLong(m.Value) || m.DisplayName.Contains("1M context", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The window of the session's model, or null when nothing says. In the order they are trusted:
    /// the model the session was started with ends in <c>[1m]</c>; the model's own entries in the
    /// list Claude Code offers are all 1M variants; the context already holds more than the
    /// standard window, which only the 1M window can. A plain alias such as "opus" is not enough:
    /// it gives the 1M window on some plans and the standard one on others.
    /// </summary>
    public static long? WindowFor(string? launchedModel, string? model, IEnumerable<ModelInfo> catalog, long? tokens)
    {
        if (IsLong(launchedModel) || IsLong(model)) return LongWindow;
        var id = model is null ? null : WithoutLong(model);
        if (id is not null)
        {
            var entries = catalog.Where(m => m.ResolvedModel == id || WithoutLong(m.Value) == id).ToList();
            if (entries.Count > 0 && entries.All(m => IsLong(m))) return LongWindow;
        }
        if (tokens > StandardWindow) return LongWindow;
        return null;
    }

    /// <summary>The share of the window used, in whole percent, held to 0 through 100.</summary>
    public static int Percent(long tokens, long window) =>
        window <= 0 ? 0 : (int)Math.Clamp(Math.Round(tokens * 100.0 / window, MidpointRounding.AwayFromZero), 0, 100);

    /// <summary>"ok" below 70%, "warn" from 70% to 89%, "danger" from 90%.</summary>
    public static string Level(int percent) => percent >= DangerPercent ? "danger" : percent >= WarnPercent ? "warn" : "ok";

    /// <summary>The Compact button shows at 70% or more, while the session is idle.</summary>
    public static bool ShowCompact(int? percent, bool idle) => idle && percent is >= WarnPercent;

    /// <summary>
    /// The least context worth compacting before an auto end: 10% of the standard window, 20,000
    /// tokens. An assumption, not a measurement: below it the conversation is mostly Claude Code's own
    /// starting context, which a summary cannot shrink, so the summarizing call would cost about what
    /// it saves. It is a token count, not a share of the session's window, because what a resume
    /// reads again costs the same on a 200k window and a 1M one.
    /// </summary>
    public const long CompactFloorTokens = StandardWindow / 10;

    /// <summary>Whether a session's context is large enough for a compact to pay off. An unknown count is not.</summary>
    public static bool WorthCompacting(long? tokens) => tokens is { } t && t >= CompactFloorTokens;

    /// <summary>A count as the window writes it: 950, 12.4k, 1M.</summary>
    public static string Count(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 1000 ? $"{n / 1000.0:0.#}k" : n.ToString();

    /// <summary>"124k / 1M (12%)", or just the count ("124k") when the window is unknown.</summary>
    public static string Describe(long tokens, long? window) =>
        window is { } w ? $"{Count(tokens)} / {Count(w)} ({Percent(tokens, w)}%)" : Count(tokens);
}

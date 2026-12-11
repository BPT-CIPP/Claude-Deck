using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// Whether a session whose status is idle still has work running for it in the background: a subagent
/// (<see cref="SubagentReader"/>), or a shell command started with <c>run_in_background</c> whose
/// completion notice has not arrived. Such work outlives the turn, and ending the session kills it.
/// Read from the session's transcript, each file once and then only from where the last read stopped.
/// Call from any thread; calls are taken one at a time.
/// </summary>
public sealed class BackgroundWork
{
    private sealed class Calls
    {
        public long Size, Offset;
        /// <summary>Tool call id to when the call was made (ms), for calls with run_in_background and no end notice yet.</summary>
        public Dictionary<string, long> Open = [];
    }

    private static readonly Regex Notice = new(@"<task-notification>.*?</task-notification>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex NoticeId = new(@"<tool-use-id>\s*([^<\s]+)\s*</tool-use-id>", RegexOptions.Compiled);
    private static readonly Regex NoticeStatus = new(@"<status>\s*([a-z_]+)\s*</status>", RegexOptions.Compiled);

    private readonly object sync = new();
    private readonly SubagentReader agents = new();
    private readonly Dictionary<string, Calls> calls = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the session's transcript shows a running subagent or a background command with no end
    /// notice yet. <paramref name="processStart"/> is when the session's Claude Code process started (ms):
    /// a command called before that was lost with the process and counts for nothing.
    /// </summary>
    public bool Any(string mainTranscript, long now, long processStart)
    {
        lock (sync)
        {
            if (agents.Read(mainTranscript, now, sessionRunning: true).Any(a => a.Status == SubagentStatus.Running)) return true;
            return Refresh(mainTranscript).Open.Values.Any(at => at >= processStart);
        }
    }

    private Calls Refresh(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists) return new Calls();
        calls.TryGetValue(file, out var c);
        if (c is not null && c.Size == info.Length) return c;
        if (c is null || info.Length < c.Offset || !History.EndsAtLineBoundary(file, c.Offset)) c = new Calls();
        c.Offset = History.ReadRecords(file, c.Offset, info.Length, o => Fold(c, o));
        c.Size = info.Length;
        calls[file] = c;
        return c;
    }

    private static void Fold(Calls c, JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object || History.Flag(o, "isSidechain")) return;
        if (History.Text(o, "type") == "assistant" && o.TryGetProperty("message", out var reply) && reply.ValueKind == JsonValueKind.Object
            && reply.TryGetProperty("content", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in blocks.EnumerateArray())
            {
                if (History.Text(block, "type") != "tool_use" || History.Text(block, "id") is not { } id) continue;
                if (block.TryGetProperty("input", out var input) && input.ValueKind == JsonValueKind.Object
                    && input.TryGetProperty("run_in_background", out var flag) && flag.ValueKind == JsonValueKind.True)
                    c.Open[id] = History.Time(o) ?? long.MaxValue;
            }
            return;
        }
        // The end notice is queued, delivered and then shown as the session's own prompt: it turns up as
        // a queue record's content, an attachment's prompt, or a user message's text.
        foreach (var text in NoticeTexts(o)) FoldNotices(c, text);
    }

    private static IEnumerable<string> NoticeTexts(JsonElement o)
    {
        if (o.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String) yield return content.GetString()!;
        if (o.TryGetProperty("attachment", out var attachment) && attachment.ValueKind == JsonValueKind.Object
            && attachment.TryGetProperty("prompt", out var prompt) && prompt.ValueKind == JsonValueKind.String) yield return prompt.GetString()!;
        if (!o.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty("content", out var body)) yield break;
        if (body.ValueKind == JsonValueKind.String) yield return body.GetString()!;
        else if (body.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in body.EnumerateArray())
                if (History.Text(block, "type") == "text" && History.Text(block, "text") is { } text) yield return text;
        }
    }

    private static void FoldNotices(Calls c, string text)
    {
        if (!text.Contains("<task-notification>", StringComparison.Ordinal)) return;
        foreach (Match notice in Notice.Matches(text))
        {
            var id = NoticeId.Match(notice.Value);
            var status = NoticeStatus.Match(notice.Value);
            // Any ending closes the call; a status that says it is still going leaves it open.
            if (id.Success && status.Success && status.Groups[1].Value is "completed" or "failed" or "killed" or "stopped")
                c.Open.Remove(id.Groups[1].Value);
        }
    }
}

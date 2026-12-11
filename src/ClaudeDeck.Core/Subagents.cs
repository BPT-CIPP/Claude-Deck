using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>One subagent of a session, as the inspector lists it.</summary>
/// <param name="Status">running, finished, failed or stopped (see <see cref="SubagentStatus"/>).</param>
/// <param name="Tokens">Everything its transcript used, counted once per message.</param>
/// <param name="StartedAt">When its first record was written (ms); null for an empty transcript.</param>
/// <param name="EndedAt">When its last record was written (ms); null for an empty transcript.</param>
public sealed record SubagentInfo(
    string AgentId, string File, string Description, string AgentType, string? Model, string Status,
    long Tokens, int ToolCalls, long? StartedAt, long? EndedAt, bool Background)
{
    /// <summary>How long it has run, or ran: to now while it runs, otherwise to its last record. Null when nothing was written.</summary>
    public long? DurationMs(long now)
    {
        if (StartedAt is not { } start) return null;
        var end = Status == SubagentStatus.Running ? now : EndedAt ?? now;
        return Math.Max(0, end - start);
    }
}

/// <summary>What is known about a subagent when its status is decided.</summary>
/// <param name="MetaFinished">The meta file says <c>finished: true</c>.</param>
/// <param name="Outcome">What the session's own transcript recorded for its Agent call: finished, failed or stopped; null when it recorded nothing.</param>
/// <param name="LastStopReason">The stop reason of the last message in the subagent's transcript (null when the last message is not Claude's).</param>
/// <param name="LastIsError">The last message is an API error.</param>
/// <param name="EndedWithOutput">The last message is the structured output call a workflow subagent finishes with.</param>
/// <param name="LastWriteMs">When its transcript was last written (ms).</param>
/// <param name="OpenCall">The session's transcript holds this subagent's Agent call and no result or end notice for it yet.</param>
public sealed record SubagentFacts(bool MetaFinished, string? Outcome, string? LastStopReason, bool LastIsError, bool EndedWithOutput, long LastWriteMs, bool OpenCall = false);

/// <summary>The four states a subagent shows, and how each is decided.</summary>
public static class SubagentStatus
{
    public const string Running = "running", Finished = "finished", Failed = "failed", Stopped = "stopped";

    /// <summary>A transcript written within this long counts as running when nothing says it ended.</summary>
    public const long RunningWindowMs = 90_000;

    /// <summary>
    /// How long an Agent call the session has not heard back from counts as running while its transcript
    /// is quiet. A call cut off by a crash or an interrupt never gets its answer, so it is stopped after this.
    /// </summary>
    public const long OpenCallWindowMs = 30 * 60_000;

    /// <summary>
    /// What the session recorded wins (failed or stopped, then finished); then the transcript's own end
    /// (an API error, the finished flag, a turn that ended, the structured output call). With no end,
    /// a subagent can run only while its session runs: an Agent call the session has not heard back
    /// from is running while its transcript was written in the last half hour (a long test run), and a subagent
    /// with no call to go by is running while its transcript is fresh. Otherwise it is stopped.
    /// </summary>
    public static string Decide(SubagentFacts f, long now, bool sessionRunning = true)
    {
        if (f.Outcome == Failed) return Failed;
        if (f.Outcome == Stopped) return Stopped;
        if (f.LastIsError) return Failed;
        if (f.Outcome == Finished || f.MetaFinished || f.LastStopReason == "end_turn" || f.EndedWithOutput) return Finished;
        if (!sessionRunning) return Stopped;
        if (f.OpenCall) return now - f.LastWriteMs <= OpenCallWindowMs ? Running : Stopped;
        return now - f.LastWriteMs <= RunningWindowMs ? Running : Stopped;
    }

    /// <summary>The lamp that stands for a status: working, ended (finished or stopped) or failed.</summary>
    public static string Lamp(string status) => status switch { Running => "working", Failed => "failed", _ => "ended" };

    public static string Label(string status) => status switch
    {
        Running => "Running",
        Finished => "Finished",
        Failed => "Failed",
        _ => "Stopped",
    };

    /// <summary>"3 subagents", "1 subagent".</summary>
    public static string Count(int n) => n == 1 ? "1 subagent" : $"{n} subagents";

    /// <summary>"45s", "2m 10s", "1h 5m".</summary>
    public static string Duration(long ms)
    {
        var s = ms / 1000;
        if (s < 60) return $"{s}s";
        if (s < 3600) return $"{s / 60}m {s % 60:00}s".Replace(" 00s", "");
        return $"{s / 3600}h {s % 3600 / 60}m".Replace(" 0m", "");
    }
}

/// <summary>
/// Reads a session's subagents from the files Claude Code writes beside its transcript:
/// <c>&lt;session&gt;/subagents/agent-&lt;id&gt;.jsonl</c> (the subagent's own conversation) and
/// <c>agent-&lt;id&gt;.meta.json</c> (its description, type and model). What the session itself says about
/// each Agent call (its result, or the notification that a background one finished) comes from the
/// session's transcript. Each file is read once and then only from where the last read stopped, so
/// asking again every few seconds while a session runs costs a look at the files' sizes.
/// </summary>
public sealed class SubagentReader
{
    private sealed class AgentState
    {
        public long Size, Modified, Offset, MetaModified;
        public Dictionary<string, Tokens> UsageById = [];
        public HashSet<string> ToolIds = [];
        public long? First, Last;
        public string? FirstPrompt, Model;
        // The last message (a prompt or Claude's reply), ignoring bookkeeping records between them.
        public string? LastType, LastStopReason;
        public bool LastIsError, EndedWithOutput;
        public string? Description, AgentType, MetaModel, ToolUseId;
        public bool MetaFinished, Background;
    }

    private sealed class MainState
    {
        public long Size, Offset;
        public HashSet<string> AgentCalls = [];
        public Dictionary<string, string> Outcomes = [];
    }


    private static readonly Regex AgentFile = new(@"^agent-([A-Za-z0-9_-]{1,64})\.jsonl$", RegexOptions.Compiled);
    private static readonly Regex NotificationId = new(@"<tool-use-id>\s*([^<\s]+)\s*</tool-use-id>", RegexOptions.Compiled);
    private static readonly Regex NotificationStatus = new(@"<status>\s*([a-z_]+)\s*</status>", RegexOptions.Compiled);

    private readonly Dictionary<string, AgentState> agents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MainState> mains = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The folder a session's subagent files are in.</summary>
    public static string FolderFor(string mainTranscript) => Path.Combine(Path.ChangeExtension(mainTranscript, null), "subagents");

    /// <summary>
    /// The session's subagents: running ones first, then the rest newest first. Empty when the session
    /// has none. Only the folder's own transcripts are listed (the nested <c>workflows</c> folders are not).
    /// sessionRunning: whether the session's Claude Code is running; when it is not, nothing is running.
    /// </summary>
    public IReadOnlyList<SubagentInfo> Read(string mainTranscript, long now, bool sessionRunning = true)
    {
        string[] names;
        try { names = Directory.GetFiles(FolderFor(mainTranscript), "agent-*.jsonl"); } catch { return []; }
        var files = names.Where(f => AgentFile.IsMatch(Path.GetFileName(f))).ToList();
        if (files.Count == 0) return [];

        var main = ReadMain(mainTranscript);
        var list = new List<SubagentInfo>();
        foreach (var file in files)
        {
            if (Refresh(file) is not { } a) continue;
            string? outcome = null;
            var openCall = false;
            if (a.ToolUseId is { } call && main is not null)
            {
                if (main.Outcomes.TryGetValue(call, out var o)) outcome = o;
                else openCall = main.AgentCalls.Contains(call);
            }
            var written = a.Modified == 0 ? now : (a.Modified - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;
            var status = SubagentStatus.Decide(new SubagentFacts(a.MetaFinished, outcome, a.LastStopReason, a.LastIsError, a.EndedWithOutput, written, openCall), now, sessionRunning);
            var total = new Tokens();
            foreach (var usage in a.UsageById.Values) total.Add(usage);
            var id = AgentFile.Match(Path.GetFileName(file)).Groups[1].Value;
            list.Add(new SubagentInfo(
                id, file,
                History.Clip(Flat(a.Description ?? a.FirstPrompt ?? "Subagent"), 200),
                a.AgentType ?? "agent", a.Model ?? a.MetaModel, status, total.Total, a.ToolIds.Count, a.First, a.Last, a.Background));
        }
        return list
            .OrderBy(a => a.Status == SubagentStatus.Running ? 0 : 1)
            .ThenByDescending(a => a.StartedAt ?? long.MaxValue)
            .ToList();
    }

    private static string Flat(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    // ---- one subagent's files -------------------------------------------------------------------
    private AgentState? Refresh(string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return null;
            agents.TryGetValue(file, out var a);
            if (a is not null && a.Size == info.Length && a.Modified == info.LastWriteTimeUtc.Ticks)
            {
                ReadMeta(file, a);
                return a;
            }
            if (a is null || info.Length < a.Offset || !History.EndsAtLineBoundary(file, a.Offset)) a = new AgentState();
            a.Offset = History.ReadRecords(file, a.Offset, info.Length, o => Fold(a, o));
            a.Size = info.Length;
            a.Modified = info.LastWriteTimeUtc.Ticks;
            ReadMeta(file, a);
            agents[file] = a;
            return a;
        }
        catch (IOException) { return agents.GetValueOrDefault(file); } // being written right now; the next read has it
        catch (UnauthorizedAccessException) { return agents.GetValueOrDefault(file); }
    }

    private static void ReadMeta(string file, AgentState a)
    {
        var meta = Path.ChangeExtension(file, null) + ".meta.json";
        try
        {
            var info = new FileInfo(meta);
            if (!info.Exists || info.LastWriteTimeUtc.Ticks == a.MetaModified) return;
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllBytes(meta));
            var o = doc.RootElement;
            a.MetaModified = info.LastWriteTimeUtc.Ticks;
            a.Description = History.Text(o, "description");
            a.AgentType = History.Text(o, "agentType");
            a.MetaModel = History.Text(o, "model");
            a.ToolUseId = History.Text(o, "toolUseId");
            a.MetaFinished = History.Flag(o, "finished");
            a.Background = History.Text(o, "requestShape") == "background";
        }
        catch (IOException) { /* written a moment from now */ }
        catch (JsonException) { /* the same */ }
    }

    private static void Fold(AgentState a, JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return;
        if (History.Time(o) is { } t)
        {
            a.First = a.First is { } f && f < t ? f : t;
            a.Last = a.Last is { } l && l > t ? l : t;
        }
        var type = History.Text(o, "type");
        if (type is not ("user" or "assistant") || !o.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
        a.LastType = type;
        a.LastStopReason = null;
        a.LastIsError = false;
        a.EndedWithOutput = false;
        if (type == "user")
        {
            if (a.FirstPrompt is null && History.PromptText(message) is { } prompt) a.FirstPrompt = prompt;
            return;
        }
        a.LastIsError = History.Flag(o, "isApiErrorMessage");
        var stop = History.Text(message, "stop_reason");
        a.LastStopReason = stop;
        if (History.Text(message, "model") is { } model && !model.StartsWith('<')) a.Model = model;
        if (message.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
            && History.RealUsage(message, out var usage))
            a.UsageById[idElement.GetString()!] = History.UsageTokens(usage);
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (History.Text(block, "type") != "tool_use") continue;
                if (History.Text(block, "id") is { } toolId) a.ToolIds.Add(toolId);
                // A workflow subagent hands its result back with this call, and has nothing more to do.
                if (History.Text(block, "name") == "StructuredOutput") a.EndedWithOutput = true;
            }
        }
    }

    // ---- what the session's own transcript says about each Agent call ------------------------------
    private MainState? ReadMain(string mainTranscript)
    {
        try
        {
            var info = new FileInfo(mainTranscript);
            if (!info.Exists) return null;
            mains.TryGetValue(mainTranscript, out var m);
            if (m is not null && m.Size == info.Length) return m;
            if (m is null || info.Length < m.Offset || !History.EndsAtLineBoundary(mainTranscript, m.Offset)) m = new MainState();
            m.Offset = History.ReadRecords(mainTranscript, m.Offset, info.Length, o => FoldMain(m, o));
            m.Size = info.Length;
            mains[mainTranscript] = m;
            return m;
        }
        catch (IOException) { return mains.GetValueOrDefault(mainTranscript); }
        catch (UnauthorizedAccessException) { return mains.GetValueOrDefault(mainTranscript); }
    }

    /// <summary>
    /// A foreground Agent call's tool result is its report (failed when the result is an error); a
    /// background one's first result only says it started, and a task notification with the call's id
    /// tells how it ended (completed, failed, killed or stopped).
    /// </summary>
    private static void FoldMain(MainState m, JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object || History.Flag(o, "isSidechain")) return;
        var type = History.Text(o, "type");
        if (!o.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
        if (type == "assistant" && message.TryGetProperty("content", out var calls) && calls.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in calls.EnumerateArray())
            {
                if (History.Text(block, "type") == "tool_use" && History.Text(block, "name") == "Agent" && History.Text(block, "id") is { } id)
                    m.AgentCalls.Add(id);
            }
        }
        else if (type == "user" && message.TryGetProperty("content", out var content))
        {
            if (content.ValueKind == JsonValueKind.String) FoldNotification(m, content.GetString());
            else if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    var kind = History.Text(block, "type");
                    if (kind == "text") FoldNotification(m, History.Text(block, "text"));
                    else if (kind == "tool_result" && History.Text(block, "tool_use_id") is { } id && m.AgentCalls.Contains(id)
                        && !IsLaunchNotice(block))
                        m.Outcomes[id] = History.Flag(block, "is_error") ? SubagentStatus.Failed : SubagentStatus.Finished;
                }
            }
        }
    }

    private static bool IsLaunchNotice(JsonElement result)
    {
        if (!result.TryGetProperty("content", out var content)) return false;
        var text = content.ValueKind == JsonValueKind.String
            ? content.GetString()
            : content.ValueKind == JsonValueKind.Array ? string.Concat(content.EnumerateArray().Select(b => History.Text(b, "text"))) : null;
        return text?.StartsWith("Async agent launched", StringComparison.Ordinal) == true;
    }

    private static void FoldNotification(MainState m, string? text)
    {
        if (text is null || !text.Contains("<task-notification>", StringComparison.Ordinal)) return;
        var id = NotificationId.Match(text);
        var status = NotificationStatus.Match(text);
        if (!id.Success || !status.Success || !m.AgentCalls.Contains(id.Groups[1].Value)) return;
        // The latest notice wins: an agent that was resumed can finish more than once.
        var outcome = status.Groups[1].Value switch
        {
            "completed" => SubagentStatus.Finished,
            "failed" => SubagentStatus.Failed,
            "killed" or "stopped" => SubagentStatus.Stopped,
            _ => null,
        };
        if (outcome is not null) m.Outcomes[id.Groups[1].Value] = outcome;
    }
}

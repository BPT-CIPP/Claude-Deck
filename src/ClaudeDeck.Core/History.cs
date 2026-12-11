using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

public sealed class Tokens
{
    public long Input { get; set; }
    public long Output { get; set; }
    public long CacheRead { get; set; }
    public long CacheWrite { get; set; }

    [JsonIgnore]
    public long Total => Input + Output + CacheRead + CacheWrite;

    public Tokens Copy() => new() { Input = Input, Output = Output, CacheRead = CacheRead, CacheWrite = CacheWrite };

    public void Add(Tokens other, int sign = 1)
    {
        Input += sign * other.Input;
        Output += sign * other.Output;
        CacheRead += sign * other.CacheRead;
        CacheWrite += sign * other.CacheWrite;
    }
}

/// <summary>The conversation's running totals as Claude Code last saved them (cost-state), which a resumed Claude carries on from.</summary>
public sealed record CostState(double CostUSD, Tokens Tokens);

/// <summary>What one transcript says about its conversation, folded from its records.</summary>
public sealed class Conversation
{
    public string SessionId { get; set; } = "";
    public string File { get; set; } = "";
    public string? Cwd { get; set; }
    public string? GitBranch { get; set; }
    public string? FirstPrompt { get; set; }
    public string? LastPrompt { get; set; }
    public string? AiTitle { get; set; }
    public string? CustomTitle { get; set; }
    public string? Tag { get; set; }
    public long? StartedAt { get; set; }
    public long? UpdatedAt { get; set; }
    public int UserTurns { get; set; }
    public int AssistantTurns { get; set; }
    public double? CostUSD { get; set; }
    public CostState? CostState { get; set; }
    /// <summary>Main conversation only; subagents' usage is in their own transcripts.</summary>
    public Tokens Tokens { get; set; } = new();
    /// <summary>Hour number (ms / 3600000) to tokens used in that hour, for the weekly usage view.</summary>
    public Dictionary<long, long> TokenHours { get; set; } = [];
    /// <summary>Tokens in the context window as of the latest reply (or the size after the latest compact).</summary>
    public long? ContextTokens { get; set; }
    public string? Model { get; set; }
    public string? Version { get; set; }
    public string? PrUrl { get; set; }

    // Where the fold stands, so a later scan carries on from it.
    public string? LastAssistantId { get; set; }
    public string? UsageId { get; set; }
    public Tokens? Usage { get; set; }
    public long? UsageHour { get; set; }

    [JsonIgnore]
    public string? Title => CustomTitle ?? AiTitle ?? (FirstPrompt is null ? null : History.Clip(FirstPrompt.Split('\n')[0], 120));

    public Conversation Copy()
    {
        var copy = (Conversation)MemberwiseClone();
        copy.Tokens = Tokens.Copy();
        copy.TokenHours = new(TokenHours);
        copy.Usage = Usage?.Copy();
        return copy;
    }
}

/// <summary>One line of a readable conversation: a prompt, some of Claude's text, or a tool call.</summary>
public sealed record TranscriptItem(string Kind, string? Text = null, int Images = 0, string? Name = null, string? Detail = null, long? Ts = null, string? Body = null);

/// <summary>
/// Reads Claude Code's transcripts (~/.claude/projects/&lt;project&gt;/&lt;sessionId&gt;.jsonl).
/// Everything here is read from local files.
/// </summary>
public static partial class History
{
    private const long HourMs = 3600000;
    // Hourly token counts are kept this long: enough for any weekly window.
    private const long KeepHours = 24 * 45;

    [GeneratedRegex("^agent-[A-Za-z0-9_-]{1,64}\\.jsonl$")]
    internal static partial Regex SubagentFile();

    // The tags Claude Code wraps its own user records in (slash commands, their output, ! shell
    // commands, background-task notices, reminders). A prompt that starts with any other "<" is the
    // person's own text (HTML, a <Component>), so it counts. See docs/CLAUDE-CODE-INTERNALS.md.
    [GeneratedRegex("^<(command-name|command-message|command-args|local-command-caveat|local-command-stdout|local-command-stderr|task-notification|bash-input|bash-stdout|bash-stderr|system-reminder|user-prompt-submit-hook)>")]
    private static partial Regex Wrapper();

    [GeneratedRegex("</?pasted_content\\b[^>]*>")]
    private static partial Regex PastedContent();

    [GeneratedRegex("\\s+")]
    private static partial Regex Spaces();

    public static string Clip(string text, int max) => text.Length > max ? text[..(max - 1)] + "…" : text;

    internal static string? Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static bool Flag(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static long Count(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) ? (long)n : 0;

    internal static long? Time(JsonElement o) =>
        Text(o, "timestamp") is { } stamp && DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeMilliseconds() : null;

    internal static Tokens UsageTokens(JsonElement usage) => new()
    {
        Input = Count(usage, "input_tokens"),
        Output = Count(usage, "output_tokens"),
        CacheRead = Count(usage, "cache_read_input_tokens"),
        CacheWrite = Count(usage, "cache_creation_input_tokens"),
    };

    /// <summary>Local command output (for example /context) is an assistant record with a model like &lt;synthetic&gt;.</summary>
    internal static bool RealUsage(JsonElement message, out JsonElement usage)
    {
        usage = default;
        if (!message.TryGetProperty("usage", out usage) || usage.ValueKind != JsonValueKind.Object) return false;
        return Text(message, "model")?.StartsWith('<') != true;
    }

    /// <summary>
    /// Token usage from an assistant record: totals, plus an hourly count. One API message is
    /// written as several records sharing message.id, each with the same usage, so the latest
    /// record for an id replaces the one before it.
    /// </summary>
    private static void FoldUsage(Conversation meta, JsonElement o)
    {
        if (!o.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object || !RealUsage(m, out var usage)) return;
        var tokens = UsageTokens(usage);
        var hour = Time(o) is { } ts ? ts / HourMs : (long?)null;
        var id = Text(m, "id");
        var same = id is not null && id == meta.UsageId && meta.Usage is not null;
        if (same)
        {
            meta.Tokens.Add(meta.Usage!, -1);
            if (meta.UsageHour is { } before) meta.TokenHours[before] = meta.TokenHours.GetValueOrDefault(before) - meta.Usage!.Total;
        }
        meta.Tokens.Add(tokens);
        if (hour is { } h) meta.TokenHours[h] = meta.TokenHours.GetValueOrDefault(h) + tokens.Total;
        meta.UsageId = id;
        meta.Usage = tokens;
        meta.UsageHour = hour;
    }

    internal static void PruneHours(Conversation meta)
    {
        var oldest = Clock.Now() / HourMs - KeepHours;
        foreach (var hour in meta.TokenHours.Where(e => e.Key < oldest || e.Value == 0).Select(e => e.Key).ToList()) meta.TokenHours.Remove(hour);
    }

    /// <summary>
    /// The text of a real user prompt, or null for tool results, slash-command wrappers, caveats,
    /// system reminders and interruption markers.
    /// </summary>
    public static string? PromptText(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("content", out var content)) return null;
        string? text = null;
        var images = 0;
        if (content.ValueKind == JsonValueKind.String) text = content.GetString();
        else if (content.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var block in content.EnumerateArray())
            {
                var type = Text(block, "type");
                if (type == "tool_result") return null;
                if (type == "text" && Text(block, "text") is { } part) parts.Add(part);
                if (type == "image") images++;
            }
            text = string.Join('\n', parts);
        }
        text = (text ?? "").Trim();
        // A prompt that is only images still counts; describe it so lists have something to show.
        if (text == "" && images > 0) return $"[{images} image{(images == 1 ? "" : "s")}]";
        if (text == "" || Wrapper().IsMatch(text) || text.StartsWith("[Request interrupted", StringComparison.Ordinal)) return null;
        // Pasted text arrives wrapped in <pasted_content> tags; the prompt is what's inside.
        var prompt = PastedContent().Replace(text, "").Trim();
        return prompt == "" ? null : prompt;
    }

    private static int ImageCount(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Count(b => Text(b, "type") == "image")
            : 0;

    public static void FoldRecord(Conversation meta, JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object) return;
        if (Time(o) is { } t)
        {
            if (meta.StartedAt is null || t < meta.StartedAt) meta.StartedAt = t;
            if (meta.UpdatedAt is null || t > meta.UpdatedAt) meta.UpdatedAt = t;
        }
        if (string.IsNullOrEmpty(meta.Cwd) && Text(o, "cwd") is { Length: > 0 } cwd) meta.Cwd = cwd;
        if (Text(o, "gitBranch") is { Length: > 0 } branch) meta.GitBranch = branch;
        if (Text(o, "version") is { Length: > 0 } version) meta.Version = version;
        var hasMessage = o.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object;

        switch (Text(o, "type"))
        {
            case "user":
                if (Flag(o, "isMeta") || Flag(o, "isSidechain") || !hasMessage) break;
                if (PromptText(message) is { } prompt)
                {
                    meta.UserTurns++;
                    meta.FirstPrompt ??= Clip(prompt, 400);
                    meta.LastPrompt = Clip(prompt, 400);
                }
                break;
            case "assistant":
                if (Flag(o, "isSidechain") || !hasMessage) break;
                // One API message is written as several lines (one per content block) sharing an id.
                if (Text(message, "id") is { Length: > 0 } id && id != meta.LastAssistantId)
                {
                    meta.AssistantTurns++;
                    meta.LastAssistantId = id;
                }
                if (Text(message, "model") is { } model && !model.StartsWith('<')) meta.Model = model;
                FoldUsage(meta, o);
                if (RealUsage(message, out var usage)) meta.ContextTokens = UsageTokens(usage).Total;
                break;
            case "system":
                if (Text(o, "subtype") == "compact_boundary" && o.TryGetProperty("compactMetadata", out var compact)
                    && compact.ValueKind == JsonValueKind.Object && compact.TryGetProperty("postTokens", out var post) && post.ValueKind == JsonValueKind.Number)
                    meta.ContextTokens = (long)post.GetDouble();
                break;
            case "ai-title":
                if (Text(o, "aiTitle") is { Length: > 0 } aiTitle) meta.AiTitle = Clip(aiTitle, 200);
                break;
            case "custom-title":
                if (Text(o, "customTitle") is { Length: > 0 } customTitle) meta.CustomTitle = Clip(customTitle, 200);
                break;
            case "tag":
                meta.Tag = Text(o, "tag") is { Length: > 0 } tag ? Clip(tag, 80) : null;
                break;
            case "last-prompt":
                if (Text(o, "lastPrompt") is { Length: > 0 } lastPrompt) meta.LastPrompt = Clip(lastPrompt, 400);
                break;
            case "cost-state":
                if (o.TryGetProperty("totalCostUSD", out var cost) && cost.ValueKind == JsonValueKind.Number)
                {
                    meta.CostUSD = cost.GetDouble();
                    var total = new Tokens();
                    if (o.TryGetProperty("modelUsage", out var models) && models.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var used in models.EnumerateObject())
                        {
                            total.Input += Count(used.Value, "inputTokens");
                            total.Output += Count(used.Value, "outputTokens");
                            total.CacheRead += Count(used.Value, "cacheReadInputTokens");
                            total.CacheWrite += Count(used.Value, "cacheCreationInputTokens");
                        }
                    }
                    meta.CostState = new CostState(cost.GetDouble(), total);
                }
                break;
            case "pr-link":
                if (Text(o, "prUrl") is { Length: > 0 } prUrl) meta.PrUrl = prUrl;
                break;
        }
    }

    internal static void FoldSubagentRecord(Conversation meta, JsonElement o)
    {
        if (Text(o, "type") == "assistant") FoldUsage(meta, o);
    }

    /// <summary>
    /// Calls onRecord with each complete JSON line in [start, end). Returns the offset just past
    /// the last complete line, so a line that is still being written is picked up on the next scan.
    /// </summary>
    internal static long ReadRecords(string file, long start, long end, Action<JsonElement> onRecord)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        stream.Position = start;
        var buffer = new byte[1 << 20];
        var filled = 0;
        var position = start;
        var consumed = start;
        while (position < end)
        {
            if (filled == buffer.Length) Array.Resize(ref buffer, buffer.Length * 2); // one very long line
            var read = stream.Read(buffer, filled, (int)Math.Min(buffer.Length - filled, end - position));
            if (read == 0) break;
            position += read;
            var search = filled; // what was carried over has no newline in it
            filled += read;
            var from = 0;
            int newline;
            while ((newline = Array.IndexOf(buffer, (byte)'\n', search, filled - search)) != -1)
            {
                var length = newline - from;
                if (length > 0 && buffer[newline - 1] == '\r') length--;
                if (length > 0)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(buffer.AsMemory(from, length));
                        onRecord(doc.RootElement);
                    }
                    catch (JsonException) { /* a line that isn't JSON is skipped */ }
                }
                consumed += newline - from + 1;
                from = newline + 1;
                search = from;
            }
            Buffer.BlockCopy(buffer, from, buffer, 0, filled - from);
            filled -= from;
        }
        return consumed;
    }

    internal static bool EndsAtLineBoundary(string file, long offset)
    {
        if (offset == 0) return true;
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        stream.Position = offset - 1;
        return stream.ReadByte() == '\n';
    }

    /// <summary>Top-level transcripts only: subagent transcripts live in subfolders and aren't resumable sessions.</summary>
    public static List<string> ListTranscriptFiles(string projectsDir)
    {
        var files = new List<string>();
        string[] dirs;
        try { dirs = Directory.GetDirectories(projectsDir); } catch { return files; }
        foreach (var dir in dirs)
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(dir, "*.jsonl").Where(f => Launch.Uuid().IsMatch(Path.GetFileNameWithoutExtension(f))));
            }
            catch { /* unreadable right now */ }
        }
        return files;
    }

    /// <summary>What a tool call was given, as its first recognised field holds it (not yet flattened or cut).</summary>
    private static string ToolValue(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return "";
        foreach (var name in new[] { "command", "file_path", "pattern", "path", "url", "description", "query", "prompt", "skill" })
        {
            if (!input.TryGetProperty(name, out var v)) continue;
            var value = v.ValueKind == JsonValueKind.String ? v.GetString()! : v.ValueKind is JsonValueKind.Null or JsonValueKind.False ? "" : v.ToString();
            if (value != "") return value;
        }
        return "";
    }

    private const int BodyMax = 4000;

    /// <summary>Adds what one transcript record says to <paramref name="items"/>. With <paramref name="whole"/>, nothing is cut.</summary>
    private static void AddRecord(JsonElement o, List<TranscriptItem> items, bool whole, bool sidechain = false)
    {
        if (!sidechain && Flag(o, "isSidechain")) return;
        var ts = Time(o);
        var type = Text(o, "type");
        if (!o.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return;
        if (type == "user" && !Flag(o, "isMeta"))
        {
            if (PromptText(message) is { } text) items.Add(new TranscriptItem("user", whole ? text : Clip(text, 6000), ImageCount(message), Ts: ts));
        }
        else if (type == "assistant" && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                var kind = Text(block, "type");
                if (kind == "text" && Text(block, "text") is { } said && said.Trim() != "")
                    items.Add(new TranscriptItem("assistant", whole ? said.Trim() : Clip(said.Trim(), 8000), Ts: ts));
                else if (kind == "tool_use")
                {
                    var raw = block.TryGetProperty("input", out var input) ? ToolValue(input) : "";
                    var flat = Spaces().Replace(raw, " ").Trim();
                    var detail = whole ? flat : Clip(flat, 160);
                    // The line is flattened and cut for the row; the body keeps the line breaks for the expanded view.
                    var body = raw.Trim() == detail ? null : whole ? raw.Trim() : Clip(raw.Trim(), BodyMax);
                    items.Add(new TranscriptItem("tool", Name: Text(block, "name") ?? "tool", Detail: detail, Ts: ts, Body: body));
                }
            }
        }
    }

    /// <summary>
    /// The whole conversation as written, for export: no message is cut, no tool call is shortened,
    /// and the read is not cached.
    /// </summary>
    public static List<TranscriptItem> ReadTranscriptWhole(string file)
    {
        var items = new List<TranscriptItem>();
        ReadRecords(file, 0, new FileInfo(file).Length, o => AddRecord(o, items, whole: true));
        return items;
    }

    private sealed class Reading
    {
        public string Stamp = "";
        public long Size;
        public long Offset;
        public int Keep;
        public List<TranscriptItem> Items = [];
        public long Used;
    }

    private static readonly Dictionary<string, Reading> Readings = [];
    private static long readingClock;

    /// <summary>
    /// The last messages of a subagent's own transcript (its instructions, text and tool calls). Every
    /// record in it is a sidechain record, which <see cref="ReadTranscript"/> leaves out.
    /// </summary>
    public static List<TranscriptItem> ReadSubagentTranscript(string file, int limit = 60)
    {
        var items = new List<TranscriptItem>();
        ReadRecords(file, 0, new FileInfo(file).Length, o =>
        {
            AddRecord(o, items, whole: false, sidechain: true);
            if (items.Count > limit * 2) items.RemoveRange(0, items.Count - limit);
        });
        return items.TakeLast(limit).ToList();
    }

    /// <summary>
    /// A readable conversation: prompts, Claude's text, and one-line tool calls. Thinking is left
    /// out. A transcript that has only grown since the last read (a session still running) is read
    /// from where that read stopped.
    /// </summary>
    public static List<TranscriptItem> ReadTranscript(string file, int limit = 200)
    {
        var info = new FileInfo(file);
        var stamp = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}";
        lock (Readings)
        {
            Readings.TryGetValue(file, out var hit);
            if (hit is not null && hit.Stamp == stamp)
            {
                hit.Used = ++readingClock;
                return hit.Items.TakeLast(limit).ToList();
            }
            var keep = Math.Max(limit, 400);
            var grown = hit is not null && hit.Keep >= keep && info.Length >= hit.Size && EndsAtLineBoundary(file, hit.Offset);
            var items = grown ? hit!.Items : [];
            var offset = ReadRecords(file, grown ? hit!.Offset : 0, info.Length, o =>
            {
                AddRecord(o, items, whole: false);
                if (items.Count > keep * 2) items.RemoveRange(0, items.Count - keep);
            });
            Readings[file] = new Reading { Stamp = stamp, Size = info.Length, Offset = offset, Keep = keep, Items = items, Used = ++readingClock };
            if (Readings.Count > 20) Readings.Remove(Readings.MinBy(r => r.Value.Used).Key); // the least recently read goes first
            return items.TakeLast(limit).ToList();
        }
    }
}

/// <summary>
/// The index of every conversation. Transcripts only grow while a session runs, so each file keeps
/// a byte offset and a folded summary, and later scans read just the appended bytes.
/// </summary>
public sealed class HistoryIndex
{
    private const int CacheVersion = 1;

    private sealed class Entry
    {
        public long Size { get; set; }
        public long Modified { get; set; }
        public long Offset { get; set; }
        public Conversation Meta { get; set; } = new();
    }

    private sealed class Cache
    {
        public int Version { get; set; }
        public Dictionary<string, Entry> Files { get; set; } = [];
        public Dictionary<string, Entry> SubFiles { get; set; } = [];
    }

    private readonly object sync = new();
    private readonly string cacheFile;
    private Dictionary<string, Entry> files = new(StringComparer.OrdinalIgnoreCase);
    // Subagent transcripts (<session>/subagents/agent-*.jsonl), read only for their token usage and
    // only for the sessions asked about (RefreshSubagents), since there can be thousands.
    private Dictionary<string, Entry> subFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> bySession = [];
    private long lastRefresh;
    private Timer? saveTimer;

    public HistoryIndex(string? cacheFile = null)
    {
        // Its own file: the Node app keeps history-cache.json, in another shape.
        this.cacheFile = cacheFile ?? Path.Combine(DeckPaths.DataDir(), "history-index.json");
        if (JsonFiles.Read<Cache>(this.cacheFile) is { Version: CacheVersion } cached)
        {
            files = new(cached.Files, StringComparer.OrdinalIgnoreCase);
            subFiles = new(cached.SubFiles, StringComparer.OrdinalIgnoreCase);
        }
        foreach (var (file, entry) in files) bySession[entry.Meta.SessionId] = file;
    }

    /// <summary>Looks at every transcript for growth. True when anything changed.</summary>
    public bool Refresh()
    {
        lock (sync)
        {
            var changed = false;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in History.ListTranscriptFiles(DeckPaths.ProjectsDir()))
            {
                seen.Add(file);
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists) continue;
                    files.TryGetValue(file, out var cached);
                    if (cached is not null && cached.Size == info.Length && cached.Modified == info.LastWriteTimeUtc.Ticks) continue;
                    var (meta, offset) = Scan(file, info.Length, cached, () => new Conversation { SessionId = Path.GetFileNameWithoutExtension(file), File = file }, History.FoldRecord);
                    files[file] = new Entry { Size = info.Length, Modified = info.LastWriteTimeUtc.Ticks, Offset = offset, Meta = meta };
                    bySession[meta.SessionId] = file;
                    changed = true;
                }
                catch (IOException) { /* locked or deleted mid-scan; next refresh */ }
                catch (UnauthorizedAccessException) { /* the same */ }
            }
            foreach (var file in files.Keys.Where(f => !seen.Contains(f)).ToList())
            {
                bySession.Remove(files[file].Meta.SessionId);
                files.Remove(file);
                changed = true;
            }
            foreach (var file in subFiles.Where(e => !bySession.ContainsKey(e.Value.Meta.SessionId)).Select(e => e.Key).ToList())
            {
                subFiles.Remove(file);
                changed = true;
            }
            lastRefresh = Clock.Now();
            if (changed) ScheduleSave();
            return changed;
        }
    }

    public bool RefreshIfOlderThan(int ms)
    {
        lock (sync) return Clock.Now() - lastRefresh >= ms && Refresh();
    }

    /// <summary>
    /// Scans a transcript, carrying on from a cached entry when the file has only grown.
    /// </summary>
    private static (Conversation Meta, long Offset) Scan(string file, long size, Entry? cached, Func<Conversation> fresh, Action<Conversation, JsonElement> fold)
    {
        Conversation meta;
        long offset;
        if (cached is not null && cached.Offset <= size && History.EndsAtLineBoundary(file, cached.Offset))
        {
            meta = cached.Meta.Copy();
            offset = cached.Offset;
        }
        else
        {
            meta = fresh();
            offset = 0;
        }
        if (offset < size)
        {
            offset = History.ReadRecords(file, offset, size, o => fold(meta, o));
            History.PruneHours(meta);
        }
        return (meta, offset);
    }

    /// <summary>Reads what the subagent transcripts of these sessions gained since the last call.</summary>
    public bool RefreshSubagents(IEnumerable<string> sessionIds)
    {
        lock (sync)
        {
            var changed = false;
            foreach (var sessionId in sessionIds.Distinct())
            {
                if (!bySession.TryGetValue(sessionId, out var main)) continue;
                var dir = Path.Combine(Path.ChangeExtension(main, null), "subagents");
                string[] names;
                try { names = Directory.GetFiles(dir); } catch { continue; }
                foreach (var file in names.Where(f => History.SubagentFile().IsMatch(Path.GetFileName(f))))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        subFiles.TryGetValue(file, out var cached);
                        if (cached is not null && cached.Size == info.Length && cached.Modified == info.LastWriteTimeUtc.Ticks) continue;
                        var (meta, offset) = Scan(file, info.Length, cached, () => new Conversation { SessionId = sessionId }, History.FoldSubagentRecord);
                        subFiles[file] = new Entry { Size = info.Length, Modified = info.LastWriteTimeUtc.Ticks, Offset = offset, Meta = meta };
                        changed = true;
                    }
                    catch (IOException) { /* being written or deleted right now; next time */ }
                    catch (UnauthorizedAccessException) { /* the same */ }
                }
            }
            if (changed) ScheduleSave();
            return changed;
        }
    }

    /// <summary>Everything a conversation used, subagents included (as far as RefreshSubagents has read them).</summary>
    public Tokens? TokensFor(string sessionId)
    {
        lock (sync)
        {
            if (!bySession.TryGetValue(sessionId, out var file)) return null;
            var total = files[file].Meta.Tokens.Copy();
            foreach (var entry in subFiles.Values.Where(e => e.Meta.SessionId == sessionId)) total.Add(entry.Meta.Tokens);
            return total;
        }
    }

    /// <summary>What the conversation's subagents used (as far as RefreshSubagents has read them): the part of <see cref="TokensFor"/> that isn't the main conversation's.</summary>
    public Tokens? SubagentTokensFor(string sessionId)
    {
        lock (sync)
        {
            if (!bySession.ContainsKey(sessionId)) return null;
            var total = new Tokens();
            foreach (var entry in subFiles.Values.Where(e => e.Meta.SessionId == sessionId)) total.Add(entry.Meta.Tokens);
            return total;
        }
    }

    /// <summary>Tokens each conversation used since a time (ms), subagents included, most first.</summary>
    public List<(Conversation Meta, long Tokens)> UsageSince(long since)
    {
        lock (sync)
        {
            var from = since / 3600000;
            var totals = new Dictionary<string, long>();
            foreach (var entry in files.Values.Concat(subFiles.Values))
            {
                var used = entry.Meta.TokenHours.Where(h => h.Key >= from).Sum(h => h.Value);
                if (used != 0) totals[entry.Meta.SessionId] = totals.GetValueOrDefault(entry.Meta.SessionId) + used;
            }
            return totals.Where(t => bySession.ContainsKey(t.Key))
                .Select(t => (files[bySession[t.Key]].Meta, t.Value))
                .OrderByDescending(t => t.Value)
                .ToList();
        }
    }

    public void Rebuild()
    {
        lock (sync)
        {
            files.Clear();
            subFiles.Clear();
            bySession.Clear();
            Refresh();
        }
    }

    private void ScheduleSave()
    {
        saveTimer ??= new Timer(_ => SaveNow());
        saveTimer.Change(2000, Timeout.Infinite);
    }

    public void SaveNow()
    {
        lock (sync)
        {
            saveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            // The cache is an optimization; a failed write only costs a rescan.
            try { JsonFiles.WriteTextAtomic(cacheFile, JsonSerializer.Serialize(new Cache { Version = CacheVersion, Files = files, SubFiles = subFiles })); } catch { }
        }
    }

    /// <summary>Conversations with at least one real prompt, newest first.</summary>
    public List<Conversation> List()
    {
        lock (sync) return files.Values.Select(e => e.Meta).Where(m => m.UserTurns > 0).OrderByDescending(m => m.UpdatedAt ?? 0).ToList();
    }

    public Conversation? Get(string sessionId)
    {
        lock (sync) return bySession.TryGetValue(sessionId, out var file) ? files[file].Meta : null;
    }

    /// <summary>Changes whenever the transcript does, so a view knows to read it again.</summary>
    public string? Stamp(string sessionId)
    {
        lock (sync) return bySession.TryGetValue(sessionId, out var file) ? $"{files[file].Size}:{files[file].Modified}" : null;
    }

    public string? FileFor(string sessionId)
    {
        lock (sync) return bySession.GetValueOrDefault(sessionId);
    }
}

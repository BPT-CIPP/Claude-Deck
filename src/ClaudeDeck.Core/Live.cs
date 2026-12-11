using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>What a running Claude Code process says about itself, in sessions/&lt;pid&gt;.json.</summary>
public sealed record SessionRecord(
    int Pid, string? SessionId, string? Cwd, string? Kind, string? Status, string? WaitingFor, long? StatusUpdatedAt, long? UpdatedAt,
    string? Name, string? NameSource, long? StartedAt, long? ProcStart);

/// <summary>
/// One session as the window lists it: a terminal of Claude Deck's own ("embedded"), or a Claude
/// Code process started elsewhere ("external").
/// </summary>
public sealed record SessionView
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public string Name { get; init; } = "";
    public string Color { get; init; } = "";
    public string? Cwd { get; init; }
    /// <summary>running, exited or failed.</summary>
    public string State { get; init; } = "running";
    /// <summary>While it runs: starting, busy, idle or waiting.</summary>
    public string? Status { get; init; }
    public string? WaitingFor { get; init; }
    public long? StatusSince { get; init; }
    /// <summary>When it ended, which clearing old ended sessions counts from; null while it runs.</summary>
    public long? EndedAt { get; init; }
    public string? SessionId { get; init; }
    public int? ClaudePid { get; init; }
    public int? ExitCode { get; init; }
    public long? LaunchedAt { get; init; }
    public string? Command { get; init; }
    public string? Note { get; init; }
    public string? LaunchError { get; init; }
    /// <summary>Something drawn to show; after a restart there's only the transcript.</summary>
    public bool Screen { get; init; }
    /// <summary>An outside session's process creation time (a Windows FILETIME), to tell it from a reused pid.</summary>
    public long? ProcStart { get; init; }

    // From the transcript.
    public string? Title { get; init; }
    public string? LastPrompt { get; init; }
    public string? GitBranch { get; init; }
    public string? Model { get; init; }
    public double? CostUSD { get; init; }
    public int UserTurns { get; init; }
    public long? ContextTokens { get; init; }
    /// <summary>The conversation's tokens, subagents included.</summary>
    public Tokens? Tokens { get; init; }
    /// <summary>The part of <see cref="Tokens"/> the conversation's subagents used.</summary>
    public Tokens? SubagentTokens { get; init; }
    public string? TranscriptStamp { get; init; }

    public bool IsExternal => Kind == "external";
    /// <summary>needs-you, working, idle or ended: the lane it is listed under, and its lamp.</summary>
    public string Lane => State != "running" ? "ended" : Status == "waiting" ? "needs-you" : Status is "busy" or "starting" ? "working" : "idle";
}

/// <summary>Worth telling the person about: a session needs them, finished its turn, or ended.</summary>
public sealed record SessionNotice(string Id, string Kind, string Label, string? Detail);

/// <summary>
/// The live view of every Claude session on this PC, from local files: Claude Code's own status
/// records, Claude Deck's terminals, and the transcripts (titles, last prompt, branch, usage).
/// </summary>
public sealed partial class Live : IDisposable
{
    private const long DayMs = 24L * 3600 * 1000;

    [GeneratedRegex("^\\d+\\.json$")]
    private static partial Regex RecordFile();

    private readonly TerminalManager terminals;
    private readonly HistoryIndex history;
    private readonly object sync = new();
    private readonly Dictionary<string, (string? Status, string State, string? WaitingFor)> previous = [];
    private string lastJson = "";
    private Timer? timer;
    private Timer? pokeTimer;
    private FileSystemWatcher? watcher;
    private int ticking;
    private bool again;

    public IReadOnlyList<SessionView> Sessions { get; private set; } = [];

    /// <summary>The list changed.</summary>
    public event Action<IReadOnlyList<SessionView>>? Changed;
    public event Action<SessionNotice>? Notice;

    public Live(TerminalManager terminals, HistoryIndex history)
    {
        this.terminals = terminals;
        this.history = history;
        // Terminal changes are pushed, so the session list reacts at once.
        terminals.Changed += (_, _) => Poke(30);
    }

    public static bool IsPidAlive(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch { return true; } // there, and not ours to look at
    }

    public static Dictionary<int, SessionRecord> ReadSessionRecords()
    {
        var records = new Dictionary<int, SessionRecord>();
        string[] files;
        try { files = Directory.GetFiles(DeckPaths.SessionsDir()); } catch { return records; }
        foreach (var file in files.Where(f => RecordFile().IsMatch(Path.GetFileName(f))))
        {
            if (JsonFiles.Read<SessionRecord>(file) is { Pid: > 0 } record && IsPidAlive(record.Pid)) records[record.Pid] = record;
        }
        return records;
    }

    /// <summary>
    /// Whether pid is still the process that wrote a session record. Claude Code records its
    /// process's creation time there (procStart, a Windows FILETIME); a record left behind by a
    /// killed Claude can name a pid Windows has since given to another program, which has a
    /// different creation time. Without procStart (older Claude Code), it can't tell.
    /// </summary>
    public static bool IsSameProcess(int pid, long? procStart)
    {
        if (procStart is not { } recorded) return true;
        try
        {
            using var process = Process.GetProcessById(pid);
            // FILETIME counts 100 ns steps; allow a second either way for rounding.
            return Math.Abs(process.StartTime.ToFileTimeUtc() - recorded) <= 10_000_000;
        }
        catch { return false; }
    }

    /// <summary>
    /// Ends a Claude Code process that was started outside Claude Deck, once it is sure the pid
    /// still names that process.
    /// </summary>
    public static void EndOutside(int pid, long? procStart)
    {
        if (!IsPidAlive(pid)) return;
        if (!IsSameProcess(pid, procStart))
            throw new UserError("That process is no longer the Claude Code session it was: Windows has given its number to another program. Nothing was ended.", 409);
        try
        {
            using var process = Process.GetProcessById(pid);
            process.Kill();
            process.WaitForExit(5000);
        }
        catch (ArgumentException) { /* it ended by itself meanwhile */ }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new UserError($"Windows would not end that session: {ex.Message}", 500);
        }
    }

    public void Start()
    {
        Tick();
        timer = new Timer(_ => Tick(), null, 1500, 1500);
        try
        {
            Directory.CreateDirectory(DeckPaths.SessionsDir());
            watcher = new FileSystemWatcher(DeckPaths.SessionsDir()) { EnableRaisingEvents = true };
            watcher.Created += (_, _) => Poke();
            watcher.Changed += (_, _) => Poke();
            watcher.Deleted += (_, _) => Poke();
            // A watched folder that's deleted ends its watcher; the timer covers it from then on.
            watcher.Error += (_, _) => { };
        }
        catch { /* the timer still covers it */ }
    }

    // Claude processes of Claude Deck's own that aren't sessions (the model list probe), by pid:
    // they write a status record too, and would show as outside sessions otherwise.
    private readonly HashSet<int> ignored = [];

    public void Ignore(int pid)
    {
        lock (sync) ignored.Add(pid);
        Poke(0);
    }

    public void Release(int pid)
    {
        lock (sync) ignored.Remove(pid);
        Poke(0);
    }

    public void Poke(int delayMs = 150)
    {
        lock (sync)
        {
            pokeTimer ??= new Timer(_ => Tick());
            pokeTimer.Change(delayMs, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        timer?.Dispose();
        pokeTimer?.Dispose();
        watcher?.Dispose();
    }

    /// <summary>Works the list out again. One at a time: a call during another runs once that one is done.</summary>
    public void Tick()
    {
        if (Interlocked.Exchange(ref ticking, 1) == 1)
        {
            again = true;
            return;
        }
        try
        {
            do
            {
                again = false;
                history.RefreshIfOlderThan(2500);
                // Subagents' token usage, for the sessions shown.
                history.RefreshSubagents(Sessions.Select(s => s.SessionId).OfType<string>());
                Compute();
            } while (again);
        }
        catch (Exception) { /* a file in the middle of being written; the next tick reads it */ }
        finally
        {
            Interlocked.Exchange(ref ticking, 0);
        }
    }

    private SessionView Describe(SessionView view)
    {
        if (view.SessionId is not { } sessionId) return view;
        var meta = history.Get(sessionId);
        return view with
        {
            TranscriptStamp = history.Stamp(sessionId),
            Tokens = history.TokensFor(sessionId),
            SubagentTokens = history.SubagentTokensFor(sessionId),
            Title = meta?.Title,
            LastPrompt = meta?.LastPrompt,
            GitBranch = meta?.GitBranch,
            Model = meta?.Model,
            CostUSD = meta?.CostUSD,
            UserTurns = meta?.UserTurns ?? 0,
            ContextTokens = meta?.ContextTokens,
            Cwd = view.Cwd ?? meta?.Cwd,
            // An ended session's time is when its conversation was last active, as History shows
            // it: Claude Deck's own clock starts again whenever it does, so an ended session
            // restored at start-up would otherwise read "just now".
            StatusSince = view.State == "exited" && meta?.UpdatedAt is { } active ? active : view.StatusSince,
            // One that ended under a Claude Deck that didn't note when counts from when its
            // conversation was last active, or with no conversation from when it started.
            EndedAt = view.State == "running" ? null : view.EndedAt ?? meta?.UpdatedAt ?? view.LaunchedAt,
        };
    }

    private void Compute()
    {
        var records = ReadSessionRecords();
        var claimed = new HashSet<int>();
        var sessions = new List<SessionView>();
        var notices = new List<SessionNotice>();

        // Claude's status comes from its own record, found by its pid, or failing that by the
        // conversation's id (a record is claimed only once).
        foreach (var t in terminals.List())
        {
            var record = t.ClaudePid is { } pid ? records.GetValueOrDefault(pid) : null;
            if (record is null && t.SessionId is not null && t.State == "running")
                record = records.Values.FirstOrDefault(r => r.SessionId == t.SessionId && !claimed.Contains(r.Pid));
            if (record is not null)
            {
                claimed.Add(record.Pid);
                terminals.Learn(t.Id, record.SessionId); // the conversation's id changes after /clear
            }
            var running = t.State == "running";
            var view = Describe(new SessionView
            {
                Id = t.Id, Kind = "embedded", Name = t.Name, Color = t.Color, Cwd = t.Cwd, State = t.State,
                Status = running ? record is null ? "starting" : record.Status ?? "idle" : null,
                WaitingFor = running && record?.Status == "waiting" ? record.WaitingFor ?? "input needed" : null,
                StatusSince = record?.StatusUpdatedAt ?? record?.UpdatedAt ?? t.StatusSince,
                EndedAt = t.EndedAt, SessionId = record?.SessionId ?? t.SessionId, ClaudePid = record?.Pid ?? t.ClaudePid,
                ExitCode = t.ExitCode, LaunchedAt = t.LaunchedAt, Command = t.Command, Note = t.Note, LaunchError = t.LaunchError, Screen = t.Screen,
            });
            sessions.Add(view);
            if (Transition(view) is { } notice) notices.Add(notice);
        }
        // Terminals that were removed leave the list; forget their last status too.
        foreach (var id in previous.Keys.Where(id => sessions.All(s => s.Id != id)).ToList()) previous.Remove(id);

        if (Prefs.Load().Flag("showExternal"))
        {
            HashSet<int> skipped;
            lock (sync) skipped = [.. ignored];
            sessions.AddRange(records.Values.Where(r => !claimed.Contains(r.Pid) && !skipped.Contains(r.Pid))
                .Select(r => Describe(new SessionView
                {
                    Id = $"pid:{r.Pid}", Kind = "external", Cwd = r.Cwd, State = "running",
                    Name = r.NameSource == "derived" ? "" : r.Name ?? "",
                    Status = r.Status ?? "idle",
                    WaitingFor = r.Status == "waiting" ? r.WaitingFor ?? "input needed" : null,
                    StatusSince = r.StatusUpdatedAt ?? r.UpdatedAt, SessionId = r.SessionId, ClaudePid = r.Pid, LaunchedAt = r.StartedAt, ProcStart = r.ProcStart,
                }))
                .OrderByDescending(s => s.StatusSince ?? 0));
        }

        var json = JsonSerializer.Serialize(sessions);
        if (json != lastJson)
        {
            lastJson = json;
            Sessions = sessions;
            Changed?.Invoke(sessions);
        }
        foreach (var notice in notices) Notice?.Invoke(notice);
    }

    /// <summary>A notice when one of Claude Deck's own sessions changes status in a way worth telling.</summary>
    private SessionNotice? Transition(SessionView view)
    {
        previous.TryGetValue(view.Id, out var before);
        var known = previous.ContainsKey(view.Id);
        previous[view.Id] = (view.Status, view.State, view.WaitingFor);
        if (!known) return null;
        var label = view.Name != "" ? view.Name : view.Title ?? Path.GetFileName(view.Cwd?.TrimEnd('\\', '/')) ?? "";
        if (view.Status == "waiting" && (before.Status != "waiting" || before.WaitingFor != view.WaitingFor)) return new(view.Id, "waiting", label, view.WaitingFor);
        if (before.Status == "busy" && view.Status == "idle") return new(view.Id, "finished", label, view.Title);
        if (before.State == "running" && view.State == "exited") return new(view.Id, "exited", label, null);
        return null;
    }

    /// <summary>
    /// Takes sessions off the list once they've been ended for as long as Preferences says
    /// (clearEnded, clearEndedDays), as Clear all does. The conversations stay in History. Each
    /// is looked at again as it's removed: one resumed a moment ago is running, and stays.
    /// Returns how many were removed.
    /// </summary>
    public int ClearEnded(long? now = null)
    {
        var prefs = Prefs.Load();
        if (!prefs.Flag("clearEnded")) return 0;
        var cutoff = (now ?? Clock.Now()) - prefs.Number("clearEndedDays") * DayMs;
        var ended = terminals.List().Where(t => t.State is "exited" or "failed").Select(t => t.Id).ToHashSet();
        var cleared = 0;
        foreach (var session in Sessions.Where(s => s.EndedAt is { } at && at <= cutoff && ended.Contains(s.Id)))
        {
            _ = terminals.End(session.Id, remove: true);
            cleared++;
        }
        if (cleared > 0) Poke(0);
        return cleared;
    }
}

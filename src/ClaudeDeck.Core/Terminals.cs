using System.Collections;
using System.Text;
using System.Threading.Channels;

namespace ClaudeDeck;

/// <summary>A terminal as the window lists it.</summary>
public sealed record TerminalSummary(
    string Id, string Name, string Color, string Cwd, string State, int? ExitCode, long LaunchedAt, long StatusSince, long? EndedAt,
    string? SessionId, int? ClaudePid, string Command, int Cols, int Rows, bool Screen, string? Note, string? LaunchError)
{
    public string Kind => "embedded";
}

/// <summary>What shows a terminal: the pane in the window, or a test standing in for it.</summary>
public interface ITerminalViewer
{
    /// <summary>The size the console draws at.</summary>
    void Size(int cols, int rows);
    /// <summary>Clear the screen: everything drawn so far follows.</summary>
    void Reset();
    void Data(byte[] bytes);
    /// <summary>
    /// Everything kept has been sent; what follows is new. A viewer acts on some output only from
    /// here on: a clipboard write from earlier (OSC 52) mustn't be done again on every reconnect.
    /// </summary>
    void Live();
    void Exit(int? exitCode);
}

/// <summary>
/// Terminal sessions inside Claude Deck: Claude Code with its full terminal interface, running in
/// a pseudo-console (<see cref="PseudoConsole"/>) and drawn in the window by xterm.js.
///
/// Keystrokes go down and the screen comes back as VT sequences, relayed as they are. The last
/// 512 KB of output is kept so a viewer that attaches (again) can draw the screen as it is. These
/// are children of Claude Deck and end when it stops; the list of them (terminals.json) survives,
/// so an ended one stays listed, ready to resume or remove.
/// </summary>
public sealed class TerminalManager
{
    // Until the window says how big its terminal is; the console repaints everything when told.
    public static readonly (int Cols, int Rows) DefaultSize = (120, 30);
    private static readonly (int Cols, int Rows) MinSize = (20, 5);
    private static readonly (int Cols, int Rows) MaxSize = (500, 300);
    private const int ScrollbackBytes = 512 * 1024;
    private const int EndGraceMs = 3000; // after Ctrl+C twice, before the process tree is ended by force
    private const int EndLimitMs = 10000; // End gives up waiting after this
    private static readonly byte[] CtrlC = [0x03];
    private const string RestartNote = "Claude Deck restarted. Resume to continue this conversation.";

    private sealed class Term
    {
        public required string Id;
        public string Name = "";
        public string Color = "";
        public string Cwd = "";
        public LaunchOptions Options = new();
        public string? SessionId; // expected at first; the latest from Claude's own status file once it runs
        public PseudoConsole? Pty;
        public Channel<byte[]>? Keys;
        public Task Finished = Task.CompletedTask;
        public int? ClaudePid;
        public string State = "starting";
        public long? EndedAt; // when its process last ended: what clearing old ended sessions counts from
        public int? ExitCode;
        public long LaunchedAt = Clock.Now();
        public long StatusSince = Clock.Now();
        public int Cols = DefaultSize.Cols;
        public int Rows = DefaultSize.Rows;
        public readonly List<byte[]> Scrollback = [];
        public int ScrollbackSize;
        // Chunks dropped off the front of the kept output so far, and the count of chunks
        // (dropped or kept) before the last full repaint of the screen. Once the front has been
        // dropped past that repaint, the kept output no longer builds the screen (see Repaint).
        public long Dropped;
        public long BaselineAt;
        public bool Stale => Dropped > BaselineAt;
        public readonly TerminalModes Modes = new();
        public readonly List<ITerminalViewer> Viewers = [];
        public string Command = "";
        public string? Note;
        public string? LaunchError;
        public bool Removing; // taken off the list once its process is gone
    }

    /// <summary>A row of terminals.json.</summary>
    private sealed record Saved(string Id, string? Name, string? Color, string? Cwd, LaunchOptions? Options, string? SessionId, long? LaunchedAt, string? Command, long? EndedAt);

    private readonly object sync = new();
    private readonly string file;
    private readonly Dictionary<string, Term> terms = [];
    private Timer? saveTimer;

    /// <summary>A terminal changed, or (with Removed) left the list.</summary>
    public event Action<TerminalSummary, bool>? Changed;

    /// <summary>Told when something happens that is worth a line in the log; set by the window.</summary>
    public Action<string>? Diagnostic { get; set; }

    public TerminalManager(string? file = null)
    {
        this.file = file ?? Path.Combine(DeckPaths.DataDir(), "terminals.json");
        foreach (var s in JsonFiles.Read<List<Saved>>(this.file) ?? [])
        {
            if (s is null || string.IsNullOrEmpty(s.Id)) continue;
            // Processes end with Claude Deck; the conversation stays, so these come back as ended.
            terms[s.Id] = new Term
            {
                Id = s.Id, Name = s.Name ?? "", Color = s.Color ?? "", Cwd = s.Cwd ?? "", Options = s.Options ?? new(),
                SessionId = s.SessionId, LaunchedAt = s.LaunchedAt ?? Clock.Now(), Command = s.Command ?? "", EndedAt = s.EndedAt,
                State = "exited", Note = RestartNote,
            };
        }
    }

    // ---- lifecycle -----------------------------------------------------------------------------
    /// <summary>
    /// Why Claude Code didn't start, in words the person can act on. Windows reads a claude.exe
    /// that is empty or only partly written as no program at all (193) or one for another version
    /// of Windows (216): that's what a session started while Claude Code updates itself meets.
    /// </summary>
    internal static string CouldNotStart(string claudePath, Exception ex) =>
        ex is System.ComponentModel.Win32Exception { NativeErrorCode: 193 or 216 }
            ? $"Claude Code's program file isn't complete right now ({claudePath}). That happens while Claude Code is updating itself: wait a minute, then start the session again. If it keeps happening, reinstall Claude Code."
            : $"Claude Code could not start: {ex.Message}";

    public TerminalSummary Create(LaunchOptions rawOptions)
    {
        var (o, claude) = Launch.Preflight(rawOptions);
        var sessionId = o.Mode == "new" ? Guid.NewGuid().ToString() : o.Mode == "resume" && !o.Fork ? o.ResumeId : null;
        var term = new Term
        {
            Id = Guid.NewGuid().ToString(), Name = o.Name, Color = o.Color, Cwd = o.Cwd, SessionId = sessionId,
            Options = o with { Prompt = "", Mode = "new", ResumeId = "", Fork = false, Worktree = "" },
        };
        // The first prompt goes on the command line, as it does for a Windows Terminal tab.
        var (args, _) = Launch.BuildArgs(o, sessionId);
        lock (sync)
        {
            try { Start(term, claude.Path, args); }
            catch (Exception ex) { throw new UserError(CouldNotStart(claude.Path, ex), 500); }
            terms[term.Id] = term;
            Save();
        }
        return Notify(term);
    }

    public TerminalSummary Resume(string id)
    {
        lock (sync)
        {
            var term = Get(id);
            if (term.Pty is not null) return Summary(term);
            if (term.SessionId is null) throw new UserError("This session never started a conversation, so there is nothing to resume.");
            var claude = ClaudeLocator.Require(Prefs.Load());
            Launch.RequireFolder(term.Cwd);
            Billing.RequirePlan(term.Cwd, Args.Parse(term.Options.ExtraArgs));
            var (args, _) = Launch.BuildArgs(Launch.Normalize(term.Options with { Cwd = term.Cwd, Mode = "resume", ResumeId = term.SessionId, Fork = false }), null);
            term.ExitCode = null;
            term.Note = term.LaunchError = null;
            term.Scrollback.Clear();
            term.ScrollbackSize = 0;
            term.Dropped = term.BaselineAt = 0;
            term.Modes.Clear();
            term.ClaudePid = null;
            try
            {
                Start(term, claude.Path, args);
            }
            catch (Exception ex)
            {
                term.State = "failed";
                term.LaunchError = CouldNotStart(claude.Path, ex);
                term.StatusSince = Clock.Now();
                term.EndedAt = term.StatusSince;
                Notify(term);
                throw new UserError(term.LaunchError, 500);
            }
            Save();
            return Notify(term);
        }
    }

    private void Start(Term term, string claudePath, List<string> args)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables()) environment[(string)entry.Key] = (string?)entry.Value ?? "";
        // Claude must see a session of the person's own: nested inside another Claude Code session
        // it keeps no transcript and writes no status file (docs/CLAUDE-CODE-INTERNALS.md).
        environment.Remove("CLAUDECODE");
        environment.Remove("CLAUDE_CODE_CHILD_SESSION");

        var pty = PseudoConsole.Start(Args.CommandLine([.. ClaudeLocator.StartCommand(claudePath), .. args]), term.Cwd, environment, term.Cols, term.Rows);
        var keys = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        term.Pty = pty;
        term.Keys = keys;
        term.ClaudePid = pty.ProcessId;
        term.State = "running";
        term.EndedAt = null;
        term.StatusSince = Clock.Now();
        term.Removing = false;
        term.Command = Launch.DisplayCommand(args);

        // The console takes pasted text slowly (about 10 KB a second), so keystrokes queue here
        // and the caller never waits on it.
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var bytes in keys.Reader.ReadAllAsync())
                {
                    pty.Input.Write(bytes);
                    pty.Input.Flush();
                }
            }
            catch { /* the program ended first */ }
        });
        var reading = Task.Run(() =>
        {
            var buffer = new byte[64 * 1024];
            try
            {
                int n;
                while ((n = pty.Output.Read(buffer, 0, buffer.Length)) > 0) Output(term, buffer.AsSpan(0, n).ToArray());
            }
            catch { /* the console closed */ }
        });
        term.Finished = Task.Run(async () =>
        {
            var code = await pty.Exit;
            await Task.WhenAny(reading, Task.Delay(2000)); // the last of the screen
            OnExit(term, pty, code);
        });
    }

    private void Output(Term term, byte[] chunk)
    {
        lock (sync)
        {
            term.Scrollback.Add(chunk);
            term.ScrollbackSize += chunk.Length;
            term.Modes.Feed(chunk);
            while (term.ScrollbackSize > ScrollbackBytes && term.Scrollback.Count > 1)
            {
                term.ScrollbackSize -= term.Scrollback[0].Length;
                term.Scrollback.RemoveAt(0);
                term.Dropped++;
            }
            foreach (var viewer in term.Viewers) viewer.Data(chunk);
        }
    }

    private void OnExit(Term term, PseudoConsole pty, int code)
    {
        lock (sync)
        {
            if (term.Pty != pty) return;
            term.Pty = null;
            term.Keys?.Writer.TryComplete();
            term.Keys = null;
            pty.Dispose();
            term.State = "exited";
            term.ExitCode = code;
            term.ClaudePid = null;
            term.StatusSince = Clock.Now();
            term.EndedAt = term.StatusSince;
            foreach (var viewer in term.Viewers) viewer.Exit(code);
            if (term.Removing)
            {
                Remove(term);
                return;
            }
            Save();
        }
        Notify(term);
    }

    /// <summary>
    /// Ctrl+C twice, as in the terminal, so Claude ends cleanly and its transcript is complete; then
    /// the whole process tree by force if it is still there after a few seconds. Completes once the
    /// program is gone. The terminal stays listed as ended, ready to resume (the conversation is in
    /// History too, once it had a prompt); remove takes it off the list. A note says why it ended
    /// (the session's header shows it; resuming the session clears it).
    /// </summary>
    public Task End(string id, bool remove = false, string? note = null)
    {
        lock (sync)
        {
            var term = Get(id);
            term.Removing = remove;
            if (note is not null && term.Pty is not null) term.Note = note;
            if (term.Pty is not null) return Stop(term);
            if (remove) Remove(term);
            return Task.CompletedTask;
        }
    }

    private static async Task Stop(Term term)
    {
        var pty = term.Pty!;
        var keys = term.Keys!;
        keys.Writer.TryWrite(CtrlC);
        await Task.WhenAny(term.Finished, Task.Delay(300));
        keys.Writer.TryWrite(CtrlC);
        if (await Task.WhenAny(term.Finished, Task.Delay(EndGraceMs)) != term.Finished) pty.KillTree();
        await Task.WhenAny(term.Finished, Task.Delay(EndLimitMs - EndGraceMs));
    }

    /// <summary>
    /// Used when Claude Deck closes. These end with it either way; this way Claude gets to finish
    /// its transcript. They stay listed (as ended) so they can be resumed next time.
    /// </summary>
    public async Task EndAll()
    {
        Task[] stopping;
        lock (sync) stopping = terms.Values.Where(t => t.Pty is not null).Select(Stop).ToArray();
        await Task.WhenAll(stopping);
        SaveNow();
    }

    private void Remove(Term term)
    {
        terms.Remove(term.Id);
        Save();
        Changed?.Invoke(Summary(term), true);
    }

    private void Save()
    {
        saveTimer ??= new Timer(_ => SaveNow());
        saveTimer.Change(300, Timeout.Infinite);
    }

    public void SaveNow()
    {
        List<Saved> rows;
        lock (sync)
        {
            saveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            rows = terms.Values.Select(t => new Saved(t.Id, t.Name, t.Color, t.Cwd, t.Options, t.SessionId, t.LaunchedAt, t.Command, t.EndedAt)).ToList();
        }
        try { JsonFiles.WriteAtomic(file, rows); } catch { /* retried on the next change */ }
    }

    // ---- the viewer's side ---------------------------------------------------------------------
    /// <summary>
    /// Shows this terminal to a viewer: the size the console draws at, everything drawn so far,
    /// Live once that's all sent, then each new piece as it comes. Dispose the result to stop.
    /// </summary>
    public IDisposable Attach(string id, ITerminalViewer viewer)
    {
        lock (sync)
        {
            var term = Get(id);
            viewer.Size(term.Cols, term.Rows);
            viewer.Reset();
            // The modes set once, early, may be in the dropped part of the kept output.
            if (term.Dropped > 0 && term.Modes.Restore() is { Length: > 0 } modes) viewer.Data(modes);
            if (term.Scrollback.Count > 0) viewer.Data(term.Scrollback.SelectMany(chunk => chunk).ToArray());
            viewer.Live();
            if (term.Pty is not null && term.Stale)
            {
                Diagnostic?.Invoke($"Terminal {term.Id}: repainting a screen whose oldest output was dropped (dropped chunks {term.Dropped}, last full draw at {term.BaselineAt}, kept {term.ScrollbackSize} bytes in {term.Scrollback.Count} chunks)");
                Repaint(term);
            }
            if (term.Pty is null) viewer.Exit(term.ExitCode);
            term.Viewers.Add(viewer);
            return new Detach(() => { lock (sync) term.Viewers.Remove(viewer); });
        }
    }

    /// <summary>
    /// The console writes only what changed on its screen, so the kept output builds the screen
    /// only from its very beginning (or from a repaint). Once the oldest output has been dropped to
    /// stay within the cap, replaying the rest leaves holes: whatever was drawn once and not changed
    /// since (the rules around the prompt, the footer) is missing, and Claude Code, which also
    /// redraws only what changed, never draws it again. A change of the console's size makes both
    /// the console and Claude Code draw the whole screen, so the size is nudged by a row and put
    /// back, and the kept output counts from there.
    /// </summary>
    private void Repaint(Term term)
    {
        var pty = term.Pty!;
        term.BaselineAt = term.Dropped + term.Scrollback.Count;
        _ = Task.Run(async () =>
        {
            try
            {
                lock (sync)
                {
                    if (term.Pty != pty) return;
                    pty.Resize(term.Cols, term.Rows > MinSize.Rows ? term.Rows - 1 : term.Rows + 1);
                }
                await Task.Delay(150);
                lock (sync)
                {
                    if (term.Pty != pty) return;
                    pty.Resize(term.Cols, term.Rows);
                }
            }
            catch { /* the console closed */ }
        });
    }

    /// <summary>
    /// Has the console and Claude Code draw the session's whole screen again (a nudge of the console's
    /// size, see <see cref="Repaint"/>): the way to fill in a screen that shows missing lines.
    /// </summary>
    public void Redraw(string id)
    {
        lock (sync)
        {
            var term = Get(id);
            if (term.Pty is null) throw new UserError("This terminal has ended. Resume it first.", 409);
            Repaint(term);
        }
    }

    private sealed class Detach(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    /// <summary>
    /// Keystrokes (or pasted text) for Claude. binary: bytes as a latin1 string, for what isn't
    /// text (mouse reports).
    /// </summary>
    public void Write(string id, string data, bool binary = false)
    {
        lock (sync)
        {
            var term = Get(id);
            if (term.Keys is null) throw new UserError("This terminal has ended. Resume it first.", 409);
            term.Keys.Writer.TryWrite((binary ? Encoding.Latin1 : Encoding.UTF8).GetBytes(data));
        }
    }

    public (int Cols, int Rows) Resize(string id, int cols, int rows)
    {
        lock (sync)
        {
            var term = Get(id);
            var size = (Cols: Math.Clamp(cols, MinSize.Cols, MaxSize.Cols), Rows: Math.Clamp(rows, MinSize.Rows, MaxSize.Rows));
            if (size.Cols == term.Cols && size.Rows == term.Rows) return size;
            term.Cols = size.Cols;
            term.Rows = size.Rows;
            term.Pty?.Resize(size.Cols, size.Rows);
            return size;
        }
    }

    // ---- bookkeeping ---------------------------------------------------------------------------
    /// <summary>
    /// What Claude's own status file says: the conversation's current id, which changes after
    /// /clear. Kept quietly: the one reading status files is the one looking.
    /// </summary>
    public void Learn(string id, string? sessionId)
    {
        lock (sync)
        {
            if (terms.TryGetValue(id, out var term) && !string.IsNullOrEmpty(sessionId)) term.SessionId = sessionId;
        }
    }

    public TerminalSummary Update(string id, string? name = null, string? color = null)
    {
        lock (sync)
        {
            var term = Get(id);
            if (name is not null) term.Name = name.Trim() is { Length: > 120 } trimmed ? trimmed[..120] : name.Trim();
            // A tag that doesn't exist (deleted since a menu was drawn) leaves the session untagged.
            if (color is not null) term.Color = color == "" || Tags.Exists(color) ? color : "";
            Save();
            return Notify(term);
        }
    }

    public List<TerminalSummary> List()
    {
        lock (sync) return terms.Values.Select(Summary).ToList();
    }

    public TerminalSummary? Find(string id)
    {
        lock (sync) return terms.TryGetValue(id, out var term) ? Summary(term) : null;
    }

    /// <summary>Launch options (model, effort, folders...) to reuse when moving this conversation elsewhere.</summary>
    public LaunchOptions OptionsOf(string id)
    {
        lock (sync) return Get(id).Options;
    }

    public TerminalSummary? FindBySession(string sessionId)
    {
        lock (sync) return terms.Values.Where(t => t.Pty is not null && t.SessionId == sessionId).Select(Summary).FirstOrDefault();
    }

    public int RunningCount()
    {
        lock (sync) return terms.Values.Count(t => t.Pty is not null);
    }

    private Term Get(string id) => terms.TryGetValue(id, out var term) ? term : throw new UserError("That terminal is no longer listed.", 404);

    private static TerminalSummary Summary(Term t) => new(
        t.Id, t.Name, t.Color, t.Cwd, t.State, t.ExitCode, t.LaunchedAt, t.StatusSince, t.EndedAt, t.SessionId, t.ClaudePid, t.Command,
        t.Cols, t.Rows, Screen: t.ScrollbackSize > 0, // something drawn to show; after a restart there's only the transcript
        t.Note, t.LaunchError);

    private TerminalSummary Notify(Term term)
    {
        TerminalSummary summary;
        lock (sync) summary = Summary(term);
        Changed?.Invoke(summary, false);
        return summary;
    }
}

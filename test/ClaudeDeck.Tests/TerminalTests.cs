using System.Text;
using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class TerminalTests
{
    /// <summary>Stands in for the terminal pane: keeps what the terminal draws, and whether it ended.</summary>
    private sealed class Viewer : ITerminalViewer
    {
        private readonly MemoryStream drawn = new();
        public List<string> Events { get; } = [];
        public bool Ended { get; private set; }
        public long Bytes { get; private set; }

        public string Text()
        {
            lock (drawn) return Encoding.UTF8.GetString(drawn.ToArray());
        }

        public void Size(int cols, int rows) => Events.Add("size");
        public void Reset() => Events.Add("reset");
        public void Live() => Events.Add("live");

        public void Data(byte[] bytes)
        {
            Events.Add("data");
            Bytes += bytes.Length;
            lock (drawn) drawn.Write(bytes);
        }

        public void Exit(int? exitCode)
        {
            Events.Add("exit");
            Ended = true;
        }
    }

    [Fact]
    public async Task A_program_runs_in_a_pseudo_console_and_its_screen_comes_back()
    {
        var environment = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "");
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var pty = PseudoConsole.Start(Args.CommandLine([cmd, "/c", "echo deck-pty-ok& exit 7"]), Box.Root, environment, 80, 25);
        var screen = new StringBuilder();
        var reading = Task.Run(() =>
        {
            var buffer = new byte[4096];
            int n;
            while ((n = pty.Output.Read(buffer, 0, buffer.Length)) > 0) lock (screen) screen.Append(Encoding.UTF8.GetString(buffer, 0, n));
        });
        Assert.Equal(7, await pty.Exit.WaitAsync(TimeSpan.FromSeconds(20)));
        await reading.WaitAsync(TimeSpan.FromSeconds(10)); // the screen ends once the program has
        Assert.Contains("deck-pty-ok", screen.ToString());
    }

    [Fact]
    public async Task A_terminal_in_the_window_draws_takes_keys_resizes_resumes_and_ends()
    {
        Box.SavePrefs(new JsonObject { ["claudePath"] = Box.FakeClaude });
        var file = Path.Combine(Box.Root, "terminals.json");
        var terms = new TerminalManager(file);
        try
        {
            var term = terms.Create(new() { Mode = "new", Cwd = Box.Root, Color = "cyan", Name = "In the window" });
            Assert.Equal(("embedded", "running"), (term.Kind, term.State));
            var shown = new Viewer();
            var detach = terms.Attach(term.Id, shown);
            await Box.Until(() => shown.Text().Contains("press q to exit"), 30000, "the stand-in's prompt");
            // The pid Claude Deck holds is the one writing Claude Code's own status file.
            var pid = terms.Find(term.Id)!.ClaudePid;
            Assert.NotNull(pid);
            await Box.Until(() => File.Exists(Path.Combine(Box.ClaudeDir, "sessions", $"{pid}.json")), 10000, "the status file by that pid");
            // A resize reaches the console: the stand-in says what it was resized to.
            Assert.Equal((100, 30), terms.Resize(term.Id, 100, 30));
            await Box.Until(() => shown.Text().Contains("size: 100x30"), 10000, "the resize");
            // A keystroke: q ends the stand-in. The terminal stays listed, as ended.
            terms.Write(term.Id, "q");
            await Box.Until(() => terms.Find(term.Id)!.State == "exited", 10000, "the exit");
            Assert.Equal(0, terms.Find(term.Id)!.ExitCode);
            Assert.True(shown.Ended, "the viewer was told");
            Assert.Contains("ended", Assert.Throws<UserError>(() => terms.Write(term.Id, "x")).Message);
            detach.Dispose();
            // A viewer attaching afterwards gets what was drawn, and that it ended.
            var later = new Viewer();
            terms.Attach(term.Id, later).Dispose();
            Assert.Contains("press q to exit", later.Text());
            Assert.True(later.Ended);
            // Live marks where the replay ends: the pane copies Claude Code's OSC 52 clipboard writes
            // only after it, or reopening a terminal would copy its last selection again.
            Assert.Equal(["size", "reset", "data", "live", "exit"], later.Events);
            // Resume: the same conversation, a new run.
            terms.Resume(term.Id);
            Assert.Equal("running", terms.Find(term.Id)!.State);
            var again = new Viewer();
            terms.Attach(term.Id, again);
            await Box.Until(() => again.Text().Contains("--resume"), 30000, "the resumed run");
            // End: the stand-in ignores Ctrl+C (as Claude does a single one), so the tree is ended by
            // force. The terminal stays listed as ended, with its screen, and is in the saved list.
            await terms.End(term.Id);
            Assert.Equal(("exited", true), (terms.Find(term.Id)!.State, terms.Find(term.Id)!.Screen));
            terms.SaveNow();
            var back = new TerminalManager(file).Find(term.Id)!;
            Assert.Equal(("exited", "In the window", term.SessionId, false, "Claude Deck restarted. Resume to continue this conversation."),
                (back.State, back.Name, back.SessionId, back.Screen, back.Note));
            // Remove takes it off the list, and out of the file.
            await terms.End(term.Id, remove: true);
            Assert.Null(terms.Find(term.Id));
            terms.SaveNow();
            Assert.Null(new TerminalManager(file).Find(term.Id));
        }
        finally
        {
            await terms.EndAll();
        }
    }

    [Fact]
    public async Task Redraw_has_the_console_draw_its_whole_screen_again_for_the_viewer()
    {
        Box.SavePrefs(new JsonObject { ["claudePath"] = Box.RedrawClaude });
        var terms = new TerminalManager(Path.Combine(Box.Root, "terminals-redraw-now.json"));
        try
        {
            var term = terms.Create(new() { Mode = "new", Cwd = Box.Root, Name = "Redraw now" });
            var viewer = new Viewer();
            using var attached = terms.Attach(term.Id, viewer);
            const string footer = "bypass permissions on";
            int Drawn() => viewer.Text().Split(footer).Length - 1;
            await Box.Until(() => Drawn() >= 1, 30000, "the footer");
            var before = Drawn();
            terms.Redraw(term.Id);
            await Box.Until(() => Drawn() > before, 15000, "the footer drawn again after Redraw");
            await terms.End(term.Id);
            Assert.Throws<UserError>(() => terms.Redraw(term.Id)); // an ended session has no console to nudge
            Assert.Throws<UserError>(() => terms.Redraw("nobody"));
        }
        finally
        {
            await terms.EndAll();
        }
    }

    [Fact]
    public async Task A_screen_drawn_once_is_drawn_again_for_a_viewer_after_more_output_than_is_kept()
    {
        // The console writes only what changed. After more than the 512 KB kept, the oldest output
        // is gone, and what was drawn once and never changed (the footer) is in none of what is left.
        Box.SavePrefs(new JsonObject { ["claudePath"] = Box.RedrawClaude });
        var terms = new TerminalManager(Path.Combine(Box.Root, "terminals-redraw.json"));
        try
        {
            var term = terms.Create(new() { Mode = "new", Cwd = Box.Root, Name = "Redraw" });
            var first = new Viewer();
            var detach = terms.Attach(term.Id, first);
            await Box.Until(() => first.Text().Contains("bypass permissions on"), 30000, "the footer");
            await Box.Until(() => first.Text().Contains("flood done"), 60000, "the rows rewritten until more than the kept output has passed");
            Assert.True(first.Bytes > 600 * 1024, $"only {first.Bytes} bytes were written");
            detach.Dispose();

            var later = new Viewer();
            using var attached = terms.Attach(term.Id, later);
            await Box.Until(() => later.Text().Contains("bypass permissions on"), 15000, "the footer drawn again for a viewer that comes later");
            // The alternate screen was entered once, at the start, which is among the dropped output.
            Assert.Contains("\u001b[?1049h", later.Text());
        }
        finally
        {
            await terms.EndAll();
        }
    }
}

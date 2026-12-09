using System.Diagnostics;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

/// <summary>
/// What may go to the Recycle Bin. The Recycle Bin call itself is replaced with one that removes
/// the folder, so nothing here reaches the real Recycle Bin.
/// </summary>
public class RecycleTests
{
    private readonly List<string> calls = [];

    public RecycleTests() => Box.Use();

    private static string Scratch()
    {
        var dir = Path.Combine(Box.Root, $"recycle-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Removes the folder, as the Recycle Bin would: only ever pointed at scratch folders made here.</summary>
    private void FakeBin(string full)
    {
        calls.Add(full);
        Directory.Delete(full, recursive: true);
    }

    /// <summary>
    /// Only notes the call, touching nothing: for every case that must be refused, so a broken
    /// check fails the test instead of removing a real folder.
    /// </summary>
    private void NoteOnly(string full) => calls.Add(full);

    private UserError Refused(string? target, params string?[] openIn) =>
        Assert.Throws<UserError>(() => Recycle.RecycleFolder(target, openIn, NoteOnly));

    [Fact]
    public void A_folder_and_what_is_in_it_goes_to_the_Recycle_Bin()
    {
        var dir = Path.Combine(Scratch(), "old project");
        Directory.CreateDirectory(Path.Combine(dir, "src"));
        File.WriteAllText(Path.Combine(dir, "src", "a.txt"), "x");
        // A session open in a folder beside it is no reason to refuse.
        Assert.Equal(dir, Recycle.RecycleFolder($"  {dir}\\ ", [dir + "-other", null, ""], FakeBin));
        Assert.Equal([dir], calls);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Folders_Windows_Claude_Code_or_Claude_Deck_need_are_refused_and_so_is_anything_holding_them()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var windows = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        // Asked through Refusal, which only looks: nothing here is ever handed to a rename or the Recycle Bin.
        foreach (var p in new[] { home, Path.GetDirectoryName(home)!, windows, AppContext.BaseDirectory, Path.GetPathRoot(Path.GetTempPath())!, Box.ClaudeDir, Box.DataDir, Box.Root })
        {
            Assert.Matches("needs|holds|whole drive", Recycle.Refusal(p) ?? $"{p} was not refused");
        }
        Assert.Contains("is a whole drive", Recycle.Refusal(@"\\server\share"));
        Assert.Contains("is a folder Windows, Claude Code or Claude Deck needs", Recycle.Refusal(Box.DataDir.ToUpperInvariant()));
        // The sandbox holds Claude Code's folder (checked before Claude Deck's data), so it names that one.
        Assert.Contains($"holds {Box.ClaudeDir.ToLowerInvariant()}, which", Recycle.Refusal(Box.Root));
        // The sandbox's own folders, through the whole call: refused with nothing touched.
        Assert.Equal(409, Refused(Box.DataDir).Status);
        Assert.Equal(409, Refused(Box.Root).Status);
        Assert.Empty(calls); // the Recycle Bin call never ran
    }

    [Fact]
    public void A_folder_a_session_is_open_in_or_under_is_refused()
    {
        var dir = Scratch();
        Directory.CreateDirectory(Path.Combine(dir, "app"));
        var under = Refused(dir, Path.Combine(dir, "app"));
        Assert.Equal(409, under.Status);
        Assert.Contains($"A session is open in {Path.Combine(dir, "app").ToLowerInvariant()}", under.Message);
        Assert.Contains("session is open in this folder", Refused(dir, dir.ToUpperInvariant()).Message);
        Assert.Empty(calls);
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public void The_folders_sessions_are_open_in_are_those_of_running_sessions()
    {
        SessionView[] sessions =
        [
            new() { Id = "t1", Kind = "embedded", State = "running", Cwd = @"C:\work\a" },
            new() { Id = "t2", Kind = "embedded", State = "ended", Cwd = @"C:\work\b" },
            new() { Id = "pid:1", Kind = "external", State = "running", Cwd = @"C:\work\c" },
            new() { Id = "pid:2", Kind = "external", State = "running", Cwd = null },
        ];
        Assert.Equal([@"C:\work\a", @"C:\work\c"], Recycle.OpenIn(sessions));
    }

    [Fact]
    public void A_missing_folder_a_file_a_relative_path_and_a_link_are_refused()
    {
        var dir = Scratch();
        var file = Path.Combine(dir, "f.txt");
        File.WriteAllText(file, "x");
        var missing = Refused(Path.Combine(dir, "nope"));
        Assert.Equal(404, missing.Status);
        Assert.Contains("not found", missing.Message);
        Assert.Contains("isn't a folder", Refused(file).Message);
        Assert.Contains("Choose a folder", Refused(@"relative\folder").Message);
        Assert.Contains("Choose a folder", Refused(null).Message);
        var target = Path.Combine(dir, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "kept.txt"), "x");
        var link = Path.Combine(dir, "link");
        Junction(link, target);
        Assert.Contains("link to another folder", Refused(link).Message);
        Assert.Empty(calls);
        Assert.True(File.Exists(Path.Combine(target, "kept.txt")));
    }

    [Fact]
    public void A_folder_with_a_file_open_in_it_is_refused_before_the_Recycle_Bin_call()
    {
        var dir = Scratch();
        var file = Path.Combine(dir, "open.txt");
        File.WriteAllText(file, "x");
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var busy = Refused(dir);
            Assert.Equal(409, busy.Status);
            Assert.Contains("in use", busy.Message);
        }
        Assert.Empty(calls);
        Assert.True(File.Exists(file));
        Assert.Equal([dir], Directory.GetDirectories(Path.GetDirectoryName(dir)!, Path.GetFileName(dir) + "*")); // nothing left renamed aside
    }

    [Fact]
    public void A_Recycle_Bin_call_that_fails_or_leaves_the_folder_is_reported()
    {
        var dir = Scratch();
        var failed = Assert.Throws<UserError>(() => Recycle.RecycleFolder(dir, run: _ => throw new IOException("the bin is full")));
        Assert.Equal(500, failed.Status);
        Assert.Contains("Couldn't move", failed.Message);
        Assert.Contains("the bin is full", failed.Message);
        var left = Assert.Throws<UserError>(() => Recycle.RecycleFolder(dir, run: NoteOnly));
        Assert.Equal(500, left.Status);
        Assert.Contains("is still there", left.Message);
        Assert.True(Directory.Exists(dir));
    }

    /// <summary>A junction, which Windows lets any account make (a symbolic link needs a privilege).</summary>
    private static void Junction(string link, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && Directory.Exists(link), $"mklink /J failed: {process.StandardError.ReadToEnd()}");
    }
}

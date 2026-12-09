using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class ClaudeProgramTests
{
    public ClaudeProgramTests() => Box.Use();

    private static string Folder(string name)
    {
        var dir = Path.Combine(Box.Root, $"{name}-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Versions_compare_as_numbers_read_from_what_claude_version_prints()
    {
        Assert.True(ClaudeCode.CompareVersions("2.1.309", "2.1.308 (Claude Code)") > 0);
        Assert.True(ClaudeCode.CompareVersions("2.1.10", "2.1.9") > 0); // not as text
        Assert.Equal(0, ClaudeCode.CompareVersions("2.1.308", "2.1.308 (Claude Code)"));
        Assert.True(ClaudeCode.CompareVersions("2.1.299", "2.2.0") < 0);
        Assert.Equal(0, ClaudeCode.CompareVersions("garbage", "2.1.308")); // can't tell: not newer
        Assert.Equal([2, 1, 308], ClaudeCode.VersionParts("2.1.308 (Claude Code)"));
        Assert.Null(ClaudeCode.VersionParts(null));
    }

    [Fact]
    public void The_newest_release_is_the_one_on_Claude_Codes_own_update_channel()
    {
        // npm's dist-tags for @anthropic-ai/claude-code, as of 2026-10-23.
        JsonNode Tags() => JsonNode.Parse("""{ "latest": "2.1.309", "stable": "2.1.308", "next": "2.1.309" }""")!;
        Assert.Equal(new ClaudeRelease("2.1.309", "latest"), ClaudeCode.LatestRelease("latest", Tags));
        Assert.Equal(new ClaudeRelease("2.1.308", "stable"), ClaudeCode.LatestRelease("stable", Tags));
        Assert.Null(ClaudeCode.LatestRelease("beta", Tags)); // a channel npm has no tag for
        Assert.Null(ClaudeCode.LatestRelease("latest", () => JsonNode.Parse("""{ "latest": "soon" }"""))); // not a version
        var offline = Assert.Throws<InvalidOperationException>(() => ClaudeCode.LatestRelease("latest", () => throw new InvalidOperationException("offline")));
        Assert.Contains("offline", offline.Message);
    }

    [Fact]
    public void Npm_is_asked_only_with_updates_on_and_nonessential_traffic_allowed()
    {
        var calls = 0;
        JsonNode Tags()
        {
            calls++;
            return JsonNode.Parse("""{ "latest": "2.1.309", "stable": "2.1.308" }""")!;
        }
        var on = new AutoUpdate(true, null, "stable");
        var off = new AutoUpdate(false, "DISABLE_AUTOUPDATER", "latest");
        var quiet = new Dictionary<string, string> { ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1" };
        var allowed = new Dictionary<string, string>();

        Assert.Null(ClaudeCode.CheckLatest(Box.FakeClaude, on, Tags, quiet));
        Assert.Null(ClaudeCode.CheckLatest(Box.FakeClaude, off, Tags, allowed));
        Assert.Null(ClaudeCode.CheckLatest(null, on, Tags, allowed)); // no Claude Code found
        Assert.Equal(0, calls);
        // The tests themselves run with the switch set (Box), as the Node tests did.
        Assert.False(ClaudeCode.MayCheckLatest(Box.FakeClaude, on));

        Assert.Equal(new ClaudeRelease("2.1.308", "stable"), ClaudeCode.CheckLatest(Box.FakeClaude, on, Tags, allowed));
        Assert.Equal(1, calls);
        Assert.Null(ClaudeCode.CheckLatest(Box.FakeClaude, on, () => throw new HttpRequestException("offline"), allowed)); // next time
    }

    [Fact]
    public void An_update_is_offered_only_for_a_newer_release()
    {
        Assert.True(ClaudeCode.UpdateAvailable(new ClaudeRelease("2.1.309", "latest"), "2.1.308 (Claude Code)"));
        Assert.False(ClaudeCode.UpdateAvailable(new ClaudeRelease("2.1.308", "stable"), "2.1.308 (Claude Code)"));
        Assert.False(ClaudeCode.UpdateAvailable(null, "2.1.308 (Claude Code)"));
        Assert.False(ClaudeCode.UpdateAvailable(new ClaudeRelease("2.1.309", "latest"), null));
    }

    [Fact]
    public void A_failed_claude_update_gives_its_reason_not_its_last_line_of_advice()
    {
        // What 2.1.309 prints when npm doesn't name the newest version in the 5 seconds it allows. The
        // last line once became the whole error ("check if you need to login"), read as Claude's sign-in.
        const string npmSlow = "Current version: 2.1.309\nChecking for updates to latest version...\n\u001b[31mFailed to check for updates\u001b[39m\nUnable to fetch latest version from npm registry\n\nPossible causes:\n  • Network connectivity issues\n\nTry:\n  • Check your internet connection\n  • Check if you need to login: npm whoami";
        Assert.Equal(new UpdateFailed(true, "Claude Code couldn't get the newest version number from npm in time"), ClaudeCode.UpdateFailure(npmSlow));
        // 2.1.328's wording of the same failure (its bundled code, read 2026-11-20).
        const string npmSlow328 = "Current version: 2.1.328\nChecking for updates to latest version…\n\u001b[31mCouldn't check for updates\u001b[39m\nCouldn't get the latest version from the npm registry\n\nPossible causes:\n  • Network problems\n\nTry:\n  • Check your internet connection\n  • Manually check: npm view @anthropic-ai/claude-code version\n  • Check if you need to log in: npm whoami";
        Assert.Equal(new UpdateFailed(true, "Claude Code couldn't get the newest version number from npm in time"), ClaudeCode.UpdateFailure(npmSlow328));
        const string native = "Current version: 2.1.309\r\nChecking for updates to latest version...\r\nError: Failed to install native update\r\nchecksum mismatch\r\nTry running \"claude doctor\" for diagnostics";
        Assert.Equal(new UpdateFailed(false, "Error: Failed to install native update"), ClaudeCode.UpdateFailure(native));
        Assert.Equal(new UpdateFailed(false, "something else went wrong"), ClaudeCode.UpdateFailure("something else went wrong\n"));
        Assert.Equal(new UpdateFailed(false, "no reason given"), ClaudeCode.UpdateFailure(""));
        Assert.True(ClaudeCode.UpdateLocked("npm error code EBUSY\nnpm error syscall rename"));
        Assert.False(ClaudeCode.UpdateLocked(npmSlow));
    }

    [Fact]
    public void A_files_stamp_changes_when_the_file_does_and_is_null_when_its_missing()
    {
        var dir = Folder("stamp");
        var file = Path.Combine(dir, "stamp-me.exe");
        File.WriteAllText(file, "one");
        var first = ClaudeCode.Stamp(file);
        Assert.NotNull(first);
        File.WriteAllText(file, "two, longer");
        Assert.NotEqual(first, ClaudeCode.Stamp(file));
        Assert.Null(ClaudeCode.Stamp(Path.Combine(dir, "missing.exe")));
    }

    [Fact]
    public void Automatic_updates_are_on_unless_Claude_Code_is_told_not_to()
    {
        var settingsFile = Path.Combine(Folder("auto-update"), "settings.json");
        var none = new Dictionary<string, string>();
        Assert.Equal(new AutoUpdate(true, null, "latest"), ClaudeCode.AutoUpdateStatus(none, settingsFile));
        File.WriteAllText(settingsFile, """{"autoUpdatesChannel":"stable","env":{"DISABLE_AUTOUPDATER":"1"}}""");
        Assert.Equal(new AutoUpdate(false, "DISABLE_AUTOUPDATER", "stable"), ClaudeCode.AutoUpdateStatus(none, settingsFile));
        File.WriteAllText(settingsFile, """{"env":{"DISABLE_AUTOUPDATER":"0"}}""");
        Assert.True(ClaudeCode.AutoUpdateStatus(none, settingsFile).Enabled); // 0 leaves them on
        File.WriteAllText(settingsFile, """{"env":{"DISABLE_AUTOUPDATER":true}}""");
        Assert.False(ClaudeCode.AutoUpdateStatus(none, settingsFile).Enabled); // a JSON true counts too
        Assert.Equal("DISABLE_UPDATES", ClaudeCode.AutoUpdateStatus(new Dictionary<string, string> { ["DISABLE_UPDATES"] = "1" }, settingsFile).BlockedBy);
    }

    [Fact]
    public void Claude_version_is_read_and_a_program_that_cannot_start_gives_none()
    {
        Assert.Equal("0.0.0 (fake Claude Code)", ClaudeCode.Version(Box.FakeClaude));
        Assert.Null(ClaudeCode.Version(Path.Combine(Box.Root, "missing.exe")));
        Assert.False(ClaudeCode.RunUpdate(Path.Combine(Box.Root, "missing.exe")).Ok);
    }

    /// <summary>The fake Claude Code's `claude update` fails as a slow npm lookup does this many more times.</summary>
    private static string SlowRuns(int runs)
    {
        var file = Path.Combine(Box.ClaudeDir, "fake-update.json");
        File.WriteAllText(file, $$"""{"npmSlowRuns":{{runs}}}""");
        return file;
    }

    [Fact]
    public async Task Update_Claude_Code_tries_again_when_npm_was_too_slow_says_so_if_it_stays_slow_and_logs_what_it_printed()
    {
        var updater = new ClaudeUpdater();
        var log = new List<string>();
        updater.Log += line => { lock (log) log.Add(line); };
        var file = SlowRuns(1); // slow once, then fine: the second try updates
        try
        {
            var result = await updater.Update(Box.FakeClaude);
            Assert.Equal((true, false, (string?)null), (result.Ok, result.NpmLookup, result.Reason));
            Assert.Equal("0.0.0 (fake Claude Code)", result.Before);
            Assert.Equal("0.0.0 (fake Claude Code)", result.After);
            Assert.Equal(2, log.Count);
            Assert.StartsWith($"claude update ({Box.FakeClaude}), attempt 1: failed\nCurrent version: 0.0.0", log[0]);
            Assert.Contains("Check if you need to log in: npm whoami", log[0]);
            Assert.StartsWith($"claude update ({Box.FakeClaude}), attempt 2: finished", log[1]);

            log.Clear();
            SlowRuns(5); // slow every time: three tries, then the reason
            result = await updater.Update(Box.FakeClaude, before: "known before");
            Assert.Equal((false, true, false), (result.Ok, result.NpmLookup, result.Locked));
            Assert.Equal("Claude Code couldn't get the newest version number from npm in time", result.Reason);
            Assert.Equal("known before", result.Before);
            Assert.Equal(3, log.Count);
            Assert.Contains("attempt 3: failed", log[2]);
            Assert.Equal(2, JsonFiles.ReadNode(file)!["npmSlowRuns"]!.GetValue<int>()); // ran three times
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Update_Claude_Code_runs_once_when_asked_twice_at_the_same_time_and_says_how_far_it_is()
    {
        var runs = 0;
        var updater = new ClaudeUpdater(run: path =>
        {
            Interlocked.Increment(ref runs);
            return ClaudeCode.RunUpdate(path);
        });
        var progress = new List<UpdateProgress>();
        updater.Progress += p => { lock (progress) progress.Add(p); };
        var file = SlowRuns(1);
        try
        {
            var first = updater.Update(Box.FakeClaude);
            var second = updater.Update(Box.FakeClaude);
            Assert.True(updater.Running);
            var results = await Task.WhenAll(first, second);
            Assert.Same(results[0], results[1]); // the second request got the first one's answer
            Assert.True(results[0].Ok);
            Assert.Equal(2, runs); // one update: a slow try, then the one that worked
            Assert.Equal([new UpdateProgress(true, 1, 3), new UpdateProgress(true, 2, 3), new UpdateProgress(false)], progress);
            await Box.Until(() => !updater.Running, 5000, "the update to be over");
            Assert.True((await updater.Update(Box.FakeClaude)).Ok); // and another can run afterwards
            Assert.Equal(3, runs);
        }
        finally
        {
            File.Delete(file);
        }
    }
}

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

/// <summary>
/// Check for updates, against throwaway git repositories: a bare one standing in for GitHub and a
/// clone standing in for an installed Claude Deck. No network; no GitHub CLI (auth is left out), and
/// winget is never run for real.
/// </summary>
public class UpdateTests
{
    public UpdateTests() => Box.Use();

    private static readonly string GitPath = Update.Locate("git") ?? throw new InvalidOperationException("These tests need Git.");

    private static string Run(string cwd, params string[] args)
    {
        var run = ProcessRun.Capture(GitPath, ["-c", "user.name=Test", "-c", "user.email=test@example.com", .. args], 60000, cwd);
        if (!run.Ok) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {run.Stderr}");
        return run.Stdout.Trim();
    }

    /// <summary>GitHub (a bare repository), an author who releases to it, and an installed copy cloned from it. One set per test.</summary>
    private sealed class Repos
    {
        public string Root { get; } = Path.Combine(Box.Root, $"update-{Guid.NewGuid().ToString()[..8]}");
        public string Origin => Path.Combine(Root, "origin.git");
        public string Author => Path.Combine(Root, "author");
        public string Install => Path.Combine(Root, "install");

        public Repos()
        {
            Directory.CreateDirectory(Root);
            Run(Root, "init", "-q", "--bare", "-b", "main", Origin);
            Run(Root, "init", "-q", "-b", "main", Author);
            WritePackage(Author, "1.0.0");
            File.WriteAllText(Path.Combine(Author, "README.md"), "Claude Deck\n");
            Run(Author, "add", ".");
            Run(Author, "commit", "-qm", "first");
            Run(Author, "remote", "add", "origin", Origin);
            Run(Author, "push", "-q", "origin", "main");
            Run(Root, "clone", "-q", Origin, Install);
            // The suggested commands run plain git (stash and rebase need a name to record).
            Run(Install, "config", "user.name", "Test");
            Run(Install, "config", "user.email", "test@example.com");
        }

        private static void WritePackage(string dir, string version) =>
            File.WriteAllText(Path.Combine(dir, "package.json"), new JsonObject { ["name"] = "claude-deck", ["version"] = version }.ToJsonString());

        public void Release(string version)
        {
            WritePackage(Author, version);
            Run(Author, "commit", "-qam", $"release {version}");
            Run(Author, "push", "-q", "origin", "main");
        }

        public string? Version() => JsonFiles.ReadNode(Path.Combine(Install, "package.json"))?["version"]?.GetValue<string>();

        public UpdateCheck Check(bool apply = false, Func<string, string?>? find = null) => Update.Check(apply, Install, auth: [], find: find);

        public UserError Refusal(bool apply = false, Func<string, string?>? find = null) => Assert.Throws<UserError>(() => Check(apply, find));

        public string Cd => $"cd '{Install.Replace("'", "''")}'; ";
    }

    /// <summary>Runs a suggested command the way the person would: in Windows PowerShell.</summary>
    private static void RunCommand(string command)
    {
        var run = ProcessRun.Capture("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", $"$ErrorActionPreference = 'Stop'; {command}"], 120000,
            environment: env => env["GIT_TERMINAL_PROMPT"] = "0");
        Assert.True(run.Ok, $"the suggested command failed: {run.Stdout}{run.Stderr}");
    }

    [Fact]
    public void Up_to_date_nothing_to_do()
    {
        var repos = new Repos();
        Assert.Equal(new UpdateCheck(false, false, "1.0.0", "1.0.0", false), repos.Check());
    }

    [Fact]
    public void A_newer_version_is_reported_first_and_only_applied_when_asked_and_then_needs_a_rebuild()
    {
        var repos = new Repos();
        repos.Release("1.1.0");
        Assert.Equal(new UpdateCheck(false, true, "1.0.0", "1.1.0", false), repos.Check());
        Assert.Equal("1.0.0", repos.Version()); // checking changes nothing
        Assert.Equal(new UpdateCheck(true, true, "1.0.0", "1.1.0", true), repos.Check(apply: true));
        Assert.Equal("1.1.0", repos.Version());
        Assert.False(repos.Check().Available);
    }

    [Fact]
    public void A_copy_with_local_changes_isnt_touched_and_the_command_given_keeps_them_while_updating()
    {
        var repos = new Repos();
        repos.Release("1.2.0");
        var readme = Path.Combine(repos.Install, "README.md");
        File.WriteAllText(readme, "Claude Deck, edited here\n");
        var error = repos.Refusal(apply: true);
        Assert.Contains("changes of its own", error.Message);
        Assert.Equal($"{repos.Cd}git stash; git pull --ff-only; git stash pop", Update.Command(error));
        Assert.EndsWith($"run this in PowerShell: {Update.Command(error)}", error.Message);
        Assert.Null(Update.Prerequisite(error));
        Assert.Equal("1.0.0", repos.Version()); // not updated
        RunCommand(Update.Command(error)!);
        Assert.Equal("1.2.0", repos.Version()); // updated by the command
        // Line endings can come back as CRLF, depending on the PC's git settings (core.autocrlf).
        Assert.Equal("Claude Deck, edited here\n", File.ReadAllText(readme).Replace("\r\n", "\n")); // the edit is back
    }

    [Fact]
    public void A_copy_on_another_branch_isnt_touched_and_the_command_given_switches_to_main_and_updates()
    {
        var repos = new Repos();
        Run(repos.Install, "checkout", "-q", "-b", "feature/mine");
        repos.Release("1.3.0");
        var error = repos.Refusal(apply: true);
        Assert.Contains("on the feature/mine branch, not main", error.Message);
        Assert.Equal($"{repos.Cd}git switch main; git pull --ff-only", Update.Command(error));
        RunCommand(Update.Command(error)!);
        Assert.Equal("main", Run(repos.Install, "rev-parse", "--abbrev-ref", "HEAD"));
        Assert.Equal("1.3.0", repos.Version());
    }

    [Fact]
    public void A_copy_with_commits_GitHub_doesnt_have_isnt_touched_and_the_command_given_keeps_them_on_top()
    {
        var repos = new Repos();
        File.WriteAllText(Path.Combine(repos.Install, "local.txt"), "mine");
        Run(repos.Install, "add", "local.txt");
        Run(repos.Install, "commit", "-qm", "local work");
        repos.Release("1.4.0");
        var error = repos.Refusal(apply: true);
        Assert.Contains("commits that aren't on GitHub", error.Message);
        Assert.Equal($"{repos.Cd}git pull --rebase origin main", Update.Command(error));
        RunCommand(Update.Command(error)!);
        Assert.Equal("1.4.0", repos.Version());
        Assert.True(File.Exists(Path.Combine(repos.Install, "local.txt"))); // the local commit is kept
        Run(repos.Install, "reset", "-q", "--hard", "origin/main");
        Assert.False(repos.Check().Available); // up to date once the local commit is gone
    }

    [Fact]
    public void A_copy_that_wasnt_cloned_with_git_says_so()
    {
        var plain = Path.Combine(Box.Root, $"plain-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(plain);
        var error = Assert.Throws<UserError>(() => Update.Check(root: plain, auth: []));
        Assert.Contains("wasn't installed with git clone", error.Message);
    }

    [Fact]
    public void GitHub_not_reachable_says_to_check_the_connection_with_nothing_to_install()
    {
        var repos = new Repos();
        Run(repos.Install, "remote", "set-url", "origin", Path.Combine(repos.Root, "missing.git"));
        var error = repos.Refusal();
        Assert.Matches(new Regex("Couldn't get the latest version from GitHub .*internet connection", RegexOptions.Singleline), error.Message);
        Assert.Null(Update.Prerequisite(error));
    }

    [Fact]
    public void No_Git_on_this_PC_says_so_as_a_prerequisite_the_window_offers_to_install()
    {
        var repos = new Repos();
        var error = repos.Refusal(find: _ => null);
        Assert.Equal("git", Update.Prerequisite(error));
        Assert.Contains("Git isn't installed", error.Message);
    }

    [Fact]
    public void Signs_in_through_the_GitHub_CLI_only_when_it_is_there_and_by_its_full_path()
    {
        Assert.Equal(["-c", "credential.helper="], Update.AuthArgs(null)); // no GitHub CLI: no credential helper at all
        Assert.Equal(["-c", "credential.helper=", "-c", @"credential.helper=!'C:\Program Files\GitHub CLI\gh.exe' auth git-credential"],
            Update.AuthArgs(@"C:\Program Files\GitHub CLI\gh.exe"));
    }

    [Fact]
    public void GitHub_asking_for_a_sign_in_means_the_GitHub_CLI_to_install_or_to_sign_in_with()
    {
        // What git 2.x says for a repository that isn't public, with prompts off and no helper (seen 2026-10-23).
        const string asked = "fatal: could not read Username for 'https://github.com': terminal prompts disabled";
        var noGh = Update.FetchFailure(asked, asked + "\n", null);
        Assert.Equal("gh", Update.Prerequisite(noGh));
        Assert.Contains("GitHub CLI, which isn't installed", noGh.Message);
        var withGh = Update.FetchFailure(asked, asked + "\n", @"C:\gh.exe");
        Assert.Null(Update.Prerequisite(withGh));
        Assert.Equal("gh auth login", Update.Command(withGh));
        var offline = Update.FetchFailure("fatal: unable to access: Could not resolve host: github.com", null, null);
        Assert.Null(Update.Prerequisite(offline));
        Assert.Contains("internet connection", offline.Message);
    }

    [Fact]
    public void An_installed_copy_is_told_from_a_built_one_by_the_installers_marker_file()
    {
        var folder = Path.Combine(Box.Root, $"kind-{Guid.NewGuid().ToString()[..8]}");
        Directory.CreateDirectory(folder);
        Assert.Equal(InstallKind.Source, Update.KindOf(folder, root: @"C:\src\Claude-Deck"));
        Assert.Equal(InstallKind.Unknown, Update.KindOf(folder, root: null)); // a download made without git
        File.WriteAllText(Path.Combine(folder, Update.InstalledMarker), "installed");
        Assert.Equal(InstallKind.Installed, Update.KindOf(folder, root: null));
        // A .git folder somewhere above the install (a home folder kept in git, say) doesn't make it a clone.
        Assert.Equal(InstallKind.Installed, Update.KindOf(folder, root: @"C:\Users\someone"));
    }

    // A release as GitHub's API answers: the tag, its page and the files attached (the MSI unless told otherwise).
    private static JsonNode? Release(string tag, string? page = null, string[]? assets = null)
    {
        var files = assets ?? [$"ClaudeDeck-{tag.TrimStart('v')}-x64.msi", $"claude-deck-{tag}-manifest.json"];
        var list = new JsonArray();
        foreach (var file in files) list.Add(new JsonObject { ["name"] = file });
        return new JsonObject { ["tag_name"] = tag, ["html_url"] = page ?? $"https://github.com/BPT-CIPP/Claude-Deck/releases/tag/{tag}", ["draft"] = false, ["assets"] = list };
    }

    [Fact]
    public void An_installed_copy_offers_a_newer_release_with_its_page_and_nothing_to_install()
    {
        var found = Update.CheckRelease("2.5.0", () => Release("v2.7.0"));
        Assert.Equal(new ReleaseCheck(true, "2.5.0", "2.7.0", "https://github.com/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0"), found);
        Assert.True(Update.CheckRelease("2.9.9", () => Release("v2.10.0")).Available); // numbers, not text
    }

    [Fact]
    public void An_installed_copy_that_is_current_or_ahead_has_nothing_to_offer()
    {
        Assert.False(Update.CheckRelease("2.7.0", () => Release("v2.7.0")).Available);
        Assert.False(Update.CheckRelease("2.8.0", () => Release("v2.7.0")).Available);
        Assert.Equal(new ReleaseCheck(false, "2.7.0", "2.7.0", "https://github.com/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0"), Update.CheckRelease("2.7.0", () => Release("v2.7.0")));
    }

    [Fact]
    public void A_release_check_with_no_release_or_an_unreadable_tag_finds_nothing()
    {
        Assert.Equal(new ReleaseCheck(false, "2.5.0", null, null), Update.CheckRelease("2.5.0", () => null)); // GitHub answered 404: no release yet
        Assert.False(Update.CheckRelease("2.5.0", () => Release("nightly")).Available);
        Assert.False(Update.CheckRelease("2.5.0", () => new JsonObject()).Available);
        Assert.False(Update.CheckRelease(null, () => Release("v2.7.0")).Available); // this copy's own version unknown
    }

    [Fact]
    public void A_release_without_its_MSI_attached_is_not_offered()
    {
        // The release exists as soon as the merge tags it; the installer is attached later, by hand.
        Assert.False(Update.CheckRelease("2.5.0", () => Release("v2.7.0", assets: ["claude-deck-v2.7.0-manifest.json"])).Available);
        Assert.False(Update.CheckRelease("2.5.0", () => Release("v2.7.0", assets: [])).Available);
        Assert.False(Update.CheckRelease("2.5.0", () => new JsonObject { ["tag_name"] = "v2.7.0" }).Available); // no assets list at all
        // Only the exact name counts: another version's MSI, the unsigned or untagged test builds, other cases.
        Assert.False(Update.CheckRelease("2.5.0", () => Release("v2.7.0", assets: ["ClaudeDeck-2.6.0-x64.msi"])).Available);
        Assert.False(Update.CheckRelease("2.5.0", () => Release("v2.7.0", assets: ["ClaudeDeck-2.7.0-x64-unsigned.msi", "ClaudeDeck-2.7.0-x64-untagged.msi", "claudedeck-2.7.0-x64.msi"])).Available);
        var found = Update.CheckRelease("2.5.0", () => Release("v2.7.0", assets: ["other.txt", "ClaudeDeck-2.7.0-x64.msi"]));
        Assert.True(found.Available);
        Assert.Equal("ClaudeDeck-2.7.0-x64.msi", Update.MsiName(found.To!));
    }

    [Fact]
    public void Only_a_plain_version_tag_counts_as_a_release()
    {
        foreach (var tag in new[] { "2.7.0", "v2.7.0" })
            Assert.True(Update.CheckRelease("2.5.0", () => Release(tag, assets: ["ClaudeDeck-2.7.0-x64.msi"])).Available, tag);
        foreach (var tag in new[] { "v2.7", "v2.7.0-rc1", "v2.7.0.1", "release-2.7.0", "vv2.7.0", "V2.7.0", "v2.7.0\n", " v2.7.0", "v2.7.x", "" })
            Assert.False(Update.CheckRelease("2.5.0", () => Release(tag, assets: ["ClaudeDeck-2.7.0-x64.msi"])).Available, tag);
    }

    [Fact]
    public void A_release_answer_that_is_not_an_object_gives_the_unexpected_answer_message()
    {
        foreach (var answer in new JsonNode?[] { new JsonArray(), JsonValue.Create("nope"), JsonValue.Create(7) })
        {
            var error = Assert.Throws<UserError>(() => Update.CheckRelease("2.5.0", () => answer));
            Assert.Contains("GitHub sent something unexpected", error.Message);
        }
    }

    [Fact]
    public void A_release_page_is_passed_on_only_when_it_is_a_Claude_Deck_release_page_on_github_com()
    {
        const string good = "https://github.com/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0";
        Assert.Equal(good, Update.ReleasePage(good));
        foreach (var bad in new[]
        {
            "https://example.com/phish",
            "http://github.com/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0",              // not https
            "https://github.com.evil.example/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0", // another host
            "https://evil.example/github.com/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0",
            "https://github.com@evil.example/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0", // github.com is a user name here
            "https://user:pw@github.com/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0",
            "https://github.com:8443/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0",
            "https://github.com/BPT-CIPP/Claude-Deck-evil/releases/tag/v2.7.0",           // another repository
            "https://github.com/BPT-CIPP/Claude-Deck/issues/1",
            "https://github.com/BPT-CIPP/Claude-Deck/releases/../../../evil/x/releases/tag/v1", // dot segments
            "https://github.com/BPT-CIPP/Claude-Deck",
            "javascript:alert(1)",
            "file:///C:/Windows/System32/calc.exe",
            "/BPT-CIPP/Claude-Deck/releases/tag/v2.7.0",
            "",
        })
            Assert.Equal(Update.ReleasesPage, Update.ReleasePage(bad));
        Assert.Equal(Update.ReleasesPage, Update.ReleasePage(null));
        var found = Update.CheckRelease("2.5.0", () => Release("v2.7.0", "https://example.com/phish"));
        Assert.True(found.Available);
        Assert.Equal(Update.ReleasesPage, found.Url);
        Assert.Equal(Update.ReleasesPage, Update.CheckRelease("2.5.0", () => new JsonObject { ["tag_name"] = "v2.7.0" }).Url);
    }

    [Fact]
    public void GitHub_limiting_requests_has_its_own_message_and_other_statuses_are_named()
    {
        foreach (var status in new[] { 403, 429 })
        {
            var error = Assert.IsType<UserError>(Update.ReleaseStatusFailure(status));
            Assert.Equal("GitHub is limiting update checks from this network. Try again later.", error.Message);
            // The window shows it as it is: the fetcher's UserError passes through the check unchanged.
            Assert.Same(error, Assert.Throws<UserError>(() => Update.CheckRelease("2.5.0", () => throw error)));
        }
        var other = Update.ReleaseStatusFailure(500);
        Assert.IsType<InvalidOperationException>(other);
        Assert.Equal("GitHub answered 500", other.Message);
        Assert.Contains("GitHub answered 500", Assert.Throws<UserError>(() => Update.CheckRelease("2.5.0", () => throw other)).Message);
    }

    [Fact]
    public void A_release_check_GitHub_cant_answer_says_to_check_the_connection()
    {
        var error = Assert.Throws<UserError>(() => Update.CheckRelease("2.5.0", () => throw new InvalidOperationException("GitHub did not answer in time")));
        Assert.Contains("GitHub did not answer in time", error.Message);
        Assert.Contains("internet connection", error.Message);
        Assert.Null(Update.Prerequisite(error));
    }

    [Fact]
    public void The_release_check_asks_one_public_address_on_Claude_Decks_repository()
    {
        Assert.Equal("https://api.github.com/repos/BPT-CIPP/Claude-Deck/releases/latest", Update.LatestReleaseUrl);
        Assert.StartsWith("https://github.com/BPT-CIPP/Claude-Deck/", Update.ReleasesPage);
    }

    [Fact]
    public void Installing_a_prerequisite_only_Git_or_the_GitHub_CLI_nothing_to_do_when_it_is_there_and_a_clear_message_when_winget_fails()
    {
        Assert.Contains("only installs Git or the GitHub CLI", Assert.Throws<UserError>(() => Update.InstallTool("node")).Message);
        Assert.Equal(new InstalledTool("the GitHub CLI", @"C:\gh.exe"), Update.InstallTool("gh", winget: "no-such-winget.exe", find: _ => @"C:\gh.exe"));
        Assert.Contains("winget isn't available on this PC", Assert.Throws<UserError>(() => Update.InstallTool("git", winget: "no-such-winget.exe", find: _ => null)).Message);
        // Something that runs and exits without installing it (git, given winget's arguments).
        var failed = Assert.Throws<UserError>(() => Update.InstallTool("git", winget: GitPath, find: _ => null));
        Assert.Matches(new Regex(@"winget didn't install Git.*git-scm\.com"), failed.Message);
        // Found once winget is done: installed.
        var calls = 0;
        var found = Update.InstallTool("git", winget: GitPath, find: _ => calls++ > 0 ? @"C:\Program Files\Git\cmd\git.exe" : null);
        Assert.Equal(@"C:\Program Files\Git\cmd\git.exe", found.Path);
    }
}

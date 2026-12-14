using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>
/// What Check for updates found. From is this copy's version, To GitHub's. Updated: this copy's
/// files were moved to the new version, and NeedsRebuild says the app must be built again before
/// the change shows (the caller does that; nothing is rebuilt or restarted here).
/// </summary>
public sealed record UpdateCheck(bool Updated, bool Available, string? From, string? To, bool NeedsRebuild);

/// <summary>How this copy of Claude Deck got onto the PC: built from a git clone, installed from the MSI, or neither.</summary>
public enum InstallKind { Source, Installed, Unknown }

/// <summary>
/// What an installed copy's check of GitHub's latest release found. From is this copy's version, To the
/// release's (null when GitHub names none). Url is the release's page, which the window opens.
/// </summary>
public sealed record ReleaseCheck(bool Available, string? From, string? To, string? Url);

/// <summary>A program updating can need, with where winget puts it.</summary>
public sealed record UpdateTool(string Exe, string Label, string Winget, string Url, IReadOnlyList<string> Places);

/// <summary>A program that is installed: what to call it and where it is.</summary>
public sealed record InstalledTool(string Label, string Path);

/// <summary>
/// Updating Claude Deck from GitHub, for a copy installed with `git clone`.
///
/// Only a copy on main, with no local changes and no commits of its own, is updated: it fetches
/// origin/main and fast-forwards to it. Anything else (another branch, edits, a copy made without
/// git) is left alone, with a message saying why, so a contributor's working copy is never touched.
///
/// The repository is public, so fetching it needs Git and nothing else. If GitHub asks for a
/// sign-in anyway (a private fork, or the repository made private again), that goes through the
/// GitHub CLI (`gh auth git-credential`) when it's installed, as the only credential helper for
/// these calls: no other helper can open a sign-in window from the background (it would open
/// behind the window). A program the update needs and this PC doesn't have is reported with
/// Prerequisite(error), which the window offers to install (InstallTool, with winget).
///
/// A copy installed from the MSI (Kind) has no git clone to fetch. It asks GitHub for the latest
/// release instead (CheckRelease: one public GET, no token) and the window offers that release's
/// page. Nothing is downloaded or installed by the program.
/// </summary>
public static partial class Update
{
    private const string Branch = "main";

    /// <summary>The file the MSI installs beside the program; its presence marks an installed copy.</summary>
    public const string InstalledMarker = "installed-from-msi.txt";

    /// <summary>GitHub's answer for the newest published release (not a draft or pre-release): public, no sign-in.</summary>
    public const string LatestReleaseUrl = "https://api.github.com/repos/BPT-CIPP/Claude-Deck/releases/latest";

    /// <summary>The releases page, for when GitHub's answer names no usable page of its own.</summary>
    public const string ReleasesPage = "https://github.com/BPT-CIPP/Claude-Deck/releases/latest";


    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private const string NoGit = "Git isn't installed, and Claude Deck needs it to update itself. Install it, then check again.";

    /// <summary>
    /// What git says when GitHub wants a sign-in it didn't get (GIT_TERMINAL_PROMPT=0 keeps it from
    /// asking), or when the account it got can't see the repository.
    /// </summary>
    [GeneratedRegex("could not read Username|terminal prompts disabled|Authentication failed|Repository not found|returned error: 40[13]", RegexOptions.IgnoreCase)]
    private static partial Regex SignIn();

    [GeneratedRegex(@"^\s+\S")]
    private static partial Regex Indented();

    [GeneratedRegex(@"^[-\\|/█▒\s]+$")]
    private static partial Regex ProgressBar();

    [GeneratedRegex(@"[\r\n]+")]
    private static partial Regex LineBreaks();

    /// <summary>
    /// The programs updating can need. Where winget installs them is looked at too: a Claude Deck
    /// started before one was installed still has the PATH it started with.
    /// </summary>
    public static IReadOnlyDictionary<string, UpdateTool> Tools
    {
        get
        {
            var programFiles = Environment.GetEnvironmentVariable("ProgramFiles") is { Length: > 0 } dir ? dir : @"C:\Program Files";
            var localApps = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "", "Programs");
            return new Dictionary<string, UpdateTool>
            {
                ["git"] = new("git.exe", "Git", "Git.Git", "https://git-scm.com/download/win", [Path.Combine(programFiles, "Git", "cmd"), Path.Combine(localApps, "Git", "cmd")]),
                ["gh"] = new("gh.exe", "the GitHub CLI", "GitHub.cli", "https://cli.github.com", [Path.Combine(programFiles, "GitHub CLI"), Path.Combine(localApps, "GitHub CLI")]),
            };
        }
    }

    /// <summary>The full path of git.exe ("git") or gh.exe ("gh") on this PC, or null.</summary>
    public static string? Locate(string name)
    {
        if (!Tools.TryGetValue(name, out var tool)) return null;
        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(dir => dir.Trim('"')).Where(dir => dir != "");
        foreach (var dir in onPath.Concat(tool.Places))
        {
            string candidate;
            try { candidate = Path.Combine(dir, tool.Exe); } catch { continue; }
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>The program ("git" or "gh") this error says is missing, which the window offers to install; else null.</summary>
    public static string? Prerequisite(Exception error) => error.Data["prerequisite"] as string;

    /// <summary>The PowerShell command this error suggests, on its own so the window can offer to copy it; else null.</summary>
    public static string? Command(Exception error) => error.Data["command"] as string;

    /// <summary>A program the update needs that this PC doesn't have; the window offers to install it.</summary>
    private static UserError Missing(string name, string message)
    {
        var error = new UserError(message);
        error.Data["prerequisite"] = name;
        return error;
    }

    /// <summary>
    /// Git signs in through the GitHub CLI and nothing else; with no GitHub CLI, through nothing. The
    /// empty value clears any credential helpers configured elsewhere.
    /// </summary>
    public static string[] AuthArgs(string? ghPath) =>
        ghPath is { Length: > 0 }
            ? ["-c", "credential.helper=", "-c", $"credential.helper=!'{ghPath}' auth git-credential"]
            : ["-c", "credential.helper="];

    /// <summary>
    /// A refusal that comes with the PowerShell command to update the copy by hand. The command is
    /// also kept on its own (Command), so the window can offer to copy it.
    /// </summary>
    private static UserError Refuse(string message, string root, string steps)
    {
        var command = $"cd '{root.Replace("'", "''")}'; {steps}";
        var error = new UserError($"{message} To update it yourself, run this in PowerShell: {command}");
        error.Data["command"] = command;
        return error;
    }

    /// <summary>
    /// Why fetching from GitHub failed, as the error to show: a sign-in GitHub asked for (the GitHub
    /// CLI to install, or to sign in with), or GitHub out of reach. message: git's last line.
    /// stderr: everything it printed.
    /// </summary>
    public static UserError FetchFailure(string message, string? stderr, string? ghPath)
    {
        if (SignIn().IsMatch($"{stderr}\n{message}"))
        {
            if (string.IsNullOrEmpty(ghPath))
                return Missing("gh", "GitHub asked for a sign-in before it would hand over Claude Deck (the repository isn't public to you), and Claude Deck signs in through the GitHub CLI, which isn't installed. Install it, sign in with gh auth login, then check again.");
            var error = new UserError("GitHub asked for a sign-in before it would hand over Claude Deck (the repository isn't public to you), and the GitHub CLI isn't signed in to an account that can see it. Check again after you sign in by running this in PowerShell: gh auth login");
            error.Data["command"] = "gh auth login";
            return error;
        }
        return new UserError($"Couldn't get the latest version from GitHub ({History.Clip(message, 300)}). Check the internet connection, then try again.");
    }

    /// <summary>A git command that failed: its last line as the message, and everything it printed.</summary>
    private sealed class GitFailed(string message, string stderr) : Exception(message)
    {
        public string Stderr { get; } = stderr;
    }

    /// <summary>Runs git in the copy and gives what it printed. GIT_TERMINAL_PROMPT=0: it never stops to ask.</summary>
    private static string Git(string gitPath, string root, IEnumerable<string> args, int timeoutMs = 60000)
    {
        var list = args.ToList();
        var run = ProcessRun.Capture(gitPath, list, timeoutMs, root, env => env["GIT_TERMINAL_PROMPT"] = "0");
        if (run.NotFound) throw Missing("git", NoGit);
        if (run.Ok) return run.Stdout.Trim();
        var fallback = !run.Started ? run.StartError ?? "git did not start"
            : run.TimedOut ? $"git {list.LastOrDefault()} did not finish in {timeoutMs / 1000} seconds"
            : $"git ended with exit code {run.ExitCode}";
        var said = run.Stderr.Trim();
        var last = (said != "" ? said : fallback).Split('\n').Select(line => line.TrimEnd('\r')).LastOrDefault(line => line != "") ?? fallback;
        throw new GitFailed(last, run.Stderr);
    }

    private static bool IsAncestor(string gitPath, string root, string a, string b)
    {
        try
        {
            Git(gitPath, root, ["merge-base", "--is-ancestor", a, b]);
            return true;
        }
        catch (GitFailed)
        {
            return false;
        }
    }

    /// <summary>
    /// This copy's version: package.json's, as the Node app read it and as every release still
    /// carries it.
    /// </summary>
    private static string? VersionIn(JsonNode? package) =>
        package?["version"] is JsonValue value && value.TryGetValue<string>(out var version) && version != "" ? version : null;

    /// <summary>
    /// The copy of Claude Deck this program runs from: the nearest folder above the program that
    /// holds a .git entry, or null for a copy made without git.
    /// </summary>
    public static string? FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Path.Exists(Path.Combine(dir.FullName, ".git"))) return dir.FullName;
        return null;
    }

    /// <summary>
    /// How a copy got here: the MSI's marker file beside the program means Installed (even if some
    /// folder above the install has a .git of its own), otherwise a git clone above the program is
    /// Source. baseDirectory: the folder of the program. root: FindRoot()'s answer.
    /// </summary>
    public static InstallKind KindOf(string baseDirectory, string? root) =>
        File.Exists(Path.Combine(baseDirectory, InstalledMarker)) ? InstallKind.Installed
        : root is not null ? InstallKind.Source
        : InstallKind.Unknown;

    /// <summary>How the running Claude Deck got onto this PC.</summary>
    public static InstallKind Kind() => KindOf(AppContext.BaseDirectory, FindRoot());

    /// <summary>
    /// GitHub's newest release as JSON, or null when the repository has none yet (404). Throws with
    /// the reason when GitHub can't be read. One GET, no token.
    /// </summary>
    public static JsonNode? FetchLatestRelease()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
        request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        // GitHub's API refuses a request with no User-Agent.
        request.Headers.TryAddWithoutValidation("User-Agent", "Claude-Deck");
        string body;
        try
        {
            using var response = Http.Send(request);
            if ((int)response.StatusCode == 404) return null;
            if ((int)response.StatusCode != 200) throw ReleaseStatusFailure((int)response.StatusCode);
            using var reader = new StreamReader(response.Content.ReadAsStream());
            body = reader.ReadToEnd();
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("GitHub did not answer in time");
        }
        try { return JsonNode.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException("GitHub sent something unexpected"); }
    }

    /// <summary>
    /// What a non-200 answer from GitHub's release endpoint means. 403 and 429 are GitHub limiting
    /// requests from this network (the unauthenticated API allows few per hour); the rest is
    /// reported by status.
    /// </summary>
    public static Exception ReleaseStatusFailure(int status) =>
        status is 403 or 429
            ? new UserError("GitHub is limiting update checks from this network. Try again later.")
            : new InvalidOperationException($"GitHub answered {status}");

    private static readonly Regex ReleaseTag = new(@"^v?([0-9]+\.[0-9]+\.[0-9]+)\z", RegexOptions.CultureInvariant);

    /// <summary>The installer a release has to carry for an installed copy to be offered it.</summary>
    public static string MsiName(string version) => $"ClaudeDeck-{version}-x64.msi";

    /// <summary>The release's own page when it is a Claude Deck release page on GitHub, otherwise the releases page.</summary>
    public static string ReleasePage(string? page) =>
        Uri.TryCreate(page, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host == "github.com"
        && uri.IsDefaultPort
        && uri.UserInfo.Length == 0
        && uri.AbsolutePath.StartsWith("/BPT-CIPP/Claude-Deck/releases/", StringComparison.Ordinal)
            ? uri.AbsoluteUri
            : ReleasesPage;

    /// <summary>
    /// For an installed copy: whether GitHub's latest release is newer than current (this copy's
    /// version) and carries its installer, a file named exactly ClaudeDeck-{version}-x64.msi.
    /// fetcher: FetchLatestRelease's stand-in, for tests. Only a tag like v2.7.0 counts, and the
    /// release's own page is passed on only when it is a Claude Deck release page on github.com.
    /// </summary>
    public static ReleaseCheck CheckRelease(string? current, Func<JsonNode?>? fetcher = null)
    {
        JsonObject? latest;
        try
        {
            var answer = (fetcher ?? FetchLatestRelease)();
            if (answer is not null && answer is not JsonObject) throw new InvalidOperationException("GitHub sent something unexpected");
            latest = answer as JsonObject;
        }
        catch (Exception ex) when (ex is not UserError)
        {
            throw new UserError($"Couldn't ask GitHub for the latest release ({History.Clip(ex.Message, 300)}). Check the internet connection, then try again.");
        }
        var tag = latest?["tag_name"] is JsonValue t && t.TryGetValue<string>(out var text) ? text : null;
        var match = ReleaseTag.Match(tag ?? "");
        if (!match.Success) return new ReleaseCheck(false, current, null, null);
        var version = match.Groups[1].Value;
        var url = ReleasePage(latest?["html_url"] is JsonValue u && u.TryGetValue<string>(out var page) ? page : null);
        var wanted = MsiName(version);
        var hasMsi = latest?["assets"] is JsonArray assets
            && assets.Any(a => a is JsonObject o && o["name"] is JsonValue n && n.TryGetValue<string>(out var name) && name == wanted);
        return new ReleaseCheck(hasMsi && ClaudeCode.CompareVersions(version, current) > 0, current, version, url);
    }

    private static int checking;

    /// <summary>
    /// Checks GitHub for a newer Claude Deck. With apply, also moves this copy's files to it; the
    /// app then has to be rebuilt (NeedsRebuild), which is left to the caller.
    /// root: the copy to update (FindRoot()'s when null). find: Locate's stand-in, for tests.
    /// auth: the sign-in arguments, instead of the GitHub CLI's. One check at a time.
    /// </summary>
    public static UpdateCheck Check(bool apply = false, string? root = null, IReadOnlyList<string>? auth = null, Func<string, string?>? find = null)
    {
        if (Interlocked.Exchange(ref checking, 1) == 1) throw new UserError("Already checking for updates.", 409);
        try
        {
            return CheckOnce(apply, root ?? FindRoot(), auth, find ?? Locate);
        }
        finally
        {
            Interlocked.Exchange(ref checking, 0);
        }
    }

    private static UpdateCheck CheckOnce(bool apply, string? root, IReadOnlyList<string>? auth, Func<string, string?> find)
    {
        if (root is null || !Path.Exists(Path.Combine(root, ".git")))
            throw new UserError("This copy of Claude Deck wasn't installed with git clone, so it can't update itself. Download the latest version from GitHub instead.");
        var gitPath = find("git") ?? throw Missing("git", NoGit);
        var branch = Git(gitPath, root, ["rev-parse", "--abbrev-ref", "HEAD"]);
        if (branch != Branch)
            throw Refuse($"This copy is on the {branch} branch, not {Branch}, so it isn't updated from here.", root, $"git switch {Branch}; git pull --ff-only");
        if (Git(gitPath, root, ["status", "--porcelain", "--untracked-files=no"]) != "")
        {
            // Set aside, update, then put back.
            throw Refuse("This copy has changes of its own, so it isn't updated from here.", root, "git stash; git pull --ff-only; git stash pop");
        }
        var package = Path.Combine(root, "package.json");
        var from = VersionIn(JsonFiles.ReadNode(package));
        var ghPath = auth is not null ? null : find("gh");
        try
        {
            Git(gitPath, root, [.. auth ?? AuthArgs(ghPath), "fetch", "--quiet", "origin", Branch]);
        }
        catch (GitFailed failed)
        {
            throw FetchFailure(failed.Message, failed.Stderr, ghPath);
        }
        var head = Git(gitPath, root, ["rev-parse", "HEAD"]);
        var latest = Git(gitPath, root, ["rev-parse", "FETCH_HEAD"]);
        var to = from;
        try { to = VersionIn(JsonFiles.Parse(Git(gitPath, root, ["show", "FETCH_HEAD:package.json"]))) ?? from; } catch (GitFailed) { /* keep this copy's */ }
        if (head == latest) return new UpdateCheck(false, false, from, to, false);
        // Commits here that GitHub doesn't have: leave them be.
        if (!IsAncestor(gitPath, root, head, latest))
        {
            // Puts this copy's own commits on top of GitHub's.
            throw Refuse($"This copy has commits that aren't on GitHub's {Branch}, so it isn't updated from here.", root, $"git pull --rebase origin {Branch}");
        }
        if (!apply) return new UpdateCheck(false, true, from, to, false);
        try
        {
            Git(gitPath, root, ["merge", "--ff-only", "--quiet", "FETCH_HEAD"]);
        }
        catch (GitFailed failed)
        {
            // Usually a file that isn't part of this copy (untracked) sits where the update puts one
            // of its own; git lists them indented. Nothing was changed.
            var inTheWay = failed.Stderr.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => Indented().IsMatch(line)).Select(line => line.Trim()).ToList();
            var why = inTheWay.Count > 0 ? $"these files are in the way: {History.Clip(string.Join(", ", inTheWay), 300)}" : History.Clip(failed.Message, 300);
            throw Refuse($"Git couldn't update this copy ({why}), so nothing was changed. Move {(inTheWay.Count > 0 ? "them" : "what it names")} somewhere else and try again.", root, "git pull --ff-only");
        }
        // The files are the new version's now; the program running is still the old build.
        return new UpdateCheck(true, true, from, VersionIn(JsonFiles.ReadNode(package)) ?? to, true);
    }

    private static int installing;

    /// <summary>
    /// Installs Git ("git") or the GitHub CLI ("gh") with winget (part of Windows' App Installer),
    /// only when the person chose Install. Both install for every user, so Windows may ask for
    /// permission. Returns once it's there. winget and find: stand-ins, for tests.
    /// </summary>
    public static InstalledTool InstallTool(string? name, string winget = "winget.exe", Func<string, string?>? find = null)
    {
        find ??= Locate;
        if (name is null || !Tools.TryGetValue(name, out var tool)) throw new UserError("Claude Deck only installs Git or the GitHub CLI from here.");
        if (find(name) is { } already) return new InstalledTool(tool.Label, already);
        if (Interlocked.Exchange(ref installing, 1) == 1) throw new UserError("Already installing; wait for it to finish.", 409);
        try
        {
            string[] args = ["install", "--id", tool.Winget, "--exact", "--source", "winget", "--silent", "--disable-interactivity", "--accept-source-agreements", "--accept-package-agreements"];
            var run = ProcessRun.Capture(winget, args, 15 * 60 * 1000);
            if (run.NotFound)
                throw new UserError($"winget isn't available on this PC, so {tool.Label} can't be installed from here. Get it from {tool.Url}, then check again.");
            if (find(name) is { } found) return new InstalledTool(tool.Label, found);
            // winget's last lines say what happened (its progress bars are carriage-return redraws).
            var said = string.Join(' ', LineBreaks().Split(run.Stdout).Select(line => line.Trim()).Where(line => line != "" && !ProgressBar().IsMatch(line)).TakeLast(2));
            // Otherwise its exit code, an HRESULT (0x8A15... are winget's own).
            var code = run.ExitCode is int exit and not 0 ? $"exit code 0x{unchecked((uint)exit):x}" : "";
            var detail = said != "" ? said : code;
            throw new UserError($"winget didn't install {tool.Label}{(detail != "" ? $" ({History.Clip(detail, 300)})" : "")}. Get it from {tool.Url}, then check again.");
        }
        finally
        {
            Interlocked.Exchange(ref installing, 0);
        }
    }
}

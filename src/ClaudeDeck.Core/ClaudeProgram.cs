using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ClaudeDeck;

/// <summary>Whether Claude Code updates itself, what turned that off (a variable's name), and the channel it follows.</summary>
public sealed record AutoUpdate(bool Enabled, string? BlockedBy, string Channel);

/// <summary>How a `claude update` run ended, with everything it printed.</summary>
public sealed record UpdateRun(bool Ok, string Output);

/// <summary>Why `claude update` failed. NpmLookup: npm didn't name the newest version in time.</summary>
public sealed record UpdateFailed(bool NpmLookup, string Reason);

/// <summary>The newest Claude Code on a release channel.</summary>
public sealed record ClaudeRelease(string Version, string Channel);

/// <summary>How far an update is: which attempt of how many, or Running false once it's over.</summary>
public sealed record UpdateProgress(bool Running, int Attempt = 0, int Of = 0);

/// <summary>
/// What Update Claude Code did. Before and After are what `claude --version` printed. Locked:
/// Windows wouldn't let an npm install replace claude.exe, because sessions are using it.
/// NpmLookup: npm didn't name the newest version in time, even after trying again. Reason: what
/// failed, or null when it worked.
/// </summary>
public sealed record ClaudeUpdateResult(bool Ok, string Output, string? Before, string? After, bool Locked, bool NpmLookup, string? Reason);

/// <summary>
/// The Claude Code program itself: its version, whether and from where it updates, and its own
/// `claude update`. Finding it is ClaudeLocator's job.
/// </summary>
public static partial class ClaudeCode
{
    /// <summary>
    /// npm's list of Claude Code's release channels and the version on each ({ latest, stable, next }):
    /// public, about 60 bytes, no sign-in. The same versions Claude Code's own updater installs.
    /// </summary>
    public const string DistTagsUrl = "https://registry.npmjs.org/-/package/@anthropic-ai/claude-code/dist-tags";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    [GeneratedRegex(@"\x1b\[[0-9;]*m")]
    private static partial Regex Colors();

    [GeneratedRegex("(Unable to fetch|Couldn't get) (the )?latest version from (the )?npm registry", RegexOptions.IgnoreCase)]
    private static partial Regex NpmLookupFailed();

    [GeneratedRegex(@"^(error\b|failed\b)", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"([0-9]+)\.([0-9]+)\.([0-9]+)")]
    private static partial Regex ThreeNumbers();

    [GeneratedRegex(@"\bEBUSY\b|resource busy or locked|executable is locked|\bEPERM\b", RegexOptions.IgnoreCase)]
    private static partial Regex LockedFile();

    /// <summary>
    /// What `claude --version` prints, or null when it can't be run. It prints and exits locally;
    /// it makes no model request.
    /// </summary>
    public static string? Version(string claudePath)
    {
        try
        {
            var command = ClaudeLocator.StartCommand(claudePath);
            var run = ProcessRun.Capture(command[0], [.. command.Skip(1), "--version"], 15000);
            return run.Ok ? run.Stdout.Trim() : null;
        }
        catch
        {
            // Some files can't be started at all (a script with no Node.js to run it).
            return null;
        }
    }

    /// <summary>
    /// The file's size and modified time: changes when Claude Code updates itself (or is updated),
    /// which is how Claude Deck notices a new version without asking `claude --version` again and
    /// again. Null when the file is missing.
    /// </summary>
    public static string? Stamp(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool On(string? value)
    {
        var text = value?.Trim().ToLowerInvariant();
        return text is not (null or "" or "0" or "false");
    }

    private static bool On(JsonNode? value) => value switch
    {
        null => false,
        JsonValue v when v.TryGetValue<string>(out var text) => On(text),
        JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => On(v.ToJsonString()),
        _ => true,
    };

    /// <summary>
    /// Whether Claude Code updates itself: it does unless DISABLE_AUTOUPDATER or DISABLE_UPDATES is
    /// set, in the environment or in the env of the user's settings.json. autoUpdatesChannel picks
    /// "latest" (the default) or "stable". Read only. env and settingsFile: for tests.
    /// </summary>
    public static AutoUpdate AutoUpdateStatus(IReadOnlyDictionary<string, string>? env = null, string? settingsFile = null)
    {
        var settings = JsonFiles.ReadNode(settingsFile ?? Path.Combine(DeckPaths.ClaudeDir(), "settings.json")) as JsonObject; // none, or unreadable
        var settingsEnv = settings?["env"] as JsonObject;
        string? InEnvironment(string name) => env is not null ? env.GetValueOrDefault(name) : Environment.GetEnvironmentVariable(name);
        var blockedBy = new[] { "DISABLE_UPDATES", "DISABLE_AUTOUPDATER" }.FirstOrDefault(name => On(InEnvironment(name)) || On(settingsEnv?[name]));
        var stable = settings?["autoUpdatesChannel"] is JsonValue channel && channel.TryGetValue<string>(out var text) && text == "stable";
        return new AutoUpdate(blockedBy is null, blockedBy, stable ? "stable" : "latest");
    }

    /// <summary>
    /// `claude update`: Claude Code checks for a newer version and installs it (its own command, run
    /// only when the person asks).
    /// </summary>
    public static UpdateRun RunUpdate(string claudePath)
    {
        try
        {
            var command = ClaudeLocator.StartCommand(claudePath);
            var run = ProcessRun.Capture(command[0], [.. command.Skip(1), "update"], 5 * 60 * 1000, environment: env => env.Remove("CLAUDECODE"));
            var failure = !run.Started ? run.StartError
                : run.TimedOut ? "claude update did not finish in 5 minutes"
                : run.ExitCode != 0 ? $"claude update ended with exit code {run.ExitCode}"
                : null;
            var output = $"{run.Stdout}{run.Stderr}".Trim();
            return new UpdateRun(run.Ok, output != "" ? output : failure ?? "");
        }
        catch (Exception ex)
        {
            return new UpdateRun(false, ex.Message);
        }
    }

    /// <summary>
    /// Why `claude update` failed, from what it printed (docs/CLAUDE-CODE-INTERNALS.md, "Updating").
    /// Its last line is usually advice, not the reason: when npm doesn't name the newest version
    /// within the 5 seconds Claude Code allows, the last line is "Check if you need to login: npm
    /// whoami", about npm, not Claude. NpmLookup when it was that lookup that failed, in either
    /// wording: "Unable to fetch latest version from npm registry" (2.1.309) or "Couldn't get the
    /// latest version from the npm registry" (2.1.328).
    /// </summary>
    public static UpdateFailed UpdateFailure(string? output)
    {
        var lines = Colors().Replace(output ?? "", "").Split('\n').Select(line => line.Trim()).Where(line => line != "").ToList();
        if (lines.Any(line => NpmLookupFailed().IsMatch(line)))
            return new UpdateFailed(true, "Claude Code couldn't get the newest version number from npm in time");
        return new UpdateFailed(false, lines.FirstOrDefault(line => ErrorLine().IsMatch(line)) ?? lines.LastOrDefault() ?? "no reason given");
    }

    /// <summary>
    /// Whether what a failed `claude update` printed says Windows wouldn't let it replace claude.exe
    /// (sessions are running it). The exact text wasn't seen; EBUSY, EPERM and "locked" are matched.
    /// </summary>
    public static bool UpdateLocked(string? output) => LockedFile().IsMatch(output ?? "");

    /// <summary>"2.1.308 (Claude Code)" or "2.1.309" gives [2, 1, 308]; anything else gives null.</summary>
    public static int[]? VersionParts(string? text)
    {
        var match = ThreeNumbers().Match(text ?? "");
        if (!match.Success) return null;
        var parts = new int[3];
        for (var i = 0; i < 3; i++)
            if (!int.TryParse(match.Groups[i + 1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out parts[i])) return null;
        return parts;
    }

    /// <summary>Above 0 when a is newer than b; 0 when the same or either can't be read.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var x = VersionParts(a);
        var y = VersionParts(b);
        if (x is null || y is null) return 0;
        for (var i = 0; i < 3; i++)
            if (x[i] != y[i]) return x[i].CompareTo(y[i]);
        return 0;
    }

    /// <summary>npm's release channels for Claude Code, as JSON. Throws with the reason when it can't be read.</summary>
    public static JsonNode? FetchDistTags()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DistTagsUrl);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        string body;
        try
        {
            using var response = Http.Send(request);
            if ((int)response.StatusCode != 200) throw new InvalidOperationException($"npm answered {(int)response.StatusCode}");
            using var reader = new StreamReader(response.Content.ReadAsStream());
            body = reader.ReadToEnd();
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("npm did not answer in time");
        }
        try { return JsonNode.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException("npm sent something unexpected"); }
    }

    /// <summary>
    /// The newest Claude Code on the channel Claude Code updates from (autoUpdatesChannel: latest or
    /// stable), or null if npm names none. Throws when npm can't be reached. fetcher: for tests.
    /// </summary>
    public static ClaudeRelease? LatestRelease(string channel, Func<JsonNode?>? fetcher = null)
    {
        var tags = (fetcher ?? FetchDistTags)();
        return tags is JsonObject list && list[channel] is JsonValue value && value.TryGetValue<string>(out var version) && VersionParts(version) is not null
            ? new ClaudeRelease(version, channel)
            : null;
    }

    /// <summary>
    /// Whether Claude Deck may ask npm for the newest Claude Code: only with a Claude Code found, its
    /// updates on, and CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC unset (Claude Code's own switch for
    /// this kind of request; the tests set it). env: for tests.
    /// </summary>
    public static bool MayCheckLatest(string? claudePath, AutoUpdate autoUpdate, IReadOnlyDictionary<string, string>? env = null)
    {
        var quiet = env is not null ? env.GetValueOrDefault("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC") : Environment.GetEnvironmentVariable("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC");
        return !string.IsNullOrEmpty(claudePath) && autoUpdate.Enabled && string.IsNullOrEmpty(quiet);
    }

    /// <summary>
    /// Whether the release looked up is newer than the Claude Code installed (`claude --version`'s
    /// text). False when either is unknown.
    /// </summary>
    public static bool UpdateAvailable(ClaudeRelease? latest, string? installed) =>
        latest is not null && !string.IsNullOrEmpty(installed) && CompareVersions(latest.Version, installed) > 0;

    /// <summary>
    /// Claude Code updates itself only from its terminal interface, at most every few minutes while
    /// one is open, so Claude Deck looks up the newest release itself, from npm's public list of
    /// release channels (the Node app did at start and every 6 hours), to offer the update. Null
    /// when the lookup isn't allowed (MayCheckLatest), npm names no version, or npm can't be
    /// reached: the next check tries again.
    /// </summary>
    public static ClaudeRelease? CheckLatest(string? claudePath, AutoUpdate autoUpdate, Func<JsonNode?>? fetcher = null, IReadOnlyDictionary<string, string>? env = null)
    {
        if (!MayCheckLatest(claudePath, autoUpdate, env)) return null;
        try { return LatestRelease(autoUpdate.Channel, fetcher); }
        catch { return null; /* offline: next time */ }
    }
}

/// <summary>
/// Update Claude Code: Claude Code's own `claude update`, only when the person asks.
///
/// One update at a time: a request made while one runs gets that run's result. A second
/// `claude update` started while the first is replacing claude.exe fails ("spawn UNKNOWN", seen
/// 2026-12-04, when a second click came 20 seconds into a run that then succeeded).
/// </summary>
public sealed class ClaudeUpdater
{
    /// <summary>
    /// Claude Code gives npm 5 seconds to name the newest version. npm's first run in a while can
    /// take far longer (21 s measured on a managed PC, then 2 s), so a lookup that ran out of time
    /// is tried again, up to this many runs in all (docs/CLAUDE-CODE-INTERNALS.md, "Updating").
    /// </summary>
    public const int Attempts = 3;

    private readonly Func<string, UpdateRun> run;
    private readonly Func<string, string?> version;
    private readonly object gate = new();
    private Task<ClaudeUpdateResult>? running;

    /// <param name="run">`claude update` for a path; a stand-in in tests.</param>
    /// <param name="version">`claude --version` for a path; a stand-in in tests.</param>
    public ClaudeUpdater(Func<string, UpdateRun>? run = null, Func<string, string?>? version = null)
    {
        this.run = run ?? ClaudeCode.RunUpdate;
        this.version = version ?? ClaudeCode.Version;
    }

    /// <summary>
    /// How far it is, as a run with a slow npm lookup takes half a minute or more: each attempt as
    /// it starts, then Running false. Raised on a background thread.
    /// </summary>
    public event Action<UpdateProgress>? Progress;

    /// <summary>A line for the log after each attempt: what was run, how it ended and what Claude Code printed.</summary>
    public event Action<string>? Log;

    /// <summary>Whether an update is running now.</summary>
    public bool Running
    {
        get { lock (gate) return running is not null; }
    }

    /// <summary>
    /// Runs `claude update`, or joins the run already under way. before: the version known so far
    /// (read with `claude --version` when not given). When After differs from Before, the caller
    /// reads Claude Code's details and model list again.
    /// </summary>
    public Task<ClaudeUpdateResult> Update(string claudePath, string? before = null)
    {
        lock (gate)
        {
            return running ??= Task.Run(() =>
            {
                try
                {
                    return Once(claudePath, before);
                }
                finally
                {
                    // Said before the next run can start, so its first attempt never comes ahead of this.
                    Raise(new UpdateProgress(false));
                    // Taken after the assignment above, so the next request starts a new run.
                    lock (gate) running = null;
                }
            });
        }
    }

    private ClaudeUpdateResult Once(string claudePath, string? before)
    {
        before ??= version(claudePath);
        var result = new UpdateRun(false, "");
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            Raise(new UpdateProgress(true, attempt, Attempts));
            result = run(claudePath);
            try { Log?.Invoke($"claude update ({claudePath}), attempt {attempt}: {(result.Ok ? "finished" : "failed")}\n{result.Output}"); } catch { /* a listener that threw */ }
            if (result.Ok || !ClaudeCode.UpdateFailure(result.Output).NpmLookup) break;
        }
        var failure = result.Ok ? null : ClaudeCode.UpdateFailure(result.Output);
        var locked = !result.Ok && ClaudeCode.UpdateLocked(result.Output);
        return new ClaudeUpdateResult(result.Ok, result.Output, before, version(claudePath), locked, failure?.NpmLookup ?? false, failure?.Reason);
    }

    private void Raise(UpdateProgress progress)
    {
        try { Progress?.Invoke(progress); } catch { /* a listener that threw */ }
    }
}

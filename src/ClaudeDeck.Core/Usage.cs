using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ClaudeDeck;

/// <summary>The sign-in Claude Code keeps in .credentials.json, as much of it as plan usage needs.</summary>
public sealed record Credentials(string AccessToken, long? ExpiresAt, string? SubscriptionType = null);

/// <summary>One plan limit: Percent used, and when it resets (milliseconds since 1970).</summary>
public sealed record UsageLimit(string Kind, string Name, string Long, int Percent, string Severity, long? ResetsAt, bool Active);

/// <summary>
/// The latest reading. Status: "loading" before the first check, "ok", "stale" (the last reading,
/// kept after a check that failed) or "unavailable" (nothing to show; Message says why).
/// </summary>
public sealed record UsageState(string Status, IReadOnlyList<UsageLimit> Limits, long? FetchedAt, string? Message);

/// <summary>
/// Plan usage limits (the numbers Claude Code's /usage shows): the 5-hour session window and weekly
/// limits, as a percentage with reset times.
///
/// Claude Code gets these from GET https://api.anthropic.com/api/oauth/usage with the signed-in
/// account's OAuth token (verified against claude.exe 2.1.281). It's an account-metadata call:
/// no model runs and no tokens are spent. The token is read from &lt;claudeDir&gt;/.credentials.json and
/// never refreshed or written here; Claude Code refreshes it while any session runs.
/// </summary>
public static class Usage
{
    public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static Credentials? ReadCredentials()
    {
        var oauth = JsonFiles.ReadNode(Path.Combine(DeckPaths.ClaudeDir(), ".credentials.json"))?["claudeAiOauth"] as JsonObject;
        if (oauth?["accessToken"] is not JsonValue token || !token.TryGetValue<string>(out var accessToken)) return null;
        var expiresAt = Number(oauth["expiresAt"]) is { } expires && expires != 0 ? (long?)expires : null;
        return new Credentials(accessToken, expiresAt, Text(oauth["subscriptionType"]));
    }

    private static string? Text(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text != "" ? text : null;

    private static double? Number(JsonNode? node)
    {
        if (node is not JsonValue value) return null;
        if (value.GetValueKind() == JsonValueKind.Number) return value.GetValue<double>();
        // Number("123") in the Node app: a number written as text still counts.
        return value.TryGetValue<string>(out var text) && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    private static double? JsonNumber(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>() : null;

    /// <summary>Rounds as JavaScript's Math.round does: halves go up.</summary>
    private static int Round(double value) => (int)Math.Floor(value + 0.5);

    /// <summary>An ISO time as milliseconds since 1970, or null when there is none or it can't be read.</summary>
    private static long? ResetsAt(JsonNode? node) =>
        Text(node) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when)
            ? when.ToUnixTimeMilliseconds()
            : null;

    private static (string Name, string Long) Label(JsonObject limit)
    {
        var model = Text(limit["scope"]?["model"]?["display_name"]);
        var kind = Text(limit["kind"]);
        var group = Text(limit["group"]);
        if (group == "session" || kind == "session") return ("Session", "Current 5-hour session");
        if (group == "weekly" || (kind ?? "").StartsWith("weekly", StringComparison.Ordinal))
            return model is not null ? ($"Week ({model})", $"This week, {model}") : ("Week", "This week, all models");
        return (kind ?? "Limit", kind ?? "Limit");
    }

    /// <summary>
    /// The response's "limits" list is what /usage renders. Older responses only had five_hour /
    /// seven_day objects, so fall back to those.
    /// </summary>
    public static List<UsageLimit> Normalize(JsonNode? json)
    {
        var result = new List<UsageLimit>();
        if (json is not JsonObject root) return result;
        if (root["limits"] is JsonArray { Count: > 0 } limits)
        {
            foreach (var entry in limits)
            {
                if (entry is not JsonObject limit || JsonNumber(limit["percent"]) is not { } percent) continue;
                var (name, longName) = Label(limit);
                var active = limit["is_active"] is JsonValue flag && flag.GetValueKind() == JsonValueKind.True;
                result.Add(new UsageLimit(Text(limit["kind"]) ?? "", name, longName, Round(percent), Text(limit["severity"]) ?? "normal", ResetsAt(limit["resets_at"]), active));
            }
            return result;
        }
        foreach (var (key, name, longName) in new[] { ("five_hour", "Session", "Current 5-hour session"), ("seven_day", "Week", "This week, all models") })
        {
            if (root[key] is JsonObject window && JsonNumber(window["utilization"]) is { } used)
                result.Add(new UsageLimit(key, name, longName, Round(used), used >= 100 ? "critical" : "normal", ResetsAt(window["resets_at"]), false));
        }
        return result;
    }

    /// <summary>
    /// Asks the usage service, with the token sent to that one address and nowhere else. Throws
    /// with the reason when it can't be read.
    /// </summary>
    public static JsonNode? Fetch(string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UsageUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
        string body;
        try
        {
            using var response = Http.Send(request);
            if ((int)response.StatusCode != 200) throw new InvalidOperationException($"the usage service answered {(int)response.StatusCode}");
            using var reader = new StreamReader(response.Content.ReadAsStream());
            body = reader.ReadToEnd();
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("the usage service did not answer in time");
        }
        try { return JsonNode.Parse(body); }
        catch (JsonException) { throw new InvalidOperationException("the usage service sent something unexpected"); }
    }
}

/// <summary>One conversation in the weekly token list: Folder is the leaf of Cwd, the name shown and filtered by.</summary>
public sealed record TokenRow(string SessionId, string Title, string? Cwd, string Folder, long Tokens);

/// <summary>
/// The span "Most tokens this week" counts, from Since (ms since 1970) to now. FromReset: it starts
/// at the plan's own weekly reset. Caption says which, as the list shows it.
/// </summary>
public sealed record TokenWindow(long Since, bool FromReset, string Caption);

/// <summary>Which window "Most tokens this week" covers, which conversations it lists, and how the full list is filtered.</summary>
public static class MostTokens
{
    /// <summary>Rows the title bar popover lists; "Show all" lists the rest.</summary>
    public const int PopoverRows = 10;

    private const long WeekMs = 7L * 24 * 3600 * 1000;

    /// <summary>
    /// From the plan's weekly reset (the all-models weekly limit's, else any weekly limit's) when
    /// the reading has one: the latest reset at or before now, found by stepping a week at a time
    /// from the reading's, so a reading that is a little old still lands on the right week. With no
    /// reset to go by, the last seven days.
    /// </summary>
    public static TokenWindow Window(UsageState state, long now, IFormatProvider? culture = null, TimeZoneInfo? zone = null)
    {
        var weekly = state.Limits.Where(l => l.ResetsAt is not null && IsWeekly(l)).ToList();
        var reset = (weekly.FirstOrDefault(l => l.Name == "Week") ?? weekly.FirstOrDefault())?.ResetsAt;
        if (reset is { } next)
        {
            var begun = next - WeekMs;
            if (begun <= now)
            {
                var since = begun + (now - begun) / WeekMs * WeekMs;
                var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(since), zone ?? TimeZoneInfo.Local);
                return new TokenWindow(since, true, $"Since {local.ToString("ddd HH:mm", culture ?? CultureInfo.CurrentCulture)}");
            }
        }
        return new TokenWindow(now - WeekMs, false, "Last 7 days");
    }

    private static bool IsWeekly(UsageLimit l) =>
        l.Name.StartsWith("Week", StringComparison.Ordinal) || l.Kind.StartsWith("weekly", StringComparison.Ordinal) || l.Kind == "seven_day";

    /// <summary>The rows for what <see cref="HistoryIndex.UsageSince"/> returned, in the order it gave them.</summary>
    public static List<TokenRow> Rows(IEnumerable<(Conversation Meta, long Tokens)> used) =>
        used.Select(u => new TokenRow(u.Meta.SessionId, u.Meta.Title ?? "Untitled conversation", u.Meta.Cwd, FolderName(u.Meta.Cwd), u.Tokens)).ToList();

    private static string FolderName(string? cwd)
    {
        var path = (cwd ?? "").TrimEnd('\\', '/');
        var leaf = Path.GetFileName(path);
        return leaf != "" ? leaf : path;
    }

    /// <summary>The folder names the rows come from, for the filter's choices, sorted.</summary>
    public static List<string> Folders(IEnumerable<TokenRow> rows) =>
        rows.Select(r => r.Folder).Where(f => f != "").Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The rows whose title or folder holds the text, and that are in the folder when one is given.</summary>
    public static List<TokenRow> Filter(IEnumerable<TokenRow> rows, string? query, string? folder)
    {
        var text = (query ?? "").Trim();
        return rows.Where(r => (string.IsNullOrEmpty(folder) || string.Equals(r.Folder, folder, StringComparison.OrdinalIgnoreCase))
            && (text == "" || r.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || r.Folder.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();
    }
}

/// <summary>
/// Holds the latest reading and refreshes it on a timer. The fetcher and the credentials can be
/// swapped out in tests so they never reach Anthropic.
/// </summary>
public sealed class UsageMonitor : IDisposable
{
    private const int PollMs = 5 * 60 * 1000;
    private const int MinGapMs = 60 * 1000;

    private readonly Func<string, JsonNode?> fetcher;
    private readonly Func<Credentials?> credentials;
    private readonly Func<long> now;
    private readonly object gate = new();
    private Timer? timer;
    private long lastAttempt;
    private volatile UsageState state = new("loading", [], null, null);

    public UsageMonitor(Func<string, JsonNode?>? fetcher = null, Func<Credentials?>? credentials = null, Func<long>? now = null)
    {
        this.fetcher = fetcher ?? Usage.Fetch;
        this.credentials = credentials ?? Usage.ReadCredentials;
        this.now = now ?? Clock.Now;
    }

    /// <summary>Raised with each new reading (on the thread that refreshed).</summary>
    public event Action<UsageState>? Changed;

    public UsageState State => state;

    /// <summary>Checks now, on a background thread, then every five minutes.</summary>
    public void Start()
    {
        lock (gate) timer ??= new Timer(_ => { try { Refresh(); } catch { /* a listener that threw */ } }, null, 0, PollMs);
    }

    public void Stop()
    {
        lock (gate)
        {
            timer?.Dispose();
            timer = null;
        }
    }

    public void Dispose() => Stop();

    /// <summary>
    /// The latest reading, checked again unless the last check was under a minute ago (force: check
    /// anyway). A call made while a check is under way waits for that check and gets its reading.
    /// </summary>
    public UsageState Refresh(bool force = false)
    {
        if (!Monitor.TryEnter(gate))
        {
            lock (gate) return state;
        }
        UsageState next;
        try
        {
            if (!force && now() - lastAttempt < MinGapMs) return state;
            lastAttempt = now();
            next = Read();
            state = next;
        }
        finally
        {
            Monitor.Exit(gate);
        }
        Changed?.Invoke(next);
        return next;
    }

    private UsageState Read()
    {
        var creds = credentials();
        if (creds is null)
            return new UsageState("unavailable", [], null, "Plan limits need a Claude account sign-in. API-key setups have no plan limits to show.");
        var kept = state.Limits.Count > 0 ? "stale" : "unavailable";
        if (creds.ExpiresAt is { } expiresAt && expiresAt < now())
        {
            // Keep the last reading; Claude Code refreshes the token the next time a session runs.
            return state with { Status = kept, Message = "Your Claude sign-in token has expired. It renews the next time a Claude session runs." };
        }
        try
        {
            var limits = Usage.Normalize(fetcher(creds.AccessToken));
            return new UsageState(limits.Count > 0 ? "ok" : "unavailable", limits, now(), limits.Count > 0 ? null : "Your plan reports no usage limits.");
        }
        catch (Exception ex)
        {
            return state with { Status = kept, Message = $"Couldn't check plan usage: {ex.Message}." };
        }
    }
}

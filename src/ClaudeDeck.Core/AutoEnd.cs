namespace ClaudeDeck;

/// <summary>The auto end preferences (autoEnd, autoEndMinutes, autoEndCompact), read together.</summary>
public readonly record struct AutoEndSettings(bool Enabled, int Minutes, bool Compact)
{
    public static AutoEndSettings From(Prefs prefs) => new(prefs.Flag("autoEnd"), prefs.Number("autoEndMinutes"), prefs.Flag("autoEndCompact"));
}

public enum AutoEndKind
{
    /// <summary>Type /compact into the session (then call <see cref="AutoEnd.CompactSent"/> or <see cref="AutoEnd.CompactRefused"/>).</summary>
    Compact,
    /// <summary>End the session and keep it listed as ended.</summary>
    End,
    /// <summary>An auto end that was under way is off. Nothing to do; the reason is for the log.</summary>
    CalledOff,
}

/// <summary>One thing for the window to carry out. <see cref="Reason"/> is the text for the ended session's note and the log.</summary>
public sealed record AutoEndStep(string Id, AutoEndKind Kind, string Reason);

/// <summary>
/// Which sessions the "End idle sessions after a while" preference ends, and when. Pure decisions:
/// the window hands over the session list, the time and the settings, and carries out the steps
/// that come back (typing /compact, ending a session). One instance serves the window's lifetime;
/// call it from one thread.
///
/// The rules:
/// - Only a session of Claude Deck's own that is running and in the Idle lane. A session that works
///   or needs the person is never ended, however long it has been in that state; one started
///   outside Claude Deck is never touched.
/// - The idle time counts from the session's last activity: the later of when its status last
///   changed (<see cref="SessionView.StatusSince"/>: when it last became idle) and the last key
///   typed into it (<see cref="NoteInput"/>). Working or typing therefore starts it again. With no
///   status time known, it counts from when the session was first seen.
/// - A session shows idle while a background subagent or shell command still works for it. The window
///   says whether a due session has such work (the <c>background</c> argument of <see cref="Evaluate"/>);
///   it then counts as active, and its idle time counts from when that work is over.
/// - Idle time is awake time. When the looks are further apart than <see cref="ResumeGapMs"/> (the PC
///   slept, or the clock jumped) and when the preference is turned on, every session's idle time counts
///   from that moment, so nothing is ended in a burst the instant the person is back or sets the time.
/// - With "compact first" on, a session that has a conversation worth compacting
///   (<see cref="ContextMeter.WorthCompacting"/>) gets /compact when its time is up, and is ended
///   once it has worked and is idle again (its status changed after the request: that also holds
///   when the work was too short for the list to catch it) and its context shrank. Typing into it, a
///   question from Claude, a compact that outlasts <see cref="CompactTimeoutMs"/>, the idle time raised
///   past what it has had, or the preference turned off calls that auto end off, and the idle time
///   starts again from the session's next activity. A /compact that never makes the session work, or
///   that leaves the context as large, is given up on and the session is ended as it is (with that
///   said in its note), and a session /compact cannot be typed into for <see cref="SendGraceMs"/> is
///   ended as it is.
/// </summary>
public sealed class AutoEnd
{
    /// <summary>How long Claude Code's prompt cache lasts, in minutes: a compact within this of a session's last activity reads the conversation from the cache.</summary>
    public const int CacheMinutes = 60;

    /// <summary>How long a compact may keep a session working before the auto end is called off (a few minutes).</summary>
    public const long CompactTimeoutMs = 5 * 60_000;

    /// <summary>How long to wait, after /compact was typed, for the session to start working before assuming it did not take.</summary>
    public const long CompactStartMs = 30_000;

    /// <summary>How long a due session is offered /compact (the window may refuse while a dialog is open) before it is ended as it is.</summary>
    public const long SendGraceMs = 2 * 60_000;

    /// <summary>How long after an End step the same session is left alone, while its process winds down.</summary>
    private const long EndWindMs = 60_000;

    /// <summary>
    /// Looks come at least every 30 seconds. Further apart than this means the PC slept or the clock
    /// jumped, and idle time is counted from then.
    /// </summary>
    public const long ResumeGapMs = 2 * 60_000;

    /// <summary>
    /// How long, once a compacting session is idle again, its context size may take to show the drop
    /// (the list reads the transcript a moment after the status) before the compact counts as failed.
    /// </summary>
    public const long CompactSettleMs = 15_000;

    /// <summary>
    /// Whether a time stops short of the prompt cache's lifetime with room to spare. The compact goes
    /// in after the idle time plus up to a look (30 s), and the cache lifetime runs from the turn's last
    /// request, which came before the session went idle, so a time at the lifetime always misses it.
    /// </summary>
    public static bool MissesCache(int minutes) => minutes >= CacheMinutes;

    /// <summary>The time Preferences suggests when the set time misses the cache.</summary>
    public const int CacheSafeMinutes = 55;

    private enum Phase { Sending, Compacting }

    private sealed class Compaction
    {
        public Phase Phase;
        public long SentAt;
        /// <summary>When the step was decided, and the session's idle time then: what the limit is judged against while it waits.</summary>
        public long DecidedAt, IdleSince;
        /// <summary>The context size when it was decided.</summary>
        public long? TokensBefore;
        /// <summary>When the session was first seen idle again after the request.</summary>
        public long? IdleSeenAt;
    }

    private readonly Dictionary<string, Compaction> compacting = [];
    private readonly Dictionary<string, long> firstSeen = [];
    private readonly Dictionary<string, long> dueSince = [];
    private readonly Dictionary<string, long> typed = [];
    private readonly Dictionary<string, long> ending = [];
    private readonly Dictionary<string, long> active = [];
    private readonly HashSet<string> watched = [];
    private long floor = long.MinValue;
    private long? lastLook;
    private bool? wasEnabled;

    /// <summary>A key was typed into the session: its idle time starts again.</summary>
    public void NoteInput(string id, long at) => typed[id] = at;

    /// <summary>Whether a key was typed into the session at or after this time.</summary>
    public bool TypedSince(string id, long at) => typed.TryGetValue(id, out var last) && last >= at;

    /// <summary>The session could not be ended right now (it turned out not to be idle); the next look decides again.</summary>
    public void EndRefused(string id) => ending.Remove(id);

    /// <summary>/compact was typed into the session. <paramref name="at"/> is the time of the <see cref="AutoEndKind.Compact"/> step.</summary>
    public void CompactSent(string id, long at)
    {
        if (!compacting.TryGetValue(id, out var entry) || entry.Phase != Phase.Sending) return;
        entry.Phase = Phase.Compacting;
        entry.SentAt = at;
        dueSince.Remove(id);
    }

    /// <summary>/compact could not be typed in right now; the next look offers it again.</summary>
    public void CompactRefused(string id)
    {
        if (compacting.TryGetValue(id, out var entry) && entry.Phase == Phase.Sending) compacting.Remove(id);
    }

    /// <summary>
    /// The steps due now for these sessions. The idle time is the settings' minutes.
    /// <paramref name="background"/> is asked about an idle session once its time is up (and then at each
    /// look while it has such work): true when a background subagent or shell command still works for it,
    /// false when none does, null when that is not known yet, in which case the session is left for the
    /// next look.
    /// </summary>
    public IReadOnlyList<AutoEndStep> Evaluate(IReadOnlyList<SessionView> sessions, long now, AutoEndSettings settings, Func<SessionView, bool?>? background = null)
    {
        var steps = new List<AutoEndStep>();
        Forget(sessions);
        // Idle time is awake time: after a gap in looking (sleep, a clock jump) or when the feature is
        // turned on, it counts from now.
        if (lastLook is { } previous && now - previous > ResumeGapMs) floor = Math.Max(floor, now);
        lastLook = now;
        if (wasEnabled == false && settings.Enabled) floor = Math.Max(floor, now);
        wasEnabled = settings.Enabled;
        if (!settings.Enabled)
        {
            foreach (var id in compacting.Keys.ToList()) steps.Add(new(id, AutoEndKind.CalledOff, "auto end was turned off"));
            compacting.Clear();
            dueSince.Clear();
            watched.Clear();
            return steps;
        }
        var limit = settings.Minutes * 60_000L;
        var described = Describe(settings.Minutes);
        foreach (var s in sessions)
        {
            if (s.IsExternal || s.State != "running") continue;
            if (compacting.TryGetValue(s.Id, out var entry))
            {
                if (settings.Compact)
                {
                    if (Compacted(s, entry, now, limit, described) is { } step) steps.Add(step);
                    continue;
                }
                // "Compact first" was turned off while waiting: the session is judged as any other from here.
                compacting.Remove(s.Id);
                steps.Add(new(s.Id, AutoEndKind.CalledOff, "compact first was turned off"));
            }
            if (ending.TryGetValue(s.Id, out var endedAt))
            {
                if (now - endedAt < EndWindMs) continue;
                ending.Remove(s.Id);
            }
            if (s.Lane != "idle")
            {
                dueSince.Remove(s.Id);
                watched.Remove(s.Id);
                continue;
            }
            var wasWatched = watched.Contains(s.Id);
            if (!wasWatched && now - IdleSince(s, now) < limit)
            {
                dueSince.Remove(s.Id);
                continue;
            }

            // Its time is up, or it has had background work: is it still there?
            var busy = false;
            if (background is not null)
            {
                if (background(s) is not { } known) continue;
                busy = known;
            }
            if (busy)
            {
                // Idle by its status but working: active, and judged again at every look.
                active[s.Id] = now;
                watched.Add(s.Id);
                dueSince.Remove(s.Id);
                continue;
            }
            if (wasWatched)
            {
                // The work is over: its idle time counts from now.
                watched.Remove(s.Id);
                active[s.Id] = now;
            }
            if (now - IdleSince(s, now) < limit) continue;

            if (!settings.Compact || !Compactable(s))
            {
                steps.Add(Ending(s.Id, now, $"Ended automatically after being idle for {described}."));
                continue;
            }
            var since = dueSince.TryGetValue(s.Id, out var first) ? first : dueSince[s.Id] = now;
            if (now - since >= SendGraceMs)
            {
                steps.Add(Ending(s.Id, now, $"Ended automatically after being idle for {described}. Claude Code did not take /compact first."));
                continue;
            }
            compacting[s.Id] = new Compaction { Phase = Phase.Sending, SentAt = now, DecidedAt = now, IdleSince = IdleSince(s, now), TokensBefore = s.ContextTokens };
            steps.Add(new(s.Id, AutoEndKind.Compact, $"idle for {described}, compacting first"));
        }
        return steps;
    }

    private AutoEndStep Ending(string id, long now, string reason)
    {
        ending[id] = now;
        dueSince.Remove(id);
        return new(id, AutoEndKind.End, reason);
    }

    /// <summary>One look at a session that was asked to compact: the step it calls for, or null to keep waiting.</summary>
    private AutoEndStep? Compacted(SessionView s, Compaction entry, long now, long limit, string described)
    {
        AutoEndStep CalledOff(string why)
        {
            compacting.Remove(s.Id);
            return new(s.Id, AutoEndKind.CalledOff, why);
        }
        // The idle time was raised past what the session has had since it was decided.
        if (entry.DecidedAt - entry.IdleSince < limit) return CalledOff("the idle time was changed");
        if (entry.Phase == Phase.Sending) return now - entry.SentAt > SendGraceMs ? CalledOff("typing /compact did not finish") : null;
        if (typed.TryGetValue(s.Id, out var at) && at > entry.SentAt) return CalledOff("something was typed into the session");
        switch (s.Lane)
        {
            case "needs-you":
                return CalledOff("Claude Code asked for input");
            case "working":
                return now - entry.SentAt > CompactTimeoutMs ? CalledOff($"compacting took more than {Describe((int)(CompactTimeoutMs / 60_000))}") : null;
        }
        // Idle: it has worked since the request when its status changed after it.
        if (s.StatusSince is { } changed && changed > entry.SentAt)
        {
            // Done when the context shrank. A compact that failed (an API error, no network) also goes
            // busy then idle, and leaves the conversation as large as it was.
            if (s.ContextTokens is { } after && entry.TokensBefore is { } before && after < before)
            {
                compacting.Remove(s.Id);
                return Ending(s.Id, now, $"Compacted, then ended automatically after being idle for {described}.");
            }
            entry.IdleSeenAt ??= now; // the context size is read a moment after the status
            if (now - entry.IdleSeenAt.Value < CompactSettleMs) return null;
            compacting.Remove(s.Id);
            return Ending(s.Id, now, $"Ended automatically after being idle for {described}. Compacting first did not shrink the conversation.");
        }
        if (now - entry.SentAt < CompactStartMs) return null;
        compacting.Remove(s.Id);
        return Ending(s.Id, now, $"Ended automatically after being idle for {described}. Claude Code did not take /compact first.");
    }

    /// <summary>A conversation that exists and holds enough context for a compact to pay off.</summary>
    private static bool Compactable(SessionView s) => s.SessionId is not null && s.UserTurns > 0 && ContextMeter.WorthCompacting(s.ContextTokens);

    private long IdleSince(SessionView s, long now)
    {
        long since;
        if (s.StatusSince is { } known) since = known;
        else if (!firstSeen.TryGetValue(s.Id, out since)) firstSeen[s.Id] = since = now;
        if (typed.TryGetValue(s.Id, out var at)) since = Math.Max(since, at);
        if (active.TryGetValue(s.Id, out var worked)) since = Math.Max(since, worked);
        return Math.Max(since, floor);
    }

    /// <summary>Drops what is kept about sessions that are gone or no longer running.</summary>
    private void Forget(IReadOnlyList<SessionView> sessions)
    {
        var running = sessions.Where(s => !s.IsExternal && s.State == "running").Select(s => s.Id).ToHashSet();
        foreach (var map in new[] { firstSeen, dueSince, typed, ending, active })
        {
            foreach (var id in map.Keys.Where(id => !running.Contains(id)).ToList()) map.Remove(id);
        }
        watched.RemoveWhere(id => !running.Contains(id));
        foreach (var id in compacting.Keys.Where(id => !running.Contains(id)).ToList()) compacting.Remove(id);
    }

    /// <summary>"5 minutes", "1 hour", "1 hour 30 minutes", "2 days": a duration in words.</summary>
    public static string Describe(int minutes)
    {
        static string Unit(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
        if (minutes >= 1440 && minutes % 1440 == 0) return Unit(minutes / 1440, "day");
        if (minutes < 60) return Unit(minutes, "minute");
        return minutes % 60 == 0 ? Unit(minutes / 60, "hour") : $"{Unit(minutes / 60, "hour")} {Unit(minutes % 60, "minute")}";
    }

    /// <summary>How Preferences shows a saved number of minutes: whole hours as hours, anything else as minutes.</summary>
    public static (int Value, string Unit) Split(int minutes) =>
        minutes >= 60 && minutes % 60 == 0 ? (minutes / 60, "hours") : (minutes, "minutes");

    /// <summary>The minutes a number in Preferences' unit ("minutes" or "hours") stands for.</summary>
    public static int ToMinutes(double value, string unit) => (int)Math.Round(value * (unit == "hours" ? 60 : 1), MidpointRounding.AwayFromZero);

    /// <summary>
    /// The number to show when the unit changes, for a saved number of minutes: in hours, rounded up
    /// to a whole hour, so switching the unit never shortens the time.
    /// </summary>
    public static double ShownIn(int minutes, string unit) => unit == "hours" ? Math.Max(1, Math.Ceiling(minutes / 60.0)) : minutes;
}

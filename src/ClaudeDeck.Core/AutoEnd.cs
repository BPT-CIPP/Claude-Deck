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
/// - With "compact first" on, a session that has a conversation worth compacting
///   (<see cref="ContextMeter.WorthCompacting"/>) gets /compact when its time is up, and is ended
///   once it has worked and is idle again (its status changed after the request: that also holds
///   when the work was too short for the list to catch it). Typing into it, a question from
///   Claude, a compact that outlasts <see cref="CompactTimeoutMs"/>, or the preference turned
///   off calls that auto end off, and the idle time starts again from the session's next activity.
///   A /compact that never makes the session work is given up on after <see cref="CompactStartMs"/>,
///   and a session /compact cannot be typed into for <see cref="SendGraceMs"/> is ended as it is.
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

    private enum Phase { Sending, Compacting }

    private sealed class Compaction
    {
        public Phase Phase;
        public long SentAt;
    }

    private readonly Dictionary<string, Compaction> compacting = [];
    private readonly Dictionary<string, long> firstSeen = [];
    private readonly Dictionary<string, long> dueSince = [];
    private readonly Dictionary<string, long> typed = [];
    private readonly Dictionary<string, long> ending = [];

    /// <summary>A key was typed into the session: its idle time starts again.</summary>
    public void NoteInput(string id, long at) => typed[id] = at;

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

    /// <summary>The steps due now for these sessions. The idle time is the settings' minutes.</summary>
    public IReadOnlyList<AutoEndStep> Evaluate(IReadOnlyList<SessionView> sessions, long now, AutoEndSettings settings)
    {
        var steps = new List<AutoEndStep>();
        Forget(sessions);
        if (!settings.Enabled)
        {
            foreach (var id in compacting.Keys.ToList()) steps.Add(new(id, AutoEndKind.CalledOff, "auto end was turned off"));
            compacting.Clear();
            dueSince.Clear();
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
                    if (Compacted(s, entry, now, described) is { } step) steps.Add(step);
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
            if (s.Lane != "idle" || now - IdleSince(s, now) < limit)
            {
                dueSince.Remove(s.Id);
                continue;
            }

            // Its time is up.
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
            compacting[s.Id] = new Compaction { Phase = Phase.Sending, SentAt = now };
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
    private AutoEndStep? Compacted(SessionView s, Compaction entry, long now, string described)
    {
        AutoEndStep CalledOff(string why)
        {
            compacting.Remove(s.Id);
            return new(s.Id, AutoEndKind.CalledOff, why);
        }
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
            compacting.Remove(s.Id);
            return Ending(s.Id, now, $"Compacted, then ended automatically after being idle for {described}.");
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
        return typed.TryGetValue(s.Id, out var at) ? Math.Max(since, at) : since;
    }

    /// <summary>Drops what is kept about sessions that are gone or no longer running.</summary>
    private void Forget(IReadOnlyList<SessionView> sessions)
    {
        var running = sessions.Where(s => !s.IsExternal && s.State == "running").Select(s => s.Id).ToHashSet();
        foreach (var map in new[] { firstSeen, dueSince, typed, ending })
        {
            foreach (var id in map.Keys.Where(id => !running.Contains(id)).ToList()) map.Remove(id);
        }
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
    public static int ToMinutes(double value, string unit) => (int)Math.Round(value, MidpointRounding.AwayFromZero) * (unit == "hours" ? 60 : 1);
}

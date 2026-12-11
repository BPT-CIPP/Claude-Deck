namespace ClaudeDeck.App.Sessions;

/// <summary>
/// "End idle sessions after a while" (Preferences). Core's <see cref="AutoEnd"/> decides which
/// sessions are due and what comes next; this carries the steps out, on every look at the list
/// (each change, and the 30-second tick that keeps "2m" current).
/// </summary>
public sealed partial class SessionsView
{
    private readonly AutoEnd autoEnd = new();
    private readonly BackgroundWork backgroundWork = new();
    private readonly Dictionary<string, (bool Busy, long At)> backgroundSeen = [];
    private readonly HashSet<string> backgroundReading = [];

    /// <summary>How long a look at a session's background work is trusted.</summary>
    private const long BackgroundFreshMs = 10_000;

    private void RunAutoEnd()
    {
        try
        {
            var now = Clock.Now();
            foreach (var step in autoEnd.Evaluate(sessions, now, AutoEndSettings.From(Prefs.Load()), HasBackgroundWork))
            {
                var session = sessions.FirstOrDefault(s => s.Id == step.Id);
                switch (step.Kind)
                {
                    case AutoEndKind.Compact when session is not null:
                        _ = CompactBeforeEnd(session, now, step.Reason);
                        break;
                    case AutoEndKind.End when session is not null:
                        _ = EndIdle(session, step.Reason);
                        break;
                    case AutoEndKind.CalledOff:
                        Log.Write($"Auto end: called off for {step.Id}: {step.Reason}.");
                        break;
                }
            }
        }
        catch (Exception ex) { Log.Write($"Auto end: {ex.Message}"); }
    }

    /// <summary>
    /// Whether a background subagent or shell command still works for an idle session, from its
    /// transcript. Read off the UI thread: the answer is null until a read has finished (the auto end
    /// looks again when it does), and a read is trusted for <see cref="BackgroundFreshMs"/>.
    /// </summary>
    private bool? HasBackgroundWork(SessionView session)
    {
        var file = session.SessionId is null ? null : Deck.History.FileFor(session.SessionId);
        if (file is null) return false; // no conversation written yet: nothing in the background
        var now = Clock.Now();
        if (backgroundSeen.TryGetValue(session.Id, out var seen) && now - seen.At < BackgroundFreshMs) return seen.Busy;
        if (!backgroundReading.Add(session.Id)) return null;
        var id = session.Id;
        var pid = session.ClaudePid;
        _ = Task.Run(() =>
        {
            bool? busy = null;
            try
            {
                var started = pid is { } p ? Live.ReadSessionRecords().GetValueOrDefault(p)?.StartedAt : null;
                busy = backgroundWork.Any(file, Clock.Now(), started ?? 0);
            }
            catch (Exception ex) { Log.Write($"Auto end: could not read the background work of {id}: {ex.Message}"); }
            DispatcherQueue.TryEnqueue(() =>
            {
                backgroundReading.Remove(id);
                if (busy is { } known) backgroundSeen[id] = (known, Clock.Now());
                RunAutoEnd();
            });
        });
        return null;
    }

    /// <summary>
    /// Whether Claude Code's own status record still says the session is idle, as it was when the list
    /// was read (the list can be a second old, and Claude Code starts turns of its own: a background
    /// task's notice, a scheduled prompt).
    /// </summary>
    private static bool StillIdle(SessionView session)
    {
        if (session.ClaudePid is not { } pid) return true;
        if (!Live.ReadSessionRecords().TryGetValue(pid, out var record)) return true;
        return record.Status == "idle" && (record.StatusUpdatedAt ?? record.UpdatedAt) == session.StatusSince;
    }

    /// <summary>Types /compact into the idle session through the same path as its Compact button, and tells the auto end whether it went in.</summary>
    private async Task CompactBeforeEnd(SessionView session, long decidedAt, string reason)
    {
        var sent = false;
        try
        {
            if (!StillIdle(session)) Log.Write($"Auto end: {session.Id} is no longer idle; not typing /compact.");
            else sent = await SendToClaudeAsync(session, "/compact", automatic: true);
        }
        catch (Exception ex) { Log.Write($"Auto end: /compact for {session.Id}: {ex.Message}"); }
        if (sent)
        {
            autoEnd.CompactSent(session.Id, decidedAt);
            Log.Write($"Auto end: typed /compact into {session.Id} ({reason}).");
        }
        else autoEnd.CompactRefused(session.Id);
    }

    /// <summary>
    /// Ends the session as the End button does: Claude Code is closed with Ctrl+C twice so its
    /// transcript is complete, and the session stays listed as ended, so it can be resumed. (Not
    /// Remove: that takes it off the list and is what Clear ended sessions does later.) The reason
    /// is the note its header shows.
    /// </summary>
    private async Task EndIdle(SessionView session, string reason)
    {
        var title = rows.GetValueOrDefault(session.Id)?.Title ?? "a session";
        try
        {
            if (!StillIdle(session))
            {
                Log.Write($"Auto end: not ending \"{title}\" ({session.Id}): Claude Code started working again. The next look decides.");
                autoEnd.EndRefused(session.Id);
                return;
            }
            Log.Write($"Auto end: ending \"{title}\" ({session.Id}). {reason}");
            await Deck.Terminals.End(session.Id, remove: false, note: reason);
        }
        catch (UserError) { /* it left the list meanwhile */ }
        catch (Exception ex) { Log.Write($"Auto end: could not end {session.Id}: {ex.Message}"); }
        Deck.Live.Poke(0);
    }
}

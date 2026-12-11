namespace ClaudeDeck.App.Sessions;

/// <summary>
/// "End idle sessions after a while" (Preferences). Core's <see cref="AutoEnd"/> decides which
/// sessions are due and what comes next; this carries the steps out, on every look at the list
/// (each change, and the 30-second tick that keeps "2m" current).
/// </summary>
public sealed partial class SessionsView
{
    private readonly AutoEnd autoEnd = new();

    private void RunAutoEnd()
    {
        try
        {
            var now = Clock.Now();
            foreach (var step in autoEnd.Evaluate(sessions, now, AutoEndSettings.From(Prefs.Load())))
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

    /// <summary>Types /compact into the idle session through the same path as its Compact button, and tells the auto end whether it went in.</summary>
    private async Task CompactBeforeEnd(SessionView session, long decidedAt, string reason)
    {
        var sent = false;
        try
        {
            sent = await SendToClaudeAsync(session, "/compact", automatic: true);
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
            Log.Write($"Auto end: ending \"{title}\" ({session.Id}). {reason}");
            await Deck.Terminals.End(session.Id, remove: false, note: reason);
        }
        catch (UserError) { /* it left the list meanwhile */ }
        catch (Exception ex) { Log.Write($"Auto end: could not end {session.Id}: {ex.Message}"); }
        Deck.Live.Poke(0);
    }
}

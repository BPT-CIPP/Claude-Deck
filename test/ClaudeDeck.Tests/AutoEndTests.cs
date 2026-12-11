using System.Text.Json.Nodes;
using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class AutoEndTests
{
    private const long Minute = 60_000;
    private static readonly AutoEndSettings Plain = new(true, 60, false);
    private static readonly AutoEndSettings Compacting = new(true, 60, true);

    /// <summary>A session of Claude Deck's own with a conversation big enough to compact.</summary>
    private static SessionView Own(string id = "a", string? status = "idle", long? since = 0, string state = "running", int turns = 4, long? tokens = 80_000) => new()
    {
        Id = id, Kind = "embedded", State = state, Status = status, StatusSince = since, SessionId = $"conv-{id}", UserTurns = turns, ContextTokens = tokens,
    };

    private static AutoEndStep? Only(IReadOnlyList<AutoEndStep> steps) => steps.SingleOrDefault();

    [Fact]
    public void An_idle_session_is_ended_once_its_time_is_up_and_not_before()
    {
        var auto = new AutoEnd();
        Assert.Empty(auto.Evaluate([Own(since: 0)], 59 * Minute, Plain));
        var step = Only(auto.Evaluate([Own(since: 0)], 60 * Minute, Plain))!;
        Assert.Equal((AutoEndKind.End, "a"), (step.Kind, step.Id));
        Assert.Equal("Ended automatically after being idle for 1 hour.", step.Reason);
    }

    [Fact]
    public void Only_the_idle_lane_is_ended_whatever_the_time()
    {
        var auto = new AutoEnd();
        var week = 7 * 24 * 60 * Minute;
        var sessions = new[]
        {
            Own("working", status: "busy"), Own("starting", status: "starting"), Own("needs", status: "waiting"),
            Own("exited", state: "exited", status: null), Own("failed", state: "failed", status: null),
        };
        Assert.Equal(["working", "starting", "needs", "exited", "failed"], sessions.Select(s => s.Id));
        Assert.Equal(["working", "working", "needs-you", "ended", "ended"], sessions.Select(s => s.Lane)); // "starting" is listed under Working
        Assert.Empty(auto.Evaluate(sessions, week, Plain));
        Assert.Empty(auto.Evaluate(sessions, week, Compacting));
        // The same session, once it is idle, is due.
        Assert.Equal("working", Only(auto.Evaluate([Own("working", since: 0)], week, Plain))!.Id);
    }

    [Fact]
    public void Sessions_started_outside_Claude_Deck_are_left_alone()
    {
        var auto = new AutoEnd();
        var outside = Own("pid:4") with { Kind = "external" };
        Assert.Empty(auto.Evaluate([outside], 100 * 60 * Minute, Plain));
        Assert.Empty(auto.Evaluate([outside], 100 * 60 * Minute, Compacting));
    }

    [Fact]
    public void The_clock_starts_again_when_the_session_works_or_is_typed_into()
    {
        var auto = new AutoEnd();
        // It worked and became idle again at minute 50: its time is up at minute 110.
        Assert.Empty(auto.Evaluate([Own(since: 50 * Minute)], 109 * Minute, Plain));
        Assert.NotNull(Only(auto.Evaluate([Own(since: 50 * Minute)], 110 * Minute, Plain)));

        // A key typed at minute 80 moves it to minute 140.
        var typing = new AutoEnd();
        typing.NoteInput("a", 80 * Minute);
        Assert.Empty(typing.Evaluate([Own(since: 0)], 139 * Minute, Plain));
        Assert.NotNull(Only(typing.Evaluate([Own(since: 0)], 140 * Minute, Plain)));

        // Typing from before it last became idle changes nothing: the later of the two counts.
        var older = new AutoEnd();
        older.NoteInput("a", 5 * Minute);
        Assert.Empty(older.Evaluate([Own(since: 30 * Minute)], 89 * Minute, Plain));
        Assert.NotNull(Only(older.Evaluate([Own(since: 30 * Minute)], 90 * Minute, Plain)));
    }

    [Fact]
    public void A_session_with_no_known_status_time_counts_from_when_it_was_first_seen()
    {
        var auto = new AutoEnd();
        var unknown = Own(since: null);
        Assert.Empty(auto.Evaluate([unknown], 1000 * Minute, Plain));
        Assert.Empty(auto.Evaluate([unknown], 1059 * Minute, Plain));
        Assert.NotNull(Only(auto.Evaluate([unknown], 1060 * Minute, Plain)));
    }

    [Fact]
    public void An_ended_session_is_asked_for_once_then_left_alone_while_it_winds_down()
    {
        var auto = new AutoEnd();
        Assert.NotNull(Only(auto.Evaluate([Own()], 60 * Minute, Plain)));
        Assert.Empty(auto.Evaluate([Own()], 60 * Minute + 5000, Plain));
        Assert.NotNull(Only(auto.Evaluate([Own()], 62 * Minute, Plain))); // still running after a minute: asked again
    }

    [Fact]
    public void Nothing_is_ended_while_the_preference_is_off()
    {
        var auto = new AutoEnd();
        Assert.Empty(auto.Evaluate([Own()], 1000 * Minute, new AutoEndSettings(false, 60, true)));
    }

    // ---- compact first -------------------------------------------------------------------------

    [Fact]
    public void With_compact_first_a_due_session_gets_compact_once_and_is_ended_after_it_worked_and_is_idle_again()
    {
        var auto = new AutoEnd();
        var due = 60 * Minute;
        var ask = Only(auto.Evaluate([Own()], due, Compacting))!;
        Assert.Equal(AutoEndKind.Compact, ask.Kind);
        // Offered once, not again while the window is typing it.
        Assert.Empty(auto.Evaluate([Own()], due + 100, Compacting));
        auto.CompactSent("a", due);

        // Working: waited for, however long within the timeout.
        Assert.Empty(auto.Evaluate([Own(status: "busy", since: due + 2000)], due + 3000, Compacting));
        Assert.Empty(auto.Evaluate([Own(status: "busy", since: due + 2000)], due + 4 * Minute, Compacting));
        // Idle again, its status changed after the request: ended.
        var end = Only(auto.Evaluate([Own(since: due + 20_000)], due + 21_000, Compacting))!;
        Assert.Equal((AutoEndKind.End, "Compacted, then ended automatically after being idle for 1 hour."), (end.Kind, end.Reason));
    }

    [Fact]
    public void A_compact_too_quick_for_the_list_to_see_still_counts_as_done()
    {
        // The status went busy and idle between two looks: only the later status time shows it.
        var auto = new AutoEnd();
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute, Compacting))!.Kind);
        auto.CompactSent("a", 60 * Minute);
        Assert.Equal(AutoEndKind.End, Only(auto.Evaluate([Own(since: 60 * Minute + 300)], 60 * Minute + 1500, Compacting))!.Kind);
    }

    [Fact]
    public void A_compact_that_outlasts_the_timeout_calls_the_auto_end_off_and_the_working_session_is_left_running()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        var working = Own(status: "busy", since: 60 * Minute + 1000);
        Assert.Empty(auto.Evaluate([working], 60 * Minute + AutoEnd.CompactTimeoutMs, Compacting));
        var off = Only(auto.Evaluate([working], 60 * Minute + AutoEnd.CompactTimeoutMs + 1, Compacting))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        Assert.Contains("5 minutes", off.Reason);
        // Still working: nothing. Idle later: its time starts from that moment, not from the old one.
        Assert.Empty(auto.Evaluate([working], 70 * Minute, Compacting));
        var later = Own(since: 90 * Minute);
        Assert.Empty(auto.Evaluate([later], 149 * Minute, Compacting));
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([later], 150 * Minute, Compacting))!.Kind);
    }

    [Fact]
    public void Typing_into_the_session_during_a_compact_calls_the_auto_end_off_and_starts_the_clock_again()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        auto.NoteInput("a", 60 * Minute + 5000);
        var off = Only(auto.Evaluate([Own(status: "busy", since: 60 * Minute + 1000)], 60 * Minute + 6000, Compacting))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        // Idle again after the compact: that is its latest activity, so it is due an hour after it.
        var idle = Own(since: 60 * Minute + 20_000);
        Assert.Empty(auto.Evaluate([idle], 120 * Minute, Compacting));
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([idle], 120 * Minute + 20_000, Compacting))!.Kind);
    }

    [Fact]
    public void Typing_while_the_command_is_being_typed_in_also_calls_it_off()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.NoteInput("a", 60 * Minute + 50);   // during the pause before the command is typed
        auto.CompactSent("a", 60 * Minute);
        Assert.Equal(AutoEndKind.CalledOff, Only(auto.Evaluate([Own(since: 60 * Minute + 20_000)], 60 * Minute + 21_000, Compacting))!.Kind);
    }

    [Fact]
    public void A_question_from_Claude_during_a_compact_calls_it_off()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        var off = Only(auto.Evaluate([Own(status: "waiting", since: 60 * Minute + 1000)], 60 * Minute + 2000, Compacting))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        Assert.Empty(auto.Evaluate([Own(status: "waiting", since: 60 * Minute + 1000)], 61 * Minute, Compacting));
    }

    [Fact]
    public void Turning_the_preference_off_during_a_compact_ends_nothing()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        var off = Only(auto.Evaluate([Own(since: 60 * Minute + 20_000)], 60 * Minute + 21_000, new AutoEndSettings(false, 60, true)))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        // Turned on again: the session is judged afresh by its own last activity.
        Assert.Empty(auto.Evaluate([Own(since: 60 * Minute + 20_000)], 61 * Minute, Compacting));
    }

    [Fact]
    public void Turning_compact_first_off_during_a_compact_lets_the_session_be_judged_like_any_other()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        var working = Own(status: "busy", since: 60 * Minute + 1000);
        var steps = auto.Evaluate([working], 60 * Minute + 5000, Plain);
        Assert.Equal(AutoEndKind.CalledOff, Assert.Single(steps).Kind); // and no End: it is working
        // Once idle again, long enough after its last activity.
        Assert.Empty(auto.Evaluate([Own(since: 70 * Minute)], 100 * Minute, Plain));
        Assert.Equal(AutoEndKind.End, Only(auto.Evaluate([Own(since: 70 * Minute)], 130 * Minute, Plain))!.Kind);
    }

    [Fact]
    public void A_compact_that_never_makes_the_session_work_is_given_up_on_and_the_session_is_ended_as_it_is()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        Assert.Empty(auto.Evaluate([Own()], 60 * Minute + AutoEnd.CompactStartMs - 1, Compacting));
        var end = Only(auto.Evaluate([Own()], 60 * Minute + AutoEnd.CompactStartMs, Compacting))!;
        Assert.Equal(AutoEndKind.End, end.Kind);
        Assert.Contains("did not take /compact", end.Reason);
    }

    [Fact]
    public void A_session_compact_cannot_be_typed_into_is_offered_again_then_ended_as_it_is()
    {
        var auto = new AutoEnd();
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute, Compacting))!.Kind);
        auto.CompactRefused("a");
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute + 30_000, Compacting))!.Kind);
        auto.CompactRefused("a");
        var end = Only(auto.Evaluate([Own()], 60 * Minute + AutoEnd.SendGraceMs, Compacting))!;
        Assert.Equal(AutoEndKind.End, end.Kind);
        Assert.Contains("did not take /compact", end.Reason);
    }

    [Fact]
    public void A_session_with_nothing_to_compact_is_ended_without_compacting()
    {
        // No conversation, no session id, no context count, and a context under the floor.
        foreach (var session in new[]
        {
            Own(turns: 0, tokens: null), Own() with { SessionId = null }, Own(tokens: null), Own(tokens: ContextMeter.CompactFloorTokens - 1),
        })
        {
            var step = Only(new AutoEnd().Evaluate([session], 60 * Minute, Compacting))!;
            Assert.Equal((AutoEndKind.End, "Ended automatically after being idle for 1 hour."), (step.Kind, step.Reason));
        }
        // At the floor it is compacted.
        Assert.Equal(AutoEndKind.Compact, Only(new AutoEnd().Evaluate([Own(tokens: ContextMeter.CompactFloorTokens)], 60 * Minute, Compacting))!.Kind);
    }

    [Fact]
    public void The_compact_floor_is_a_tenth_of_the_standard_window()
    {
        Assert.Equal(20_000, ContextMeter.CompactFloorTokens);
        Assert.False(ContextMeter.WorthCompacting(null));
        Assert.False(ContextMeter.WorthCompacting(19_999));
        Assert.True(ContextMeter.WorthCompacting(20_000));
    }

    // ---- words and numbers ---------------------------------------------------------------------

    [Fact]
    public void A_duration_is_told_in_words_and_split_into_a_number_and_a_unit()
    {
        Assert.Equal(["5 minutes", "45 minutes", "1 hour", "1 hour 30 minutes", "2 hours", "1 day", "7 days", "25 hours"],
            new[] { 5, 45, 60, 90, 120, 1440, 10080, 1500 }.Select(AutoEnd.Describe));
        Assert.Equal((1, "hours"), AutoEnd.Split(60));
        Assert.Equal((168, "hours"), AutoEnd.Split(10080));
        Assert.Equal((90, "minutes"), AutoEnd.Split(90));
        Assert.Equal((5, "minutes"), AutoEnd.Split(5));
        Assert.Equal(180, AutoEnd.ToMinutes(3, "hours"));
        Assert.Equal(45, AutoEnd.ToMinutes(45.4, "minutes"));
    }

    // ---- the preferences -----------------------------------------------------------------------

    [Fact]
    public void The_preferences_default_to_off_an_hour_and_no_compact_and_take_5_minutes_to_7_days()
    {
        Box.Use();
        var prefs = Prefs.Load();
        Assert.Equal((false, 60, false), (prefs.Flag("autoEnd"), prefs.Number("autoEndMinutes"), prefs.Flag("autoEndCompact")));
        Assert.Equal(new AutoEndSettings(false, 60, false), AutoEndSettings.From(prefs));
        Assert.Equal(new AutoEndSettings(true, 10080, true), AutoEndSettings.From(Prefs.Save(new JsonObject { ["autoEnd"] = true, ["autoEndMinutes"] = 10080, ["autoEndCompact"] = true })));
        Assert.Equal(5, Prefs.Save(new JsonObject { ["autoEndMinutes"] = 5 }).Number("autoEndMinutes"));
        foreach (var bad in new JsonNode[] { 4, 10081, 2.5, 0 })
            Assert.Contains("whole number from 5 to 10080", Assert.Throws<UserError>(() => Prefs.Save(new JsonObject { ["autoEndMinutes"] = bad.DeepClone() })).Message);
        Assert.Contains("wrong type", Assert.Throws<UserError>(() => Prefs.Save(new JsonObject { ["autoEnd"] = "yes" })).Message);
        Prefs.Save(new JsonObject { ["autoEnd"] = false, ["autoEndMinutes"] = 60, ["autoEndCompact"] = false });
    }

    // ---- a real session, ended the way the window ends it --------------------------------------

    [Fact]
    public async Task An_auto_ended_session_goes_to_Ended_with_its_reason_stays_listed_keeps_its_conversation_and_resumes()
    {
        Box.SavePrefs(new JsonObject { ["claudePath"] = Box.FakeClaude });
        var terms = new TerminalManager(Path.Combine(Box.Root, "terminals-autoend.json"));
        using var live = new Live(terms, new HistoryIndex(Path.Combine(Box.Root, "history-autoend.json")));
        try
        {
            var made = terms.Create(new() { Mode = "new", Cwd = Box.Root, Name = "Auto end" });
            SessionView Find() => live.Sessions.Single(s => s.Id == made.Id);
            // The stand-in works for 12 seconds, then is idle (and has written its transcript by then).
            await Box.Until(() => { live.Tick(); return live.Sessions.Any(s => s.Id == made.Id && s.Lane == "idle" && s.UserTurns > 0); }, 60000, "the session idle with a conversation");
            Assert.Equal("idle", Find().Lane);

            var auto = new AutoEnd();
            var idleSince = Find().StatusSince!.Value;
            Assert.Empty(auto.Evaluate(live.Sessions, idleSince + 59 * Minute, Plain));
            var step = Only(auto.Evaluate(live.Sessions, idleSince + 60 * Minute, Plain))!;
            Assert.Equal(AutoEndKind.End, step.Kind);

            // What the window does with the step: End, which keeps the session listed.
            await terms.End(made.Id, remove: false, note: step.Reason);
            await Box.Until(() => { live.Tick(); return Find().Lane == "ended"; }, 15000, "the Ended lane");
            var ended = Find();
            Assert.Equal(("exited", "Ended automatically after being idle for 1 hour."), (ended.State, ended.Note));
            Assert.NotNull(ended.EndedAt);
            Assert.NotNull(ended.SessionId);
            Assert.Contains(live.Sessions, s => s.Id == made.Id); // not removed from the list
            // Its conversation is known to History, by the id the session resumes with.
            Assert.True(ended.UserTurns > 0, "the conversation has a prompt");
            // The clear-ended feature takes it off later, not now.
            Assert.Equal(0, live.ClearEnded());
            Assert.Equal(1, live.ClearEnded(Clock.Now() + 15L * 24 * 3600 * 1000));

            // An ended session that stays listed resumes; here a second one is ended and resumed.
            var second = terms.Create(new() { Mode = "new", Cwd = Box.Root, Name = "Resume me" });
            await Box.Until(() => { live.Tick(); return live.Sessions.Any(s => s.Id == second.Id && s.Lane == "idle" && s.UserTurns > 0); }, 60000, "the second session idle");
            await terms.End(second.Id, remove: false, note: "Ended automatically after being idle for 1 hour.");
            await Box.Until(() => { live.Tick(); return live.Sessions.Any(s => s.Id == second.Id && s.Lane == "ended"); }, 15000, "the second session ended");
            terms.Resume(second.Id);
            Assert.Equal("running", terms.Find(second.Id)!.State);
            Assert.Null(terms.Find(second.Id)!.Note); // the reason goes with the resume
        }
        finally
        {
            await terms.EndAll();
        }
    }
}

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

    /// <summary>Looks every 30 seconds from the time after <paramref name="from"/> up to <paramref name="to"/>, as the window does, and returns every step.</summary>
    private static List<AutoEndStep> Walk(AutoEnd auto, long from, long to, IReadOnlyList<SessionView> sessions, AutoEndSettings settings, Func<SessionView, bool?>? background = null)
    {
        var steps = new List<AutoEndStep>();
        for (var at = from + 30_000; at < to; at += 30_000) steps.AddRange(auto.Evaluate(sessions, at, settings, background));
        steps.AddRange(auto.Evaluate(sessions, to, settings, background));
        return steps;
    }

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
        Assert.Empty(Walk(auto, 1000 * Minute, 1059 * Minute, [unknown], Plain));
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

    [Fact]
    public void A_session_that_was_asked_to_end_but_is_not_idle_any_more_is_offered_again_at_the_next_look()
    {
        var auto = new AutoEnd();
        Assert.NotNull(Only(auto.Evaluate([Own()], 60 * Minute, Plain)));
        auto.EndRefused("a");
        Assert.NotNull(Only(auto.Evaluate([Own()], 60 * Minute + 1500, Plain)));
    }

    [Fact]
    public void Typing_is_told_apart_by_the_time_it_happened()
    {
        var auto = new AutoEnd();
        Assert.False(auto.TypedSince("a", 0));
        auto.NoteInput("a", 100);
        Assert.True(auto.TypedSince("a", 100));
        Assert.True(auto.TypedSince("a", 50));
        Assert.False(auto.TypedSince("a", 101));
        Assert.False(auto.TypedSince("b", 0));
    }

    // ---- background work -----------------------------------------------------------------------

    [Fact]
    public void An_idle_session_with_background_work_is_never_ended_and_its_time_counts_from_when_the_work_is_over()
    {
        var auto = new AutoEnd();
        var asked = new List<string>();
        var working = true;
        bool? Background(SessionView s) { asked.Add(s.Id); return working; }

        // Not asked while the time is not up.
        Assert.Empty(Walk(auto, 0, 59 * Minute, [Own()], Plain, Background));
        Assert.Empty(asked);
        // Due, with work in the background: not ended, however long that goes on.
        Assert.Empty(Walk(auto, 59 * Minute, 300 * Minute, [Own()], Plain, Background));
        Assert.NotEmpty(asked);
        // The work finishes at minute 300: its idle time counts from there.
        working = false;
        Assert.Empty(Walk(auto, 300 * Minute, 359 * Minute, [Own()], Plain, Background));
        var end = Only(Walk(auto, 359 * Minute, 360 * Minute + 30_000, [Own()], Plain, Background))!;
        Assert.Equal(AutoEndKind.End, end.Kind);
    }

    [Fact]
    public void A_session_whose_background_work_is_not_known_yet_is_left_for_the_next_look_and_working_ones_are_not_asked()
    {
        var auto = new AutoEnd();
        Assert.Empty(auto.Evaluate([Own()], 60 * Minute, Plain, _ => null));
        // Known now: ended.
        Assert.Equal(AutoEndKind.End, Only(auto.Evaluate([Own()], 60 * Minute + 1500, Plain, _ => false))!.Kind);

        var asked = 0;
        Assert.Empty(auto.Evaluate([Own("w", status: "busy")], 60 * Minute + 3000, Plain, _ => { asked++; return false; }));
        Assert.Equal(0, asked);
    }

    [Fact]
    public void A_compact_is_not_sent_to_a_session_with_background_work()
    {
        var auto = new AutoEnd();
        Assert.Empty(Walk(auto, 0, 120 * Minute, [Own()], Compacting, _ => true));
        // When the work is over the session counts from then, and is compacted an hour on.
        Assert.Empty(Walk(auto, 120 * Minute, 179 * Minute, [Own()], Compacting, _ => false));
        Assert.Equal(AutoEndKind.Compact, Only(Walk(auto, 179 * Minute, 180 * Minute + 30_000, [Own()], Compacting, _ => false))!.Kind);
    }

    // ---- sleep, clock jumps and turning the preference on ---------------------------------------

    [Fact]
    public void Idle_time_is_awake_time_so_nothing_is_ended_in_a_burst_when_the_PC_wakes()
    {
        var auto = new AutoEnd();
        Assert.Empty(auto.Evaluate([Own("a"), Own("b")], 30 * Minute, Plain));
        // The next look comes eight hours later, from the waking PC, with the old list.
        var wake = 30 * Minute + 8 * 60 * Minute;
        Assert.Empty(auto.Evaluate([Own("a"), Own("b")], wake, Plain));
        Assert.Empty(Walk(auto, wake, wake + 59 * Minute, [Own("a"), Own("b")], Plain));
        // Due an hour after the wake.
        var steps = Walk(auto, wake + 59 * Minute, wake + 60 * Minute, [Own("a"), Own("b")], Plain);
        Assert.Equal(["a", "b"], steps.Select(s => s.Id).Order());
    }

    [Fact]
    public void A_jump_of_the_clock_forward_is_a_gap_too_and_one_backward_ends_nothing()
    {
        var auto = new AutoEnd();
        Assert.Empty(auto.Evaluate([Own()], 10 * Minute, Plain));
        Assert.Empty(auto.Evaluate([Own()], 10 * Minute + 30_000 + 3 * 24 * 60 * Minute, Plain));
        var back = new AutoEnd();
        Assert.Empty(back.Evaluate([Own(since: 100 * Minute)], 120 * Minute, Plain));
        Assert.Empty(back.Evaluate([Own(since: 100 * Minute)], 10 * Minute, Plain));
    }

    [Fact]
    public void Turning_the_preference_on_counts_idle_time_from_that_moment_but_a_start_up_with_it_on_does_not()
    {
        var off = new AutoEnd();
        var five = new AutoEndSettings(false, 60, false);
        var idleForHours = Own(since: 0);
        Assert.Empty(Walk(off, 0, 5 * 60 * Minute, [idleForHours], five));
        // On at hour 5: nothing for an hour, then due.
        var on = 5 * 60 * Minute + 30_000;
        Assert.Empty(off.Evaluate([idleForHours], on, Plain));
        Assert.Empty(Walk(off, on, on + 59 * Minute, [idleForHours], Plain));
        Assert.NotNull(Only(Walk(off, on + 59 * Minute, on + 60 * Minute, [idleForHours], Plain)));

        // The program starts with it on: a session restored idle counts from its real last activity.
        var startup = new AutoEnd();
        Assert.NotNull(Only(startup.Evaluate([Own(since: 0)], 5 * 60 * Minute, Plain)));
    }

    // ---- the time changed while waiting ---------------------------------------------------------

    [Fact]
    public void Raising_the_idle_time_during_a_compact_calls_the_auto_end_off_and_ends_nothing()
    {
        var auto = new AutoEnd();
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute, Compacting))!.Kind);
        auto.CompactSent("a", 60 * Minute);
        var longer = new AutoEndSettings(true, 7 * 24 * 60, true);
        var off = Only(auto.Evaluate([Own(status: "busy", since: 60 * Minute + 1000)], 60 * Minute + 5000, longer))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        Assert.Contains("idle time was changed", off.Reason);
        // Idle again after the compact: far from due on the longer time.
        Assert.Empty(Walk(auto, 60 * Minute + 5000, 70 * Minute, [Own(since: 60 * Minute + 20_000, tokens: 30_000)], longer));
    }

    [Fact]
    public void Raising_the_idle_time_while_the_command_is_being_typed_in_calls_it_off_too()
    {
        var auto = new AutoEnd();
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute, Compacting))!.Kind);
        var off = Only(auto.Evaluate([Own()], 60 * Minute + 500, new AutoEndSettings(true, 120, true)))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        // Lowering it does not.
        var lower = new AutoEnd();
        lower.Evaluate([Own()], 60 * Minute, Compacting);
        Assert.Empty(lower.Evaluate([Own()], 60 * Minute + 500, new AutoEndSettings(true, 30, true)));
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
        Assert.Empty(Walk(auto, due + 3000, due + 4 * Minute, [Own(status: "busy", since: due + 2000)], Compacting));
        // Idle again, its status changed after the request and its context shrank: ended.
        var end = Only(auto.Evaluate([Own(since: due + 4 * Minute + 10_000, tokens: 30_000)], due + 4 * Minute + 20_000, Compacting))!;
        Assert.Equal((AutoEndKind.End, "Compacted, then ended automatically after being idle for 1 hour."), (end.Kind, end.Reason));
    }

    [Fact]
    public void A_compact_too_quick_for_the_list_to_see_still_counts_as_done()
    {
        // The status went busy and idle between two looks: only the later status time shows it.
        var auto = new AutoEnd();
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute, Compacting))!.Kind);
        auto.CompactSent("a", 60 * Minute);
        Assert.Equal(AutoEndKind.End, Only(auto.Evaluate([Own(since: 60 * Minute + 300, tokens: 30_000)], 60 * Minute + 1500, Compacting))!.Kind);
    }

    [Fact]
    public void A_compact_that_failed_leaves_the_context_as_large_and_the_session_is_ended_saying_so()
    {
        // An API error or no network: the status goes busy and idle all the same, and nothing shrinks.
        var auto = new AutoEnd();
        Assert.Equal(AutoEndKind.Compact, Only(auto.Evaluate([Own()], 60 * Minute, Compacting))!.Kind);
        auto.CompactSent("a", 60 * Minute);
        var idle = Own(since: 60 * Minute + 4000);
        Assert.Empty(auto.Evaluate([idle], 60 * Minute + 5000, Compacting)); // the context size may still be catching up
        Assert.Empty(auto.Evaluate([idle], 60 * Minute + 5000 + AutoEnd.CompactSettleMs - 1, Compacting));
        var end = Only(auto.Evaluate([idle], 60 * Minute + 5000 + AutoEnd.CompactSettleMs, Compacting))!;
        Assert.Equal(AutoEndKind.End, end.Kind);
        Assert.Equal("Ended automatically after being idle for 1 hour. Compacting first did not shrink the conversation.", end.Reason);

        // A context size that shows up a moment after the status still counts as compacted.
        var late = new AutoEnd();
        late.Evaluate([Own()], 60 * Minute, Compacting);
        late.CompactSent("a", 60 * Minute);
        Assert.Empty(late.Evaluate([Own(since: 60 * Minute + 4000)], 60 * Minute + 5000, Compacting));
        var done = Only(late.Evaluate([Own(since: 60 * Minute + 4000, tokens: 25_000)], 60 * Minute + 6500, Compacting))!;
        Assert.Equal("Compacted, then ended automatically after being idle for 1 hour.", done.Reason);

        // No context count at all after it is the same as no shrink.
        var unknown = new AutoEnd();
        unknown.Evaluate([Own()], 60 * Minute, Compacting);
        unknown.CompactSent("a", 60 * Minute);
        var gone = Own(since: 60 * Minute + 4000, tokens: null);
        unknown.Evaluate([gone], 60 * Minute + 5000, Compacting);
        Assert.Contains("did not shrink", Only(unknown.Evaluate([gone], 60 * Minute + 5000 + AutoEnd.CompactSettleMs, Compacting))!.Reason);
    }

    [Fact]
    public void A_compact_that_outlasts_the_timeout_calls_the_auto_end_off_and_the_working_session_is_left_running()
    {
        var auto = new AutoEnd();
        auto.Evaluate([Own()], 60 * Minute, Compacting);
        auto.CompactSent("a", 60 * Minute);
        var working = Own(status: "busy", since: 60 * Minute + 1000);
        Assert.Empty(Walk(auto, 60 * Minute, 60 * Minute + AutoEnd.CompactTimeoutMs, [working], Compacting));
        var off = Only(auto.Evaluate([working], 60 * Minute + AutoEnd.CompactTimeoutMs + 1, Compacting))!;
        Assert.Equal(AutoEndKind.CalledOff, off.Kind);
        Assert.Contains("5 minutes", off.Reason);
        // Still working: nothing. Idle later: its time starts from that moment, not from the old one.
        Assert.Empty(Walk(auto, 65 * Minute, 90 * Minute, [working], Compacting));
        var later = Own(since: 90 * Minute);
        Assert.Empty(Walk(auto, 90 * Minute, 149 * Minute, [later], Compacting));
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
        Assert.Empty(Walk(auto, 60 * Minute + 6000, 120 * Minute, [idle], Compacting));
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
        Assert.Empty(Walk(auto, 60 * Minute + 5000, 129 * Minute, [Own(since: 70 * Minute)], Plain));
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
        // 1.5 hours is 90 minutes, not 2 hours; and the unit switch never shortens the time.
        Assert.Equal(90, AutoEnd.ToMinutes(1.5, "hours"));
        Assert.Equal(2.0, AutoEnd.ShownIn(89, "hours"));
        Assert.Equal(1.0, AutoEnd.ShownIn(60, "hours"));
        Assert.Equal(1.0, AutoEnd.ShownIn(5, "hours")); // the least an hour box takes; saved as 60
        Assert.Equal(168.0, AutoEnd.ShownIn(10080, "hours"));
        Assert.Equal(89.0, AutoEnd.ShownIn(89, "minutes"));
        foreach (var minutes in new[] { 5, 59, 61, 89, 90, 119, 1500, 10079 })
            Assert.True(AutoEnd.ToMinutes(AutoEnd.ShownIn(minutes, "hours"), "hours") >= minutes || minutes < 60, $"{minutes} minutes shown in hours");
    }

    [Fact]
    public void A_time_at_or_above_the_prompt_cache_lifetime_misses_the_cache()
    {
        Assert.False(AutoEnd.MissesCache(55));
        Assert.False(AutoEnd.MissesCache(59));
        Assert.True(AutoEnd.MissesCache(60));
        Assert.True(AutoEnd.MissesCache(61));
        Assert.False(AutoEnd.MissesCache(AutoEnd.CacheSafeMinutes));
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

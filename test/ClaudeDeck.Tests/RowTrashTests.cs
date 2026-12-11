using ClaudeDeck;

namespace ClaudeDeck.Tests;

public class RowTrashTests
{
    private static SessionView Own(string state, string? status = null, string? sessionId = null, int userTurns = 0) => new()
    {
        Id = "t1", Kind = "embedded", State = state, Status = status, SessionId = sessionId, UserTurns = userTurns,
    };

    [Fact]
    public void An_ended_session_is_removed()
    {
        Assert.Equal(TrashKind.Remove, RowTrash.For(Own("exited")));
        Assert.Equal("Remove", RowTrash.Label(TrashKind.Remove));
    }

    [Fact]
    public void A_failed_launch_sits_in_the_ended_lane_and_is_removed()
    {
        Assert.Equal(TrashKind.Remove, RowTrash.For(Own("failed")));
    }

    [Fact]
    public void An_idle_session_is_ended_and_removed()
    {
        Assert.Equal(TrashKind.EndAndRemove, RowTrash.For(Own("running", "idle")));
        Assert.Equal("End and remove", RowTrash.Label(TrashKind.EndAndRemove));
    }

    [Theory]
    [InlineData("busy")]
    [InlineData("waiting")]
    [InlineData("starting")]
    public void Working_and_waiting_rows_have_no_trash_can(string status)
    {
        Assert.Equal(TrashKind.None, RowTrash.For(Own("running", status)));
        Assert.Equal("", RowTrash.Label(TrashKind.None));
    }

    [Theory]
    [InlineData("running", "idle")]
    [InlineData("exited", null)]
    [InlineData("failed", null)]
    public void Outside_sessions_have_no_trash_can(string state, string? status)
    {
        var outside = Own(state, status) with { Kind = "external" };
        Assert.Equal(TrashKind.None, RowTrash.For(outside));
    }

    [Fact]
    public void The_conversation_is_in_History_once_it_had_a_prompt()
    {
        Assert.True(RowTrash.HasConversation(Own("running", "idle", sessionId: "abc", userTurns: 2)));
        Assert.False(RowTrash.HasConversation(Own("running", "idle", sessionId: "abc", userTurns: 0)));
        Assert.False(RowTrash.HasConversation(Own("running", "idle", sessionId: null, userTurns: 3)));
    }
}

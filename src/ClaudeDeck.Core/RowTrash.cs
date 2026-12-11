namespace ClaudeDeck;

/// <summary>What a session row's trash can does.</summary>
public enum TrashKind
{
    /// <summary>The row has no trash can.</summary>
    None,
    /// <summary>An ended session: off the list, as the row menu's Remove does it.</summary>
    Remove,
    /// <summary>An idle session of Claude Deck's own: ended, then off the list, in one step.</summary>
    EndAndRemove,
}

/// <summary>
/// Which rows of the Sessions list get a trash can, and what it is called. Rows in the Ended and
/// Idle lanes have one; sessions started outside Claude Deck and rows that are working or need
/// the person have none.
/// </summary>
public static class RowTrash
{
    public static TrashKind For(SessionView s) =>
        s.IsExternal ? TrashKind.None
        : s.Lane == "ended" ? TrashKind.Remove
        : s.Lane == "idle" ? TrashKind.EndAndRemove
        : TrashKind.None;

    /// <summary>The tooltip and screen-reader name; empty when there is no trash can.</summary>
    public static string Label(TrashKind kind) => kind switch
    {
        TrashKind.Remove => "Remove",
        TrashKind.EndAndRemove => "End and remove",
        _ => "",
    };

    /// <summary>
    /// The conversation can be found in History, and resumed, once the session had a prompt.
    /// </summary>
    public static bool HasConversation(SessionView s) => s.SessionId is not null && s.UserTurns > 0;
}

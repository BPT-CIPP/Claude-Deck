namespace ClaudeDeck;

/// <summary>What a session row's trash can does.</summary>
public enum TrashKind
{
    /// <summary>The row has no trash can.</summary>
    None,
    /// <summary>An ended session: off the list, as the row menu's Remove does it.</summary>
    Remove,
    /// <summary>An idle session of Claude Deck's own: ended, as the header's End session does it. It moves to Ended, still listed and resumable.</summary>
    End,
}

/// <summary>
/// Which rows of the Sessions list get a trash can, and what it is called. Rows in the Ended and
/// Idle lanes have one; sessions started outside Claude Deck and rows that are working or need
/// the person have none. Closing a session takes two steps: the trash can on an idle row ends it,
/// and the trash can on the ended row removes it from the list.
/// </summary>
public static class RowTrash
{
    public static TrashKind For(SessionView s) =>
        s.IsExternal ? TrashKind.None
        : s.Lane == "ended" ? TrashKind.Remove
        : s.Lane == "idle" ? TrashKind.End
        : TrashKind.None;

    /// <summary>The tooltip and screen-reader name; empty when there is no trash can.</summary>
    public static string Label(TrashKind kind) => kind switch
    {
        TrashKind.Remove => "Remove",
        TrashKind.End => "End session",
        _ => "",
    };
}

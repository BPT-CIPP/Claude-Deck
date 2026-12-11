using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App.Sessions;

// What the session menus do with a conversation as a whole (copy its last reply, export it, redraw
// the screen), and the reader that shows an ended or outside session's conversation.
public sealed partial class SessionsView
{
    /// <summary>The most messages the reader of an ended or outside session shows; Export has the whole conversation.</summary>
    private const int TranscriptLimit = 2000;

    /// <summary>The session whose conversation the reader shows, so a re-read of the same one keeps the reading position.</summary>
    private string? transcriptSession;

    /// <summary>The session's transcript file, or null before Claude has written one.</summary>
    private static string? TranscriptFile(SessionView s) => s.SessionId is null ? null : Deck.History.FileFor(s.SessionId);

    private void ShowErrorBar(string message)
    {
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void Tell(string message, string? action, Action? run) => Notice?.Invoke(message, action, run);

    /// <summary>
    /// Copy last reply and Export (read from the transcript, so they work while Claude is busy and for
    /// an ended or outside session), then Redraw screen for a session running here.
    /// </summary>
    private void AddConversationItems(IList<MenuFlyoutItemBase> items, SessionView s)
    {
        var file = TranscriptFile(s);
        var noReply = file is null || s.UserTurns == 0;
        items.Add(new MenuFlyoutSeparator());
        // WinUI 3 shows no tooltip on a disabled menu item, so the reason is a line of its own above the pair.
        if (noReply) items.Add(Ui.MenuItem(file is null ? "Conversation: Nothing to copy or export yet" : "Conversation: No reply to copy yet", () => { }, enabled: false));
        items.Add(Ui.MenuItem("Copy last reply", () => CopyLastReply(s), enabled: !noReply, glyph: "\uE8C8"));
        items.Add(Ui.MenuItem("Export...", () => ExportConversation(s), enabled: file is not null, glyph: "\uE74E"));
        if (Transcript.Visibility == Visibility.Visible) items.Add(Ui.MenuItem("Find in conversation", () => Transcript.Find(), enabled: file is not null, keys: "Ctrl+F", glyph: "\uE721"));
        if (s.IsExternal || s.State != "running") return;
        items.Add(Ui.MenuItem("Redraw screen", () => Redraw(s), glyph: "\uE72C"));
    }

    private async void CopyLastReply(SessionView s)
    {
        if (TranscriptFile(s) is not { } file) { Tell("No reply to copy yet", null, null); return; }
        ErrorBar.IsOpen = false;
        await ConversationExport.CopyLastReply(file, ShowErrorBar, Tell);
    }

    private async void ExportConversation(SessionView s)
    {
        if (TranscriptFile(s) is not { } file) { ShowErrorBar("Nothing to export yet."); return; }
        ErrorBar.IsOpen = false;
        var title = rows.GetValueOrDefault(s.Id)?.Title ?? s.Title ?? "Conversation";
        await ConversationExport.Save(title, file, ShowErrorBar, Tell);
    }

    /// <summary>Has Claude Code draw the session's whole screen again, the remedy for a screen with missing lines.</summary>
    private void Redraw(SessionView s)
    {
        Try(() => Deck.Terminals.Redraw(s.Id));
        // After the menu has closed, which would otherwise hand the keyboard back to its button.
        DispatcherQueue.TryEnqueue(() =>
        {
            if (Selected?.Id == s.Id) FocusSurface();
        });
    }

    // ---- the conversation of an ended or outside session --------------------------------------------
    private async void ShowTranscript(SessionView s)
    {
        var key = $"{s.Id}:{s.TranscriptStamp}";
        if (transcriptShown == key) return;
        transcriptShown = key;
        // The first look at a session shows a progress ring; a re-read as it grows doesn't flash one.
        var again = transcriptSession == s.Id;
        transcriptSession = s.Id;
        if (!again)
        {
            Transcript.SetWarning(null);
            Transcript.SetLoading(true);
        }
        var file = TranscriptFile(s);
        List<TranscriptItem> items = [];
        var failed = false;
        if (file is not null)
        {
            try { items = await Task.Run(() => History.ReadTranscript(file, TranscriptLimit)); }
            catch (IOException) { failed = true; } // being written; the next change reads it again
        }
        if (transcriptShown != key) return; // another session was picked meanwhile
        if (failed)
        {
            // Try again on the next look instead of waiting for the file's stamp to change.
            transcriptShown = null;
            if (again)
            {
                // A re-read that failed keeps the conversation already on screen.
                Transcript.SetWarning("The latest changes couldn't be read, so what is shown may be out of date. It is read again when you come back to this session.");
                return;
            }
            transcriptSession = null;
        }
        Transcript.EmptyMessage = failed ? "This conversation couldn't be read. It is read again when you come back to this session." : "No messages in this conversation yet.";
        // A session still running elsewhere grows at the end, which is where it is read; an ended one is read from the end too.
        Transcript.SetItems(items, again ? Controls.TranscriptView.Start.Keep : Controls.TranscriptView.Start.End);
        Transcript.SetWarning(items.Count >= TranscriptLimit ? $"Showing the latest {TranscriptLimit:N0} messages. Export has the whole conversation." : null);
    }

    // ---- files dragged onto the conversation of an ended or outside session ---------------------------
    // The reader has no prompt to type into: a drag says why, and a drop says it again as a notice.
    private static string DropRefusal(SessionView s) => s.IsExternal ? "Continue this session here to drop files" : "Resume this session to drop files";

    private void OnSurfaceDragOver(object sender, DragEventArgs e)
    {
        if (Transcript.Visibility != Visibility.Visible || Selected is not { } s || !e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        // Copy is accepted so the drop arrives and can be answered with a notice; the caption says why nothing is attached.
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
        e.DragUIOverride.Caption = DropRefusal(s);
        e.DragUIOverride.IsContentVisible = false;
        e.DragUIOverride.IsGlyphVisible = false;
        e.Handled = true;
    }

    private void OnSurfaceDrop(object sender, DragEventArgs e)
    {
        if (Transcript.Visibility != Visibility.Visible || Selected is not { } s) return;
        ErrorNotice?.Invoke(DropRefusal(s) + ".");
        e.Handled = true;
    }
}

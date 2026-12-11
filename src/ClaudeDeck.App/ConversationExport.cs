using Microsoft.Windows.Storage.Pickers;

namespace ClaudeDeck.App;

/// <summary>
/// Taking a conversation out of its transcript file: saved as a Markdown or plain text file the person
/// picks (History's Export and the session menu's Export share this), or its last reply copied. Both
/// read the transcript natively, so they work for a session that is busy, ended or started elsewhere.
/// </summary>
internal static class ConversationExport
{
    /// <summary>Saves the whole conversation as a file the person picks, then offers its folder. Problems go to <paramref name="showError"/>.</summary>
    public static async Task Save(string title, string transcriptFile, Action<string> showError, Action<string, string?, Action?> notice)
    {
        List<TranscriptItem> items;
        try { items = await Task.Run(() => History.ReadTranscriptWhole(transcriptFile)); }
        catch (IOException ex)
        {
            showError($"Couldn't read this conversation to export it: {ex.Message}");
            return;
        }
        if (items.Count == 0)
        {
            showError("Nothing to export yet.");
            return;
        }
        var picker = new FileSavePicker(App.WindowId)
        {
            SuggestedFileName = TranscriptExport.FileName(title),
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            DefaultFileExtension = ".md",
        };
        picker.FileTypeChoices.Add("Markdown (*.md)", [".md"]);
        picker.FileTypeChoices.Add("Plain text (*.txt)", [".txt"]);
        if (await picker.PickSaveFileAsync() is not { } picked) return;
        var plain = Path.GetExtension(picked.Path).Equals(".txt", StringComparison.OrdinalIgnoreCase);
        var text = plain ? TranscriptExport.ToPlainText(title, items) : TranscriptExport.ToMarkdown(title, items);
        var name = Path.GetFileName(picked.Path);
        try { await File.WriteAllTextAsync(picked.Path, text, new System.Text.UTF8Encoding(false)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            showError($"Couldn't save {name}: {ex.Message} Pick another folder and export again.");
            return;
        }
        notice($"Exported to {name}", "Open folder", () => Deck.OpenFolder(Path.GetDirectoryName(picked.Path)));
    }

    /// <summary>Puts Claude's newest message of text on the clipboard.</summary>
    public static async Task CopyLastReply(string transcriptFile, Action<string> showError, Action<string, string?, Action?> notice)
    {
        List<TranscriptItem> items;
        try { items = await Task.Run(() => History.ReadTranscriptWhole(transcriptFile)); }
        catch (IOException ex)
        {
            showError($"Couldn't read this conversation to copy its last reply: {ex.Message}");
            return;
        }
        if (TranscriptExport.LastReply(items) is not { } reply)
        {
            notice("No reply to copy yet", null, null);
            return;
        }
        Deck.Copy(reply);
        notice("Copied last reply", null, null);
    }
}

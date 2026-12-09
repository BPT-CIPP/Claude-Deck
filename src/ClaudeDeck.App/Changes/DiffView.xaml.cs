using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ClaudeDeck.App.ChangesViews;

/// <summary>One drawn line of a diff: both line numbers, the kind of change, and the text.</summary>
public sealed class DiffRow
{
    internal DiffRow(string old, string @new, DiffKind? kind, string text, string narration)
    {
        Old = old;
        New = @new;
        Text = text;
        Narration = narration;
        AddVisibility = kind == DiffKind.Add ? Visibility.Visible : Visibility.Collapsed;
        DeleteVisibility = kind == DiffKind.Delete ? Visibility.Visible : Visibility.Collapsed;
    }

    public string Old { get; }
    public string New { get; }
    public string Text { get; }
    public string Narration { get; }
    public Visibility AddVisibility { get; }
    public Visibility DeleteVisibility { get; }
}

/// <summary>
/// A file's diff: old and new line numbers, a + or - marker, and the line in the code font, with
/// added and removed lines washed green and red. Only the lines in view are drawn, so a diff of
/// thousands of lines stays quick.
/// </summary>
public sealed partial class DiffView : UserControl
{
    // A line longer than this is shown cut short: a minified file can be one line of megabytes.
    private const int MaxLineChars = 2000;
    private const double Gutters = 52 + 52 + 20 + 4 + 12;
    private double textWidth;

    public DiffView()
    {
        InitializeComponent();
        Scroller.SizeChanged += (_, _) => FitWidth();
    }

    /// <summary>Nothing selected: an empty pane.</summary>
    public void Clear()
    {
        Lines.ItemsSource = null;
        Message.Visibility = Visibility.Collapsed;
    }

    public void ShowLoading() => Say("Loading diff...", busy: true);

    /// <summary>A sentence in place of the lines.</summary>
    public void ShowMessage(string text) => Say(text, busy: false);

    private void Say(string text, bool busy)
    {
        Lines.ItemsSource = null;
        MessageText.Text = text;
        Ring.IsActive = busy;
        Ring.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Message.Visibility = Visibility.Visible;
    }

    /// <summary>Draws a diff, or says why there are no lines to draw.</summary>
    internal void ShowDiff(FileDiff diff)
    {
        AutomationProperties.SetName(Scroller, $"Diff of {Path.GetFileName(diff.Path)}");
        if (diff.Unknown) { ShowMessage("Claude Code saved no snapshot of this file, so it can't be restored from here."); return; }
        if (diff.Binary) { ShowMessage("Binary file: no preview."); return; }
        if (diff.Large) { ShowMessage("This file is too large to show a diff."); return; }
        if (diff.Hunks.Count == 0) { ShowMessage("Only line endings changed."); return; }

        var rows = new List<DiffRow>();
        var longest = 0;
        for (var h = 0; h < diff.Hunks.Count; h++)
        {
            // Unchanged lines between hunks are left out: a row of dots marks the gap.
            if (h > 0) rows.Add(new DiffRow("", "", null, "...", "Unchanged lines left out"));
            foreach (var line in diff.Hunks[h].Lines)
            {
                var text = line.Text.Replace("\t", "    ");
                if (text.Length > MaxLineChars) text = text[..MaxLineChars] + " [line continues]";
                longest = Math.Max(longest, text.Length);
                var narration = line.Kind switch
                {
                    DiffKind.Add => $"Added, new line {line.NewNumber}: {text}",
                    DiffKind.Delete => $"Removed, old line {line.OldNumber}: {text}",
                    _ => $"Line {line.NewNumber}: {text}",
                };
                rows.Add(new DiffRow(line.OldNumber?.ToString() ?? "", line.NewNumber?.ToString() ?? "", line.Kind, text, narration));
            }
        }
        Message.Visibility = Visibility.Collapsed;
        Ring.IsActive = false;
        textWidth = longest * CharWidth();
        FitWidth();
        Lines.ItemsSource = rows;
        Scroller.ChangeView(0, 0, null, disableAnimation: true);
    }

    // Every line is as wide as the longest, so the washes reach the edge and sideways scrolling
    // stays steady while lines of other lengths scroll into view.
    private void FitWidth() => Lines.Width = Math.Max(Gutters + textWidth, Math.Max(0, Scroller.ViewportWidth - 1));

    // The code font is fixed width: one character's width, measured each time, since Preferences
    // can change the font.
    private static double CharWidth()
    {
        var probe = Ui.Text(new string('0', 40), "DeckCodeStyle", wrap: false);
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width > 0 ? probe.DesiredSize.Width / 40 : 7.5;
    }
}

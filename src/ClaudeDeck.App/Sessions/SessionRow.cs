using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ClaudeDeck.App.Sessions;

/// <summary>One session as a row of the list. The same row is kept as the session changes, so the list's selection holds.</summary>
public sealed class SessionRow(SessionView view) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id => View.Id;
    public SessionView View { get; private set; } = view;
    public ElementTheme Theme { get; private set; }
    public bool Wide { get; private set; } = true;

    /// <summary>needs-you, working, idle, ended or failed: which lamp to show.</summary>
    public string Lamp => View.State == "failed" ? "failed" : View.Lane;

    /// <summary>The lane it is listed under. A failed launch is listed with the ended ones.</summary>
    public string Lane => View.Lane;

    public string Title => View.Name != "" ? View.Name : View.Title ?? FolderName ?? "Session";
    public string? FolderName => string.IsNullOrEmpty(View.Cwd) ? null : Path.GetFileName(View.Cwd.TrimEnd('\\', '/'));
    public string Since => Deck.Ago(View.StatusSince);

    public string StatusText => View.State == "failed" ? "Failed to start"
        : View.State != "running" ? "Ended"
        : View.Status switch { "waiting" => "Needs you", "busy" => "Working", "starting" => "Starting", _ => "Idle" };

    public string SubLine
    {
        get
        {
            var parts = new List<string>();
            if (View.IsExternal) parts.Add("Outside");
            if (View.State == "failed") parts.Add("Failed to start. Select for details.");
            else if (View.State != "running") parts.Add(View.ExitCode is > 0 ? $"Ended with exit code {View.ExitCode}" : "Ended");
            else if (View.Status == "waiting") parts.Add(View.WaitingFor ?? "Needs you");
            else if (View.Status == "starting") parts.Add("Starting Claude Code");
            else
            {
                if (FolderName is { } folder && folder != Title) parts.Add(folder);
                if (!string.IsNullOrEmpty(View.GitBranch)) parts.Add(View.GitBranch);
                if (View.Status == "busy" && !string.IsNullOrEmpty(View.LastPrompt)) parts.Add(View.LastPrompt.Split('\n')[0]);
            }
            return string.Join(" · ", parts);
        }
    }

    /// <summary>What a screen reader says for the row, the same whether the list is wide or lamps only.</summary>
    public string Narration => string.Join(", ", new[] { Title, StatusText.ToLowerInvariant(), View.WaitingFor, FolderName, Since, View.IsExternal ? "started outside Claude Deck" : null }.Where(s => !string.IsNullOrEmpty(s)));

    public string Monogram => Title.Length >= 2 ? Title[..2] : Title;
    public Brush TagBrush => Deck.TagBrush(View.Color, Theme);
    public Visibility TagVisibility => View.IsExternal ? Visibility.Collapsed : Visibility.Visible;
    public Visibility WideVisibility => Wide ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NarrowVisibility => Wide ? Visibility.Collapsed : Visibility.Visible;
    public Brush? Wash => Lamp == "needs-you" ? Themes.Brush("DeckWaitingWashBrush") : Lamp == "failed" ? Themes.Brush("DeckDiffDelWashBrush") : null;
    public double TitleOpacity => View.State == "running" ? 1 : 0.7;

    public void Update(SessionView view, ElementTheme theme, bool wide)
    {
        View = view;
        Theme = theme;
        Wide = wide;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)); // every property
    }
}

/// <summary>A lane of the list with its rows: Needs you, Working, Idle or Ended.</summary>
public sealed class LaneGroup(string lane) : ObservableCollection<SessionRow>
{
    public string Lane { get; } = lane;

    public string Header => $"{Name} ({Count})";

    /// <summary>"Clear all" shows on the Ended lane.</summary>
    public Microsoft.UI.Xaml.Visibility ClearVisibility => Lane == "ended" ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string Name => Lane switch { "needs-you" => "Needs you", "working" => "Working", "idle" => "Idle", _ => "Ended" };

    protected override void OnCollectionChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        base.OnCollectionChanged(e);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Header)));
    }
}

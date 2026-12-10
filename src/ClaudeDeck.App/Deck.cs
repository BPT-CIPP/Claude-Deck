using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace ClaudeDeck.App;

/// <summary>What the whole window shares: the sessions, the transcript index and the live view of both.</summary>
internal static class Deck
{
    public static TerminalManager Terminals { get; private set; } = null!;
    public static HistoryIndex History { get; private set; } = null!;
    public static Live Live { get; private set; } = null!;

    public static void Start()
    {
        Terminals = new TerminalManager();
        History = new HistoryIndex();
        Live = new Live(Terminals, History);
        // The first look at every transcript can take a while; the window opens meanwhile.
        Task.Run(Live.Start);
    }

    public static async Task Stop()
    {
        Live.Dispose();
        await Terminals.EndAll();
        History.SaveNow();
    }

    public static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public static void OpenFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { ArgumentList = { folder } });
    }

    /// <summary>What to type to pick this conversation up in any terminal.</summary>
    public static string ResumeCommand(string sessionId) => $"claude --resume {sessionId}";

    /// <summary>"3m", "2h", "5d": how long ago, short enough for a list row.</summary>
    public static string Ago(long? time)
    {
        if (time is not { } t) return "";
        var seconds = Math.Max(0, (Clock.Now() - t) / 1000);
        return seconds < 60 ? "now" : seconds < 3600 ? $"{seconds / 60}m" : seconds < 86400 ? $"{seconds / 3600}h" : $"{seconds / 86400}d";
    }

    public static string Count(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 1000 ? $"{n / 1000.0:0.#}k" : n.ToString();

    // The seven tag colors, light then dark (the design tokens). Tags are told apart by these
    // alone, so they stay clear of the lamp colors.
    private static readonly Dictionary<string, (Color Light, Color Dark)> Tags = new()
    {
        ["slate"] = (Rgb(0x64748B), Rgb(0x94A3B8)),
        ["cyan"] = (Rgb(0x0E7490), Rgb(0x38BDF8)),
        ["amber"] = (Rgb(0xB45309), Rgb(0xD99B38)),
        ["sage"] = (Rgb(0x3F7D58), Rgb(0x6BB384)),
        ["rose"] = (Rgb(0xBE4B78), Rgb(0xE07AA2)),
        ["violet"] = (Rgb(0x6D4FC2), Rgb(0x9F8AE0)),
        ["sand"] = (Rgb(0x9A7B2C), Rgb(0xCDB36A)),
    };

    private static Color Rgb(int value) => Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

    /// <summary>
    /// A token brush for the theme an element is actually shown in. Looked up from code,
    /// Application.Resources answers for Windows' own theme, which the window's can differ from.
    /// </summary>
    public static Brush ThemeBrush(string key, ElementTheme theme)
    {
        var name = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast ? "HighContrast" : theme == ElementTheme.Dark ? "Dark" : "Light";
        foreach (var dictionary in Application.Current.Resources.MergedDictionaries)
        {
            if (dictionary.ThemeDictionaries.TryGetValue(name, out var themed) && themed is ResourceDictionary colors && colors.TryGetValue(key, out var brush)) return (Brush)brush;
        }
        return (Brush)Application.Current.Resources[key];
    }

    /// <summary>"rose" as it is shown: "Rose".</summary>
    public static string TagName(string color) => color == "" ? "No tag" : char.ToUpperInvariant(color[0]) + color[1..];

    /// <summary>
    /// The seven tag colors as menu items, each with a swatch of its color, the current one checked.
    /// With <paramref name="none"/>, an item to take the tag away comes last.
    /// </summary>
    public static IEnumerable<MenuFlyoutItemBase> TagItems(string? current, ElementTheme theme, Action<string> pick, bool none = false)
    {
        foreach (var color in Launch.Colors)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = TagName(color), GroupName = "tag", IsChecked = current == color,
                Icon = new FontIcon { Glyph = "", Foreground = TagBrush(color, theme) },
            };
            item.Click += (_, _) => pick(color);
            yield return item;
        }
        if (!none) yield break;
        yield return new MenuFlyoutSeparator();
        var clear = new MenuFlyoutItem { Text = "No tag" };
        clear.Click += (_, _) => pick("");
        yield return clear;
    }

    public static Brush TagBrush(string color, ElementTheme theme)
    {
        var (light, dark) = Tags.GetValueOrDefault(color, Tags["slate"]);
        return new SolidColorBrush(theme == ElementTheme.Dark ? dark : light);
    }
}

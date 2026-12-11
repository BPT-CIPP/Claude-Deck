using System.Diagnostics;
using System.Reflection;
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
        Terminals = new TerminalManager { Diagnostic = Log.Write };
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

    /// <summary>Opens a web page (https only) in the default browser, through explorer.exe like a folder.</summary>
    public static void OpenLink(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { ArgumentList = { uri.AbsoluteUri } });
    }

    /// <summary>This program's version (package.json's, as built in), or "" when it can't be read.</summary>
    public static string Version => Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";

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

    // The built-in tags' tuned colors, light then dark. A built-in tag shows its pair until its color is changed; they
    // stay clear of the lamp colors.
    private static readonly Dictionary<string, (Color Light, Color Dark)> Tuned = new()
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

    /// <summary>
    /// The tags as menu items, each with a swatch of its color and the current one checked, then
    /// "No tag" and "New tag...". The last asks for a name and color in a dialog over
    /// <paramref name="owner"/>, then picks the tag it made. With <paramref name="mixed"/> (several
    /// conversations that don't share one tag) nothing is checked.
    /// </summary>
    public static IEnumerable<MenuFlyoutItemBase> TagItems(string? current, ElementTheme theme, Action<string> pick, FrameworkElement owner, bool mixed = false)
    {
        foreach (var tag in Tags.All())
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = tag.Name, GroupName = "tag", IsChecked = current == tag.Id,
                Icon = new FontIcon { Glyph = "\uE8EC", Foreground = TagBrush(tag.Id, theme) },
            };
            item.Click += (_, _) => pick(tag.Id);
            yield return item;
        }
        yield return new MenuFlyoutSeparator();
        var clear = new RadioMenuFlyoutItem { Text = "No tag", GroupName = "tag", IsChecked = !mixed && !Tags.Exists(current) };
        clear.Click += (_, _) => pick("");
        yield return clear;
        var create = new MenuFlyoutItem { Text = "New tag...", Icon = new FontIcon { Glyph = "\uE710" } };
        create.Click += async (_, _) =>
        {
            if (await TagDialog.Show(owner) is { } made) pick(made.Id);
        };
        yield return create;
    }

    /// <summary>
    /// The tag's color as shown: its own when it has one, otherwise the tuned pair of a built-in
    /// tag for the theme. A tag that doesn't exist has none (a transparent brush).
    /// </summary>
    public static Color TagColor(string? id, ElementTheme theme)
    {
        if (Tags.Find(id) is not { } tag) return Color.FromArgb(0, 0, 0, 0);
        if (tag.Color is { } hex) return Rgb(Convert.ToInt32(hex[1..], 16));
        var (light, dark) = Tuned.GetValueOrDefault(tag.Id, Tuned["slate"]);
        return theme == ElementTheme.Dark ? dark : light;
    }

    public static Brush TagBrush(string? id, ElementTheme theme) => new SolidColorBrush(TagColor(id, theme));

    /// <summary>
    /// A rounded-square swatch of the tag's color with a hairline outline, so a color close to the surface
    /// still shows; no tag is drawn as an empty ring.
    /// </summary>
    public static Border Swatch(string? id, ElementTheme theme, double size) => new()
    {
        Width = size, Height = size, Background = TagBrush(id, theme), VerticalAlignment = VerticalAlignment.Center,
        CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), BorderBrush = ThemeBrush("DeckBorderStrongBrush", theme),
    };
}

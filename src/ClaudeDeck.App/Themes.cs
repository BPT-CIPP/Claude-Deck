using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ClaudeDeck.App;

/// <summary>
/// The window's themes and fonts, from Preferences. Light, dark and Windows' own high contrast are
/// the three theme dictionaries in Themes/DesignTokens.xaml. A named theme is one of those plus a
/// handful of colors of its own, laid over it.
/// </summary>
internal static class Themes
{
    /// <summary>The themes offered, in the order Preferences lists them.</summary>
    public static readonly (string Id, string Name)[] Offered =
    [
        ("system", "Match Windows"), ("light", "Light"), ("dark", "Dark"), ("high-contrast", "High contrast"), ("sepia", "Warm paper"), ("claude", "Claude"),
    ];

    /// <summary>Fonts that ship with Windows, by the id Preferences stores.</summary>
    public static readonly (string Id, string Name, string Family)[] Fonts =
    [
        ("default", "Default", ""), ("segoe", "Segoe UI", "Segoe UI"), ("aptos", "Aptos", "Aptos"), ("calibri", "Calibri", "Calibri"),
        ("verdana", "Verdana", "Verdana"), ("tahoma", "Tahoma", "Tahoma"), ("trebuchet", "Trebuchet MS", "Trebuchet MS"), ("georgia", "Georgia", "Georgia"),
        ("bahnschrift", "Bahnschrift", "Bahnschrift"), ("cascadia", "Cascadia Code", "Cascadia Code"), ("consolas", "Consolas", "Consolas"),
        ("lucida", "Lucida Console", "Lucida Console"), ("courier", "Courier New", "Courier New"),
    ];

    private static readonly Dictionary<string, string> DefaultFonts = new()
    {
        ["DeckTextFontFamily"] = "Segoe UI Variable Text, Segoe UI",
        ["DeckLabelFontFamily"] = "Segoe UI Variable Display, Segoe UI",
        ["DeckCodeFontFamily"] = "Cascadia Code, Cascadia Mono, Consolas",
    };

    /// <summary>A named theme: the base it is laid over, its own colors, and its terminal.</summary>
    private sealed record Named(ElementTheme Base, Dictionary<string, uint> Colors, string[] Terminal);

    private static readonly Dictionary<string, Named> Overlays = new()
    {
        ["sepia"] = new(ElementTheme.Light, new()
        {
            ["DeckSurfaceBaseBrush"] = 0xEFE8D6, ["DeckSurfaceLayerBrush"] = 0xF6F1E3, ["DeckSurfaceElevatedBrush"] = 0xFBF8F0, ["DeckSurfaceSunkBrush"] = 0xE5DCC7,
            ["DeckBorderSubtleBrush"] = 0xDDD3BC, ["DeckBorderStrongBrush"] = 0xBFB295, ["DeckTextPrimaryBrush"] = 0x2E251B, ["DeckTextSecondaryBrush"] = 0x5E503E,
            ["DeckTextTertiaryBrush"] = 0x756550, ["DeckAccentBrush"] = 0x8C5327, ["DeckAccentHoverBrush"] = 0x7A461F, ["DeckAccentPressedBrush"] = 0x663918,
            ["DeckAccentTextBrush"] = 0xFFFFFF, ["DeckLampWaitingBrush"] = 0xC27200, ["DeckLampWorkingBrush"] = 0x1D7A96, ["DeckLampIdleBrush"] = 0x2F7A4A,
            ["DeckLampEndedBrush"] = 0x8C7E6B, ["DeckLampBezelBrush"] = 0x2B231A, ["DeckSuccessBrush"] = 0x246B3C, ["DeckWarningBrush"] = 0x965400,
            ["DeckDangerBrush"] = 0xB3261E, ["DeckInfoBrush"] = 0x2A608F,
        }, ["#FAF5E8", "#2E251B", "#8C5327", "rgba(140, 83, 39, 0.22)"]),
        ["claude"] = new(ElementTheme.Dark, new()
        {
            ["DeckSurfaceBaseBrush"] = 0x1A1918, ["DeckSurfaceLayerBrush"] = 0x222120, ["DeckSurfaceElevatedBrush"] = 0x2B2927, ["DeckSurfaceSunkBrush"] = 0x141312,
            ["DeckBorderSubtleBrush"] = 0x34322F, ["DeckBorderStrongBrush"] = 0x4D4944, ["DeckTextPrimaryBrush"] = 0xF5F0E8, ["DeckTextSecondaryBrush"] = 0xB8AEA1,
            ["DeckTextTertiaryBrush"] = 0x8F867A, ["DeckAccentBrush"] = 0xD97757, ["DeckAccentHoverBrush"] = 0xE2896B, ["DeckAccentPressedBrush"] = 0xC46546,
            ["DeckAccentTextBrush"] = 0x1A1918, ["DeckLampWaitingBrush"] = 0xF0A73C, ["DeckLampWorkingBrush"] = 0x5CC8E0, ["DeckLampIdleBrush"] = 0x68B882,
            ["DeckLampEndedBrush"] = 0x6F685F, ["DeckLampBezelBrush"] = 0x11100F, ["DeckSuccessBrush"] = 0x7DD087, ["DeckWarningBrush"] = 0xF0A73C,
            ["DeckDangerBrush"] = 0xF0666A, ["DeckInfoBrush"] = 0x78B4E0,
        }, ["#1A1918", "#F5F0E8", "#D97757", "rgba(217, 119, 87, 0.28)"]),
        // For when Windows' own high contrast is off: black, white and yellow.
        ["high-contrast"] = new(ElementTheme.Dark, new()
        {
            ["DeckSurfaceBaseBrush"] = 0x000000, ["DeckSurfaceLayerBrush"] = 0x000000, ["DeckSurfaceElevatedBrush"] = 0x000000, ["DeckSurfaceSunkBrush"] = 0x000000,
            ["DeckBorderSubtleBrush"] = 0xFFFFFF, ["DeckBorderStrongBrush"] = 0xFFFFFF, ["DeckTextPrimaryBrush"] = 0xFFFFFF, ["DeckTextSecondaryBrush"] = 0xFFFFFF,
            ["DeckTextTertiaryBrush"] = 0xE0E0E0, ["DeckAccentBrush"] = 0xFFFF00, ["DeckAccentHoverBrush"] = 0xFFFF66, ["DeckAccentPressedBrush"] = 0xCCCC00,
            ["DeckAccentTextBrush"] = 0x000000, ["DeckLampWaitingBrush"] = 0xFFC400, ["DeckLampWorkingBrush"] = 0x00E5FF, ["DeckLampIdleBrush"] = 0x00E676,
            ["DeckLampEndedBrush"] = 0xE0E0E0, ["DeckLampBezelBrush"] = 0xFFFFFF, ["DeckSuccessBrush"] = 0x00E676, ["DeckWarningBrush"] = 0xFFC400,
            ["DeckDangerBrush"] = 0xFF5252, ["DeckInfoBrush"] = 0x00E5FF,
        }, ["#000000", "#FFFFFF", "#FFFF00", "rgba(255, 255, 0, 0.35)"]),
    };

    private static ResourceDictionary? overlay;
    private static Named? named;

    /// <summary>
    /// A theme saved by the browser version that this window doesn't offer shows as the nearest
    /// of the ones it does.
    /// </summary>
    public static string Resolve(string id) => id switch
    {
        "system" or "light" or "dark" or "high-contrast" or "sepia" or "claude" => id,
        "solarized-light" or "rose" => "light",
        _ => "dark",
    };

    /// <summary>Applies the theme and fonts in Preferences to the window's root.</summary>
    public static void Apply(FrameworkElement root)
    {
        var prefs = Prefs.Load();
        var id = Resolve(prefs.Theme);
        named = Overlays.GetValueOrDefault(id);
        // With Windows' own high contrast on, its colors govern: no theme of ours is laid over them.
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) named = null;
        var target = named?.Base ?? id switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };

        if (overlay is not null) root.Resources.MergedDictionaries.Remove(overlay);
        overlay = null;
        if (named is not null)
        {
            // Nearer than the app's own dictionaries, so everything inside the window finds these first.
            overlay = new ResourceDictionary();
            static Color Rgb(uint rgb, byte alpha = 255) => Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            foreach (var (key, rgb) in named.Colors) overlay[key] = new SolidColorBrush(Rgb(rgb));
            // Windows' own controls (accent buttons, switches, the selection bar) draw with these.
            overlay["AccentFillColorDefaultBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckAccentBrush"]));
            overlay["AccentFillColorSecondaryBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckAccentHoverBrush"]));
            overlay["AccentFillColorTertiaryBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckAccentPressedBrush"]));
            overlay["TextOnAccentFillColorPrimaryBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckAccentTextBrush"]));
            // The faint washes behind a waiting row and behind added and removed lines.
            overlay["DeckWaitingWashBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckLampWaitingBrush"], 0x22));
            overlay["DeckDiffAddWashBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckSuccessBrush"], 0x22));
            overlay["DeckDiffDelWashBrush"] = new SolidColorBrush(Rgb(named.Colors["DeckDangerBrush"], 0x22));
            root.Resources.MergedDictionaries.Add(overlay);
        }

        foreach (var (role, pref) in new[] { ("DeckTextFontFamily", "fontText"), ("DeckLabelFontFamily", "fontLabels"), ("DeckCodeFontFamily", "fontCode") })
        {
            var family = Fonts.FirstOrDefault(f => f.Id == prefs.Text(pref)).Family;
            Application.Current.Resources[role] = new FontFamily(string.IsNullOrEmpty(family) ? DefaultFonts[role] : $"{family}, {DefaultFonts[role]}");
        }

        // What is already on screen looks its colors and fonts up again when the theme changes,
        // so it is changed away and back.
        root.RequestedTheme = target == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
        root.RequestedTheme = target;
        // Worked out here: the root's own ActualTheme follows only once it is on screen.
        Shown = target != ElementTheme.Default ? target : Application.Current.RequestedTheme == ApplicationTheme.Dark ? ElementTheme.Dark : ElementTheme.Light;
    }

    /// <summary>Light or dark: what the window is showing now.</summary>
    public static ElementTheme Shown { get; private set; } = ElementTheme.Light;

    /// <summary>A token brush as the window now shows it: the named theme's own, or the base theme's.</summary>
    public static Brush Brush(string key) =>
        overlay is not null && overlay.TryGetValue(key, out var brush) ? (Brush)brush : Deck.ThemeBrush(key, Shown);

    /// <summary>The terminal's background, text, cursor and selection colors for the theme shown.</summary>
    public static string[] Terminal(ElementTheme theme)
    {
        if (named is not null) return named.Terminal;
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return ["#000000", "#FFFFFF", "#FFFF00", "rgba(255, 255, 0, 0.35)"];
        return theme == ElementTheme.Dark
            ? ["#181A1B", "#E6E8EA", "#E6E8EA", "rgba(96, 205, 255, 0.26)"]
            : ["#FAFAFA", "#1F2328", "#005FB8", "rgba(0, 95, 184, 0.22)"];
    }

    /// <summary>The theme was changed in Preferences.</summary>
    public static event Action? Changed;

    public static void RaiseChanged() => Changed?.Invoke();
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App.Controls;

/// <summary>
/// A session's status as a lamp: needs-you (amber, flashing), working, idle (green), ended (a
/// hollow ring) or failed (red, with a cross). Every waiting lamp flashes on one clock.
/// </summary>
public sealed partial class StatusLamp : UserControl
{
    private static readonly DispatcherTimer FlashClock = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private static bool dimmed;
    private static event Action? Ticked;

    /// <summary>Windows' "Animation effects" setting: off means lamps hold steady.</summary>
    public static bool Motion { get; } = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    static StatusLamp()
    {
        FlashClock.Tick += (_, _) =>
        {
            dimmed = !dimmed;
            Ticked?.Invoke();
        };
    }

    public static readonly DependencyProperty LaneProperty = DependencyProperty.Register(
        nameof(Lane), typeof(string), typeof(StatusLamp), new PropertyMetadata("ended", (d, _) => ((StatusLamp)d).Show()));

    /// <summary>needs-you, working, idle, ended or failed.</summary>
    public string Lane
    {
        get => (string)GetValue(LaneProperty);
        set => SetValue(LaneProperty, value);
    }

    public StatusLamp()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Ticked += Flash;
            if (Motion && !FlashClock.IsEnabled) FlashClock.Start();
            Show();
        };
        Unloaded += (_, _) => Ticked -= Flash;
    }

    private void Show()
    {
        var lane = Lane;
        Waiting.Visibility = Visible(lane == "needs-you");
        Working.Visibility = Visible(lane == "working");
        Idle.Visibility = Visible(lane == "idle");
        Ended.Visibility = Visible(lane == "ended");
        Failed.Visibility = Cross.Visibility = Visible(lane == "failed");
        // Steady, it still has to differ from the working lamp.
        Notch.Visibility = Visible(lane == "needs-you" && !Motion);
        Flash();
    }

    private void Flash() => Waiting.Opacity = Motion && dimmed ? 0.45 : 1;

    private static Visibility Visible(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
}

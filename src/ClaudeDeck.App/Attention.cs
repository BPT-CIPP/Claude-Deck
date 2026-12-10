using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ClaudeDeck.App;

/// <summary>
/// What pulls the person back when Claude Deck isn't in front: Windows notifications when a
/// session needs them or finishes, and the mascot on the taskbar button and in the title bar, which
/// sweats while any session works and gets an amber dot when one needs them (MascotIcons).
/// </summary>
internal sealed class Attention
{
    private readonly Window window;
    private readonly Dictionary<string, string> icons = [];
    private readonly DispatcherTimer sweat = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, (IntPtr Big, IntPtr Small)> handles = [];
    private uint handlesDpi;
    private bool closed;
    private string state = "";
    private bool frame;
    private bool active = true;
    private bool registered;

    /// <summary>A notification was clicked: the session it was about.</summary>
    public event Action<string>? Opened;

    public Attention(Window window)
    {
        this.window = window;
        window.Activated += (_, e) => active = e.WindowActivationState != WindowActivationState.Deactivated;
        sweat.Tick += (_, _) =>
        {
            frame = !frame;
            SetIcon(frame ? "working-2" : "working-1");
        };
        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, args) =>
            {
                if (args.Arguments.TryGetValue("session", out var id)) window.DispatcherQueue.TryEnqueue(() => Opened?.Invoke(id));
            };
            Log.Write("Notifications: registering");
            AppNotificationManager.Default.Register();
            registered = true;
            Log.Write("Notifications: registered");
        }
        catch (Exception ex) { Log.Write($"Notifications are unavailable: {ex.Message}"); }
        MakeIcons();
        Show(needsYou: 0, working: 0);
    }

    public void Close()
    {
        sweat.Stop();
        ReleaseIcons();
        try
        {
            Log.Write("Notifications: unregistering");
            if (registered) AppNotificationManager.Default.Unregister();
            Log.Write("Notifications: unregistered");
        }
        catch { /* closing anyway */ }
    }

    // ---- notifications -------------------------------------------------------------------------
    /// <summary>Tells the person, if Preferences says to and the window isn't the one in front.</summary>
    public void Notify(SessionNotice notice, string? folder)
    {
        var prefs = Prefs.Load();
        var wanted = notice.Kind == "waiting" ? prefs.Flag("notifyOnWaiting") : prefs.Flag("notifyOnFinished");
        if (!wanted || active) return;
        var (title, body) = notice.Kind switch
        {
            "waiting" => ($"{notice.Label} needs you", string.Join(" · ", new[] { notice.Detail, folder }.Where(s => !string.IsNullOrEmpty(s)))),
            "finished" => ($"{notice.Label} finished", string.IsNullOrEmpty(folder) ? "Idle" : $"Idle in {folder}"),
            _ => ($"{notice.Label} ended", folder ?? ""),
        };
        Send(title, body, notice.Id, prefs.Flag("notifySound"));
        if (notice.Kind == "waiting" && Controls.StatusLamp.Motion) Flash();
    }

    /// <summary>Preferences' "Send a test": shown whether or not the window is in front.</summary>
    public bool SendTest() => Send("Claude Deck notifications are on", "This is how a session that needs you will look.", null, Prefs.Load().Flag("notifySound"));

    private bool Send(string title, string body, string? sessionId, bool sound)
    {
        if (!registered) return false;
        try
        {
            var builder = new AppNotificationBuilder().AddText(title);
            if (body != "") builder.AddText(body);
            if (sessionId is not null) builder.AddArgument("session", sessionId);
            if (!sound) builder.MuteAudio();
            AppNotificationManager.Default.Show(builder.BuildNotification());
            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Notification: {ex.Message}");
            return false;
        }
    }

    // ---- the taskbar icon ----------------------------------------------------------------------
    /// <summary>Needs you wins over working, which wins over the plain mascot.</summary>
    public void Show(int needsYou, int working)
    {
        var next = needsYou > 0 ? "waiting" : working > 0 ? "working" : "idle";
        if (next == state) return;
        state = next;
        sweat.Stop();
        if (next == "working")
        {
            frame = false;
            SetIcon("working-1");
            // Preferences' "Animate the mascot", not Windows' animation setting: the person asked
            // for it by name. Off, the drops hold still on one side.
            if (Prefs.Load().Flag("animateMascot")) sweat.Start();
        }
        else SetIcon(next);
    }

    /// <summary>"Animate the mascot" changed: a sweating mascot starts or stops changing sides now.</summary>
    public void MotionChanged()
    {
        if (state != "working") return;
        sweat.Stop();
        frame = false;
        SetIcon("working-1");
        if (Prefs.Load().Flag("animateMascot")) sweat.Start();
    }

    private void SetIcon(string name)
    {
        try
        {
            // WM_SETICON with icon handles loaded once, not AppWindow.SetTaskbarIcon (once
            // MainWindow has called SetIcon for the window, the taskbar button ignores nearly every
            // later SetTaskbarIcon: measured, one or two changes show, then the button stays put)
            // and not AppWindow.SetIcon(path) per frame (it keeps the taskbar current but leaks
            // GDI and USER objects on every call: measured, about +3 GDI and +1 USER per second).
            // A WM_SETICON message allocates nothing, so the swap every second is free.
            if (!closed) SendIcon(name);
        }
        catch (Exception ex) { Log.Write($"Taskbar icon: {ex.Message}"); }
        Shown?.Invoke(name);
    }

    // ---- icon handles: loaded once per DPI, sent per frame ---------------------------------------
    private const uint ImageIcon = 1, LoadFromFile = 0x10, WmSetIcon = 0x0080;
    private const int IconSmall = 0, IconBig = 1, MetricBig = 11, MetricSmall = 49;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadImage(IntPtr instance, string file, uint type, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    private readonly HashSet<string> loadFailures = [];

    private void SendIcon(string name)
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var dpi = GetDpiForWindow(hwnd);
        // The window moved to a screen with another scale: load the sizes for it, send the current
        // icon from the new handles, and only then free the old ones, so the window never holds a
        // handle that is already destroyed.
        var old = dpi != handlesDpi && handles.Count > 0 ? new Dictionary<string, (IntPtr Big, IntPtr Small)>(handles) : null;
        if (dpi != handlesDpi)
        {
            handles.Clear();
            handlesDpi = dpi;
        }
        if (!handles.TryGetValue(name, out var pair))
        {
            if (!icons.TryGetValue(name, out var file)) return;
            var big = LoadImage(IntPtr.Zero, file, ImageIcon, GetSystemMetricsForDpi(MetricBig, dpi), GetSystemMetricsForDpi(MetricBig, dpi), LoadFromFile);
            var bigError = big == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            var small = LoadImage(IntPtr.Zero, file, ImageIcon, GetSystemMetricsForDpi(MetricSmall, dpi), GetSystemMetricsForDpi(MetricSmall, dpi), LoadFromFile);
            var smallError = small == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            pair = (big, small);
            if (pair.Big == IntPtr.Zero || pair.Small == IntPtr.Zero)
            {
                // Once per icon: a damaged file would otherwise be logged with every frame.
                if (loadFailures.Add(name)) Log.Write($"Taskbar icon: {name}.ico couldn't be loaded (errors {bigError}, {smallError}); the taskbar keeps the program's icon for it.");
                if (pair.Big != IntPtr.Zero) DestroyIcon(pair.Big);
                if (pair.Small != IntPtr.Zero) DestroyIcon(pair.Small);
                return;
            }
            handles[name] = pair;
        }
        SendMessage(hwnd, WmSetIcon, IconBig, pair.Big);
        SendMessage(hwnd, WmSetIcon, IconSmall, pair.Small);
        if (old is not null) DestroyAll(old);
    }

    private static void DestroyAll(Dictionary<string, (IntPtr Big, IntPtr Small)> set)
    {
        foreach (var (big, small) in set.Values)
        {
            DestroyIcon(big);
            DestroyIcon(small);
        }
    }

    /// <summary>
    /// Hands the window back to the program's own icon, then frees the handles. The order matters:
    /// DestroyIcon on a handle the window still holds leaves the taskbar button pointing at a dead
    /// icon, so the window is given AppWindow's own icon (which owns its handles) first.
    /// </summary>
    private void ReleaseIcons()
    {
        closed = true;
        try
        {
            var program = Path.Combine(AppContext.BaseDirectory, "claude-deck.ico");
            if (File.Exists(program)) window.AppWindow.SetIcon(program);
        }
        catch (Exception ex) { Log.Write($"Taskbar icon: {ex.Message}"); }
        DestroyAll(handles);
        handles.Clear();
    }

    /// <summary>The mascot changed (one of <see cref="MascotIcons.Names"/>): the title bar's follows.</summary>
    public event Action<string>? Shown;

    private void MakeIcons()
    {
        var dir = Path.Combine(DeckPaths.DataDir(), "icons");
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var name in MascotIcons.Names)
            {
                var file = Path.Combine(dir, $"{name}.ico");
                File.WriteAllBytes(file, MascotIcons.Ico(name));
                icons[name] = file;
            }
        }
        catch (Exception ex) { Log.Write($"Taskbar icons: {ex.Message}"); }
    }

    // ---- one flash of the taskbar button, until the window is looked at ---------------------------
    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags, Count, Timeout;
    }

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FlashInfo info);

    private void Flash()
    {
        const uint tray = 2, untilForeground = 12;
        var info = new FlashInfo { Size = (uint)Marshal.SizeOf<FlashInfo>(), Window = WinRT.Interop.WindowNative.GetWindowHandle(window), Flags = tray | untilForeground, Count = 1 };
        FlashWindowEx(ref info);
    }
}

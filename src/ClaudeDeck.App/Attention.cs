using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ClaudeDeck.App;

/// <summary>
/// What pulls the person back when Claude Deck isn't in front: Windows notifications when a
/// session needs them or finishes, and the taskbar icon, where the mascot sweats while any session
/// works and gets an amber dot when one needs them.
/// </summary>
internal sealed class Attention
{
    private readonly Window window;
    private readonly Dictionary<string, string> icons = [];
    private readonly DispatcherTimer sweat = new() { Interval = TimeSpan.FromMilliseconds(500) };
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
            SetIcon("working-1");
            if (Controls.StatusLamp.Motion) sweat.Start(); // still, with reduced motion
        }
        else SetIcon(next);
    }

    private void SetIcon(string name)
    {
        try
        {
            if (icons.TryGetValue(name, out var file)) window.AppWindow.SetTaskbarIcon(file);
        }
        catch (Exception ex) { Log.Write($"Taskbar icon: {ex.Message}"); }
    }

    // 14 x 10 pixel grid: B = body, E = eye, . = clear. The same grid as the brand mark.
    private static readonly string[] Mascot =
    [
        "..BBBBBBBBBB..",
        "..BBBBBBBBBB..",
        "..BBEBBBBEBB..",
        "..BBEBBBBEBB..",
        "BBBBBBBBBBBBBB",
        "BBBBBBBBBBBBBB",
        "..BBBBBBBBBB..",
        "..BBBBBBBBBB..",
        "..B.B....B.B..",
        "..B.B....B.B..",
    ];

    private const int Size = 48, Cell = 3;
    private const uint Body = 0xFFD97757, Eye = 0xFF141413, Amber = 0xFFE39A0B, Ring = 0xFF1B1F23, Drop = 0xFF4B9CE2;

    private void MakeIcons()
    {
        var dir = Path.Combine(DeckPaths.DataDir(), "icons");
        try
        {
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "idle", "waiting", "working-1", "working-2" })
            {
                var pixels = new uint[Size * Size];
                var left = (Size - 14 * Cell) / 2;
                var top = (Size - 10 * Cell) / 2;
                for (var row = 0; row < 10; row++)
                    for (var col = 0; col < 14; col++)
                        if (Mascot[row][col] != '.') Fill(pixels, left + col * Cell, top + row * Cell, Cell, Cell, Mascot[row][col] == 'B' ? Body : Eye);
                if (name == "waiting")
                {
                    Disc(pixels, 38, 38, 9, Ring);
                    Disc(pixels, 38, 38, 7, Amber);
                }
                else if (name.StartsWith("working", StringComparison.Ordinal))
                {
                    // Drops of sweat, on one side then the other.
                    var x = name == "working-1" ? left + 13 * Cell : left - Cell;
                    Fill(pixels, x, top - 6, Cell, Cell * 2, Drop);
                    Fill(pixels, name == "working-1" ? x - 5 * Cell : x + 5 * Cell, top - 8, Cell, Cell, Drop);
                }
                var file = Path.Combine(dir, $"{name}.ico");
                File.WriteAllBytes(file, Ico(pixels));
                icons[name] = file;
            }
        }
        catch (Exception ex) { Log.Write($"Taskbar icons: {ex.Message}"); }
    }

    private static void Fill(uint[] pixels, int x, int y, int width, int height, uint color)
    {
        for (var py = Math.Max(0, y); py < Math.Min(Size, y + height); py++)
            for (var px = Math.Max(0, x); px < Math.Min(Size, x + width); px++)
                pixels[py * Size + px] = color;
    }

    private static void Disc(uint[] pixels, int cx, int cy, int radius, uint color)
    {
        for (var y = cy - radius; y <= cy + radius; y++)
            for (var x = cx - radius; x <= cx + radius; x++)
                if (x >= 0 && y >= 0 && x < Size && y < Size && (x - cx) * (x - cx) + (y - cy) * (y - cy) <= radius * radius) pixels[y * Size + x] = color;
    }

    /// <summary>One 32-bit image as an .ico file: the header, the bitmap bottom row first, then an empty mask.</summary>
    private static byte[] Ico(uint[] pixels)
    {
        var maskRow = (Size + 31) / 32 * 4;
        var imageBytes = 40 + Size * Size * 4 + maskRow * Size;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((short)0); writer.Write((short)1); writer.Write((short)1);
        writer.Write((byte)Size); writer.Write((byte)Size); writer.Write((byte)0); writer.Write((byte)0);
        writer.Write((short)1); writer.Write((short)32); writer.Write(imageBytes); writer.Write(22);
        writer.Write(40); writer.Write(Size); writer.Write(Size * 2); writer.Write((short)1); writer.Write((short)32);
        writer.Write(0); writer.Write(Size * Size * 4); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        for (var y = Size - 1; y >= 0; y--)
            for (var x = 0; x < Size; x++)
                writer.Write(pixels[y * Size + x]);
        writer.Write(new byte[maskRow * Size]);
        return stream.ToArray();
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

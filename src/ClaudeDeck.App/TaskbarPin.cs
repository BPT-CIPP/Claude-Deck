using System.Runtime.InteropServices;
using Windows.UI.Shell;

namespace ClaudeDeck.App;

/// <summary>
/// "Pin to taskbar" through Windows' own supported API, Windows.UI.Shell.TaskbarManager
/// (https://learn.microsoft.com/windows/uwp/design/shell/pin-to-taskbar): Windows asks the person to confirm,
/// and the call must come from the foreground window after a click. Windows builds from KB5074105
/// (26200.7705 and 26100.7705) on need no unlock token; on older builds the API is a Limited Access Feature
/// that Microsoft unlocks per app, which Claude Deck has none for, so those builds get the two manual steps.
/// Microsoft's page also asks a desktop app to check first that the TaskbarManager activation factory carries the
/// ITaskbarManagerDesktopAppSupportStatics marker interface; the .NET projection (SDK 19041) does not expose it,
/// so <see cref="DesktopAppSupportPresent"/> asks for it by its IID (from the Windows SDK's windows.ui.shell.h).
/// </summary>
internal static class TaskbarPin
{
    private const string FeatureKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModel\LimitedAccessFeatures\com.microsoft.windows.taskbar.pin";
    // The value's name in Microsoft's documentation for "com.microsoft.windows.taskbar.pin".
    private const string FeatureValue = "4096B239A7295B635C090E647E867B5707DA6AB6CB78340B01FE4E0C8F4953D4";

    // Windows.UI.Shell.ITaskbarManagerDesktopAppSupportStatics
    private static readonly Guid DesktopAppSupportIid = new("cdfefd63-e879-4134-b9a7-8283f05f9480");

    /// <summary>
    /// What the button did: a message for the toast, or null when the manual steps should be shown (the
    /// request is unavailable, or Windows answered with something unexpected, which is logged).
    /// </summary>
    public static async Task<string?> Request()
    {
        try
        {
            if (!DesktopAppSupportPresent() || NeedsUnlockToken()) return null;
            var manager = TaskbarManager.GetDefault();
            if (!manager.IsSupported || !manager.IsPinningAllowed) return null;
            var already = await manager.IsCurrentAppPinnedAsync();
            var pinned = already || await manager.RequestPinCurrentAppAsync();
            return DeckShortcuts.PinMessage(pinned, already, StartMenuEntryExists());
        }
        catch (Exception ex)
        {
            // Whatever Windows, the registry or the WinRT projection throws, the button falls back to the manual
            // steps: this runs from a click handler, where an unhandled exception ends the whole program.
            Log.Write($"Pin to taskbar: Windows did not take the request: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Whether this Windows lets a desktop app use TaskbarManager (the marker interface is on its activation factory).</summary>
    public static bool DesktopAppSupportPresent()
    {
        if (WindowsCreateString("Windows.UI.Shell.TaskbarManager", "Windows.UI.Shell.TaskbarManager".Length, out var className) != 0) return false;
        try
        {
            var iid = DesktopAppSupportIid;
            if (RoGetActivationFactory(className, ref iid, out var factory) != 0) return false;
            Marshal.Release(factory);
            return true;
        }
        finally { WindowsDeleteString(className); }
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    /// <summary>Whether the Windows build asks for Microsoft's unlock token before pinning.</summary>
    public static bool NeedsUnlockToken()
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(FeatureKey);
        return DeckShortcuts.PinNeedsUnlockToken(key?.GetValue(FeatureValue));
    }

    /// <summary>Windows pins a program that has a Start menu entry (the installer makes one).</summary>
    private static bool StartMenuEntryExists() =>
        File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), DeckShortcuts.FileName));
}

using Windows.UI.Shell;

namespace ClaudeDeck.App;

/// <summary>
/// "Pin to taskbar" through Windows' own supported API, Windows.UI.Shell.TaskbarManager
/// (https://learn.microsoft.com/windows/uwp/design/shell/pin-to-taskbar): Windows asks the person to confirm,
/// and the call must come from the foreground window after a click. Windows builds from KB5074105
/// (26200.7705 and 26100.7705) on need no unlock token; on older builds the API is a Limited Access Feature
/// that Microsoft unlocks per app, which Claude Deck has none for, so those builds get the two manual steps.
/// </summary>
internal static class TaskbarPin
{
    private const string FeatureKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModel\LimitedAccessFeatures\com.microsoft.windows.taskbar.pin";
    // The value's name in Microsoft's documentation for "com.microsoft.windows.taskbar.pin".
    private const string FeatureValue = "4096B239A7295B635C090E647E867B5707DA6AB6CB78340B01FE4E0C8F4953D4";

    /// <summary>What the button did: a message for the toast, or null when the manual steps should be shown.</summary>
    public static async Task<string?> Request()
    {
        if (NeedsUnlockToken()) return null;
        try
        {
            var manager = TaskbarManager.GetDefault();
            if (!manager.IsSupported || !manager.IsPinningAllowed) return null;
            var already = await manager.IsCurrentAppPinnedAsync();
            var pinned = already || await manager.RequestPinCurrentAppAsync();
            return DeckShortcuts.PinMessage(pinned, already, StartMenuEntryExists());
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.InvalidComObjectException)
        {
            Log.Write($"Pin to taskbar: Windows did not take the request: {ex.Message}");
            return null;
        }
    }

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

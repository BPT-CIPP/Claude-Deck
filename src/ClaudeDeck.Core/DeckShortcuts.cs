using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeDeck;

/// <summary>Everything a Windows shortcut (.lnk) to Claude Deck is made of.</summary>
public sealed record ShortcutSpec(string Path, string Target, string WorkingDirectory, string IconPath, int IconIndex, string Description);

public enum ShortcutResult { Created, AlreadyThere, PointsElsewhere }

/// <summary>
/// What <see cref="DeckShortcuts.Create"/> did. For <see cref="ShortcutResult.PointsElsewhere"/>,
/// <paramref name="OtherTarget"/> is where the shortcut already on the desktop points (null when Windows could
/// not read it as a shortcut) and <paramref name="OtherTargetMissing"/> says that place no longer exists.
/// </summary>
public sealed record ShortcutOutcome(ShortcutResult Result, string? OtherTarget = null, bool OtherTargetMissing = false);

/// <summary>
/// The "Claude Deck" shortcut the installer (Start-ClaudeDeckApp.ps1) puts on the desktop and in the Start menu,
/// made from the program itself: same name, target, working folder, icon and description. Like the installer's,
/// it carries no AppUserModelID of its own (Windows takes the program's path as the identity, and the
/// running program has none either: GetCurrentProcessExplicitAppUserModelID reports none, checked 2026-12-11), so a shortcut made here groups with the running window the same way.
/// </summary>
public static class DeckShortcuts
{
    public const string FileName = "Claude Deck.lnk";
    public const string Description = "Run and watch Claude Code sessions";
    private const string IconFile = "claude-deck.ico";

    /// <summary>The shortcut for the program at <paramref name="programPath"/>, in <paramref name="folder"/> (the desktop).</summary>
    public static ShortcutSpec For(string folder, string programPath)
    {
        var programFolder = System.IO.Path.GetDirectoryName(programPath) ?? "";
        // The icon file ships beside the program; without it the program's own embedded icon is the same picture.
        var icon = System.IO.Path.Combine(programFolder, IconFile);
        var hasIcon = File.Exists(icon);
        return new ShortcutSpec(System.IO.Path.Combine(folder, FileName), programPath, programFolder, hasIcon ? icon : programPath, 0, Description);
    }

    /// <summary>
    /// Makes the shortcut. A shortcut already at its path is read: one that points at this program is left as it
    /// is (<see cref="ShortcutResult.AlreadyThere"/>); one that points elsewhere (an install that moved, another
    /// copy of Claude Deck, a file of that name that is not a shortcut) is reported as
    /// <see cref="ShortcutResult.PointsElsewhere"/> and left alone, unless <paramref name="replace"/> is set.
    /// </summary>
    public static ShortcutOutcome Create(ShortcutSpec spec, bool replace = false)
    {
        if (File.Exists(spec.Path) && !replace)
        {
            string? existing = null;
            try { existing = ShellLink.Read(spec.Path).Target; }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException) { /* not a shortcut Windows can read */ }
            if (string.IsNullOrEmpty(existing)) return new ShortcutOutcome(ShortcutResult.PointsElsewhere);
            return SameFile(existing, spec.Target)
                ? new ShortcutOutcome(ShortcutResult.AlreadyThere)
                : new ShortcutOutcome(ShortcutResult.PointsElsewhere, existing, !File.Exists(existing));
        }
        if (!File.Exists(spec.Target)) throw new UserError($"Claude Deck's program was not found at {spec.Target}, so there is nothing for a shortcut to start.");
        try
        {
            ShellLink.Write(spec);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException or ArgumentException)
        {
            throw new UserError($"Windows did not let Claude Deck make the shortcut: {ex.Message}");
        }
        return new ShortcutOutcome(ShortcutResult.Created);
    }

    private static bool SameFile(string a, string b)
    {
        try { return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Windows' own switch for taskbar pinning, as Microsoft describes it: some Windows builds let only apps with an unlock token from Microsoft pin, and say so in this registry value.</summary>
    public static bool PinNeedsUnlockToken(object? registryValue) => registryValue is int value && value != 0;

    /// <summary>The pin button's outcome, from what Windows answered.</summary>
    public static string PinMessage(bool pinned, bool alreadyPinned, bool startMenuEntry) =>
        alreadyPinned ? "Claude Deck is already pinned to the taskbar."
        : pinned ? "Claude Deck is pinned to the taskbar."
        : startMenuEntry ? "Claude Deck was not pinned."
        : "Claude Deck was not pinned. Windows pins only programs that have a Start menu entry: run Start-ClaudeDeckApp.ps1 -InstallShortcut, or pin it by hand from its taskbar button.";
}

/// <summary>Writes a .lnk through the shell's own IShellLink.</summary>
internal static class ShellLink
{
    public static void Write(ShortcutSpec spec)
    {
        var link = (IShellLinkW)new ShellLinkObject();
        try
        {
            link.SetPath(spec.Target);
            link.SetWorkingDirectory(spec.WorkingDirectory);
            link.SetIconLocation(spec.IconPath, spec.IconIndex);
            link.SetDescription(spec.Description);
            ((IPersistFile)link).Save(spec.Path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    /// <summary>What a shortcut on disk holds (for checking one that was written).</summary>
    public static ShortcutSpec Read(string path)
    {
        var link = (IShellLinkW)new ShellLinkObject();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(1024);
            var folder = new StringBuilder(1024);
            var icon = new StringBuilder(1024);
            var description = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            link.GetWorkingDirectory(folder, folder.Capacity);
            link.GetIconLocation(icon, icon.Capacity, out var index);
            link.GetDescription(description, description.Capacity);
            return new ShortcutSpec(path, target.ToString(), folder.ToString(), icon.ToString(), index, description.ToString());
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkObject { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string relativePath, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}

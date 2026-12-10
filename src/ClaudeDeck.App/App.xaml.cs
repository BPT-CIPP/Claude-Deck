using Microsoft.UI;
using Microsoft.UI.Xaml;

namespace ClaudeDeck.App;

public partial class App : Application
{
    private MainWindow? window;

    /// <summary>The window, for what has to be told which window it belongs to (the folder picker).</summary>
    public static WindowId WindowId { get; private set; }

    private static App? current;

    /// <summary>Claude Deck was started again while it runs: show the window that is already there.</summary>
    public static void BringToFront() => current?.window?.DispatcherQueue.TryEnqueue(() =>
    {
        var window = current.window;
        var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (Program.IsIconic(handle)) Program.ShowWindow(handle, 9); // restore from minimized
        window.Activate();
        Program.SetForegroundWindow(handle);
    });

    public App()
    {
        current = this;
        InitializeComponent();
        UnhandledException += (_, e) => Log.Write($"Unhandled: {e.Exception}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Write("Starting");
        Deck.Start();
        window = new MainWindow();
        Log.Write("Window made");
        WindowId = window.AppWindow.Id;
        window.Activate();
    }
}

/// <summary>Claude Deck's own log, in the data folder.</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string line)
    {
        try
        {
            Directory.CreateDirectory(DeckPaths.LogsDir());
            lock (Gate) File.AppendAllText(Path.Combine(DeckPaths.LogsDir(), "claude-deck.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
        }
        catch { /* the log is a convenience */ }
    }
}

using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace ClaudeDeck.App;

/// <summary>
/// Where the program starts. One Claude Deck runs per data folder: its sessions are its own child
/// processes and it keeps the list of them, so a second copy hands over to the first and leaves.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var first = AppInstance.FindOrRegisterForKey("ClaudeDeck:" + DeckPaths.DataDir().ToLowerInvariant());
        if (!first.IsCurrent)
        {
            // Off this thread, which has to stay free while the other copy answers.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => first.RedirectActivationToAsync(activation).AsTask().Wait()).Wait(TimeSpan.FromSeconds(10));
            return;
        }
        first.Activated += (_, _) => App.BringToFront();
        Application.Start(started =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            var app = new App();
        });
    }

    [DllImport("user32.dll")]
    internal static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    internal static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    internal static extern bool IsIconic(IntPtr window);
}

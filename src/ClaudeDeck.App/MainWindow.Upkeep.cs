using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App;

/// <summary>
/// What the window keeps an eye on besides sessions: plan usage, Claude Code's version, Claude
/// Deck's own updates, and the tidying done at start and every hour.
/// </summary>
public sealed partial class MainWindow
{
    private readonly UsageMeter usage = new();
    private readonly ClaudeWatch claude = new();
    private readonly DispatcherTimer hourly = new() { Interval = TimeSpan.FromHours(1) };
    private readonly InfoBar claudeBar = new() { Severity = InfoBarSeverity.Informational, IsOpen = false };
    private readonly InfoBar deckBar = new() { Severity = InfoBarSeverity.Informational, IsOpen = false };
    private bool checkingForUpdates;

    private void StartUpkeep()
    {
        BarRight.Children.Insert(0, usage.Button);
        usage.ConversationWanted += id => ConversationWanted?.Invoke(id);
        usage.OpenAll = OpenDialog;
        // A check run with nobody at the keyboard (tools\smoke-app.ps1) makes no requests of its own.
        var unattended = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE"));
        if (!unattended) usage.Start();

        Banners.Children.Add(deckBar);
        Banners.Children.Add(claudeBar);
        claude.Notice += Toast;
        claude.Changed += () =>
        {
            if (view == "preferences") preferences.Fill();
        };
        claude.UpdateOffered += version =>
        {
            claudeBar.Title = $"Claude Code {version} is available";
            claudeBar.Message = $"You have {claude.Version}. Sessions already running keep the version they started with.";
            claudeBar.ActionButton = Ui.Button("Update now", () =>
            {
                claudeBar.IsOpen = false;
                claude.Update();
            });
            claudeBar.IsOpen = true;
        };
        preferences.ClaudeRows = claude.PreferenceRows;
        preferences.AboutRows = () => [Ui.Row("Updates", Update.Kind() == InstallKind.Installed
                ? "Checks GitHub for a newer release and links to its page, where you download the new installer."
                : "Looks on GitHub for a newer Claude Deck. Nothing is installed until you say so.", Ui.Button("Check for updates", () => _ = CheckForUpdates(asked: true)))];
        claude.Start(probe: !unattended);

        // Tidying: deleted conversations leave the trash after 30 days, notes about conversations
        // that are gone are dropped, and old ended sessions leave the list.
        Task.Run(() =>
        {
            try
            {
                Trash.PurgeOld();
                Deck.History.RefreshIfOlderThan(1000);
                HistoryFolders.Tidy(Deck.History);
            }
            catch (Exception ex) { Log.Write($"Tidying: {ex.Message}"); }
        });
        hourly.Tick += (_, _) => Deck.Live.ClearEnded();
        hourly.Start();
        Deck.Live.ClearEnded();

        // The guided tour: by itself the first time the window opens, and whenever asked for.
        var tour = new Tour(Root, part => part switch
        {
            "usage" => usage.Button,
            "preferences" => Nav.FooterMenuItems.OfType<NavigationViewItem>().LastOrDefault(),
            _ => sessions.TourTarget(part),
        });
        void TakeTour()
        {
            Show("sessions");
            tour.Start();
        }
        tour.Finished += () =>
        {
            var state = Sessions.UiState.Load();
            state.TourSeen = true;
            state.Save();
        };
        preferences.TakeTour += TakeTour;
        TourWanted += TakeTour;
        if (!unattended && !Sessions.UiState.Load().TourSeen) Root.Loaded += (_, _) => TakeTour();

        // Once, as the window opens: quiet unless there is something newer.
        if (!unattended) _ = CheckForUpdates(asked: false);
    }

    private void StopUpkeep()
    {
        hourly.Stop();
        usage.Stop();
        claude.Stop();
    }

    /// <summary>The guided tour was asked for (the palette).</summary>
    private event Action? TourWanted;

    /// <summary>A conversation in History was asked for from outside it (the usage list).</summary>
    public event Action<string>? ConversationWanted;

    /// <summary>
    /// Looks on GitHub for a newer Claude Deck. A copy built from source fetches its clone (only a
    /// clean copy on main); a copy installed from the MSI asks for GitHub's latest release and offers
    /// its page. Nothing changes until the person says so. Asked for by hand, it says what it
    /// found; at launch it stays quiet unless there is an update.
    /// </summary>
    private async Task CheckForUpdates(bool asked)
    {
        if (checkingForUpdates) return;
        checkingForUpdates = true;
        try
        {
            if (Update.Kind() == InstallKind.Installed)
            {
                var release = await Task.Run(() => Update.CheckRelease(Deck.Version));
                if (!release.Available)
                {
                    if (asked) Toast("Claude Deck is up to date.");
                    return;
                }
                deckBar.Title = $"Claude Deck {release.To} is available";
                deckBar.Message = $"You have {release.From}. Open the release page to download the new installer.";
                deckBar.ActionButton = Ui.Button("Open release page", () => Deck.OpenLink(release.Url));
                deckBar.IsOpen = true;
                return;
            }
            var found = await Task.Run(() => Update.Check(apply: false));
            if (!found.Available)
            {
                if (asked) Toast("Claude Deck is up to date.");
                return;
            }
            deckBar.Title = $"Claude Deck {found.To} is available";
            deckBar.Message = $"You have {found.From}. Updating closes this window, ends its sessions (they can be resumed), rebuilds Claude Deck and opens it again.";
            deckBar.ActionButton = Ui.Button("Update and restart", () => _ = ApplyUpdate());
            deckBar.IsOpen = true;
        }
        catch (UserError error) when (asked)
        {
            // A program it needs is missing: offered for install, and installed only on a yes.
            if (Update.Prerequisite(error) is { } tool && await Ui.Confirm(Root, $"Install {tool}?", $"{error.Message}\n\nClaude Deck can install it with winget, Windows' own installer.", $"Install {tool}"))
            {
                try
                {
                    var installed = await Task.Run(() => Update.InstallTool(tool));
                    Toast($"{installed.Label} is installed. Check for updates again.");
                }
                catch (UserError failed) { ShowError(failed); }
            }
            else ShowError(error);
        }
        catch (Exception ex)
        {
            if (asked) Toast($"The update check did not finish: {ex.Message}");
            else Log.Write($"Update check: {ex.Message}");
        }
        finally
        {
            checkingForUpdates = false;
        }
    }

    private async Task ApplyUpdate()
    {
        deckBar.IsOpen = false;
        try
        {
            var result = await Task.Run(() => Update.Check(apply: true));
            if (!result.Updated) return;
            // The program can't replace itself while it runs: the launcher script rebuilds it once
            // this window has gone, then opens it again.
            var script = Update.FindRoot() is { } root ? Path.Combine(root, "Start-ClaudeDeckApp.ps1") : null;
            if (script is null || !File.Exists(script))
            {
                var launcher = Update.FindRoot() is { } found
                    ? $"& '{Path.Combine(found, "Start-ClaudeDeckApp.ps1").Replace("'", "''")}' -Update"
                    : "Start-ClaudeDeckApp.ps1 -Update";
                Toast($"Updated to {result.To}. Close Claude Deck and run this command to rebuild it.", null, null, launcher);
                return;
            }
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Update", "-WaitFor", Environment.ProcessId.ToString() },
                UseShellExecute = false,
            });
            Close();
        }
        catch (UserError error) { ShowError(error); }
    }
}

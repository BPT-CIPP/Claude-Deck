using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ClaudeDeck.App.SettingsViews;

/// <summary>
/// Plugin marketplaces and MCP servers. Neither is a file this page writes: each change runs
/// Claude Code's own command (claude plugin marketplace, claude mcp), one at a time, and the line
/// Claude Code prints is shown.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly Plugins plugins = new();
    private readonly McpConfig mcpConfig = new();
    private IReadOnlyList<PluginMarketplace>? marketplaces;
    private McpServerList? mcpServers;
    private bool cliBusy;

    // MCP servers by where they are saved: the scope, its heading, and what it means.
    private static readonly (string Scope, string Title, string Note)[] McpGroups =
    [
        ("user", "User", "Saved in your Claude Code configuration. Every session in every project starts them."),
        ("project", "Project (.mcp.json)", "Saved in the project's .mcp.json, so everyone using the project gets them. Claude Code asks each person to approve them first."),
        ("local", "Project (local)", "Saved in your Claude Code configuration, for this project only."),
    ];

    private void ShowCommands()
    {
        AddMarketButton.IsEnabled = RefreshMarketButton.IsEnabled = AddMcpButton.IsEnabled = RefreshMcpButton.IsEnabled = !cliBusy;
        UpdateAllButton.IsEnabled = !cliBusy && marketplaces is { Count: > 0 };
    }

    private void OnRefreshExtensions(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = ErrorBar.IsOpen = false;
        _ = scope == MarketplacesScope ? LoadMarketplaces(loadGen) : LoadMcp(loadGen);
    }

    /// <summary>Runs one Claude Code command, shows what it said, then lists again.</summary>
    private async Task RunCli(Func<string> work)
    {
        if (cliBusy) return;
        var gen = loadGen;
        cliBusy = true;
        SetBusy(true);
        ErrorBar.IsOpen = ResultBar.IsOpen = false;
        ShowCommands();
        ShowBody();
        try
        {
            var said = await Task.Run(work);
            if (gen == loadGen) ShowResult(said == "" ? "Done." : said);
        }
        catch (Exception ex) when (ex is UserError or IOException or InvalidOperationException)
        {
            if (gen == loadGen) ShowError(ex.Message);
        }
        finally
        {
            cliBusy = false;
            SetBusy(false);
            ShowCommands();
        }
        if (gen == loadGen) await (scope == MarketplacesScope ? LoadMarketplaces(gen) : LoadMcp(gen));
    }

    /// <summary>A table row: cells in fixed columns, with a hairline under it.</summary>
    private static Grid TableRow(double[] widths, params FrameworkElement[] cells)
    {
        var row = new Grid { ColumnSpacing = 12, MinHeight = 36, BorderBrush = Themes.Brush("DeckBorderSubtleBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 2, 4, 2) };
        foreach (var width in widths) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width < 0 ? GridLength.Auto : width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return row;
    }

    private static TextBlock Cell(string text, string style = "DeckBodyStyle")
    {
        var cell = Ui.Text(text, style, wrap: false);
        cell.TextTrimming = TextTrimming.CharacterEllipsis;
        if (text != "") ToolTipService.SetToolTip(cell, text);
        return cell;
    }

    private Button RowButton(string label, string name, Action click)
    {
        var button = new Button { Content = label, MinHeight = 28, Padding = new Thickness(8, 2, 8, 2), IsEnabled = !cliBusy };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The empty state of a list: what it is for, and the one thing to do.</summary>
    private static FrameworkElement EmptyList(string title, string text, string action, Action run)
    {
        var heading = Ui.Text(title, "DeckSectionTitleStyle");
        heading.HorizontalTextAlignment = TextAlignment.Center;
        var body = Ui.Text(text, "DeckCaptionStyle");
        body.HorizontalTextAlignment = TextAlignment.Center;
        var button = Ui.Button(action, run);
        button.HorizontalAlignment = HorizontalAlignment.Center;
        return new StackPanel { Spacing = 10, MaxWidth = 420, Margin = new Thickness(0, 32, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Children = { heading, body, button } };
    }

    // ---- plugin marketplaces ---------------------------------------------------------------------
    private async Task LoadMarketplaces(int gen)
    {
        SetBusy(true);
        try
        {
            var list = await Task.Run(() => plugins.Marketplaces());
            if (gen == loadGen)
            {
                marketplaces = list;
                bodyMessage = null;
            }
        }
        catch (Exception ex) when (ex is UserError or IOException or InvalidOperationException)
        {
            if (gen == loadGen)
            {
                marketplaces = null;
                bodyMessage = ex.Message;
            }
        }
        finally
        {
            SetBusy(false);
        }
        if (gen != loadGen) return;
        ShowCommands();
        ShowBody();
    }

    private FrameworkElement MarketplacesView()
    {
        if (marketplaces is null) return Message(bodyMessage ?? "");
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Note("Where Claude Code finds plugins to install. Claude Code downloads each marketplace from its source. Add only marketplaces you trust: plugins run with your permissions."));
        if (marketplaces.Count == 0)
        {
            panel.Children.Add(EmptyList("No plugin marketplaces yet", "Add one by its GitHub owner/repo, a git URL, or a folder on this PC.", "Add marketplace", () => OnAddMarketplace(this, new RoutedEventArgs())));
            return Scrolled(panel);
        }
        double[] widths = [220, 110, 0, -1];
        var table = new StackPanel();
        table.Children.Add(TableRow(widths, Cell("Name", "DeckLaneHeaderStyle"), Cell("Source", "DeckLaneHeaderStyle"), Cell("Location", "DeckLaneHeaderStyle"), new Border()));
        foreach (var market in marketplaces)
        {
            var name = market.Name ?? "";
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(RowButton("Update", $"Update {name}", () => _ = RunCli(() => plugins.UpdateMarketplaces(name))));
            actions.Children.Add(RowButton("Remove", $"Remove {name}", () => _ = RemoveMarketplace(name)));
            table.Children.Add(TableRow(widths, Cell(name, "DeckBodyStrongStyle"), Cell(market.Source ?? "", "DeckCaptionStyle"), Cell(market.Location ?? "", "DeckCodeStyle"), actions));
        }
        panel.Children.Add(table);
        return Scrolled(panel);
    }

    private async void OnAddMarketplace(object sender, RoutedEventArgs e)
    {
        if (cliBusy) return;
        var box = new TextBox { PlaceholderText = "owner/repo, a git URL, or a folder", IsSpellCheckEnabled = false, FontFamily = CodeFont };
        AutomationProperties.SetName(box, "Marketplace source");
        var dialog = new ContentDialog
        {
            Title = "Add a plugin marketplace", PrimaryButtonText = "Add marketplace", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            Content = new StackPanel
            {
                Spacing = 8, Width = 460,
                Children =
                {
                    Ui.Text("A GitHub owner/repo, a git URL, or the full path of a folder on this PC.", "DeckCaptionStyle"),
                    box,
                    Ui.Text("Claude Code downloads it from there. Add only marketplaces you trust: plugins run with your permissions.", "DeckCaptionStyle"),
                },
            },
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim() != "";
        if (await Ui.Show(dialog, this) != ContentDialogResult.Primary) return;
        var source = box.Text.Trim();
        await RunCli(() => plugins.AddMarketplace(source));
    }

    private void OnUpdateAllMarketplaces(object sender, RoutedEventArgs e) => _ = RunCli(() => plugins.UpdateMarketplaces());

    private async Task RemoveMarketplace(string name)
    {
        if (!await Ui.Confirm(this, $"Remove \"{name}\"?", "Claude Code will remove this marketplace from your plugin marketplaces. Plugins you installed from it may stop getting updates.", "Remove")) return;
        await RunCli(() => plugins.RemoveMarketplace(name));
    }

    // ---- MCP servers -----------------------------------------------------------------------------
    private async Task LoadMcp(int gen)
    {
        SetBusy(true);
        var target = FolderArg;
        try
        {
            var list = await Task.Run(() => McpConfig.List(target));
            if (gen == loadGen)
            {
                mcpServers = list;
                bodyMessage = null;
            }
        }
        catch (Exception ex) when (ex is UserError or IOException or UnauthorizedAccessException)
        {
            if (gen == loadGen)
            {
                mcpServers = null;
                bodyMessage = ex.Message;
            }
        }
        finally
        {
            SetBusy(false);
        }
        if (gen != loadGen) return;
        ShowCommands();
        ShowBody();
    }

    private FrameworkElement McpView()
    {
        if (mcpServers is null) return Message(bodyMessage ?? "");
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Note("The MCP servers Claude Code starts in its sessions. Claude Code saves each change itself; sessions pick changes up when they start or are resumed. Servers that plugins bring, and claude.ai connectors, are managed where they come from."));
        var total = mcpServers.User.Count + mcpServers.Project.Count + mcpServers.Local.Count;
        if (total == 0 && mcpServers.Folder is null)
        {
            panel.Children.Add(EmptyList("No MCP servers yet", "Add one that every project uses, or choose a project folder above to see and add that project's own.", "Add MCP server", () => OnAddMcpServer(this, new RoutedEventArgs())));
            return Scrolled(panel);
        }
        double[] widths = [180, 90, 0, 220, -1];
        foreach (var (groupScope, title, note) in McpGroups)
        {
            var heading = Ui.Text(title, "DeckSectionTitleStyle");
            AutomationProperties.SetHeadingLevel(heading, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            heading.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(heading);
            panel.Children.Add(Note(note));
            var servers = groupScope switch { "user" => mcpServers.User, "project" => mcpServers.Project, _ => mcpServers.Local };
            if (groupScope != "user" && mcpServers.Folder is null)
            {
                panel.Children.Add(Ui.Text("Choose a project folder above to see them.", "DeckCaptionStyle"));
                continue;
            }
            if (servers.Count == 0)
            {
                panel.Children.Add(Ui.Text("None.", "DeckCaptionStyle"));
                continue;
            }
            var table = new StackPanel();
            table.Children.Add(TableRow(widths, Cell("Name", "DeckLaneHeaderStyle"), Cell("Transport", "DeckLaneHeaderStyle"), Cell("Command / URL", "DeckLaneHeaderStyle"),
                Cell("Env / header names", "DeckLaneHeaderStyle"), new Border()));
            foreach (var server in servers)
            {
                var what = server.Type == "stdio" ? string.Join(' ', new[] { server.Command ?? "" }.Concat(server.Args).Where(a => a != "")) : server.Url ?? "";
                // Names only: the values are often keys and tokens.
                var names = string.Join(", ", server.Env.Concat(server.Headers));
                var transport = server.Type switch { "stdio" => "stdio", "http" => "HTTP", "sse" => "SSE", _ => server.Type };
                var remove = RowButton("Remove", $"Remove {server.Name}", () => _ = RemoveMcpServer(server.Name, server.Scope));
                table.Children.Add(TableRow(widths, Cell(server.Name, "DeckBodyStrongStyle"), Cell(transport, "DeckCaptionStyle"), Cell(what, "DeckCodeStyle"),
                    Cell(names == "" ? "None" : names, "DeckCodeStyle"), remove));
            }
            panel.Children.Add(table);
        }
        return Scrolled(panel);
    }

    private async void OnAddMcpServer(object sender, RoutedEventArgs e)
    {
        if (cliBusy) return;
        var dialog = new McpServerDialog(mcpConfig, mcpServers?.Folder);
        cliBusy = true;
        ShowCommands();
        try
        {
            if (await Ui.Show(dialog, this) != ContentDialogResult.Primary) return;
        }
        finally
        {
            cliBusy = false;
            ShowCommands();
        }
        ErrorBar.IsOpen = false;
        ShowResult(dialog.Said == "" ? "Added." : dialog.Said);
        await LoadMcp(loadGen);
    }

    private async Task RemoveMcpServer(string name, string serverScope)
    {
        var where = serverScope switch
        {
            "user" => "your Claude Code configuration, for every project",
            "project" => $"the .mcp.json of {Path.GetFileName(folder.TrimEnd('\\', '/'))}",
            _ => $"your Claude Code configuration for {Path.GetFileName(folder.TrimEnd('\\', '/'))}",
        };
        if (!await Ui.Confirm(this, $"Remove \"{name}\"?", $"Claude Code will remove this MCP server from {where}. Sessions already running keep it until they end.", "Remove")) return;
        var target = FolderArg;
        await RunCli(() => mcpConfig.Remove(new McpServerForm { Name = name, Scope = serverScope, Folder = target }));
    }
}

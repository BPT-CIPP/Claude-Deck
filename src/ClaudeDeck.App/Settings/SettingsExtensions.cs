using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace ClaudeDeck.App.SettingsViews;

/// <summary>
/// Plugins, plugin marketplaces and MCP servers. None is a file this page writes: each change runs
/// Claude Code's own command (claude plugin, claude plugin marketplace, claude mcp), one at a time,
/// and the line Claude Code prints is shown.
/// </summary>
public sealed partial class SettingsPage
{
    private readonly Plugins plugins = new();
    private readonly McpConfig mcpConfig = new();
    private PluginList? pluginList;
    private int marketCount;
    private string pluginTab = "installed";
    private string? pluginCategory;
    private string pluginQuery = "";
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
        RefreshPluginsButton.IsEnabled = !cliBusy;
        AddMarketButton.IsEnabled = RefreshMarketButton.IsEnabled = AddMcpButton.IsEnabled = RefreshMcpButton.IsEnabled = !cliBusy;
        UpdateAllButton.IsEnabled = !cliBusy && marketplaces is { Count: > 0 };
    }

    private void OnRefreshExtensions(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = ErrorBar.IsOpen = false;
        _ = Reload(loadGen, refresh: true);
    }

    /// <summary>Asks Claude Code for the open list again. refresh: also past what Claude Deck kept from a minute ago.</summary>
    private Task Reload(int gen, bool refresh = false) => scope switch
    {
        PluginsScope => LoadPlugins(gen, refresh),
        MarketplacesScope => LoadMarketplaces(gen),
        _ => LoadMcp(gen),
    };

    /// <summary>Runs one Claude Code command, shows what it said (nothing, when it returns null), then lists again.</summary>
    private async Task RunCli(Func<string?> work)
    {
        if (cliBusy) return;
        var gen = loadGen;
        cliBusy = true;
        SetBusy(true);
        ErrorBar.IsOpen = ResultBar.IsOpen = false;
        var place = PlaceInBody();
        ShowCommands();
        ShowBody();
        place();
        try
        {
            var said = await Task.Run(work);
            if (gen == loadGen && said is not null) ShowResult(said == "" ? "Done." : said);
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
        if (gen == loadGen)
        {
            await Reload(gen);
            if (gen == loadGen) place();
        }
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

    // ---- plugins ---------------------------------------------------------------------------------
    private async Task LoadPlugins(int gen, bool refresh)
    {
        SetBusy(true);
        try
        {
            var (list, markets) = await Task.Run(() => (plugins.List(null, refresh), plugins.Marketplaces().Count));
            if (gen == loadGen)
            {
                pluginList = list;
                marketCount = markets;
                bodyMessage = null;
            }
        }
        catch (Exception ex) when (ex is UserError or IOException or InvalidOperationException)
        {
            if (gen == loadGen)
            {
                pluginList = null;
                bodyMessage = "Claude Code's plugins couldn't be read.";
                ShowError(ex.Message, "Try again", () => _ = LoadPlugins(loadGen, refresh: true));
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

    /// <summary>
    /// Notes the body's scroll position and the focused control (by its automation name). The returned
    /// action puts both back on the rebuilt body, so a change from a list row leaves the user where they were.
    /// </summary>
    private Action PlaceInBody()
    {
        var offset = (Body.Child as ScrollViewer)?.VerticalOffset ?? 0;
        var name = XamlRoot is null ? null : FocusManager.GetFocusedElement(XamlRoot) is DependencyObject focused ? AutomationProperties.GetName(focused) : null;
        return () =>
        {
            if (Body.Child is not ScrollViewer scroller) return;
            scroller.UpdateLayout();
            scroller.ChangeView(null, offset, null, true);
            if (!string.IsNullOrEmpty(name) && FindByName(scroller, name) is Control target && target.IsEnabled) target.Focus(FocusState.Programmatic);
        };
    }

    private static DependencyObject? FindByName(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Control && AutomationProperties.GetName(child) == name) return child;
            if (FindByName(child, name) is { } found) return found;
        }
        return null;
    }

    private void OnPluginTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (selecting || sender.SelectedItem?.Tag is not string tag) return;
        ShowPluginTab(tag);
    }

    private void ShowPluginTab(string tab)
    {
        if (tab == pluginTab) return;
        pluginTab = tab;
        selecting = true;
        PluginTabs.SelectedItem = PluginTabs.Items.FirstOrDefault(i => (string)i.Tag == tab);
        selecting = false;
        ShowBody();
    }

    private FrameworkElement PluginsView()
    {
        if (pluginList is null) return Message(bodyMessage ?? "");
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Note("Plugins add commands, agents, skills and MCP servers to Claude Code, for every project. Sessions that are already open may need /reload-plugins to see a change."));
        if (cliBusy) panel.Children.Add(Ui.Text("Claude Code is working on a change. The controls are off until it finishes.", "DeckCaptionStyle"));
        if (pluginTab == "browse") BrowsePlugins(panel, pluginList);
        else InstalledPlugins(panel, pluginList);
        return Scrolled(panel, capped: true);
    }

    /// <summary>A plugin's row: something on the left or right, then its name, where it is from, and what it does.</summary>
    private static Grid PluginRow(FrameworkElement? before, string name, string detail, string description, FrameworkElement? after)
    {
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var title = Ui.Text(name, "DeckBodyStrongStyle", wrap: false);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        head.Children.Add(title);
        if (detail != "")
        {
            var where = Ui.Text(detail, "DeckCaptionStyle", wrap: false);
            where.VerticalAlignment = VerticalAlignment.Center;
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            head.Children.Add(where);
        }
        text.Children.Add(head);
        if (description != "")
        {
            var what = Ui.Text(description, "DeckCaptionStyle");
            what.MaxLines = 3;
            what.MaxWidth = Ui.Size("DeckReadingMaxWidth");
            what.HorizontalAlignment = HorizontalAlignment.Left;
            what.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTipService.SetToolTip(what, description);
            text.Children.Add(what);
        }
        var row = new Grid { ColumnSpacing = 12, MinHeight = 48, BorderBrush = Themes.Brush("DeckBorderSubtleBrush"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 8, 4, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        foreach (var (element, column) in new[] { (before, 0), (after, 2) })
        {
            if (element is null) continue;
            element.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }
        return row;
    }

    private void InstalledPlugins(StackPanel panel, PluginList list)
    {
        if (list.Installed.Count == 0)
        {
            panel.Children.Add(EmptyList("No plugins installed yet", "Find one in the plugin marketplaces you have added, and install it here.", "Browse marketplaces", () => ShowPluginTab("browse")));
            return;
        }
        foreach (var plugin in list.Installed)
        {
            var toggle = new ToggleSwitch { IsOn = plugin.Enabled, OnContent = "On", OffContent = "Off", MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Right, IsEnabled = !cliBusy };
            AutomationProperties.SetName(toggle, plugin.Name);
            var current = plugin;
            toggle.Toggled += (_, _) => _ = SetPluginEnabled(current, toggle.IsOn);
            var detail = string.Join(" · ", new[] { plugin.Marketplace, plugin.Version == "unknown" ? null : plugin.Version, plugin.Scope is null or "user" ? null : $"{plugin.Scope} scope" }.Where(d => !string.IsNullOrEmpty(d)));
            panel.Children.Add(PluginRow(null, plugin.Name, detail, plugin.Description, toggle));
        }
    }

    private Task SetPluginEnabled(InstalledPlugin plugin, bool on) =>
        RunCli(() =>
        {
            plugins.SetEnabled(plugin.Id, on);
            return on ? $"Turned on {plugin.Name}." : $"Turned off {plugin.Name}.";
        });

    private void BrowsePlugins(StackPanel panel, PluginList list)
    {
        if (marketCount == 0)
        {
            panel.Children.Add(EmptyList("Add a marketplace first", "Plugins come from marketplaces. Add one, then browse its plugins here.", "Go to Plugin marketplaces", () => _ = GoToScope(MarketplacesScope)));
            return;
        }
        if (list.Available.Count == 0)
        {
            panel.Children.Add(EmptyList("No plugins to install", "Your marketplaces offer nothing that isn't installed. Update them to look for new ones.", "Go to Plugin marketplaces", () => _ = GoToScope(MarketplacesScope)));
            return;
        }
        var categories = PluginBrowse.Categories(list.Available);
        if (pluginCategory is not null && !categories.Contains(pluginCategory, StringComparer.OrdinalIgnoreCase)) pluginCategory = null;
        var category = new ComboBox { MinWidth = 200, MaxWidth = 280 };
        category.Items.Add("All categories");
        foreach (var name in categories) category.Items.Add(name);
        category.SelectedIndex = pluginCategory is null ? 0 : categories.FindIndex(c => string.Equals(c, pluginCategory, StringComparison.OrdinalIgnoreCase)) + 1;
        AutomationProperties.SetName(category, "Category");
        var search = new AutoSuggestBox { Text = pluginQuery, PlaceholderText = "Search plugins", QueryIcon = new SymbolIcon(Symbol.Find), MaxWidth = 360 };
        AutomationProperties.SetName(search, "Search plugins");
        var filters = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { MaxWidth = 360 } } };
        filters.Children.Add(category);
        Grid.SetColumn(search, 1);
        filters.Children.Add(search);
        var count = Ui.Text("", "DeckCaptionStyle");
        AutomationProperties.SetLiveSetting(count, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var results = new StackPanel();
        panel.Children.Add(filters);
        panel.Children.Add(count);
        panel.Children.Add(results);

        const int shownMost = 100;
        void Fill()
        {
            results.Children.Clear();
            var found = PluginBrowse.Filter(list.Available, pluginCategory, pluginQuery);
            if (found.Count == 0)
            {
                count.Text = "No plugins match.";
                var clear = Ui.Button("Clear filters", () =>
                {
                    // The filters are reset in place, so the keyboard stays in the search box instead of being lost to a redraw.
                    category.SelectedIndex = 0;
                    search.Text = "";
                    Fill();
                    search.Focus(FocusState.Keyboard);
                });
                clear.Margin = new Thickness(0, 4, 0, 0);
                results.Children.Add(clear);
                return;
            }
            count.Text = found.Count > shownMost ? $"Showing {shownMost} of {found.Count} plugins. Search or choose a category to narrow them." : found.Count == 1 ? "1 plugin" : $"{found.Count} plugins";
            foreach (var plugin in found.Take(shownMost))
            {
                var install = new Button { Content = "Install", MinHeight = 28, Padding = new Thickness(12, 2, 12, 2), IsEnabled = !cliBusy };
                AutomationProperties.SetName(install, $"Install {plugin.Name}");
                var current = plugin;
                install.Click += (_, _) => _ = InstallPlugin(current);
                var detail = string.Join(" · ", new[] { plugin.Marketplace, plugin.Category, plugin.InstallCount is { } n ? $"{n:N0} installs" : null }.Where(d => !string.IsNullOrEmpty(d)));
                results.Children.Add(PluginRow(null, plugin.Name, detail, plugin.Description, install));
            }
        }
        category.SelectionChanged += (_, _) =>
        {
            pluginCategory = category.SelectedIndex <= 0 ? null : (string)category.SelectedItem;
            Fill();
        };
        search.TextChanged += (_, _) =>
        {
            pluginQuery = search.Text;
            Fill();
        };
        search.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || search.Text.Length == 0) return;
            search.Text = "";
            e.Handled = true;
        };
        Fill();
    }

    /// <summary>
    /// Asks first, with the command Claude Code will run. Some marketplaces install by a command of
    /// their own; Claude Code refuses those until it has been shown, so that command is shown too,
    /// and only exactly that one is accepted.
    /// </summary>
    private async Task InstallPlugin(AvailablePlugin plugin)
    {
        if (cliBusy) return;
        var ask = new ContentDialog
        {
            Title = $"Install \"{plugin.Name}\"?", PrimaryButtonText = "Install", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
            Content = new StackPanel
            {
                Spacing = 8, Width = 460,
                Children =
                {
                    Ui.Text("Claude Deck asks Claude Code to run this command, which installs the plugin for your user, so every project can use it.", "DeckCaptionStyle"),
                    CommandBox($"claude plugin install {plugin.Id}"),
                    Ui.Text("Plugins run with your permissions. Install only plugins from marketplaces you trust.", "DeckCaptionStyle"),
                },
            },
        };
        if (await Ui.Show(ask, this) != ContentDialogResult.Primary) return;
        PluginInstall? held = null;
        await RunCli(() =>
        {
            var result = plugins.Install(plugin.Id);
            if (result.NeedsConfirmation)
            {
                held = result;
                return null;
            }
            return $"Installed {plugin.Name}.";
        });
        if (held is null) return;
        var body = new StackPanel
        {
            Spacing = 8, Width = 460,
            Children =
            {
                Ui.Text($"{plugin.Marketplace ?? "Its marketplace"} installs this plugin by running the command below on this PC.", "DeckCaptionStyle"),
                CommandBox(held.Command ?? ""),
            },
        };
        if (held.ArchiveUrl is { } archive) body.Children.Add(Ui.Text($"It downloads from {archive}", "DeckCaptionStyle"));
        body.Children.Add(Ui.Text("Run it only if you trust the marketplace. Claude Code runs exactly this command and no other.", "DeckCaptionStyle"));
        var confirm = new ContentDialog
        {
            Title = $"\"{plugin.Name}\" installs by running a command", PrimaryButtonText = "Run command and install", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close, Content = body,
        };
        if (await Ui.Show(confirm, this) != ContentDialogResult.Primary) return;
        var sha256 = held.Sha256;
        await RunCli(() =>
        {
            var result = plugins.Install(plugin.Id, sha256);
            if (!result.Ok) throw new UserError($"The marketplace's install command changed, so it wasn't run. Install {plugin.Name} again to see the new command.");
            return $"Installed {plugin.Name}.";
        });
    }

    /// <summary>A command shown in full, on its own line, to select and copy.</summary>
    private static Border CommandBox(string command)
    {
        var text = Ui.Text(command, "DeckCodeStyle");
        text.IsTextSelectionEnabled = true;
        return new Border
        {
            Child = text, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
            Background = Themes.Brush("DeckSurfaceSunkBrush"), BorderBrush = Themes.Brush("DeckBorderSubtleBrush"),
        };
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

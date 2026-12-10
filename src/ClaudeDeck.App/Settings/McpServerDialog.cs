using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ClaudeDeck.App.SettingsViews;

/// <summary>
/// Adds an MCP server through Claude Code's own `claude mcp add-json`: its name, where it is
/// saved, and how it runs. Environment variable and header values are typed into password boxes
/// and passed straight to Claude Code; they are never shown.
/// </summary>
internal sealed class McpServerDialog : ContentDialog
{
    private readonly McpConfig config;
    private readonly string? folder;
    private readonly TextBox name = new() { PlaceholderText = "github", IsSpellCheckEnabled = false, MaxLength = 64 };
    private readonly ComboBox where = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox type = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox command = new() { PlaceholderText = "npx", IsSpellCheckEnabled = false };
    private readonly TextBox args = new() { PlaceholderText = "One argument per line", AcceptsReturn = true, MinHeight = 64, MaxHeight = 140, IsSpellCheckEnabled = false };
    private readonly TextBox url = new() { PlaceholderText = "https://example.com/mcp", IsSpellCheckEnabled = false };
    private readonly PairList env = new("Environment variables", "Add variable", "NAME", "=");
    private readonly PairList headers = new("Headers", "Add header", "Authorization", ": ");
    private readonly StackPanel local = new() { Spacing = 12 };
    private readonly StackPanel remote = new() { Spacing = 12 };
    private readonly InfoBar problem = new() { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false };
    private readonly ProgressBar progress = new() { IsIndeterminate = true, Visibility = Visibility.Collapsed };

    /// <summary>The line Claude Code printed, once the server is added.</summary>
    public string Said { get; private set; } = "";

    public McpServerDialog(McpConfig config, string? folder)
    {
        this.config = config;
        this.folder = folder;
        Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"];
        Title = "Add an MCP server";
        PrimaryButtonText = "Add server";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        Resources["ContentDialogMaxWidth"] = 668.0;

        var code = (FontFamily)Application.Current.Resources["DeckCodeFontFamily"];
        foreach (var box in new[] { name, command, args, url }) box.FontFamily = code;
        var leaf = folder is null ? null : Path.GetFileName(folder.TrimEnd('\\', '/'));
        where.Items.Add(new ComboBoxItem { Content = "User: every project", Tag = "user" });
        where.Items.Add(new ComboBoxItem { Content = leaf is null ? "Project (.mcp.json): choose a project folder first" : $"Project (.mcp.json): {leaf}, shared", Tag = "project", IsEnabled = folder is not null });
        where.Items.Add(new ComboBoxItem { Content = leaf is null ? "Project (local): choose a project folder first" : $"Project (local): {leaf}, just you", Tag = "local", IsEnabled = folder is not null });
        where.SelectedIndex = 0;
        type.Items.Add(new ComboBoxItem { Content = "Command (stdio)", Tag = "stdio" });
        type.Items.Add(new ComboBoxItem { Content = "HTTP", Tag = "http" });
        type.Items.Add(new ComboBoxItem { Content = "SSE", Tag = "sse" });
        type.SelectedIndex = 0;
        type.SelectionChanged += (_, _) => ShowType();

        local.Children.Add(Labeled("Command", command));
        local.Children.Add(Labeled("Arguments", args));
        local.Children.Add(env);
        remote.Children.Add(Labeled("URL", url));
        remote.Children.Add(headers);
        ShowType();

        var two = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        two.Children.Add(Labeled("Where to save it", where));
        var how = Labeled("How it runs", type);
        Grid.SetColumn(how, 1);
        two.Children.Add(how);
        var caution = new TextBlock
        {
            Text = "Add only servers you trust: a command runs with your permissions, and a server sees what Claude sends it. Values typed here go to Claude Code and stay hidden.",
            Style = (Style)Application.Current.Resources["DeckCaptionStyle"], TextWrapping = TextWrapping.Wrap,
        };
        Content = new ScrollViewer
        {
            Content = new StackPanel { Spacing = 12, Width = 600, Children = { Labeled("Name", name), two, local, remote, caution, problem, progress } },
        };
        PrimaryButtonClick += OnAdd;
    }

    private static StackPanel Labeled(string label, FrameworkElement control)
    {
        AutomationProperties.SetName(control, label);
        return new StackPanel
        {
            Spacing = 4,
            Children = { new TextBlock { Text = label, Style = (Style)Application.Current.Resources["DeckLaneHeaderStyle"] }, control },
        };
    }

    private string Picked(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private void ShowType()
    {
        var stdio = Picked(type) == "stdio";
        local.Visibility = stdio ? Visibility.Visible : Visibility.Collapsed;
        remote.Visibility = stdio ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>The fields as Core's form takes them: one argument, variable or header per line.</summary>
    private McpServerForm Form() => new()
    {
        Name = name.Text.Trim(),
        Scope = Picked(where),
        Folder = folder,
        Type = Picked(type),
        Command = command.Text,
        Args = args.Text.Replace("\r\n", "\n").Replace('\r', '\n'),
        Env = env.Lines(),
        Url = url.Text,
        Headers = headers.Lines(),
    };

    // The dialog stays open while Claude Code adds the server, so a refusal can be fixed here.
    private async void OnAdd(ContentDialog sender, ContentDialogButtonClickEventArgs e)
    {
        var deferral = e.GetDeferral();
        try
        {
            var form = Form();
            if (form.Name == "") throw new UserError("Enter a name for the server.");
            McpConfig.ServerJson(form);
            problem.IsOpen = false;
            progress.Visibility = Visibility.Visible;
            IsPrimaryButtonEnabled = false;
            Said = await Task.Run(() => config.Add(form));
        }
        catch (Exception ex) when (ex is UserError or IOException or InvalidOperationException)
        {
            problem.Message = ex.Message;
            problem.IsOpen = true;
            e.Cancel = true;
        }
        finally
        {
            progress.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }

    /// <summary>Name and value rows. Values go into password boxes, which never show them.</summary>
    private sealed class PairList : StackPanel
    {
        private readonly List<(TextBox Name, PasswordBox Value)> rows = [];
        private readonly StackPanel list = new() { Spacing = 6 };
        private readonly string title;
        private readonly string placeholder;
        private readonly string separator;

        public PairList(string title, string action, string placeholder, string separator)
        {
            this.title = title;
            this.placeholder = placeholder;
            this.separator = separator;
            Spacing = 4;
            Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["DeckLaneHeaderStyle"] });
            Children.Add(list);
            var add = new Button { Content = action };
            AutomationProperties.SetName(add, action);
            add.Click += (_, _) => AddRow(focus: true);
            Children.Add(add);
        }

        private void AddRow(bool focus)
        {
            var number = rows.Count + 1;
            var name = new TextBox { PlaceholderText = placeholder, IsSpellCheckEnabled = false, FontFamily = (FontFamily)Application.Current.Resources["DeckCodeFontFamily"] };
            AutomationProperties.SetName(name, $"{title} {number}: name");
            var value = new PasswordBox { PlaceholderText = "Value", PasswordRevealMode = PasswordRevealMode.Hidden };
            AutomationProperties.SetName(value, $"{title} {number}: value");
            var remove = new Button { Content = "Remove" };
            AutomationProperties.SetName(remove, $"Remove {title.ToLowerInvariant()} {number}");
            var line = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = new GridLength(200) }, new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } } };
            line.Children.Add(name);
            Grid.SetColumn(value, 1);
            line.Children.Add(value);
            Grid.SetColumn(remove, 2);
            line.Children.Add(remove);
            var row = (name, value);
            rows.Add(row);
            remove.Click += (_, _) =>
            {
                rows.Remove(row);
                list.Children.Remove(line);
            };
            list.Children.Add(line);
            if (focus) name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        }

        /// <summary>NAME=value (or Name: value) per line. A value needs its name.</summary>
        public string Lines()
        {
            var lines = new List<string>();
            foreach (var (name, value) in rows)
            {
                var key = name.Text.Trim();
                if (key == "" && value.Password == "") continue;
                if (key == "") throw new UserError($"{title}: enter a name for each value.");
                lines.Add($"{key}{separator}{value.Password}");
            }
            return string.Join('\n', lines);
        }
    }
}

using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;

namespace ClaudeDeck.App;

/// <summary>
/// Shows one terminal session: Claude Code's own interface, drawn by xterm.js in a WebView2
/// (Web/terminal.html). Keystrokes typed there go to the session, and the session's screen is
/// relayed to it as it comes. One session is shown at a time; showing another draws that one's
/// screen from what <see cref="TerminalManager"/> kept.
/// </summary>
public sealed class TerminalPane : UserControl, ITerminalViewer
{
    private const string Host = "terminal.claude-deck";
    private readonly WebView2 web = new();
    private readonly TerminalManager terms;
    private readonly DispatcherQueue ui = DispatcherQueue.GetForCurrentThread();
    private bool pageReady;
    private string? shownId;
    private IDisposable? attached;
    private JsonObject? look;

    /// <summary>
    /// A key the window keeps for itself was pressed in the terminal: ctrl+tab, ctrl+shift+tab,
    /// ctrl+k, ctrl+shift+n, alt+1 to alt+4, f2, f6, shift+f6. Every other key is Claude Code's.
    /// </summary>
    public event Action<string>? Shortcut;

    /// <summary>The person typed or pasted into this session's terminal (its id); mouse and focus reports don't count.</summary>
    public event Action<string>? UserInput;

    /// <summary>The terminal took or gave up the keyboard.</summary>
    public event Action<bool>? TerminalFocusChanged;

    public TerminalPane(TerminalManager terms)
    {
        this.terms = terms;
        Content = web;
        IsTabStop = false;
        web.GotFocus += (_, _) => TerminalFocusChanged?.Invoke(true);
        web.LostFocus += (_, _) => TerminalFocusChanged?.Invoke(false);
        Loaded += async (_, _) =>
        {
            try { await Start(); }
            catch (Exception ex) { Log.Write($"Terminal pane could not start: {ex}"); }
        };
    }

    private async Task Start()
    {
        if (web.CoreWebView2 is not null) return;
        // WebView2 keeps its profile here, in Claude Deck's data folder.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(DeckPaths.DataDir(), "webview"));
        await web.EnsureCoreWebView2Async();
        var core = web.CoreWebView2!;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "Web"), CoreWebView2HostResourceAccessKind.Allow);
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        // The page is Claude Deck's own and stays there.
        core.NavigationStarting += (_, e) => { if (new Uri(e.Uri).Host != Host) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += (_, e) => OnPageMessage(e.WebMessageAsJson);
        core.Navigate($"https://{Host}/terminal.html");
    }

    /// <summary>Shows this session's screen, in place of the one shown before; null shows none.</summary>
    public void Show(string? id)
    {
        if (shownId == id) return;
        shownId = id;
        Attach();
    }

    private void Attach()
    {
        attached?.Dispose();
        attached = null;
        if (!pageReady || shownId is null) return;
        try { attached = terms.Attach(shownId, this); }
        catch (UserError) { /* it left the list */ }
    }

    /// <summary>Gives the keyboard to Claude Code.</summary>
    public void FocusTerminal()
    {
        web.Focus(FocusState.Programmatic);
        Send(new JsonObject { ["t"] = "focus" });
    }

    /// <summary>The terminal's colors, font and cursor, to match the window's theme.</summary>
    public void SetLook(string background, string foreground, string cursor, string selection, string font, bool cursorBlink)
    {
        look = new JsonObject
        {
            ["t"] = "look", ["background"] = background, ["foreground"] = foreground, ["cursor"] = cursor,
            ["selection"] = selection, ["font"] = font, ["cursorBlink"] = cursorBlink,
        };
        if (pageReady) Send((JsonObject)look.DeepClone());
    }

    /// <summary>Saves the pane as a PNG (what the page drew), for checking it by eye.</summary>
    public async Task Capture(string file)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        var bytes = new byte[stream.Size];
        using var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        File.WriteAllBytes(file, bytes);
    }

    // ---- from the page -------------------------------------------------------------------------
    private void OnPageMessage(string json)
    {
        try
        {
            var message = JsonNode.Parse(json)!;
            var id = shownId;
            switch (message["t"]!.GetValue<string>())
            {
                case "ready":
                    pageReady = true;
                    if (look is not null) Send((JsonObject)look.DeepClone());
                    Attach();
                    break;
                case "input" when id is not null:
                {
                    var data = message["d"]!.GetValue<string>();
                    var binary = message["binary"]?.GetValue<bool>() ?? false;
                    terms.Write(id, data, binary);
                    // Mouse reports ("ESC [ <" and "ESC [ M") and focus reports ("ESC [ I", "ESC [ O") aren't typing.
                    if (!binary && !data.StartsWith("\u001b[<", StringComparison.Ordinal) && !data.StartsWith("\u001b[M", StringComparison.Ordinal)
                        && data != "\u001b[I" && data != "\u001b[O") UserInput?.Invoke(id);
                    break;
                }
                case "resize" when id is not null:
                    terms.Resize(id, message["cols"]!.GetValue<int>(), message["rows"]!.GetValue<int>());
                    break;
                case "copy":
                    Deck.Copy(message["text"]!.GetValue<string>());
                    break;
                case "paste":
                    _ = Paste();
                    break;
                case "shortcut":
                    Shortcut?.Invoke(message["key"]!.GetValue<string>());
                    break;
            }
        }
        catch (UserError) { /* the session ended as the key was typed */ }
        catch (Exception ex) { Log.Write($"Terminal pane: {ex.Message}"); }
    }

    private async Task Paste()
    {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text)) return;
        var text = await content.GetTextAsync();
        if (text != "") Send(new JsonObject { ["t"] = "paste", ["text"] = text });
    }

    // ---- to the page: the session's screen (called from the session's own threads) --------------
    void ITerminalViewer.Size(int cols, int rows) => Send(new JsonObject { ["t"] = "size", ["cols"] = cols, ["rows"] = rows });
    void ITerminalViewer.Reset() => Send(new JsonObject { ["t"] = "reset" });
    void ITerminalViewer.Data(byte[] bytes) => Send(new JsonObject { ["t"] = "data", ["d"] = Convert.ToBase64String(bytes) });
    void ITerminalViewer.Live() => Send(new JsonObject { ["t"] = "live" });
    void ITerminalViewer.Exit(int? exitCode) => Send(new JsonObject { ["t"] = "exit", ["code"] = exitCode });

    private void Send(JsonObject message)
    {
        var json = message.ToJsonString();
        // In order: the queue runs these one after another on the window's thread.
        ui.TryEnqueue(() =>
        {
            try { web.CoreWebView2?.PostWebMessageAsJson(json); } catch { /* the window is closing */ }
        });
    }
}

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

    /// <summary>Something to tell the person in passing (a drop attached or refused), with (optionally) one thing they can do about it.</summary>
    public event Action<string, string?, Action?>? Notice;

    /// <summary>A drop that was refused or failed: shown as an error notice, so it is announced and not mistaken for a passing note.</summary>
    public event Action<string>? DropError;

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
        core.WebMessageReceived += (_, e) => OnPageMessage(e.WebMessageAsJson, e.AdditionalObjects);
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
            ["accent"] = Hex("DeckAccentBrush", "#005FB8"), ["accentText"] = Hex("DeckAccentTextBrush", "#FFFFFF"),
        };
        if (pageReady) Send((JsonObject)look.DeepClone());
    }

    /// <summary>A token brush as #rrggbb, for the page.</summary>
    private static string Hex(string key, string fallback) =>
        Themes.Brush(key) is Microsoft.UI.Xaml.Media.SolidColorBrush { Color: var c } ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : fallback;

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
    private void OnPageMessage(string json, IReadOnlyList<object>? extras = null)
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
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE")) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_DROP"))) _ = DropForCapture();
                    if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE")) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_KEYS"))) _ = KeysForCapture();
                    break;
                case "drop":
                    _ = AttachDropped(message["names"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").ToList() ?? [], extras);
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

    // ---- files dropped on the pane ---------------------------------------------------------------
    // WebView2 takes drops for itself: the window never sees them, so the page does (Web/terminal.js)
    // and posts the dropped files with the message, which is how the host gets their paths.

    /// <summary>
    /// Copies the dropped files into the session's attachments folder and types their quoted paths into
    /// the prompt as pasted text, for the person to read before pressing Enter. A drop on a session that
    /// has ended, a file that is too large or one that can't be read is told in a notice of its own.
    /// </summary>
    private async Task AttachDropped(List<string> names, IReadOnlyList<object>? dropped)
    {
        var id = shownId;
        if (id is null) return;
        if (terms.Find(id) is not { State: "running" })
        {
            DropError?.Invoke("Resume this session to drop files.");
            return;
        }
        var files = dropped?.OfType<CoreWebView2File>().Select(f => f.Path).ToList() ?? [];
        // A drop with no path (a file Windows builds on the fly, such as an Outlook attachment) has nothing to copy.
        var unreadable = Enumerable.Range(0, Math.Max(names.Count, files.Count)).Where(i => i >= files.Count || string.IsNullOrEmpty(files[i]))
            .Select(i => new RefusedFile(i < names.Count && names[i] != "" ? names[i] : "A dropped item", RefusedWhy.Unreadable)).ToList();
        var result = await Task.Run(() => Attachments.Copy(id, files.Where(f => !string.IsNullOrEmpty(f))));
        result = new AttachResult(result.Attached, result.Refused.Concat(unreadable).ToList());
        if (Attachments.AttachedLine(result) is { } line)
        {
            if (shownId == id && terms.Find(id) is { State: "running" })
            {
                Send(new JsonObject { ["t"] = "paste", ["text"] = result.Typed });
                FocusTerminal();
                Notice?.Invoke(line, null, null);
            }
            else DropError?.Invoke($"{line}, but the session changed before its path could be typed. Drop the files again.");
        }
        foreach (var refusal in Attachments.RefusedLines(result)) DropError?.Invoke(refusal);
    }

    /// <summary>
    /// For tools\smoke-app.ps1 -Drop (an unattended capture run only): with CLAUDE_DECK_CAPTURE_DROP set to a file, drags it over the pane (the
    /// drop overlay shows) and, unless the value starts with "over:", drops it, through the browser's
    /// own drag events (the Windows drag and drop that hands a drop to WebView2 is not exercised).
    /// </summary>
    private async Task DropForCapture()
    {
        try
        {
            var value = Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_DROP") ?? "";
            var over = value.StartsWith("over:", StringComparison.Ordinal);
            var files = value[(over ? 5 : 0)..].Split('|', StringSplitOptions.RemoveEmptyEntries);
            await Task.Delay(TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_DROP_AFTER"), out var wait) ? wait : 6));
            var core = web.CoreWebView2!;
            string Event(string type) => new JsonObject
            {
                ["type"] = type, ["x"] = 400, ["y"] = 300,
                ["data"] = new JsonObject { ["items"] = new JsonArray(), ["files"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray()), ["dragOperationsMask"] = 1 },
            }.ToJsonString();
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchDragEvent", Event("dragEnter"));
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchDragEvent", Event("dragOver"));
            if (over) return;
            await Task.Delay(1500);
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchDragEvent", Event("drop"));
        }
        catch (Exception ex) { Log.Write($"Capture drop: {ex.Message}"); }
    }

    /// <summary>
    /// For tools\smoke-app.ps1 -Keys (an unattended capture run only): types into the pane through the
    /// browser's own key events (the DevTools protocol's Input.dispatchKeyEvent), so a key goes through
    /// the page's handlers and the browser's default actions (a paste) as a physical key does. Steps are
    /// separated by "|": <c>type:abc</c>, <c>key:shift+enter</c> (also ctrl+v, alt+v, ctrl+shift+v),
    /// <c>clip:text</c> (puts text on the clipboard), <c>clipimage:file.png</c> (an image), <c>raw:\e[Z</c> (bytes straight to the session,
    /// with \e \r \n \x16), <c>wait:ms</c>. The clipboard's text is put back at the end.
    /// </summary>
    private async Task KeysForCapture()
    {
        string? saved = null;
        var touchedClipboard = false;
        try
        {
            var steps = (Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_KEYS") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
            await Task.Delay(TimeSpan.FromSeconds(int.TryParse(Environment.GetEnvironmentVariable("CLAUDE_DECK_CAPTURE_KEYS_AFTER"), out var wait) ? wait : 8));
            var core = web.CoreWebView2!;
            FocusTerminal();
            await Task.Delay(500);
            async Task Dispatch(string type, string key, string code, int vk, int modifiers, string? text)
            {
                var e = new JsonObject { ["type"] = type, ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = modifiers };
                if (text is not null) { e["text"] = text; e["unmodifiedText"] = text; }
                await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", e.ToJsonString());
            }
            foreach (var step in steps)
            {
                var colon = step.IndexOf(':');
                var verb = colon < 0 ? step : step[..colon];
                var arg = colon < 0 ? "" : step[(colon + 1)..];
                switch (verb)
                {
                    case "wait":
                        await Task.Delay(int.TryParse(arg, out var ms) ? ms : 500);
                        break;
                    case "clip":
                        if (!touchedClipboard)
                        {
                            var now = Clipboard.GetContent();
                            if (now.Contains(StandardDataFormats.Text)) saved = await now.GetTextAsync();
                            touchedClipboard = true;
                        }
                        Deck.Copy(arg);
                        break;
                    case "clipimage":
                    {
                        if (!touchedClipboard)
                        {
                            var now = Clipboard.GetContent();
                            if (now.Contains(StandardDataFormats.Text)) saved = await now.GetTextAsync();
                            touchedClipboard = true;
                        }
                        var package = new DataPackage();
                        package.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromFile(await Windows.Storage.StorageFile.GetFileFromPathAsync(arg)));
                        Clipboard.SetContent(package);
                        break;
                    }
                    case "raw":
                        if (shownId is not null) terms.Write(shownId, arg.Replace("\\x16", "\u0016").Replace("\\e", "\u001b").Replace("\\r", "\r").Replace("\\n", "\n"));
                        break;
                    case "type":
                        foreach (var ch in arg)
                        {
                            await Dispatch("keyDown", ch.ToString(), char.IsLetter(ch) ? "Key" + char.ToUpperInvariant(ch) : "", char.ToUpperInvariant(ch), 0, ch.ToString());
                            await Dispatch("keyUp", ch.ToString(), char.IsLetter(ch) ? "Key" + char.ToUpperInvariant(ch) : "", char.ToUpperInvariant(ch), 0, null);
                        }
                        break;
                    case "key":
                    {
                        var parts = arg.ToLowerInvariant().Split('+');
                        var modifiers = (parts.Contains("alt") ? 1 : 0) | (parts.Contains("ctrl") ? 2 : 0) | (parts.Contains("shift") ? 8 : 0);
                        var name = parts[^1];
                        var (key, code, vk) = name == "enter" ? ("Enter", "Enter", 13) : (name, "Key" + name.ToUpperInvariant(), (int)char.ToUpperInvariant(name[0]));
                        // A key with Ctrl or Alt held makes no character; Enter makes a carriage return.
                        var text = name == "enter" ? "\r" : null;
                        await Dispatch(text is null ? "rawKeyDown" : "keyDown", key, code, vk, modifiers, text);
                        await Dispatch("keyUp", key, code, vk, modifiers, null);
                        break;
                    }
                }
                await Task.Delay(300);
            }
        }
        catch (Exception ex) { Log.Write($"Capture keys: {ex.Message}"); }
        finally
        {
            // Claude Code reads an image off the clipboard a moment after the key, so the text goes back later.
            if (touchedClipboard) await Task.Delay(8000);
            if (touchedClipboard && saved is not null) try { Deck.Copy(saved); } catch (Exception ex) { Log.Write($"Capture keys: clipboard not restored: {ex.Message}"); }
        }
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

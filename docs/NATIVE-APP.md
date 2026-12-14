# The native app

Claude Deck as a Windows program: C#, .NET 8, a WinUI 3 window (Windows App SDK). It took over
from the browser version (a Node server and an Edge page), which was retired in 2.0.0; that code
is in git history at tag `v1.25.0`. For the undocumented Claude Code behavior it relies on, see
[CLAUDE-CODE-INTERNALS.md](CLAUDE-CODE-INTERNALS.md).

## The pieces

```
ClaudeDeck.exe (one process, one window)
  ├─ sessions: claude.exe in a Windows pseudo-console (ConPTY), one per session
  │     keys in ──► claude.exe ──► screen out, as VT sequences
  │     drawn by xterm.js in the window's one WebView2 pane
  ├─ reads ~/.claude/sessions/<pid>.json   live status of every Claude process
  └─ reads ~/.claude/projects/*/*.jsonl    titles, prompts, transcripts, cost, checkpoints
```

- **A session is Claude Code's own terminal interface.** Claude Deck draws no conversation, reply
  box, permission prompt or model picker: the interface in the pane is Claude Code's, so it works
  as it does in any terminal and gains Claude Code's new features as Claude Code updates.
  `PseudoConsole.cs` starts `claude.exe` in a pseudo-console with `CreatePseudoConsole`;
  `Terminals.cs` keeps the list of sessions (`terminals.json`), the last 512 KB each one drew, and
  ends one with Ctrl+C twice so its transcript is complete.
- **The window's one web surface is the terminal pane** (`TerminalPane.cs`, `Web/terminal.html`,
  `Web/terminal.js`, and xterm.js vendored in `public/vendor/xterm`). Everything else is native
  WinUI 3. The pane and the window talk in small JSON messages (keys and resizes one way; size,
  reset, data, live, exit and the theme the other).
- **The window has a minimum size** (520 px high; wide enough for the compact navigation pane, the list at its least and a 380 px session pane, at the display's scale, never under 720 px; `MainWindow.UpdateMinWidth`). The list column gives up width before the session pane drops below 380 px, the open navigation pane is offered only where that still fits, and the header's More shows its icon alone when even that is tight. The session header lays itself out
  from its own width (`SessionsView.UpdateHeaderFit`): buttons go to the More menu one at a time, then
  the tag chip, while the title keeps room; the status text and the title trim with an ellipsis. An
  `Auto` column cannot do this, because it measures its content without a limit.
- **A session shown again** gets the 512 KB of output the console wrote last. The console writes only
  what changed, so once the oldest output is dropped, what was drawn once is missing from the replay;
  the console's size is nudged a row and back (`TerminalManager.Repaint`) and both it and Claude Code
  draw the whole screen. The terminal modes set once at the start (alternate screen, bracketed paste,
  focus and mouse reports, cursor visibility) are tracked (`TerminalModes`) and sent to the viewer first.
  Each repaint is logged (`Terminal <id>: repainting ...`), so the next occurrence of blank rules
  shows whether this path ran.
- **Sessions started elsewhere** (Claude Code in any other terminal) are listed from their own
  status records, shown as a read-only transcript, and can be ended or continued in the window.
  An ended session with no screen left, and an outside one, show their conversation in the same
  formatted reader History uses (`Controls/TranscriptView`: Markdown, find, collapsible tool rows),
  with a progress ring while it is read, a note when only the latest 2,000 messages are shown, and
  the reading position kept while a running outside session grows.
- **Files dropped on a session's terminal** are copied into `<data folder>\attachments\<session
  id>\` (`Attachments`: safe, never-overwriting names, 40 MB limit per file) and their quoted paths
  are typed into the prompt as a bracketed paste, without Enter, so the person reads them before
  sending. WebView2 takes drops for itself, so the window around it never sees them: native
  `AllowDrop` on the pane was not used. The page (`Web/terminal.js`) listens for the drag events,
  shows the overlay (a still dashed frame and a pill, set with `textContent`), and on a drop posts
  the files with `chrome.webview.postMessageWithAdditionalObjects`; the host reads each file's path
  from `WebMessageReceivedEventArgs.AdditionalObjects` (`CoreWebView2File.Path`) in
  `TerminalPane.AttachDropped`. Checked with the browser's own drag events (a drag simulated
  through the DevTools protocol, run by `tools/smoke-app.ps1 -Drop <file>`, which sets `CLAUDE_DECK_CAPTURE_DROP` for an unattended capture run only): the
  overlay, the copy, the typed paste, the success toast and the too-large toast all worked. Not
  checked: a real drag from File Explorer, which reaches the page through WebView2's own handling
  of Windows drag and drop, and a file Windows builds on the fly (an Outlook attachment), which has
  no path and is refused with a notice. An ended session's overlay reads "Resume this session to
  drop files" and a drop there is answered with that notice (the page keeps the drop effect at copy so
  the drop still arrives). The conversation reader of an ended or outside session takes drops natively
  (`AllowDrop` on the surface, `SessionsView.OnSurfaceDragOver` and `OnSurfaceDrop`): the drag caption
  and the notice say why nothing is attached. Names are claimed by creating the file (`CreateNew`),
  so drops at the same moment never share or delete each other's copy. Dropped copies are kept until deleted by hand.
- **Copy last reply, Export and Redraw screen** are in the More menu and the row menu. Copy last
  reply and Export read the transcript (`TranscriptExport`, `History.ReadTranscriptWhole`), so they
  work while Claude is busy and for an ended or outside session; Export uses the same save picker and
  "Exported to <file>" notice as History (`ConversationExport`). Redraw screen
  (`TerminalManager.Redraw`) nudges the console's size so Claude Code draws the whole screen: the
  remedy for a screen with missing lines.
- **The More menu's Claude Code items** (Model, Effort, Plugins, MCP servers, Config, Rewind; also in a
  row's right-click menu) type the matching slash command into an idle session of the window's own
  (`SessionsView.SendToClaude`). The header's buttons move into the same menu when the header is
  too narrow for them. After Plugins, MCP servers, Config, Rewind or a bare Model or Effort opens a dialog in
  Claude Code, the items wait until the person types in the terminal or the status changes.
- **The facts row's insights** (`Sessions/SessionsView.Insights.cs`, logic in Core). An "N subagents"
  pill (hidden at 0) opens the subagents inspector: a 340 px column beside the terminal, which narrows
  and refits (in a window under 1100 px wide it opens as a dialog). It is read-only, fed by
  `SubagentReader` from the session's `subagents/` files. The Context fact shows
  `124k / 1M (12%)` with a 48 x 5 bar (`ContextMeter`: amber from 70%, red from 90%) and a Compact
  button from 70% while the session is idle, which confirms and then types `/compact` through
  `SendToClaude`. The window's size comes from the session's launch model, the model list or a context already over 200k:
  when nothing says, the count shows alone. Choosing the Tokens fact opens its breakdown
  (`TokenBreakdown`).
- **Update errors that suggest a command** (`MainWindow.ShowError`) show it on its own line with a
  Copy command button, and the notice stays until closed.
- **One Claude Deck per data folder** (`Program.cs`): its sessions are its child processes and it
  keeps their list, so a second copy hands over to the first and leaves.

## Code layout

```
ClaudeDeck.sln
src/ClaudeDeck.Core/        logic, no window; every file has its tests
  DeckPaths, Util, Prefs    where things are; JSON files; Claude Deck's own preferences
  ClaudeLocator, ClaudeProgram  finds claude.exe; its version, updates (`claude update`), npm's newest
  Billing                   the billing guard (see below)
  Launch                    launch options and Claude Code's command line
  PseudoConsole, Terminals  ConPTY; the sessions in the window
  Live                      every Claude session on the PC, by lane; notices; clearing old ended ones
  AutoEnd                   Preferences' "End idle sessions": which idle own sessions to compact first or
                            end, and when; `SessionsView.AutoEnd.cs` types /compact and ends them
  BackgroundWork            whether an idle session still has a background subagent or shell command
                            (Auto end leaves such a session alone)
  History, HistoryFolders   the transcript index and reader; History's folders, names and titles
  Trash, Folders            deleting a conversation (trash, Undo); full folder paths
  Attachments               files dropped on a terminal: copied per session, safe names, 40 MB limit
  DeckShortcuts             the desktop shortcut (Preferences > Shortcuts): its .lnk through IShellLink,
                            same name, target, icon and description as the installer's
  Markdown, TranscriptDoc, TranscriptExport   Claude's Markdown as blocks; a transcript to show and
                            search; a transcript as a .md or .txt file, and its last reply
  Subagents, ContextMeter, TokenBreakdown   a session's subagents from their files; the context window
                            reading and Compact thresholds; the Tokens fact's breakdown
  Timeline                  the change timeline: turns, diffs, restore, undo
  SettingsFiles, SettingsSchema, Plugins, McpConfig   Claude Code's settings, marketplaces, MCP servers
  Usage                     plan usage limits
  Update                    Claude Deck's own update check (git)
  Models                    the model list Claude Code offers
src/ClaudeDeck.App/         the window
  Program, App              start-up, one copy at a time
  MainWindow(.Upkeep)       title bar, navigation, banners, notices, keys, palette, upkeep
  Sessions/                 the Sessions view, the session row, the New session dialog
  History/, Changes/, Settings/   those pages
  PreferencesView, Palette, Tour, Instruments (usage meter, Claude Code watch), Attention
                            (notifications, taskbar icon), TaskbarPin (the Pin to taskbar button: Windows.UI.Shell.TaskbarManager), MascotIcons (the mascot's icons and the
                            title bar's sweat drops), Themes, Ui, Deck (shared services)
  Controls/                 StatusLamp, PaneSplitter, SubagentsPane (the inspector), TranscriptView (a conversation as it reads: Markdown,
                            find, tool rows; MarkdownRenderer draws the blocks)
  Themes/DesignTokens.xaml  every colour, size and text style
  Web/                      the terminal pane's page
test/ClaudeDeck.Tests/      xunit; Box.cs sandboxes CLAUDE_CONFIG_DIR and CLAUDE_DECK_DATA
Start-ClaudeDeckApp.ps1     the one launcher: first-time setup (prerequisites, download when run alone),
                            builds into app\, starts, updates, installs and removes
tools/smoke-app.ps1         runs the window unattended and saves pictures of it
tools/Build-Installer.ps1   builds the program and the MSI for a release, with two stops to sign by hand
installer/                  the WiX project (ClaudeDeck.Installer.wixproj, Package.wxs); not in ClaudeDeck.sln
```

## Why it's built this way

- **Two ways to get the program: the signed MSI, or a build from source.** The MSI
  (`installer/`, WiX 5.0.2; `tools/Build-Installer.ps1`; steps in CONTRIBUTING.md) installs the
  self-contained build per user under `%LOCALAPPDATA%\Programs\Claude Deck` (per machine with
  `ALLUSERS=1`), with a Start menu shortcut and an entry in Settings > Apps. It also installs
  `installed-from-msi.txt` beside the program: `Update.Kind` reads it to tell an installed copy
  from a clone. The owner signs the binaries and the MSI by hand outside the repo; nothing here
  holds or calls a signing credential. How it behaves: a per-user and a per-machine install do not
  see each other (one per PC); Settings > Apps lists a per-user install, an entry Windows Installer
  writes itself; `DESKTOPSHORTCUT=1` is remembered across upgrades (a registry value under
  `HKCU\Software\Bastionpoint Technology\Claude Deck`); the same version replaces an installed
  one; uninstall removes the program, the Start menu shortcut and the Start with Windows Run value
  (a custom action, since WiX 5 has no uninstall-only removal of a single value), and leaves the
  data folder and a desktop shortcut made in Preferences > Shortcuts. Known limit: the shortcut
  components' and Run value's HKCU keys belong to the user running the install, so under
  `ALLUSERS=1` another user's copy is not covered.
- **Built where Defender allows it (a source build).** Managed PCs commonly run Defender's attack
  surface reduction rule that blocks programs Windows has not seen before (event 1121, rule
  `01443614-cd74-433a-b99e-2ecdc07bfc25`). A program built on the PC is always one of those. So
  a source build goes on the PC, from this folder, into `app\` beside the source, and the folder
  is kept under a location the organization's Defender policy excludes from that rule.
  `Start-ClaudeDeckApp.ps1` says so when Windows answers "Access is denied". Never work around the
  block.
- **One program of its own, and no others.** The build output is `ClaudeDeck.exe` and the
  libraries it ships with (the Windows App SDK, self-contained). It starts `claude.exe`, `git`
  (and `gh` only as git's credential helper), `winget.exe` on a yes, `explorer.exe` to open a
  folder, and Windows PowerShell for the update rebuild. NuGet packages: the Windows App SDK, and
  xunit for tests. Ask before adding any.
- **The non-negotiables in CLAUDE.md**: no Claude API calls; sessions
  on the Claude plan only (`Billing.RequirePlan` before every way of starting Claude Code); Claude
  Code's files written only through `SettingsFiles` (backup first, refused if the file changed)
  and `Trash` (moved, never deleted); plugins and MCP servers changed only through Claude Code's
  own CLI.
- **Outbound requests it makes by itself:** the plan usage call (`Usage`), npm's list of Claude
  Code release channels (`ClaudeProgram`, skipped when Claude Code's updates or non-essential
  traffic are off), and the update check as the window opens (`Update`). A source copy fetches its
  clone (a clean copy on `main` only). An installed copy asks GitHub for the latest release
  (`Update.CheckRelease`: `GET https://api.github.com/repos/BPT-CIPP/Claude-Deck/releases/latest`,
  no token), and when it is newer and carries its `ClaudeDeck-X.Y.Z-x64.msi` the bar offers **Open release page**, which opens the release in
  the browser through `explorer.exe`; nothing is downloaded or installed by the program.
  `tools/smoke-app.ps1` makes none of them.
- **Data files keep the shapes the browser version wrote** (`prefs.json`, `terminals.json`,
  `history-folders.json`, `history-titles.json`, `models.json`, `backups\`, `rewinds\`, `trash\`),
  so a PC that ran the browser version keeps its preferences, folders, names and backups. Four
  files are the native app's own: `history-index.json` (the transcript index, a cache),
  `history-colors.json` (each conversation's tag, by tag id, noted from its session as
  `history-titles.json` notes its name), `tags.json` (the tags to choose from: id, name and color;
  without it the seven built-in tags) and `window.json` (the window's layout).
- **A PC moving from the browser version** runs `Start-ClaudeDeckApp.ps1 -Install`. Its
  `Remove-DeckBrowserVersion` (also run by `-Uninstall`, and silent when there is nothing to clear)
  stops a browser-version server that is still running (`runtime.json` and `secret.json` in the data
  folder), removes that version's "Start Claude Deck" shortcuts and Startup-folder shortcut, and
  removes its "Claude Deck" sign-in task. The retired `Start-ClaudeDeck.ps1`, which those shortcuts
  and that task ran, was removed in 2.6.0.
- **One launcher script, `Start-ClaudeDeckApp.ps1`.** Every installed copy's "Update and restart"
  runs `Start-ClaudeDeckApp.ps1 -Update -WaitFor <pid>` from the repo root with the old program, so
  the script keeps its name, place and switches. `-Update` never asks a question: a missing .NET SDK
  stops it with a message. Everything else that installs or downloads asks a yes/no question first
  (default No; `-Yes` answers Yes), through `Confirm-DeckPrerequisites`: Git (`Git.Git`), the .NET 8
  SDK (`Microsoft.DotNet.SDK.8`), the WebView2 Runtime (`Microsoft.EdgeWebView2Runtime`; detected by the
  `pv` value under the EdgeUpdate Clients key `{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}`, per Microsoft's
  WebView2 distribution page) and Claude Code (its official installer, then its sign-in). With no
  switches, a copy whose program was never built gets the full setup, unless a "Claude Deck"
  shortcut already starts another copy (`Get-DeckForeignShortcut`): then it only builds and starts,
  and says to run `-Install` to repoint the shortcuts. A built copy only checks whether the source
  changed, with no winget calls, before starting. `-Update` shows a failure in its window (held
  open until Enter when someone can press it) and in `update-error.log` in the data folder, and
  runs the browser-version clean-up after the restart. Native commands go through
  `Invoke-DeckNative`: under `$ErrorActionPreference = 'Stop'`, Windows PowerShell 5.1 throws when a
  native command writes to a redirected stderr (`2>&1`, `2>$null`, `*> $null`). A script with no source beside
  it (downloaded alone) asks for a folder (`-InstallTo` skips the question), clones the repo with
  Git, and runs that copy's `-Install` in the same window. The repository address is `$repoUrl` at
  the top of the script.

## Design

The window is plain Windows 11 Fluent: stock WinUI 3 controls, a left navigation pane, command
bars with labelled actions, breadcrumbs on drill-downs. These rules hold for anything added to it:

- **Tokens, never literals.** Every color, size and text style is in
  `Themes/DesignTokens.xaml`: `{ThemeResource DeckXxxBrush}` in XAML, `Themes.Brush("DeckXxxBrush")`
  in code. A brush taken from `Application.Current.Resources` in code follows Windows' theme,
  which can differ from the window's. Inside a theme dictionary a brush carries its color as a
  literal value, for the same reason.
- **The status lamp is the one custom status element** (`Controls/StatusLamp`), and its colors
  mean status only: amber needs you (flashing; steady with a dark center under reduced motion),
  working, green idle, a hollow ring ended, red with a cross failed. Status is never told by color
  alone: the lane, the row's text and the lamp's shape say it too.
- **The terminal pane belongs to Claude Code.** The window keeps a few keys for itself (Ctrl+Tab,
  Ctrl+Shift+Tab, Ctrl+K, Ctrl+Shift+N, Alt+1 to Alt+4, F2, F6). The page (`Web/terminal.js`) also
  answers three keys the way a terminal does, and every other key goes to Claude Code: Ctrl+V pastes
  the clipboard's text through the browser's paste (a clipboard with an image and no text sends
  Alt+V, Claude Code's own image paste on Windows), Ctrl+Shift+V and Ctrl+Shift+C paste and copy,
  and Shift+Enter sends a line feed, which Claude Code takes as a line break in the prompt box.
  Alt+1 on Sessions (or F6) is the way out of the terminal by keyboard, and a 2 px accent
  bar above the pane shows when Claude Code has the keyboard. Arrow keys in the session list change
  what is shown and stay in the list; a click, Enter or Ctrl+Tab goes into the session.
- **Card and form pages stop at a readable width.** Preferences and the card pages of Claude Code
  settings (Common, All settings, Permissions, Environment, Plugins) are capped at
  `DeckFormMaxWidth` (1120 px) and stay left-aligned, through `Ui.FormWidth` (a star column with a
  `MaxWidth`: a stretched element with a `MaxWidth` alone centers itself). Description text in
  setting cards and plugin rows wraps at `DeckReadingMaxWidth` (760 px). Tables and editors
  (Plugin marketplaces, MCP servers, Raw JSON, CLAUDE.md) keep the full width.
- **Nothing slides across the terminal.** Banners push the view down; dialogs, flyouts and
  notices fade in place.
- **One main action per view**, in the accent color; every action has a visible labelled control,
  and a right-click menu only repeats them. Destructive confirmations default to Cancel, their
  buttons are verbs ("Restore 3 files"), and what can be taken back offers Undo.
- **Themes:** Match Windows, Light, Dark, High contrast, Warm paper and Claude (`Themes.cs`). A
  named theme is light or dark plus a few colors of its own laid over it. With Windows' own high
  contrast on, Windows' colors govern.
- **Copy:** sentence case, plain verbs; an error says what happened and what to do.

## Checking a change

```
dotnet test ClaudeDeck.sln                         # every Core class; the stand-in for claude.exe needs Node.js
powershell -NoProfile -File tools\smoke-app.ps1    # the real window against a throwaway data folder, real
    [-View sessions|history|settings|preferences|changes] [-Theme <id>]   # claude.exe in the pane, no prompt sent,
                                                   # no outbound request; saves <picture> and <picture>.window.png
```

The smoke run shows that the window draws. It clicks nothing: say so when a change was only seen
in a picture.

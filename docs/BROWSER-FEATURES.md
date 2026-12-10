# Browser version features, and where the native app stands

Every feature of the browser version (tag `v1.25.0`), compared with the native app as of version
2.1.0 (customizable tags; search in Settings and Preferences), checked 2026-12-10. Use it to choose
what to bring over next, and update a row when its feature lands.

**Sources.** Browser: `README.md`, `CHANGELOG.md` (1.0.0 to 1.25.0), `docs/SLASH-COMMANDS.md`,
`docs/ARCHITECTURE.md` and `public/app.js`, `src/prefs.js` at `v1.25.0`. Native: `src/ClaudeDeck.App`,
`src/ClaudeDeck.Core`, `README.md`, `CHANGELOG.md` (2.x), `docs/NATIVE-APP.md`. Features the browser
version had already dropped before 1.25.0 (the Board and its Focus switch, removed in 1.7.0) are left
out.

**Status key.**

- **Present**: the native app does it (file cited).
- **Partial**: some of it (what's missing is named).
- **Missing**: the native app doesn't do it, and Claude Code's TUI doesn't cover it.
- **N/A in a TUI**: Claude Code's own interface in the pane does it (the command or key named).

Keys and commands named for the TUI come from the browser version's own docs (README's Inlaid CLI
and Terminal keys rows, docs/SLASH-COMMANDS.md for Claude Code 2.1.312), except where a row says
"training knowledge".

Paths below are shortened: `App/` is `src/ClaudeDeck.App/`, `Core/` is `src/ClaudeDeck.Core/`.

## Sessions list

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Lanes by status | *Needs you*, *Working*, *Idle*, *Ended* | Present: `App/Sessions/SessionsView.xaml.cs` (`LaneOrder`) | |
| Status lamps | Amber flashing needs you, white working, green idle, unlit ended | Present: `App/Controls/StatusLamp.xaml.cs` | |
| Row details | Title, time since, subline | Present: `App/Sessions/SessionRow.cs` (what it waits for, last prompt while busy) | |
| Filter (/) | Filter box, `/` focuses it | Present: `SessionsView.xaml` `FilterBox`, `MainWindow.xaml.cs` `OnRootKey` | |
| Narrow to lamps (Ctrl+B) | Session list as lamps only | Present: `SessionsView.ToggleRail` | |
| Resizable list | Drag the line between list and session | Present: `SessionsView` `Splitter` (width kept in `window.json`) | |
| Auto-narrow below 900px | List narrows to lamps in a narrow window | Missing: only the navigation pane compacts (`MainWindow` `SizeChanged`) | Low |
| Trash button on each row | Ends a session, or removes an ended one | Partial: End / Remove are in the header and the row's right-click menu (`FillMenu`), no per-row button | Low |
| Clear all ended | Beside *Ended*, after one confirmation | Present: `SessionsView.ClearEnded`, lane header link | |
| Ended sessions clear themselves | After N days (1 to 365), or never | Present: `Core/Live.cs` `ClearEnded`, `PreferencesView` "Sessions list" | |
| Ended chat shows its conversation | After a restart too, from the transcript | Present: `SessionsView.ShowTranscript` (last 150 items, plain text) | |
| Ended terminal keeps its last screen | Inlaid CLI ended keeps the screen | Present: `Core/Terminals.cs` keeps 512 KB per session; `SessionsView.ShowSelected` (`s.Screen`) | |
| Outside sessions | Sessions started in other terminals, with status | Present: `Core/Live.cs` (`IsExternal`), read-only transcript in `SessionsView` | |
| End an outside session | Ends it, checking the pid wasn't reused | Present: `Live.EndOutside(pid, procStart)` | |
| Continue here | Ends it there, resumes in Claude Deck | Present: `SessionsView.ContinueHere` | |
| Show outside sessions (toggle) | Preference | Present: `PreferencesView` `showExternal` | |
| Rename (F2, double-click) | Rename in place; History follows | Partial: F2 and the menu rename in place (`BeginRename`), History follows (`HistoryFolders.SetTitle`); no double-click | Low |
| Tag color | Fly-out of colors per session | Present: `SessionsView.SetTag`, header tag chip, `Deck.TagItems` | |
| Ctrl+W end with Undo | Ends (asks if Claude is mid-task), Undo toast; removes an ended one | Present: `SessionsView.EndOrRemoveSelected`, toast with *Resume* | |
| Move between sessions | Arrows, Enter, Ctrl+Tab / Ctrl+Shift+Tab | Present: `SessionsView.OnListKey`, `SelectNext` | |
| Sort | (not in browser) | Native extra: `SessionsView` sort menu | |

## Session header and controls

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Status above the title | Status, time | Present: `SessionsView` `StatusLine` (adds what it waits for) | |
| Running subagents badge | "2 subagents" badge, opens the panel | Missing | High: the TUI only shows them while you look at that session |
| Folder: copy, open in Explorer | Copy and ↗ buttons | Present: Folder fact copies (`ShowFacts`), *Open folder* button | |
| Session ID: copy | Copy button | Present: ID fact copies the full id; *Copy session ID*, *Copy resume command* in the menu | |
| Prompt count | In the header | Present: *Prompts* fact | |
| Context meter | "120k / 1M, 12%", needle shows what the last turn added | Partial: *Context* fact is a token count only, no window size or percentage (`ShowFacts`) | High: the one number that predicts auto-compact |
| Compact button | Beside the context meter, asks first | N/A in a TUI: `/compact` | Medium: a button that types `/compact` into an idle session |
| Current cost | For the current conversation | Present: *Cost* fact (`CostUSD`) | |
| Current total tokens, hover for input/output/cache | Subagents included | Partial: *Tokens* fact shows the total only, no breakdown (`ShowFacts`) | Medium |
| Model shown | Menu showing the model it runs with | Partial: *Model* fact, read-only | Low (the TUI's `/model` changes it) |
| Hide details / Show details | Folds the instrument row away, one setting | Present: More menu, `UiState.DetailsHidden` | |
| End session | Button | Present: `EndButton` | |
| Session menu: Rename, Tag color, Changes, Copy resume command | ▾ menu | Present: `FillMenu` | |
| Session menu: Continue in terminal / Continue in Windows Terminal | Moves the conversation to a Windows Terminal tab | Missing | Medium (see Terminal row) |
| Session menu: Continue as a chat / Continue here (between chat and CLI) | Switch interface, same conversation | N/A in a TUI: there is one interface now | Low |
| Session menu: Subagents | Opens the subagents panel | Missing | High (see Subagents) |
| Session menu: Config… | Claude Code's `/config` options with values, changed via `/config key=value` | N/A in a TUI: `/config` | Low |
| Session menu: Go back to an earlier message… | Rewind, optionally restoring files | N/A in a TUI: Esc Esc, `/rewind` | Low |
| Git branch | (not in browser) | Native extra: *Branch* fact | |

## Chat and conversation view

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Replies as whole messages with Markdown | Headings, lists, tables, quotes, code, links | N/A in a TUI: Claude Code renders it. Partial for ended and outside sessions: `SessionsView.ShowTranscript` and History's preview are plain text | Medium: render the transcript view |
| Working spinner with verbs and elapsed time | `public/spinner-verbs.js` | N/A in a TUI: Claude Code's spinner | Low |
| Sleep left out of working time | 1.3.1 | N/A in a TUI | Low |
| Tool calls expand to input and result | Click to expand | N/A in a TUI: Claude Code's own (expanding with Ctrl+O is training knowledge) | Low |
| Tool call icons (preference) | Off by default | N/A in a TUI | Low |
| Edits show their diff | Line numbers, as the terminal draws them | N/A in a TUI | Low |
| Thinking as a collapsed line | 1.11.0 | N/A in a TUI | Low |
| *You* / *Claude* labels | Where each side starts | N/A in a TUI. The transcript view labels them (`TranscriptLine`) | |
| Message timestamps | Time on every message, date when not today, also in History | Missing: `History.ReadTranscript` already returns `Ts` per item; neither the transcript view nor History's preview shows it | Medium |
| "Done in 12s · 45.2k tokens, 12.1k from subagents" | Per finished reply | N/A in a TUI for elapsed time; per-turn tokens not shown anywhere | Low |
| Notes when context is cleared or compacted | In the chat | N/A in a TUI | Low |
| /focus view | Prompt, one-line summary of steps, reply | N/A in a TUI: `/focus` | Low |
| /clear clears the chat (preference) | Appearance setting | N/A in a TUI | Low |
| Claude's to-do list above the reply box | When Claude Code's to-do tools are on | N/A in a TUI: Claude Code draws it | Low |
| Plan shown in full at end of plan mode | Approve with or without asking, or keep planning | N/A in a TUI: Claude Code's plan approval | Low |
| Sign-in expired help | "Run `claude auth login`", Copy command | N/A in a TUI: `/login` | Low |
| Failed chat says so with Try again | 1.7.1 | Present: *Retry* for a failed start (`SessionsView` `PrimaryButton`) | |

## Composer (reply box)

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Enter sends, Shift+Enter new line | Reply box | N/A in a TUI | Low |
| Queue while Claude works, *Queued* tag | Enter queues | N/A in a TUI: typing while Claude works queues | Low |
| Interrupt and send now | Interrupt button | N/A in a TUI: Esc | Low |
| Send now (Ctrl+Enter, Ctrl+X Ctrl+S) | Claude Code's send-now | N/A in a TUI: same keys | Low |
| ↑ / ↓ recall and take back queued messages | As in Claude Code | N/A in a TUI | Low |
| Long pastes collapse to `[Pasted text #1 +N lines]` | Over 800 characters or two line breaks | N/A in a TUI: Claude Code does it | Low |
| Large paste "on its way" note | From 6 KB in the Inlaid CLI | Missing: `TerminalPane.Paste` sends it with no note | Low |
| Paste images (Ctrl+V, Alt+V) | Into the reply box | Present: `App/Web/terminal.js` forwards Ctrl+V to Claude Code when the clipboard holds a file | |
| Drop image files on the reply box | Scaled to the API's limits | Missing: no drop handling in `terminal.js` or `TerminalPane.cs` | High |
| Drop any file: its path goes in at the cursor | Copy kept in `attachments\` | Missing | High |
| **Image** button | Pick an image | Missing | Low |
| @ file list | From Claude Code's file index | N/A in a TUI: `@` | Low |
| !command shell mode | In PowerShell, in the chat's folder | N/A in a TUI: `!` | Low |
| /btw side question | Answer above the reply box | N/A in a TUI: `/btw` | Low |
| Ctrl+R prompt history search | Claude Code's `history.jsonl` | N/A in a TUI: Ctrl+R | Low |
| Suggested next prompt, Tab takes it | In the empty box | N/A in a TUI | Low |
| Shift+Tab permission modes | Ask, accept edits, plan | N/A in a TUI: Shift+Tab | Low |
| Ctrl+B background a command or subagent, list with Stop | Above the reply box | N/A in a TUI: Ctrl+B, `/tasks` | Low |
| Esc in an empty reply box → session list | Keyboard way out | Present (as Alt+1 or F6): `MainWindow.OnShortcut`, `terminal.js` `deckKey` | |

## Slash commands

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| `/` menu anywhere in the reply box | Commands and skills, Enter/Tab fills | N/A in a TUI | Low |
| Command at start runs, later asks Claude | | N/A in a TUI | Low |
| Terminal-only commands done by Claude Deck: `/status`, `/hooks`, `/permissions`, `/memory`, `/skills`, `/diff` | Shown above the reply box, from control requests | N/A in a TUI: each command works there | Low |
| `/export` as a download, `/copy [N]` | | N/A in a TUI: `/export`, `/copy` | Low (but see Export in Misc) |
| `/plan`, `/add-dir`, `/branch`, `/fork`, `/rewind`, `/tasks`, `/resume`, `/exit`, `/help`, `/theme`, `/plugin` | Mapped to Claude Deck controls | N/A in a TUI: each command works there | Low |
| `/login`, `/logout` | Instructions | N/A in a TUI | Low |
| Other terminal-only commands offer the Inlaid CLI | `/sandbox`, `/ide`, `/terminal-setup` and the rest | N/A in a TUI: every command works | Low |

## Permission prompts and questions

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Permission card: Allow once, Claude's suggestion, Deny with a note | | N/A in a TUI: Claude Code's prompt | Low |
| Multiple-choice questions, own answer | | N/A in a TUI | Low |
| What it waits for, in the list and notification | | Present: `Live` `WaitingFor` in `SessionRow`, header, `Attention.Notify` | |

## Subagents

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Panel opens when Claude starts a subagent | Type, model, time, current step, tool calls, tokens | Missing | High: watching parallel subagents was the browser's strongest view |
| Click a subagent: everything it did, live | Instructions, every step with results, tokens (input, output, cache) | Missing | High |
| Stop a running subagent | **Stop** | N/A in a TUI: Claude Code's own controls (`/tasks`) | Low |
| Close the panel, reopen from the menu | | Missing | Medium |
| Subagent tokens counted into totals | | Present: `Core/History.cs` `RefreshSubagents`, `Core/Live.cs` (tokens "subagents included") | |

## Changes (timeline)

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Files per turn with line counts | From Claude's file checkpoints | Present: `Core/Timeline.cs`, `App/Changes/ChangesPage.xaml.cs` | |
| Diffs | Per file | Present: `Timeline.Diff`, `App/Changes/DiffView` | |
| "Changed outside Claude" marker | Changes not through edit tools | Present: `TimelineFile.Outside`, *Changed outside Claude* | |
| Restore to before this turn, listing what it will do first | | Present: `ChangesPage` (restore preview, then confirm) | |
| Undo the restore | | Partial: only restores made in this window can be undone (`ChangesPage` `undoIds` comment) | Low |
| Changes from History | | Present: History *Changes* button | |

## History

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| By folder (one per working directory) | Folders open in place | Present: `App/History/HistoryPage` *By folder* | |
| List by day | | Present: *By date* | |
| By tag color | (not in browser) | Native extra: *By tag color* | |
| Search, finds folder names too | | Present: `HistoryPage` search over titles, prompts, folders, names, IDs, branch, tag | |
| Folder filter | | Present: tree of folders with counts | |
| Drag a conversation onto a folder | Move, Claude Code's files untouched | Partial: *Move to folder...* and checked bulk moves (`HistoryPage.MoveTo`); no drag | Medium |
| Move to any folder on the PC | Folder picker | Present: `MoveTo` with Windows' `FolderPicker` | |
| Moved conversation says where it came from, put it back | | Present: "moved from", *Put back* | |
| Name History's folders (F2, pencil) | | Present: `OnGroupRename` (*Rename*); F2 on a folder not found | Low |
| Reorganize: bubble map, zoom, pan, Fit, Spacing | 1.22.0 | Missing (deliberately replaced by checkboxes, CHANGELOG 1.25.0) | Low |
| Reorganize: Show empty folders, browse every folder on the PC | | Missing | Low |
| Reorganize: Add subfolder | Makes a folder on disk | Missing | Low |
| Reorganize: Delete a folder to the Recycle Bin | With refusals for system and in-use folders | Missing | Low |
| Pick several conversations and act together | Reorganize's pick and Move / Delete | Present: checkboxes, bulk move, tag, delete, put back (`HistoryPage`) | |
| Resizable list | Drag, double-click to reset | Present: `HistoryPage` `Splitter` (width not kept) | |
| Preview a conversation | | Present (plain text, no timestamps): `HistoryPage` preview | Medium (Markdown, times) |
| Resume here | | Present: `HistoryPage.Start(fork: false)` | |
| Resume in terminal (Windows Terminal tab) | | Missing | Medium |
| Fork a copy, named "(fork)" | | Present: `Start(fork: true)` | |
| Delete to trash with Undo; open conversations refused | 30-day trash | Present: `Core/Trash.cs`, `HistoryPage.Delete` | |
| Renamed sessions listed under that name; resumed with it | | Present: `HistoryFolders.SetTitle`, `Start` passes the name | |
| Sort by prompts or cost, Rescan, linked PR | (not in browser) | Native extras | |

## New session dialog

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Chat interface: native or Inlaid CLI | | N/A in a TUI: one interface | Low |
| Folder: browse, pinned, recent | In-app folder picker with New folder | Present: `App/Sessions/NewSessionDialog.cs` (Windows picker, pin toggle, pinned and recent chips) | |
| Name | | Present | |
| Tag color | | Present | |
| New or continue the latest | | Present: *Start with* | |
| Model menu with a flyout per family (latest, 1M, Opus for planning, specific versions, other ID) | | Partial: aliases from `Launch.ModelAliases`, then versions from `Models`, editable for any ID; no per-family flyouts or names | Low |
| Effort, permission mode | | Present | |
| Git worktree (with name) | | Present | |
| Extra folders, extra arguments | | Present | |
| First prompt | | Present | |
| Shows the exact `claude` command, Copy | | Present: `preview`, *Copy* | |
| Presets: save, apply | | Present: `SavePreset`, `ApplyPreset` | |
| Billing guard refuses with a reason | | Present: `NewSessionDialog.OnStart` shows the `UserError` | |
| Ctrl+Shift+N quick start in the default folder | | Present: `SessionsView.QuickStart` | |

## Models, effort and permission mode (in a running session)

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Model menu in the header | Takes effect from Claude's next step | N/A in a TUI: `/model` | Low |
| Effort menu | | N/A in a TUI: `/effort` | Low |
| Permission mode menu (Claude Code's own names) | | N/A in a TUI: Shift+Tab | Low |
| Fast mode, gated by *Allow API billing* | Billed as extra usage | N/A in a TUI: `/fast`. The gate is lost: nothing stops `/fast` in a session (see Billing guard) | Medium |
| Ultracode | Per chat | N/A in a TUI: `/effort ultracode` (per CHANGELOG 1.22.0) | Low |
| Model list read from Claude Code once per version | Startup handshake, no prompt | Present: `Core/Models.cs` `Probe`, `ClaudeWatch.RefreshModels` | |

## Plugins

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Installed plugins with on/off checkbox | Header *Plugins* menu | N/A in a TUI: `/plugin`. `Core/Plugins.cs` has `List` and `SetEnabled`, unused by the window | Medium |
| Marketplace list by category, search, **Install** | Hover card with description, installs | N/A in a TUI: `/plugin`. `Plugins.Install` exists, unused | Medium |
| Command-based installs shown before running | | N/A in a TUI | Low |
| Prompt-cache warning when a plugin adds tools mid-conversation | | N/A in a TUI | Low |
| Plugin marketplaces: list, add, update, update all, remove | Settings tab | Present: `App/Settings/SettingsExtensions.cs` | |

## MCP servers

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Per-session status count in the header | "3 of 4 connected" | N/A in a TUI: `/mcp` | Low |
| Each server's status, tools, version, where it's set up | | N/A in a TUI: `/mcp` | Low |
| Turn a server on or off for the folder; Reconnect; Sign in | | N/A in a TUI: `/mcp` | Low |
| Settings: list configured servers, add (command or HTTP/SSE), remove via `claude mcp` | Values never shown | Present: `Core/McpConfig.cs`, `App/Settings/McpServerDialog.cs`, `SettingsExtensions.cs` | |

## Claude Code settings editor

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| User, project, project-local `settings.json` | | Present: `App/Settings/SettingsPage.xaml.cs` scopes | |
| User and project `CLAUDE.md` | | Present | |
| A form for every setting (SchemaStore schema) | | Present: `Core/SettingsSchema.cs`, *All settings* tab (plus Common, Permissions, Environment) | |
| Raw JSON | | Present: *Raw JSON* tab | |
| Backup before save; refuse if changed on disk; keep BOM, line endings, symlinks | | Present: `Core/SettingsFiles.cs`, conflict bar | |
| Ctrl+S saves; asks before leaving unsaved | | Present: `MainWindow.OnShortcut`, `ShowAsync` | |
| Restore a backup | (not in browser) | Native extra: *Backups* | |

## Plan usage, cost and tokens

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Session and weekly limits on the top bar, click for all with reset times | Same numbers as `/usage` | Present: `App/Instruments.cs` `UsageMeter` | |
| Most tokens this week: top 10 since the weekly reset, subagents included | | Partial: top 5 over the last 7 days in the usage popover (`UsageMeter.Fill`); not since the plan's reset | Medium |
| Most tokens: **Show all** with a filter | | Missing | Medium |
| Most tokens in the palette | Ctrl+K command | Missing | Low |
| Per-session cost and tokens | Header | Present (see header rows) | |

## Notifications and taskbar

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Notification when a session needs you / finishes | Optional chime | Present: `App/Attention.cs` (`notifyOnWaiting`, `notifyOnFinished`, `notifySound`) | |
| Click a notification to open the session | | Present: `Attention.Opened` | |
| Mascot sweats while working, amber dot when waiting | Taskbar icon | Present: `Attention.Show`, `MascotIcons.cs`, title bar too | |
| Taskbar flash when one needs you | (not in browser) | Native extra: `Attention.Flash` | |
| "(N) Claude Deck" window title | | Present: `MainWindow` `CountsChanged` | |

## Search and palette

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Ctrl+K: sessions, conversations, commands | | Present: `App/Palette.cs`, `MainWindow.PaletteEntries` | |
| Commands: New session, History, Settings, Preferences, shortcuts, tour | | Present, plus rename, end, open folder, lamps-only | |

## Keyboard shortcuts

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| ? lists every key | | Present: `ShortcutsDialog` | |
| Ctrl+Shift+N, F2, Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+K, Alt+1 to Alt+4 (also from inside the terminal) | | Present: `MainWindow.AddKey`, `terminal.js` `deckKey` | |
| Ctrl+W, Ctrl+B, Ctrl+S, /, arrows, Enter | | Present | |
| Ctrl+Shift+C / Ctrl+Shift+V in the terminal | Shift+drag selection | Present: `terminal.js` | |
| Drag to copy through Claude Code (OSC 52) | 1.20.0 fix | Present: `terminal.js` OSC 52 handler and mouse-mode fix | |
| Up/Down in empty reply, Ctrl+Enter, Esc in empty reply | | N/A in a TUI (see Composer) | Low |

## Themes, fonts and appearance

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Themes | 15: Match Windows, Dark, Light, Claude, Midnight, Graphite, Nord, Dracula, Forest, Ocean, Solarized Dark, High Contrast, Sepia, Solarized Light, Rose | Partial: 6 (Match Windows, Light, Dark, High contrast, Warm paper, Claude) in `App/Themes.cs`; others shown as the nearest | Low |
| Text, label and code fonts from Windows' own fonts | | Present: `PreferencesView` (*Text*, *Heading*, *Code font*) | |
| Terminal follows theme and code font | | Present: `SessionsView.ApplyLook` | |
| Animate the mascot | (not in browser) | Native extra | |

## Preferences

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Claude Code program path | | Present: `PreferencesView` *Program* | |
| Default folder; pinned folders; presets (manage) | | Present | |
| New sessions: Chat interface (`runHereAs`) | | N/A in a TUI | Low |
| Windows Terminal: shared window or one per session, profile | `windowMode`, `wtProfile` | Missing (no Windows Terminal tabs) | Low |
| Notifications, sound | | Present, plus *Send a test* | |
| Appearance: tool call icons, /clear clears chat | | N/A in a TUI | Low |
| Ended sessions: days | | Present | |
| Billing: Allow API billing, warns before on | | Present | |
| Data folder: Open | | Present, plus *Copy path* | |
| Version, link to release notes | | Partial: version shown, no release-notes link | Low |
| Restart server, Stop server, stop when closed | | N/A: no server | Low |
| Taskbar app: install the Edge app, Start with Windows, fix the sign-in task's priority | | Present as *Start with Windows* (Run key); the rest N/A (no Edge app, no task) | |

## Updates (Claude Deck and Claude Code)

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Update check as the window opens, quiet unless newer | Clean `main` copy only | Present: `MainWindow.Upkeep.cs` `CheckForUpdates`, `Core/Update.cs` | |
| Check for updates by hand, says why it failed | | Present: Preferences → About | |
| Offer to install a missing Git (and GitHub CLI) with winget | | Present: `Update.Prerequisite`, `InstallTool` | |
| Manual-update command with Copy command when it can't update | | Partial: says to run the script, no copy button | Low |
| Release manifest verify | `tools/release-manifest.js` | Present: same tool | |
| Claude Code version, notices a change within a minute | | Present: `ClaudeWatch.Detect` | |
| Newer Claude Code from npm every 6 hours, **Update now** | Skipped when updates or non-essential traffic are off | Present: `ClaudeWatch.CheckLatest`, banner | |
| `claude update` with 3 tries, says why it failed | Countdown note while it runs | Present: `Core/ClaudeProgram.cs` (`Attempts = 3`), `ClaudeWatch.Update`; no seconds countdown | Low |
| Shows whether Claude Code updates itself | | Present: `PreferenceRows` | |

## Billing guard

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Refuses sessions that would bill an API or cloud account | Env, stored env, managed settings and registry policy, user and project settings, `--settings` | Present: `Core/Billing.cs`, `Launch.Preflight` | |
| Red banner saying what it found | | Present: `MainWindow.CheckBilling` `BillingBar` | |
| Allow API billing, off by default, asks again | | Present: `PreferencesView` | |
| Fast mode needs Allow API billing | Extra usage on top of the plan | Missing: `/fast` in the TUI isn't gated | Medium |

## Tour and onboarding

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| First-run guided tour, again from Preferences or Ctrl+K | Lights up each part | Present: `App/Tour.cs` (6 steps) | |
| Installer offers missing prerequisites and signs Claude Code in | | Present: `Start-ClaudeDeckApp.ps1 -Install` (README) | |

## Terminal and Windows Terminal integration

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Claude Code's TUI in the window | Inlaid CLI over `conhost --headless`, xterm.js | Present: `Core/PseudoConsole.cs` (ConPTY), `App/TerminalPane.cs`, `App/Web/terminal.js` | |
| Window keeps a few keys, the rest go to Claude Code | | Present: `terminal.js` `deckKey` | |
| Continue in a Windows Terminal tab / Resume in terminal | One tab per session in a shared window | Missing. Needs `wt.exe`, which the "one program of its own" rule doesn't list (ask first) | Medium |
| Open terminal brings the tab forward; tab status tracked | | Missing | Low |
| Per-session windows, WT profile | | Missing | Low |

## Misc

| Feature | Browser version | Native app | Port value |
|---|---|---|---|
| Log file in the data folder | `logs\claude-deck.log`, 4 files | Present: `Log.Write` (README) | |
| Data files keep their shapes | | Present (docs/NATIVE-APP.md) | |
| One instance per data folder | | Present: `App/Program.cs` | |
| Export a conversation to a file | `/export` in a chat | N/A in a TUI for a running session. Missing for ended and History conversations | Medium |
| Installable app with taskbar pin | Edge PWA | N/A: a real program | |
| Local server on 127.0.0.1 with a token | | N/A: no server | |

## Counts

| Status | Rows |
|---|---|
| Present | 108 |
| Partial | 12 |
| Missing | 24 |
| N/A in a TUI | 59 |
| N/A, no server or Edge app (restart server, Edge app install, local server) | 3 |
| **Total browser features** | **206** |

Seven rows marked "Native extra" (features the browser version never had) aren't counted.

## Best candidates to bring over

Ordered by value for the effort. "Type into the terminal" means `TerminalManager.Write(id, text)`
(`Core/Terminals.cs`), used only when the session is idle at its prompt (`Status` from
`sessions/<pid>.json`), so it never mixes with what the person is typing.

1. **Subagents panel** (Missing, High). A side panel beside the terminal, fed from the subagent
   transcripts `HistoryIndex.RefreshSubagents` already reads: each subagent's type, model, current
   step, tool calls, tokens and elapsed time, click for its steps. A "N subagents" badge in the
   header and on the row. Record the subagent transcript layout in CLAUDE-CODE-INTERNALS.md first.
2. **Drop files and images on the terminal** (Missing, High). A drop handler in `terminal.js`
   (WebView2 gives the file), the window copies it under `attachments\<session>\` and types its
   quoted path into the terminal, as dropping a file into Claude Code's terminal does.
3. **Plugins page in Claude Code settings** (N/A in a TUI, Medium, cheap). `Core/Plugins.cs` already
   has `List`, `SetEnabled` and `Install`. A page beside *Plugin marketplaces*: installed plugins
   with on/off, the marketplaces' plugins by category with search and **Install**, command
   installs shown first. Works for every session at once, which `/plugin` in one session doesn't
   make obvious.
4. **Context meter with percentage, and Compact** (Partial, High). Show "120k / 1M, 12%" in the
   facts row (window size from the model ID, `[1m]` or the model list), amber near auto-compact;
   a **Compact** button types `/compact` into an idle session.
5. **Session actions that type a slash command** (N/A in a TUI, Medium). A header menu with
   *Model…*, *Effort…*, *Compact*, *Config*, *MCP servers*, *Plugins*, *Rewind*, *Export*, *Copy
   last reply*, each typing the command into an idle session and focusing the terminal. Brings
   back the browser's discoverable controls without drawing Claude Code's own UI.
6. **Transcript reader with Markdown and times** (Partial, Medium). The ended/outside session view
   and History's preview render Markdown (headings, lists, tables, code), collapse tool calls, and
   show each message's time (`TranscriptItem.Ts` is already read).
7. **Most tokens this week, in full** (Partial, Medium). Count from the plan's weekly reset (the
   usage reply's weekly `ResetsAt`) instead of 7 days, top 10 in the popover, **Show all** with a
   filter, and a palette command.
8. **Token breakdown** (Partial, Medium). Hover the *Tokens* fact for input, output, cache read and
   write, and the subagents' share; `Tokens` in `Core/History.cs` already holds them.
9. **Fast mode billing gate** (Missing, Medium). The window can't stop `/fast` inside the TUI. It
   could notice fast mode from what Claude Code records (to be verified and recorded in
   CLAUDE-CODE-INTERNALS.md) and show the billing banner, or start sessions with fast mode turned
   off unless *Allow API billing* is on, if Claude Code has a setting for it (unverified).
10. **Export a conversation from History** (Missing, Medium). *Export* in History's More menu
    writes the transcript as Markdown or text to a file the person picks, for ended conversations
    that have no TUI to run `/export` in.
11. **Drag conversations onto folders in History** (Partial, Medium). Drag rows in *By folder*
    onto a folder header to move them, alongside *Move to folder...*.
12. **Continue in Windows Terminal** (Missing, Medium). *Continue in Windows Terminal* and History's
    *Resume in terminal* end the in-window session and run `wt.exe` with the resume command. Needs
    the owner's approval to add `wt.exe` to the programs Claude Deck starts.
13. **Large paste note** (Missing, Low). From 6 KB, a passing notice in `TerminalPane.Paste` saying
    how long the console takes (about 10 KB a second).

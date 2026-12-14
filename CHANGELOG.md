# Changelog

What changed in each version of Claude Deck. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow
[semantic versioning](https://semver.org/): MAJOR for breaking changes, MINOR for new features,
PATCH for fixes. Each version's section becomes the notes of its GitHub release (see
[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md#versioning-and-releases)).

## [2.7.0] - 2026-12-11

### Added
- **A Windows installer (MSI)**, built with WiX 5.0.2 from `installer/`. It installs the
  self-contained build under `%LOCALAPPDATA%\Programs\Claude Deck` for the current user with no
  administrator prompt (a per-machine install under Program Files is `msiexec /i <msi> ALLUSERS=1`
  from an elevated prompt), adds a Start menu shortcut named *Claude Deck* and an optional desktop
  shortcut (`DESKTOPSHORTCUT=1`), lists itself in Settings > Apps with the publisher *Bastionpoint
  Technology*, upgrades an older install in place, and refuses to replace a newer one with a clear
  message. Uninstalling leaves the data folder alone. A PC without the WebView2 Evergreen Runtime
  gets a message with the download link. Building from source stays supported.
- **`tools/Build-Installer.ps1`** builds the program and the MSI for a release. It pauses twice so
  the files can be signed by hand (first Claude Deck's own binaries, then the MSI), checks every
  signature with `Get-AuthenticodeSignature` (valid and timestamped) before it goes on, and ends by
  printing the file's SHA-256 and the `gh release upload` command. `-SkipSigning` builds an
  `...-unsigned.msi` for testing. It signs and uploads nothing.
- **Installed copies check GitHub's latest release.** A copy installed from the MSI (it has
  `installed-from-msi.txt` beside the program) compares its version with the newest published
  release, as the window opens and on *Check for updates*. When one is newer and has its
  `ClaudeDeck-X.Y.Z-x64.msi` attached, the bar says *Claude Deck X is available* with an **Open
  release page** button that opens the release in the browser.
  Nothing is downloaded or installed by the program. One public request, no token.
- `tools/smoke-app.ps1 -Program <ClaudeDeck.exe>` runs any built copy (the installer's program
  folder, for one) against the throwaway data folder.

## [2.6.0] - 2026-12-11

### Added
- **First-time setup from one command.** On a PC with no copy of Claude Deck, one line of
  PowerShell (in the README's Install section and at the end of every release's notes) downloads
  `Start-ClaudeDeckApp.ps1`, which asks which folder to use, downloads Claude Deck there with Git
  and installs it. In a copy that has never been built, running the script with no switches does
  the full setup, the same as `-Install`. `-InstallTo <folder>` skips the folder question.
- **Dependencies are checked and offered.** The installer checks for Git, the .NET 8 SDK, the
  Microsoft Edge WebView2 Runtime (new) and Claude Code, and offers to install a missing one:
  Git, .NET and WebView2 with winget (when winget is missing, it says how to get "App
  Installer"), Claude Code with its official installer. Each offer is a yes/no question that
  defaults to No; `-Yes` answers Yes to all of them, for setup without anyone at the keyboard.
  Building again after a source change offers a missing .NET SDK the same way. With `-Yes`, a
  Claude Code that is not signed in is left for you to sign in later (its sign-in needs a browser).
- **A failed update stays visible.** If the rebuild after "Update and restart" fails, the window
  stays open with the reason, and it is saved in `%LOCALAPPDATA%\ClaudeDeck\update-error.log`.
- **A copy that was never built does not repoint your shortcuts.** When a **Claude Deck** shortcut
  already starts another copy, running the script in a new copy builds and starts that copy and
  says to run `-Install` to switch the shortcuts to it.

### Changed
- **One script.** `Start-ClaudeDeckApp.ps1` does everything; its switches and what "Update and
  restart" runs are unchanged, and `-Update` still never asks a question. `-Install` and
  `-Uninstall` now also clear what the retired browser version left on a PC (a running server, its
  "Start Claude Deck" shortcuts and its "Claude Deck" sign-in task), saying nothing when there is
  nothing to clear.
- **Release notes end with an "Install or update" section** holding the install command and how an
  existing copy updates.

### Removed
- **`Start-ClaudeDeck.ps1`**, the script that moved a PC from the browser version to the app. A PC
  still on the browser version keeps working data (the app reads the same data folder), but the
  browser version's "Start Claude Deck" shortcuts and its "Claude Deck" sign-in task ran that
  script and stop working: run the install command once, and the installer removes them.

## [2.5.1] - 2026-12-11

### Fixed
- **The trash can on an idle session row** ends the session and moves it to *Ended*, where its
  trash can removes it from the list. Closing a session takes two steps, by design (before, one
  click ended and removed an idle session). **Delete** on the selected row follows the same two
  steps. Conversations stay in History.

## [2.5.0] - 2026-12-11

### Added
- **End idle sessions after a while** (Preferences, Sessions list): an idle session that Claude
  Deck started ends itself after the time you choose (5 minutes to 7 days, 60 by default) and
  moves to *Ended*, where it can be resumed and later leaves the list with the clear-ended
  setting. Sessions that are working or need you are left alone, and so is an idle session that
  still has a background subagent or shell command running. Idle time counts awake time: after
  the PC sleeps, or when you turn the setting on, it counts from that moment. **Compact the
  conversation first** types `/compact`, waits for it to finish, then ends the session; the idle
  time and this option sit together under the toggle. A time of 1 hour or more shows a caution
  (*Compacting will miss the prompt cache*), because the prompt cache expires after 1 hour of
  inactivity and compacting after it uses more tokens; the option's description suggests 55
  minutes or less. The session's header says why it ended.
- **A trash can on Ended and Idle session rows**, on the row under the pointer, the selected row
  and the row with keyboard focus (also the Delete key, listed in the shortcuts dialog). On an
  ended row it removes the session from the list; on an idle row it ends the session and removes
  it, with a toast to **Resume** it. Either is one click. Conversations stay in History.
  A long folder and branch line on a row trims before the trash can.
- **Preferences > Shortcuts** has two buttons. **Add desktop shortcut** puts a Claude Deck shortcut on
  your desktop (same target, icon and description as the installer's Start menu one; a second press
  says it is already there, and a shortcut that points at another copy or at a folder that is gone
  is reported, with **Replace it** offered for the gone one). **Pin to taskbar** asks Windows to pin Claude Deck through its supported
  taskbar API, and Windows shows its own confirmation. Where Windows does not offer the request, a
  dialog gives the two manual steps.
- **Shift+Enter adds a line break** to a session's prompt, with nothing to set up. It sends a line
  feed, which Claude Code takes as a new line in any terminal (Ctrl+J). It's in the shortcuts
  list (?) and the README.

### Fixed
- **Ctrl+V pastes text into a session.** The terminal turned Ctrl+V into a control character Claude
  Code ignores on Windows, so only Alt+V (Claude Code's image paste) did anything. Ctrl+V now pastes
  the clipboard's text; an image on the clipboard is attached through Claude Code's own Alt+V.
  Ctrl+Shift+V keeps working.

### Changed
- **Preferences and the card pages of Claude Code settings stop at 1,120 px and stay left-aligned**
  on a wide window (Common, All settings, Permissions, Environment and Plugins). Setting, plugin
  and Preferences row descriptions wrap at 760 px. Tables and editors (Plugin marketplaces, MCP servers,
  Raw JSON, CLAUDE.md) keep the full width.

## [2.4.0] - 2026-12-11

### Added
- **A formatted conversation reader**, in History's preview and for ended and outside sessions:
  Markdown, a time on each turn, tool calls as rows that open to show their input, code blocks
  with **Copy**, and find (Ctrl+F while reading).
- **Export...** in History, in a session's **More** menu and in the right-click menus: saves the
  whole conversation as Markdown or plain text and offers **Open folder**.
- **Copy last reply** and **Rewind...** in a session's **More** menu and right-click menu.
  **Rewind...** types `/rewind` into an idle session.
- **Redraw screen** in **More** for a running session, to fill in a screen with missing lines.
- **Drop files or images onto a session's terminal.** Each is copied into Claude Deck's
  attachments folder for that session (40 MB limit per file) and its quoted path is typed into
  the prompt for you to review before sending.
- **A subagents inspector.** An "N subagents" pill in the session's facts opens a read-only pane
  beside the terminal (a dialog in a narrow window): each subagent's status, description, type,
  tokens and time, and its last messages.
- **A context meter** in the session's facts (used, window and percent, with a bar), and a
  **Compact** button from 70% while the session is idle. It asks first, then types `/compact`.
- **A token breakdown**: click **Tokens** for input, output, cache read, cache write and
  subagents. History's preview shows the same **Tokens** fact with its breakdown.
- **Compact** and **Subagents** in a session's **More** menu, so both stay reachable when the
  details are hidden or the context window size is unknown.
- **A Plugins page** in Claude Code settings: turn installed plugins on and off, browse your
  marketplaces by category and search, and install with the command shown first.
- **Most tokens this week, in full**: counted from your plan's weekly reset, the top 10 with
  their folders, **Show all** with search and a folder filter, and an entry in Ctrl+K.
- **Drag conversations onto a folder heading** in History's Folders view; checked conversations
  move together, with Undo.

### Changed
- **History remembers the width of its list.**

## [2.3.1] - 2026-12-11

### Fixed
- **The session header fits the window.** A long title trims with an ellipsis, the buttons move
  into More one at a time, and More stays visible at every width (as an icon when space is
  tight). Short status text such as "Idle · 1h" stays visible, and the rename box fits a narrow
  header.
- **The window has a minimum size** that follows the display scale, and the session list narrows
  before the session pane gets too small to show its header.
- **Preferences and Claude Code settings use the window's full width** in place of a fixed
  column on the left.
- **A session shown again after heavy output is drawn whole.** Claude Deck keeps the last part of
  a session's output; when the part that drew the prompt box's lines and the footer has been
  dropped, the screen is redrawn and the terminal's modes (alternate screen, paste, focus and
  mouse reports, cursor) are restored. Each redraw is written to the log file.

## [2.3.0] - 2026-12-10

### Added
- **A tag chip in History's preview**, as in a session's header: see a conversation's tag while
  reading it, and change it there.
- **History's views are labelled** (Folders, Date, Tags) as well as drawn as icons.
- **A preview in the tag dialog**, so a color that's hard to see shows before you save it; the New
  tag flyout in the New session dialog gains Cancel, starts in the name box, and creates on Enter.

### Changed
- **The session header gives up its buttons one at a time** as the window narrows (Open folder,
  then Changes, then End session), and More lists only the ones hidden.
- **Why the Claude Code items in More are off now shows in the menu** ("Claude Code: Resume the
  session first."); Windows shows no tooltip on a disabled menu item. Model shows the session's
  model, with the aliases and the specific versions in separate groups.
- **Tags are squares, not dots**, everywhere, so they're never mistaken for a status lamp; the
  tag chip has square corners to match.
- **Claude Code settings has one search box**: in **All settings** the header box filters the
  settings as you type (with **Clear filter**), and it can go to Common and Raw JSON too.
- **Preferences' search sits beside the page title**, and finds the Claude Code program's path; an
  empty search offers **Clear search**. "New tag..." is a plain button.
- **Errors that suggest a command show as errors**, with the command in a framed box; "Updated to
  X" offers its rebuild command to copy.
- The waiting dot on the mascot is the waiting lamp's amber. Search boxes name both keys
  (Ctrl+F or /).

### Fixed
- **Hovering anywhere in the window, the terminal too, showed a "Ctrl+S" tooltip.**
- History's tag colors follow Windows switching between light and dark under Match Windows.

## [2.2.1] - 2026-12-10

### Fixed
- **The taskbar button shows the mascot again.** It changed once or twice and then stayed put,
  pinned or not, while the title bar's mascot kept sweating: once the window had its icon, Windows
  ignored the way Claude Deck changed the taskbar's. It now sweats from side to side every second
  while a session works and shows the amber dot when one needs you. Each picture is loaded once
  and reused, so a long working day costs nothing extra (measured: GDI and USER objects stay flat;
  the first attempt at this fix used about 3 more every second).

## [2.2.0] - 2026-12-10

### Added
- **Claude Code's controls in the session's More menu:** **Model** and **Effort** set the model or
  effort level with one pick (`/model`, `/effort`), and **Plugins...**, **MCP servers...** and
  **Config...** open Claude Code's own screens. They type the command into the session's Claude
  Code, so they're offered while it's idle; a draft you had started is cleared first and comes back
  with **Up**.
- **Copy command** on update errors that suggest a command (for example a copy on another branch
  than main): the command shows on its own line, and the message stays until you close it.
- `docs/BROWSER-FEATURES.md`: every feature the browser version had, and where the app stands on
  each, for choosing what to bring over next.

### Changed
- **One More menu.** The session header no longer shows a second "..." menu beside More; in a
  narrow window its buttons move into More itself.

## [2.1.0] - 2026-12-10

### Added
- **Your own tags.** The seven built-in tags can be renamed, recolored with a color picker, reset
  or deleted, and you can add as many of your own as you like (up to 50): in the new **Preferences
  → Tags** section, or with **New tag...** at the end of every tag menu (the session's tag, its
  right-click menu, History's menus, and the New session dialog). Each tag has one color, used in
  light and dark themes; the built-in ones keep their tuned pair until you change their color.
  Deleting a tag leaves the sessions and conversations that had it untagged, and **No tag** is now
  a choice everywhere a tag is.
- **Search in Claude Code settings.** A **Search settings** box in the page's header suggests
  matching settings and pages as you type; choosing a setting opens **All settings** filtered to
  it, and choosing a page (MCP servers, CLAUDE.md, Permissions...) goes there.
- **Search in Preferences.** A **Search preferences** box shows only the rows that match, section
  by section.
- **/** or **Ctrl+F** goes to the current page's search box in Settings and Preferences.

### Changed
- A session started without choosing a tag (Ctrl+Shift+N) is untagged, rather than Slate.

## [2.0.2] - 2026-12-10

### Fixed
- **The mascot sweats from side to side again on PCs with Windows' animation effects off.** It held
  still there, on purpose, which read as broken. **Preferences → Appearance → Animate the mascot**
  (on by default) now decides, and the drops change sides every second instead of twice a second.

## [2.0.1] - 2026-12-10

### Changed
- **Hide details is in the session's More menu.** It was a button of its own beside More, and in
  a narrower window it fell into a second "..." menu next to More.

## [2.0.0] - 2026-12-10

### Removed
- **The browser version.** Claude Deck is now the Windows program alone (see **Install** in the
  README): the Node server, the Edge page with its in-app chats and tracked Windows Terminal tabs,
  and their tests, sandbox and nightly Claude Code compatibility check are gone. Their code stays in
  git history at `v1.25.0`.

### Changed
- **`Start-ClaudeDeck.ps1` moves a PC from the browser version to the app.** The browser
  version's shortcuts and sign-in task run it, so using either after this update does it for you:
  it stops the browser version if it's still running, removes its **Start Claude Deck** shortcuts
  and its **Claude Deck** sign-in task, and opens a window that installs the app with
  `Start-ClaudeDeckApp.ps1 -Install`. Your data folder carries over.

## [1.25.0] - 2026-12-08

### Added
- **Claude Deck as a native Windows program.** A C# rewrite with a WinUI 3 window, in which every
  session is Claude Code's own terminal interface, so sessions work as they do in any terminal and
  gain Claude Code's new features as it updates. Around the terminal the window keeps the session
  list by lane with its status lamps (right-click a session for its actions: resume or end,
  remove, changes, open folder, rename, tag color, copy), sessions started in other terminals (listed, read as a
  transcript, ended or continued in the window), Windows notifications, the mascot on the taskbar
  button and in the title bar (it sweats while a session works and gets an amber dot when one needs
  you), History (by folder, by date or by tag color; search; check conversations to move, tag or
  delete them together, with Undo; resume, fork; right-click a conversation for its actions; a
  folder filter that opens as a tree of the folders holding conversations, from your default
  folder down, each with its count, which lists its conversations' titles on hover), the
  change timeline (diffs, restore, undo), the
  Claude Code settings editor (settings files, CLAUDE.md, plugin marketplaces, MCP servers), plan
  usage (the 5-hour limit at a glance, the weekly limits a click away), Ctrl+K search, a guided
  tour, and Preferences with six themes and three font choices. Install it with `Start-ClaudeDeckApp.ps1 -Install`
  (run without switches, the script builds it again first when its source changed); see
  **The native app** in the README. It reads the same data folder as the browser version, which
  stays as it is: use one or the other at a time.
- **The native app is built on your own PC**, into `app\` beside the source. On a managed PC, keep
  the folder under a location your organization's Defender policy excludes from the rule that
  blocks programs Windows has not seen before; the installer says so when Windows refuses to start
  the program.

### Changed
- In the native app, sessions run only inside the window: it has no in-app chat with its own reply
  box and no tracked Windows Terminal tabs. Claude Code's interface does what the chat's controls
  did (model, effort, permission mode, plugins, MCP servers, slash commands, rewind).
- The native app offers six themes (Match Windows, Light, Dark, High contrast, Warm paper, Claude).
  A theme saved by the browser version that it lacks shows as Light or Dark, whichever is nearer.
- In the native app, a conversation keeps its session's tag color in History, where it can also be
  tagged, and a session resumed from History starts with that tag. The browser version's
  Reorganize map is replaced by checkboxes in History's lists.

## [1.24.0] - 2026-12-07

### Added
- **Ended sessions clear themselves from the Sessions list.** A session that has been ended for 14
  days leaves the list, as **Clear all** would remove it (an ended Windows Terminal tab is closed);
  its conversation stays in History. Set the number of days (1 to 365), or turn it off, under
  **Claude Deck Preferences → Dashboard → Ended sessions**. The days count from when the session
  ended. One that ended before this version counts from when its conversation was last active.

### Fixed
- **A conversation resumed from History keeps its name.** History listed a conversation under the
  name its session was given in Claude Deck, but resuming it started a session with no name, which
  showed Claude Code's own title for it (often the first prompt). The session now starts under the
  name History shows, and a fork is named after it with "(fork)". **Continue here** on a session
  started outside Claude Deck, and **Most tokens this week**, use that name too.
- **Desktop notifications carry Claude Deck's current icon.** They named no icon, so Edge showed
  the one it saved when Claude Deck was installed as an app, which could be an older one.

## [1.23.2] - 2026-12-04

### Fixed
- **Update Claude Code shows that it's working.** An update takes from a few seconds to a minute,
  and the only sign of it was a note that left after four seconds. A note now stays up for as long
  as the update runs, counting the seconds, and says when npm was slow and Claude Deck is trying
  again (try 2 of 3). **Update Claude Code now** in Claude Deck Preferences reads *Updating…*
  meanwhile, in every open window.
- **Asking for the update twice runs it once.** A second click while an update was running started
  a second `claude update`, which failed (*spawn UNKNOWN*) because the first was replacing Claude
  Code's program at that moment, and showed an error although the update went through. A request
  made during an update now waits for that update and gets its result.

## [1.23.1] - 2026-11-20

### Fixed
- **Update Claude Code works with Claude Code 2.1.328.** Claude Code gives npm 5 seconds to name the
  newest version, and Claude Deck tries again when that's what failed. Claude Code 2.1.328 words
  that failure differently, so Claude Deck no longer recognized it: it gave up after one try and
  showed Claude Code's last line of advice ("Check if you need to log in: npm whoami") as the
  reason. It now recognizes both wordings and tries up to three times again.

## [1.23.0] - 2026-11-20

### Added
- **Settings → MCP servers.** A new tab in Claude Code Settings lists the MCP servers Claude Code
  is set up to start: every project's, and with a project folder chosen, that project's shared ones
  (its `.mcp.json`) and your own for it. **Add a server** takes a name, where it goes, and either a
  command (with arguments and environment variables) or an HTTP or SSE URL (with headers);
  **Remove** takes one away. Claude Code makes each change itself (`claude mcp add-json`,
  `claude mcp remove`), and sessions pick it up when they start or are resumed. Environment
  variable and header values are never shown.
- **Clear all ended sessions.** **Clear all**, beside *Ended* in the session list, removes every
  ended session listed there in one go, as each one's trash button would, after one confirmation.
  The conversations stay in History.

### Fixed
- **Claude Code Settings scrolls.** A tab taller than the window was cut off at the bottom, along
  with its Save and Revert bar; the tab's content now scrolls and the bar stays in view.

## [1.22.0] - 2026-11-13

### Added
- **Move a conversation to any folder.** In History, the folder button beside a conversation's
  delete button opens Claude Deck's folder picker; the conversation is filed under the folder you
  choose, with Undo. As with dragging, it still resumes from the folder it was started in.
- **Reorganize History.** **Reorganize**, History's third view beside Folders and List, shows History as a map of bubbles (every folder's subfolders radiating outward from it): a
  large bubble for each folder, with the folders inside it hanging off it, and a small bubble for
  each conversation around its folder. Drag a conversation onto a folder's bubble, or pick one or
  more conversations, pick a folder and choose **Move**. Pick a folder alone and **Add subfolder**
  makes a new folder inside it to file conversations under. **Undo move** takes back the last
  move. Bubbles glide to their new place and a folder ripples when something lands in it (the
  map holds still under Windows' reduced-motion setting). Scroll zooms, dragging the background
  pans, **Fit** shows everything. **Show empty folders** puts every folder on the PC within reach,
  as places to move to: the map starts at the drives, with the folders on the way down to History.
  Drives and folders with conversations show the folders inside them; double-click any folder (or
  Shift+Enter) to open or close it. A folder with more than 16 inside shows them a page at a
  time, with letter tabs (A-C, D-J, as many letters to a page as fit) to pick the page. Hidden
  folders and node_modules are left out. An empty folder with nothing open under it is a hollow
  bubble with its name written along its line, so it packs as closely as a conversation.
  **Spacing** sets how long the lines between folders may
  be: lowering it draws the longest lines in first, each folder (and everything under it) sliding
  in along its line only as far as it goes without touching anything, so shorter lines follow
  only once longer ones are down to them; folders, names and lines never overlap at any setting. **Delete** deletes the picked
  conversations (to the trash, with **Undo delete**), or, with only a folder picked, moves the
  folder on disk to the Windows Recycle Bin after a confirmation showing its full path. Drives,
  folders Windows, Claude Code or Claude Deck need (or that hold one), folders a session is open
  in, and folders with a file in use are refused.
- **Ultracode in a chat's header.** Beside Fast mode, while Claude Code offers it (dynamic
  workflows on, and a model that supports it): Claude runs multi-agent workflows on its own, at any
  effort level, for that chat only, as /effort ultracode does in the terminal.

### Changed
- **The Config window lists Claude Code's options in alphabetical order** of the name shown, rather
  than in the order of Claude Code's own keys.
- **A chat's header shows the model, effort and permission mode it actually runs with.** Model and
  Effort no longer have a "Default" entry: they land on what Claude Code is really using (Opus 5.5,
  medium, as it reports them), and Permissions uses Claude Code's own names for its modes (Manual,
  Plan, Accept edits, Auto, Don't Ask, Bypass Permissions), on the mode the session is in.

### Fixed
- **Every font follows Preferences.** History's folder names and paths, Settings' setting names and
  file path, the Reorganize map's names and tabs, and the folder lists in the picker, palette and
  usage panel were drawn in the code font, so a changed Text font didn't reach them; they're text
  now, and follow it. Code itself (code blocks, diffs, commands, settings editors and the Inlaid
  CLI) gets its own **Code font** in Preferences, fixed-width fonts only.
- **A renamed session shows its new name in History.** Renaming a session in Sessions changed its
  name there only; History kept showing the title from Claude Code's transcript. History now lists
  a conversation under the name its session has, and keeps it after the session ends. Clearing the
  name shows Claude Code's title again.

## [1.21.0] - 2026-11-02

### Added
- **Claude Code's terminal-only slash commands work in chats.** In a chat, Claude Code runs only
  some of its commands; for the rest it isn't even asked. Claude Deck now does them itself:
  **/status**, **/hooks**, **/permissions**, **/memory**, **/skills** and **/diff** show what
  Claude Code knows (above the reply box, where **/btw** answers go), **/export** saves the
  conversation as a text file, **/copy** copies Claude's last reply (**/copy 2** the one before),
  **/plan** switches to plan mode (or shows the plan when already planning), **/add-dir** lets
  Claude work in another folder too, **/branch** and **/fork** carry the conversation on in a new
  chat, and **/rewind**, **/tasks**, **/plugin**, **/resume**, **/exit**, **/theme** and
  **/help** open the matching part of Claude Deck. The / list includes them.
- **/focus**: focus view, as in Claude Code's terminal. Each turn shows just your prompt, one line
  summing up Claude's steps ("3 steps: Read, Edit ×2"), and its reply. **/focus** again (or
  **/focus off**) shows everything. Claude Code itself answers "/focus isn't available here yet" in
  a chat.
- **Commands only Claude Code's own interface can run** (**/sandbox**, **/ide**, **/terminal-setup**
  and the like) offer to continue the conversation in the Inlaid CLI, where they work.
- **The session header folds away.** **Hide details**, beside End session, hides the prompt line
  and the row of controls (model, effort, permissions, plugins, MCP servers, context, cost, tokens)
  for more room to read; **Show details** brings them back. It's one setting for every session and
  is kept after a reload.
- **Every slash command, documented.** docs/SLASH-COMMANDS.md lists all 124 of Claude Code
  2.1.312's commands, what each does in a chat, and what Claude Deck does about it.

## [1.20.0] - 2026-10-27

### Added
- **Every message shows when it was sent.** Your messages and Claude's replies show their time at
  the top right (with the date when it isn't today; the full date and time on hover), in chats,
  in a resumed chat's earlier messages and in History. A queued message shows its tag beside it.
- **Claude Deck keeps a log.** What the server prints, which went nowhere because it runs without a
  window, now also goes to `logs\claude-deck.log` in the data folder (**Claude Deck Preferences →
  Dashboard → Data folder → Open**), with the time on every entry: starts and stops, errors,
  crashes, Claude Code version changes, and everything **Update Claude Code now** printed. It keeps
  four files of 1 MB at most, and leaves out Claude Deck's access token.
- **Claude Deck asks to fix a low-priority sign-in task when its window opens.** See Fixed.

### Fixed
- **MCP servers time out far less often in chats.** The sign-in task that starts Claude Deck was
  created without a priority, so Windows ran it at its background default: below-normal CPU, low
  disk and low memory priority. Every chat and every MCP server it started inherited that, and
  servers run through `npx` or `uvx` (chrome-devtools, browser-use) missed Claude Code's 30-second
  start limit far more often than in a terminal. The task is now created at normal priority. A task
  set up by an earlier version is detected when the window opens, with **Update the task** (also
  under **Claude Deck Preferences → Taskbar app**); then sign out of Windows and back in, since the
  server already running keeps its priority.
- **Update Claude Code now says why it failed.** It showed only the last line of what Claude Code
  printed, which when npm was slow to answer was "Check if you need to login: npm whoami": about
  npm, but it read like your Claude sign-in. Claude Code gives npm 5 seconds to name the newest
  version, and npm's first run in a while can take far longer, so Claude Deck now tries up to three
  times, and if it still fails says what happened. Other failures show the line that names the error.
- **Copying from the Inlaid CLI works.** Dragging over text did nothing: when you click into the
  terminal, Claude Code switches its mouse modes on again, and the terminal briefly dropped back
  to clicks only, losing the drag. Claude Code saw a click and a release, so it selected and copied
  nothing. A drag now reaches it, it highlights the text and copies it when you let go ("copied N
  chars to clipboard"), and Claude Deck says **Copied**. Claude Deck also takes Claude Code's
  request to set the clipboard itself (as Windows Terminal does), so the copy lands even when the
  PowerShell copy Claude Code also tries is too slow; reopening a terminal never copies again
  what was copied before. Shift+drag still selects without Claude Code, for **Ctrl+Shift+C**.

## [1.19.1] - 2026-10-23

### Changed
- **A big paste into the Inlaid CLI says it's on its way.** Windows' console takes pasted text at
  about 10 KB a second however it's fed (Windows Terminal included), and Claude Code shows nothing
  until all of it is in, so a 50 KB paste looks stuck for 5 seconds. From 6 KB up, a note now says
  how much is being pasted and roughly how long it takes. The rate itself is Windows' and Claude
  Code's, not Claude Deck's: the page-to-server hop adds milliseconds (measured; see
  docs/CLAUDE-CODE-INTERNALS.md). A native chat takes a paste of any size at once.

## [1.19.0] - 2026-10-23

### Added
- **Claude Deck tells you when a newer Claude Code is out.** Claude Code updates itself only from
  its own terminal interface (the Inlaid CLI, a Windows Terminal tab), never from native chats, and
  an npm-installed Claude Code can't update while any session is running it. So on a PC that mostly
  uses chats, it could stay on one version for weeks. Claude Deck now checks npm's public list of
  Claude Code releases at start and every 6 hours, and says **Claude Code X is out** with
  **Update now** (Claude Code's own `claude update`). Not when Claude Code's updates are turned
  off. **Claude Deck Preferences → Claude Code** says so too.
- **A nightly check against the newest Claude Code** (for contributors). `npm run compat` drives
  Claude Deck's own chat, Inlaid CLI, History and live-status code against the real `claude.exe`,
  with the mock API in place of Anthropic. GitHub runs it every night on the newest Claude Code and
  opens an issue naming what broke, so a Claude Code change is caught within a day, usually before
  anyone has updated. See docs/TESTING.md.

### Fixed
- **The Claude Code version shown is the one installed.** Claude Deck read the version only when its
  server started, so after Claude Code updated it kept showing the old one, and the model menus
  missed the new version's models until a restart. It now notices within a minute (or when the
  window opens) and reads the new version's models.
- **Update Claude Code now says what happened.** If sessions are using Claude Code, Windows won't
  let the update replace it; that's now said, with what to do. And when Claude Code holds back a
  version npm already has (Anthropic releases them gradually), it says so instead of "up to date".

## [1.18.1] - 2026-10-23

### Fixed
- **A stale suggested prompt no longer reappears after you send.** Claude Code's suggested next
  prompt (shown in an empty reply box; Tab takes it) arrives a moment after Claude finishes. A
  message sent in that moment cleared the box, then the late suggestion showed up in it anyway,
  for a prompt you'd already moved past. It's now left out; the next turn brings its own.

## [1.18.0] - 2026-10-23

### Added
- **A second chat interface: the Inlaid CLI.** Claude Code's own terminal interface, with
  every command, dialog and key exactly as in its terminal (`/config`, `/mcp`, `/login`, plan
  mode, Shift+Tab, Ctrl+B, Esc Esc, image paste with Ctrl+V), drawn in the dashboard in place of
  the chat. New session's **Chat interface** picks it or **Claude Deck native** (the chat as
  before) for each session; **Claude Deck Preferences → New sessions → Chat interface** sets the
  one New session starts on, and the one Ctrl+Shift+N, *Resume here* and *Continue here* use
  (native, unless changed). The session list, lamps, notifications,
  History and Changes work for both. **End session** leaves the terminal listed under *Ended*
  with its last screen, ready to **Resume** (or **Remove**), and the list survives a server
  restart as chats do (the conversation then shows from its transcript). As in any Claude Code
  terminal, the conversation reaches History once a prompt has been sent; a session that only
  ran `/config` or `/mcp` has no transcript. A terminal's session menu has **Continue in Windows
  Terminal** and **Continue as a chat**; Ctrl+W ends it (with Undo), as for a chat. In the
  terminal, **Ctrl+Shift+C** copies the selection and **Ctrl+Shift+V** pastes; Ctrl+Tab,
  Ctrl+Shift+N, F2 and Alt+1–4 stay Claude Deck's, every other key is Claude Code's.
- Under the hood: the pseudo-console is Windows' own `conhost.exe --headless` (what Windows
  Terminal uses), held by a small Windows PowerShell script (`src/pty-host.ps1`, .NET built-ins
  only); the page draws it with xterm.js (`public/vendor/xterm`, MIT). No new executable, nothing
  compiled, nothing installed: the managed-PC rules in CLAUDE.md still hold. Like chats, these
  terminals end when the server stops.
- **Updating says what's missing, and offers to install it.** If Git isn't installed, the update
  check (when the window opens, or **Check for updates**) says so and offers **Install**, which
  installs it with `winget` (Windows may ask for permission) and checks again. The same goes for
  the GitHub CLI, but only when GitHub asks for a sign-in (a private fork); then you sign in with
  `gh auth login`.

### Changed
- **The update needs only Git.** The repository is public, so fetching it needs no sign-in, and
  the GitHub CLI is no longer a requirement. If GitHub does ask for a sign-in, it still goes
  through the GitHub CLI, found by its full path (so one installed after the server started works
  too). "Couldn't get the latest version" now says to check the connection, not the GitHub CLI.
- New session's **Run it** section is now **Chat interface**: *Claude Deck native* or *Inlaid
  CLI*. Starting a new session in a Windows Terminal tab is no longer offered there; a
  conversation still continues in one with **Resume in terminal** (History) or **Continue in
  terminal** (a session's menu). A preset saved with "In a Windows Terminal tab" now starts in
  the Inlaid CLI.
- The dashboard's content security policy now allows inline styles (`style-src 'unsafe-inline'`),
  which xterm.js needs for its colors and cell sizes. Scripts are still only the server's own,
  and the page still never uses `innerHTML`.
- In the session list, a Windows Terminal tab now reads *Windows Terminal* (a terminal in the
  window reads *Terminal*).

## [1.17.0] - 2026-10-21

### Added
- **Name History's folders.** The pencil at the end of a folder's line in History (or **F2** on
  it) gives it a name there, such as *Client work* in place of a long path. Enter saves, Esc
  cancels, and an empty name shows the path again; the toast has **Undo**. Only History's name for
  it changes: the folder on disk keeps its own name, so its conversations still resume there and
  Claude Code's files aren't touched. The folder filter, moved conversations' "from …" and search
  use the name too.
- **History's list can be resized**, as the session list can: drag the line between the list and
  the preview (or focus it and use ← and →), and double-click it to go back to the usual width.
  The width is remembered.

## [1.16.0] - 2026-10-21

### Added
- **Send now, as in Claude Code.** While Claude works, **Ctrl+Enter** (or **Ctrl+X** then
  **Ctrl+S**, Claude Code's own keys) sends your message and has Claude take it next instead of
  after the turn: Claude Code stops what it's doing to make way, and anything queued ahead of it
  still goes first. With nothing typed, the messages already queued go now. A **Send now** button
  beside the reply box does the same while Claude works; Enter still queues, and **Ctrl+X** then
  **Enter** queues too. When Claude is idle, all of these simply send.

## [1.15.0] - 2026-10-21

### Added
- **History is filed by folder.** Conversations are grouped one folder per working directory, as
  Claude Code keeps them (every conversation started in `…\Documents\Claude` is under that
  folder), most recently active first. A folder opens in place to show its conversations, with
  the other folders still in view. Drag a conversation onto another folder to move it there:
  Claude Deck remembers that in its own data, Claude Code's files aren't touched, and the
  conversation still resumes from the folder it was started in. A moved conversation says where it
  came from, with a button to put it back, and the move can be undone from its toast. **Folders**
  / **List** at the top of History switches to the old single list by day; the choice, and which
  folders are open, are remembered.

## [1.14.0] - 2026-10-21

### Added
- **Config, in a chat's ▾ menu.** Opens Claude Code's `/config` options (theme, editor mode,
  auto-compact, model, default permission mode, notifications, output style and the rest, 32 in
  Claude Code 2.1.301) with their current values, and changes them. The list comes from the chat's
  own Claude Code, so new options appear as Claude Code adds them, and each change is made by
  Claude Code itself (`/config key=value`), which checks it and saves it where it belongs. Nothing
  is added to the conversation. Each option says whether it applies to all sessions or just this
  folder.

### Changed
- **The ▾ menu button beside a session's name is easier to see**: it has an outline and a lighter
  background.
- **Enter takes the highlighted command or file** when the `/` or `@` list is open in the reply
  box, as in Claude Code, instead of sending the half-typed word. A command typed out in full is
  still sent.
- **Dropped files are cleaned up.** The copy Claude Deck keeps of a file dropped on a chat
  (`attachments\`) goes when the chat is removed from the list, and copies left by chats that are
  no longer listed go when the server starts.
- **Faster to start a session.** The billing guard's registry check waits for `reg.exe` only once,
  when the server starts; after that it answers from what it last read and refreshes in the
  background, so starting, resuming or rewinding a session no longer pauses every other chat.
- **The Changes list is quicker to refresh** on a long conversation: earlier turns' file lists are
  kept while the transcript is unchanged, and only the latest turn is compared with the disk again.

### Fixed
- **Config: a change's reply can no longer be mistaken for something else's.** A `/config` reply is
  now matched to the command Claude Deck sent (by the uuid Claude Code reports progress on), so a
  `!` command's result or a message sent at the same moment doesn't answer it, and its real reply
  no longer lands in the conversation. A reply that arrives after the window gave up waiting is
  read, not shown as Claude's.
- **Config shows the value `/config` saved.** A setting in a project's shared `.claude/settings.json`
  no longer hides the one Claude Code writes for all sessions, which made a change look as if it
  hadn't taken and made every save wait the full three seconds.
- **Config: changes are checked before any is made**, so a bad one can't leave the others half
  done; when a later change fails, the earlier ones' confirmations are still shown, with what
  stopped it. A value can't carry a second `name=` into the command, and clearing a free-text
  option's box (which `/config` can't do) keeps its value instead of failing on Save.
- **"Claude Code isn't signed in" only for Claude Code's own sign-in.** An MCP server's OAuth
  failure no longer brings up the `claude auth login` instructions.
- **Continue here says what to do when Claude won't stop.** If Claude in a terminal or outside
  session hasn't exited after its tab was told to close, the message now says to resume the
  conversation from History once it has, instead of "try again", which could no longer work.
- **Preferences no longer loses what you're typing** when the window regains focus: the billing
  check that runs then updates only its own status line instead of rebuilding the view.
- **No "Outside" session flashes up** while Claude Deck asks Claude Code for its model list (at
  start after a Claude Code update, and after *Update Claude Code now*).
- **A `!` command that runs out of time is stopped with everything it started**, not just the
  PowerShell that ran it.
- **Choosing Default in a chat's model menu** no longer keeps showing the previous model's name;
  the default's name comes with Claude's next reply.
- **Going back to an earlier message** reads the transcript a line at a time, so a very large one
  can't fail with "isn't in this conversation's saved transcript".
- **Dismissing a session that never started, or resuming one in a new tab,** no longer leaves its
  launch files behind in the data folder.
- **A request whose body isn't a JSON object** gets a "bad request" answer instead of a server
  error in the log, and a pinned folder or preset of the wrong shape is refused rather than
  breaking the New session window later.

## [1.13.0] - 2026-10-13

### Added
- **Claude Deck checks for updates when it opens.** For a copy cloned from GitHub (on `main`, with
  access to the repository through the GitHub CLI), it asks **Update found: would you like to
  update Claude Deck now?** when a newer version is out, then updates and restarts if you say yes.
  If the check or the update can't run (no access, no GitHub CLI, offline, a copy that isn't
  updated from here), it says nothing and Claude Deck carries on. A declined version isn't offered
  again until the window is next opened. **Check for updates** in Preferences still explains any
  problem.
- **How to sign in again when Claude Code's sign-in expires.** When a chat fails because Claude Code
  isn't signed in or its sign-in expired ("OAuth session expired"), the chat now says to open
  PowerShell and run `claude auth login`, with a **Copy command** button. Typing `/login` in a chat,
  which only works in Claude Code's terminal, shows the same instructions instead of "isn't
  available in this environment".

### Fixed
- **The model menu in New session works again.** It opened, but clicks and hovers went through it
  to the window underneath (showing that window's tooltips), so no model could be chosen. Browsers
  block everything outside an open dialog, and the menu sat outside it; it now opens inside it.
- **New session opens in the default folder you choose.** Choosing a folder with **Browse…** under
  Preferences → New sessions → Default folder now saves it right away (it used to wait for
  **Save**), and saving a default makes it where the next New session opens, even when it
  remembered a folder from an earlier session.

## [1.12.0] - 2026-10-10

### Added
- **The installer offers to install missing prerequisites.** `Start-ClaudeDeck.ps1 -Install` used to
  stop with an error when Node.js was missing. Now it asks before installing Node.js (LTS) or
  Windows Terminal with `winget`, or Claude Code with Claude Code's official installer, then picks
  them up without a new PowerShell window. Each question defaults to no. Answer no, or run it where
  there's no `winget`, and it says where to get each one, as before.
- **The installer signs Claude Code in.** If Claude Code isn't signed in to your Claude plan, the
  installer starts its sign-in (`claude auth login`), so the first chat doesn't stop at "Not logged
  in".
- **A guided tour for first-time users.** The first time Claude Deck opens, a two-minute tour lights
  up each part of the page (New session, the session list and its lamps, the conversation and its
  controls, plan usage, search, History, Settings and Preferences) and explains it for someone who
  has never used Claude Code. Skip it with Esc; take it again from Preferences → Dashboard or Ctrl+K.
- **The conversation fills the window.** It spans the whole chat pane instead of a fixed 560px
  column, at the same text size. Below 900px wide, the session list narrows to its lamps instead
  of stacking above the chat, so the conversation and the reply bar stay on screen; the
  narrow/widen button and Ctrl+B still widen it there, without changing your choice for wider
  windows.

### Fixed
- **A Claude Code installed after Claude Deck started is found.** Preferences no longer says "not
  found", and the model menus fill in, once Claude Code turns up: Claude Deck looks again when the
  page loads or a session starts, and checks winget's and npm's install folders, which the server's
  PATH from before the install can't see.

## [1.11.0] - 2026-10-09

### Added
- **MCP servers** in a chat's header, beside Plugins: how many of the chat's MCP servers are
  connected, and a list like `/mcp`'s with each one's status (connected with its tools and version,
  connecting, failed and why, needs sign-in, off) and where it's set up. Turn a server off or on
  (Claude Code remembers it for the folder, as `/mcp` does), or reconnect one that failed. A
  server's settings, which can hold keys, never reach the page.
- **Long pastes collapse**, as in Claude Code: text over 800 characters or with more than two line
  breaks goes in the reply box as `[Pasted text #1 +123 lines]`, and the full text is sent in its
  place. Paste the same text again straight after to expand it in the box. In the conversation your
  message shows the placeholder too; click it to show the text. **↑** and taking back a queued
  message bring the placeholders back, as in Claude Code.
- A **Claude** label marks where Claude's side starts after each of your messages (over its reply,
  first tool or the working spinner), matching the **You** label on yours.
- **More of Claude Code's terminal, in chats:**
  - **Edits show their diff** under the tool line, with line numbers, as the terminal draws them.
  - **Thinking** shows as a collapsed line you can open.
  - **Plans:** at the end of plan mode, Claude's plan is shown in full with *Yes, and make the edits
    without asking*, *Yes, and ask before each edit*, or *Keep planning* with what to change.
  - **Shift+Tab** in the reply box steps through ask before edits, accept edits and plan mode.
  - **@** lists files in the chat's folder as you type, from Claude Code's own file index.
  - **!command** runs a command right away in PowerShell, in the chat's folder; Claude sees it and its
    output with your next message, as the terminal's shell mode does.
  - **/btw question** asks Claude something aside: the answer shows above the reply box and stays
    out of the conversation.
  - **Ctrl+B** sends what Claude is waiting on (a long command or a subagent) to the background so
    it carries on; what's running in the background is listed above the reply box, with Stop.
  - **Esc Esc** (or *Go back to an earlier message…* in the session menu) takes the conversation
    back to before one of your messages, optionally putting files back too, and puts that message
    back in the reply box. The conversation as it was stays in History.
  - **Ctrl+R** searches your earlier prompts, this folder's first, from Claude Code's own prompt
    history (pastes included, where Claude Code still keeps them).
  - Claude Code's **suggested next prompt**, when it offers one, shows in the empty reply box;
    **Tab** takes it.
  - **MCP servers** that need it can be signed in to from the MCP servers dropdown.
  - **Fast mode** can be turned on in a chat's header. It's billed as extra usage on top of your
    plan, so it needs *Allow API billing*.
  - **Claude's to-do list** shows above the reply box while it works. Claude Code currently turns
    its to-do tools off outside the terminal (and, on the PC this was built on, in the terminal too),
    so this shows once Claude Code turns them on.

### Fixed
- Every ended session in the Sessions list read "just now" after the server restarted, because its
  time was taken from when Claude Deck loaded it. An ended session's time is now when its
  conversation was last active, from Claude Code's transcript, the same time History shows.
- Replies showed Markdown as plain text apart from code, inline code and bold, so headings, tables,
  lists and quotes looked nothing like they do in Claude Code's terminal. Replies (and subagents'
  results) now lay out headings, bulleted and numbered lists (nested, with code inside), tables
  (with column alignment), quotes, rules, italics, strikethrough and links. Web links open in a new
  window; a link to a file shows its text, with the path on hover.

## [1.10.0] - 2026-09-29

### Changed
- **A new look: the signal box.** Every screen is redesigned around one idea: each session is a
  line with a lamp, and the line you pick runs straight into a calm reading area.
  - The navigation moved from a left rail to a shelf across the top, which also holds plan usage,
    Search, the connection lamp and **New session**. The session list keeps the whole left side.
  - Status lamps sit in dark bezels: amber needs you (and flashes once a second), lit white is
    working, green is idle, unlit is ended. Group headers and view names are engraved plates.
  - The chat header is two quiet lines and one row of instruments (model, effort, permissions,
    plugins, context, cost, tokens); **End session** moved up beside the title. Replies read at a
    comfortable line length, and tool calls are ruled lines instead of boxes.
  - The context meter shows what the latest turn added, and its needle moves there smoothly.
  - Double-click a session's name (or press **F2**) to rename it where it sits.
  - **Ctrl+B** now narrows the session list to its lamps, for more reading room.
  - Icons are drawn instead of text symbols. All 15 themes keep working in the new layout.
  - **Most tokens this week** moved into the plan-usage dropdown, as its own button at the bottom.
  - In a narrower window the top bar gives up words, not space: first the Search and Live labels,
    then "Claude Code" and "Claude Deck" before Settings and Preferences (and the usage bars), then
    the name and the New session label. The view names never run into the buttons on the right.
- **Text font** and **Label font** in Claude Deck Preferences → Appearance: pick the font for
  messages, lists and controls, and for the capitals on plates and labels, from fonts that come with
  Windows (nothing is downloaded). A font this PC doesn't have is listed but can't be picked.
- The README is up to date with 1.9: updating Claude Code, the slash command and model rows,
  dropped files, and the sign-in task fix.

## [1.9.1] - 2026-09-29

### Fixed
- The model menu's flyouts named the current version "Opus 5.5 only" but earlier versions by model
  ID (`claude-opus-4-8`), in one mixed list. Each flyout now lists what follows the newest version
  first (Opus 5.5, Opus 5.5 · 1M context, Opus 5.5 for planning), then, under *Specific versions*,
  every version by its model ID, newest first: `claude-opus-5-5`, `claude-opus-5-5[1m]`,
  `claude-opus-5`, `claude-opus-4-8` and so on. Hover one for its name.
- In the New session window the model menu opened behind the window, so it couldn't be used. It
  now opens in front, above the button when there's no room below, and a long flyout stays on
  screen.

## [1.9.0] - 2026-09-29

### Added
- **Clear the chat on /clear** (Claude Deck Preferences → Appearance, on by default): `/clear` also
  clears the chat's messages, as Claude Code clears its screen. Messages still queued stay, and
  **↑** still brings back your earlier messages.
- Dropping a file that isn't an image (a PDF, say) on the reply box puts its path in your message,
  as dropping a file into Claude Code's terminal does. Claude reads it from a copy kept in Claude
  Deck's data folder.

- The model menus (chat header, New session, Claude Code Settings) have a flyout for each model,
  named with its version as your Claude Code reports it (*Opus 5.5 ▸*, *Sonnet 5.5 ▸*, *Fable 5.1 ▸*,
  *Haiku 4.5 ▸*), listing its variants: the latest, with a 1M-token context, and pinned to that
  version. The list comes from Claude Code itself and is read again whenever Claude Code updates,
  so a new model shows up without a Claude Deck update.
- **Update Claude Code now** in Claude Deck Preferences → Claude Code runs `claude update`, and the
  section says whether Claude Code updates itself (and when it's been told not to).

### Changed
- The slash command list opens wherever you type `/` in the reply box, not only at the start, as in
  Claude Code. Picking a command replaces just that word. A command at the start of a message runs
  as before; one later in it asks Claude to run it.

### Fixed
- Dropping a PDF or another file that isn't an image on the reply box opened it in Edge in place of
  Claude Deck. A file dropped anywhere else in the window now does nothing.
- The sign-in task's supervisor showed as an open PowerShell window (a Windows Terminal tab where
  Terminal is the default terminal app), printing "Claude Deck is already running" every 30
  seconds after a restart. It now runs with no window. Turn *Start with Windows* off and on again,
  or run `.\Start-ClaudeDeck.ps1 -InstallStartup`, to update an existing task.
- **↑** stopped at a recalled message that was a slash command (such as `/clear`), because the
  command list opened and took the next **↑**. The list stays closed while you step through.

## [1.8.1] - 2026-09-28

### Fixed
- The release workflow took a missing tag for an existing one, so the merges for 1.7.1 and 1.8.0
  failed with "already exists on another commit" and published no release. It now checks the tag
  in a way that tells the two apart, and fails only on a real conflict or a GitHub API error.

## [1.8.0] - 2026-09-28

### Changed
- *Most tokens this week* moved from the top of the session list to the Sessions header, at the
  right beside the filter. It stays highlighted while its list is showing.

## [1.7.1] - 2026-09-27

### Fixed
- The server could be stopped by a malformed web address, such as one a web page opens (a lone `%`,
  a NUL, or an unusual token), ending every open chat. Such requests now just get an error.
- Setting Claude Code's path to `claude.cmd` (what `where claude` shows for an npm install) stopped
  the server from starting at all. Claude Deck now uses the program that file starts.
- Deleting a conversation from History could lose some of its files if Windows had one of them
  locked partway through. Now everything is either moved to the trash or put back, and what can't
  be put back stays in the trash. An Undo that stops partway can be tried again.
- Restoring files to before a turn now puts back the files already restored if one can't be
  written, refuses to overwrite a file it can't read, and Undo no longer overwrites work done on a
  file after the restore.
- The billing guard now also checks a `--settings` file in a session's extra arguments, managed
  settings from the `managed-settings.d` folder and the Claude Code registry policy, and resuming in
  a terminal tab with **R**.
- Moving a session between a chat and a terminal (or **Continue here**) no longer ends it when the
  new one can't start, for example because the billing guard refuses.
- **End** on an outside session no longer ends another program if Windows has reused that session's
  process ID.
- Two Claude Deck servers could end up running at once (sign-in and the shortcut at the same moment,
  or Restart pressed twice). The second one now leaves it to the first.
- Conversations whose prompts start with `<` (HTML, or a `<Component>` name) were missing from
  History and the change timeline. Pasted text shows without its wrapper.
- Saving a settings or CLAUDE.md file kept neither its byte-order mark nor its Windows line endings,
  and replaced a symbolic link with a plain file. It keeps all three now. A file that appears or
  changes while the editor is open is no longer overwritten without asking, and switching folders
  while one is loading can't save one folder's settings into the other.
- Arrow keys in a session's ▾ menu also switched sessions, and Enter on a subagent opened and at once
  closed it.
- Pressing Enter twice quickly sent a message twice, and text typed while a message was being sent
  was wiped. Ctrl+Enter in the New session window could start two sessions.
- The session header no longer resets a model ID being typed, or an open dropdown, every minute, and
  keyboard focus in the session list is kept across updates.
- A chat that failed to load stayed blank; it now says so, with **Try again**. The subagent panels no
  longer rebuild every second (losing clicks on **Stop** and collapsing what you'd opened), and
  reloading plugins no longer reloads the whole chat.
- After the server restarts on a new version, an open window reloads itself instead of running the
  old page.
- Any web page could lock the installed app out by opening its address with a made-up token. A token
  in the address is kept only once the server accepts it.
- Code blocks with a language like `c++`, or Windows line endings, showed as plain text.
- The folder picker and recent folders no longer freeze Claude Deck while a disconnected network
  drive times out. Long conversations load and refresh faster.
- Wording left from the Board ("card").

### Changed
- Releases are published only after the checks pass on the merge, and a version that's already
  tagged fails loudly instead of being skipped. The repo's Claude Code hooks refuse every push to
  `main` and every force-push, however it's written.

## [1.7.0] - 2026-09-26

### Added
- A context meter in a chat's header: how full Claude's context
  window is (for example 120k / 1M, 12%). In-app chats have a **Compact** button beside it,
  which summarizes the conversation so far to free up room, like `/compact`. Terminal and outside
  sessions show the context size from their transcript.
- *Current total tokens* in a chat's header: the tokens the current conversation has used,
  subagents included. Hover for input, output and cache.
- Each finished reply shows the tokens it used next to *Done in*, subagents included, and how many
  were the subagents', for example "Done in 12s · 45.2k tokens, 12.1k from subagents".
- *Most tokens this week*, pinned at the top of the session list, lists the 10 conversations that used the most tokens since
  your plan's weekly limit reset (or in the last 7 days), subagents included. **Show all** lists
  every one, with a filter. Click one to open it, or to find it in History.
- Notes in the chat when the context is cleared and when the conversation is compacted.
- **Restart server** in Claude Deck Preferences, next to *Stop server now*: the server stops, starts
  again on the same address and the window reloads, so changes to Claude Deck take effect without
  reopening anything. If Claude Deck runs from the sign-in task, the task keeps watching the new
  server.
- **Check for updates** in Claude Deck Preferences, to the left of *Restart server*: if GitHub has
  a newer Claude Deck, it asks, gets it and restarts on it. It signs in through the GitHub CLI
  (`gh auth login`), and only updates a copy on `main` with no changes or commits of its own;
  otherwise it leaves the copy alone and gives the PowerShell command to update it by hand, with a
  button to copy it.
- A billing guard: Claude Deck won't start a chat or terminal session when Claude Code is set up to
  bill an Anthropic API account or a cloud provider instead of your Claude plan (an API key or
  token, an `apiKeyHelper`, or a Bedrock, Vertex or similar switch, in the environment or Claude
  Code's settings). A red banner says what it found. The only way past it is *Allow API billing*
  in Claude Deck Preferences → Billing, off by default, which warns again before it turns on.
- **F2** renames the selected session, even while typing a reply, so it works right after Ctrl+Tab.
- The running version (for example v1.7.0) next to *Live* at the bottom of the sidebar.

### Changed
- A redesigned, much shorter session header, so the conversation gets more room:
  - Above the title: the status, a badge when subagents are running, and the full folder path and
    session ID with their copy and open buttons.
  - **▾** beside the title opens a menu with **Rename**, **Tag color** (a fly-out of colors),
    **Changes**, **Continue in terminal** and **Subagents**. The separate *Open folder* button is
    gone; the folder's ↗ opens it.
  - One row of controls under the title: model, effort, permissions, plugins, context (with
    **Compact**), *Current cost* and *Current total tokens*, with **End session** on the right.
  - The header's *Stop* button is gone: the reply box's **Interrupt** does the same (with nothing
    typed, it just stops Claude).
- *Est. cost* is now *Current cost*, since it's the current conversation's cost: it starts again
  after `/clear`, which starts a new conversation.
- The Board is gone: Sessions is the session list and the selected session, always (so the Board
  / Focus switch and **F** are gone too). Each row in the list has a trash button that ends the
  session, or removes it once it has ended. **Esc** in an empty reply box goes to the session list.
- **Ctrl+Shift+N** starts a new chat right away, without the New session window: in your default
  folder (Claude Deck Preferences → New sessions), with Claude Code's own settings for model,
  effort and permissions. It works from anywhere in Sessions, even while typing a reply, and
  replaces the **N** shortcut.
- The icons beside tool calls in a chat are off by default. Turn them on in Claude Deck
  Preferences → Appearance → *Tool calls*.
- The subagents panel opens by itself when Claude starts a subagent. **✕** closes it until another
  starts, and **Subagents** in the session menu opens it again.

### Fixed
- A chat that ended when Claude Deck restarted showed an empty conversation until you resumed it.
  It now shows the conversation so far, as History does.

## [1.6.1] - 2026-09-26

### Fixed
- Hovering over a plugin in the Plugins menu (or tabbing to it) shows a card with its name,
  marketplace, category, install count and its full description. Before, the tooltip showed only
  the plugin's ID, and descriptions over 300 characters (41 in the official marketplace) were cut
  off.

## [1.6.0] - 2026-09-26

### Added
- The Plugins menu's *Marketplace* list is grouped by the category each marketplace gives its
  plugins (Database, Development, Productivity and so on). Groups start closed and show how many
  plugins they hold; a search opens every group with a match and also matches category names.
  Plugins without a category are under *Uncategorized*.

### Fixed
- Adding, updating or removing a marketplace now shows just the result, not Claude Code's
  progress text (which could hide the result when it was long).

## [1.5.0] - 2026-09-26

### Added
- A Plugins menu in a chat's header, to the right of Permissions.
  - *Installed* lists Claude Code's plugins, with a checkbox to turn each one on or off.
  - *Marketplace* lists what your marketplaces offer, with search and **Install**. An installed
    plugin moves up to *Installed*.
  - Changes apply to all your Claude Code sessions, and the chat you're in picks them up right
    away. If that would reset Claude's prompt cache mid-conversation (a plugin that adds tools),
    you're asked first.
  - A plugin that installs by running a command shows you the command before anything runs.
- **Plugin marketplaces** in Claude Code Settings lists where Claude Code finds plugins, and adds,
  updates or removes them.

### Changed
- "Claude settings" is now **Claude Code Settings**, and "Preferences" is now **Claude Deck
  Preferences**, so each says whose settings it holds.

## [1.4.0] - 2026-09-26

### Added
- Each release now includes a manifest (`claude-deck-vX.Y.Z-manifest.json`) listing every file with
  its size and SHA-256. `node tools\release-manifest.js verify <manifest>` checks that a folder
  holds exactly that release and names any file that's missing or different. Earlier releases
  have one too.

## [1.3.1] - 2026-09-26

### Fixed
- Time the PC spends asleep no longer counts as Claude working. The working timer and a turn's
  "Done in" leave it out. Chats that are waiting on you keep counting, since they really were
  waiting that long.

## [1.3.0] - 2026-09-26

### Added
- An effort selector in a chat's header. It changes the effort Claude uses from its next step
  on, and Default goes back to the model's own default.

### Changed
- The chat header now has two rows. The first shows the folder, session ID, prompt count and
  estimated cost, and the second holds the model, effort and permission mode.
- Long folder paths are cut from the start rather than the end, so the folder's own name stays
  visible.

### Fixed
- The model picker in the header no longer draws a box inside its box.

## [1.2.0] - 2026-09-26

### Added
- Releases: each version merged to `main` is tagged `vX.Y.Z` and published as a GitHub release
  with its notes from this file.
- This changelog.
- Preferences shows which version of Claude Deck is running, with a link to the release notes.
- `npm run verify` checks that this changelog has a section for the version in `package.json`.

## [1.1.0] - 2026-09-25

### Added
- In a chat's reply box, ↑ takes queued messages back out of Claude's queue to edit, images
  included; with nothing queued it recalls your earlier messages (↓ steps forward again).

### Fixed
- The test stand-in for Claude Code could ignore an interrupt sent together with its message,
  which made the interrupt tests fail intermittently.

## [1.0.0] - 2026-09-25

### Added
- First release: in-app chats and Windows Terminal sessions on one board, focus view, history
  with resume, fork and delete, a change timeline with restore and undo, live subagent details,
  plan usage, a Claude Code settings editor, themes, keyboard shortcuts, and the team workflow
  (verify gate, Stop hook, GitHub Actions checks, sandbox).

[2.7.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.6.0...v2.7.0
[2.6.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.5.1...v2.6.0
[2.5.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.5.0...v2.5.1
[2.5.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.4.0...v2.5.0
[2.4.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.3.1...v2.4.0
[2.3.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.3.0...v2.3.1
[2.3.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.2.1...v2.3.0
[2.2.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.2.0...v2.2.1
[2.2.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.1.0...v2.2.0
[2.1.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.0.2...v2.1.0
[2.0.2]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.0.1...v2.0.2
[2.0.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v2.0.0...v2.0.1
[2.0.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.25.0...v2.0.0
[1.25.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.24.0...v1.25.0
[1.24.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.23.2...v1.24.0
[1.23.2]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.23.1...v1.23.2
[1.23.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.23.0...v1.23.1
[1.23.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.22.0...v1.23.0
[1.22.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.21.0...v1.22.0
[1.21.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.20.0...v1.21.0
[1.20.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.19.1...v1.20.0
[1.19.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.19.0...v1.19.1
[1.19.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.18.1...v1.19.0
[1.18.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.18.0...v1.18.1
[1.18.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.17.0...v1.18.0
[1.17.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.16.0...v1.17.0
[1.16.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.15.0...v1.16.0
[1.15.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.14.0...v1.15.0
[1.14.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.13.0...v1.14.0
[1.13.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.12.0...v1.13.0
[1.12.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.11.0...v1.12.0
[1.11.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.10.0...v1.11.0
[1.10.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.9.1...v1.10.0
[1.9.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.9.0...v1.9.1
[1.9.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.8.1...v1.9.0
[1.8.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.8.0...v1.8.1
[1.8.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.7.1...v1.8.0
[1.7.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.7.0...v1.7.1
[1.7.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.6.1...v1.7.0
[1.6.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.6.0...v1.6.1
[1.6.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.5.0...v1.6.0
[1.5.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.3.1...v1.4.0
[1.3.1]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/BPT-CIPP/Claude-Deck/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/BPT-CIPP/Claude-Deck/releases/tag/v1.0.0

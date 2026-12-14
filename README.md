# Claude Deck

One window for all your Claude Code sessions on Windows. Start sessions in any folder, see what
every session is doing at a glance, switch between them, review and undo the files they changed,
and pick up old conversations from history. It also edits your Claude Code settings.

- **Claude Code's own interface.** Every session is Claude Code's terminal interface inside the
  window, so it works as it does in any terminal and gains Claude Code's new features as Claude
  Code updates.
- **Your plan, your sign-in.** Sessions run your own `claude` with your sign-in, so they use your
  Claude plan exactly as any Claude Code session does. Everything else Claude Deck shows comes from
  files Claude Code already writes.
- **One program.** Claude Deck is one Windows program (C#, WinUI 3), installed from the MSI or
  built from this folder with the .NET SDK, in a location your organization's Defender policy
  allows.

## Contents

- [Requirements](#requirements)
- [Install](#install)
- [Moving from the browser version](#moving-from-the-browser-version)
- [Update](#update)
- [Uninstall](#uninstall)
- [Using Claude Deck](#using-claude-deck)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [Cost, privacy and your files](#cost-privacy-and-your-files)
- [Troubleshooting](#troubleshooting)
- [Contributing](#contributing)
- [License](#license)

## Requirements

| Needed | Why | Get it |
|---|---|---|
| **Windows 11**, or Windows 10 version 2004 or later | Claude Deck is a Windows program | |
| **The .NET 8 SDK** | builds Claude Deck on your PC | the installer offers it (`winget install Microsoft.DotNet.SDK.8`) |
| **Claude Code**, signed in | the sessions themselves | the installer offers its official installer; [Claude Code docs](https://code.claude.com/docs) |
| **The Microsoft Edge WebView2 Runtime** | draws the terminal pane | part of Windows 11; the installer offers it otherwise (`winget install Microsoft.EdgeWebView2Runtime`) |
| **Git** | to download and update Claude Deck | the installer offers it (`winget install Git.Git`) |
| **winget** | installs the four above | part of "App Installer" from the Microsoft Store ([aka.ms/getwinget](https://aka.ms/getwinget)); present on current Windows 10 and 11 |

The installer checks each of these and offers to install what is missing, so the only thing to
have is Windows and a network connection.

**Where the folder has to be.** The program is built on your own PC, and many managed PCs run a
Microsoft Defender rule that blocks programs Windows has not seen before. Keep this folder under a
location your organization's Defender policy excludes from that rule. Whoever manages Defender on
your PC can tell you which folders those are.

## Install

### Install with the installer

Download `ClaudeDeck-<version>-x64.msi` from the
[latest release](https://github.com/BPT-CIPP/Claude-Deck/releases/latest) and open it. It installs
for your Windows user under `%LOCALAPPDATA%\Programs\Claude Deck` (no administrator prompt), adds a
**Claude Deck** Start menu shortcut, and lists Claude Deck in Settings > Apps. It carries its own
.NET runtime; the Microsoft Edge WebView2 Runtime (part of Windows 11) and Claude Code are the two
things to have on the PC.
A newer version installs over an older one (and so does the same version), and uninstalling leaves
your data folder alone. An installed copy checks GitHub's latest release when its window opens and
offers **Open release page** when one is newer, once that release's installer is attached.
Per-machine install and the optional desktop shortcut:
`msiexec /i ClaudeDeck-<version>-x64.msi ALLUSERS=1 DESKTOPSHORTCUT=1` from an elevated prompt.

Good to know:
- A per-user and a per-machine install do not see each other. Pick one per PC; to switch, uninstall
  the first.
- Settings > Apps lists a per-user install too. Windows Installer writes that entry itself.
- `DESKTOPSHORTCUT=1` is remembered: later upgrades keep the desktop shortcut without it. A
  desktop shortcut made in Preferences > Shortcuts is the program's own and stays after uninstall.
- Uninstalling removes the program, its Start menu shortcut and the **Start with Windows** entry.

### Build from source

One script, `Start-ClaudeDeckApp.ps1`, takes a PC from nothing to a running Claude Deck. Run it as
the Windows user who will use Claude Deck.

### From nothing

On a PC with no copy of Claude Deck, paste this into Windows PowerShell:

```powershell
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; $s = Join-Path $env:TEMP 'Start-ClaudeDeckApp.ps1'; Invoke-WebRequest -UseBasicParsing 'https://raw.githubusercontent.com/BPT-CIPP/Claude-Deck/main/Start-ClaudeDeckApp.ps1' -OutFile $s; powershell -NoProfile -ExecutionPolicy Bypass -File $s
```

It downloads the script to a temporary file and runs it. The script offers Git if needed, asks
which folder to put Claude Deck in (press Enter for a `Claude-Deck` folder in your user profile,
or type a folder your organization's Defender policy allows), downloads Claude Deck there, and
installs it as below. The folder cannot be under the Windows folder or Program Files, nor inside
another git working tree. To skip the folder question, add `-InstallTo <folder>` after `-File $s`;
setup with `-Yes` needs `-InstallTo`.

### From a copy you already have

In the Claude-Deck folder (a clone, or an unzipped download):

```powershell
powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeckApp.ps1
```

A copy that has never been built gets the full setup, unless a **Claude Deck** shortcut already
starts another copy: then this copy is built and started, the shortcuts stay as they are, and the
script says to run `-Install` to make this copy the one the shortcuts start. `-Install` does the
full setup at any time, for example after moving the folder.

### What it installs and asks

Each step is a yes/no question that defaults to No; `-Yes` answers Yes to all of them, for setup
without anyone at the keyboard. winget may still show a Windows administrator prompt (UAC) for
machine-wide installs such as Git, the .NET SDK and the WebView2 Runtime. With `-Yes`, a Claude Code
that is not signed in stays that way (its sign-in needs a browser); the script prints the command
to run later, `claude auth login`.

- **Git**, **the .NET 8 SDK** and **the WebView2 Runtime**, when missing, with winget. Without
  winget, it says how to get "App Installer" and gives the download link for each.
- **Claude Code**, when missing, with its official installer, then its sign-in in your browser.
- Then it builds Claude Deck into `app\` beside the source, creates **Claude Deck** shortcuts on the
  desktop and in the Start menu, and starts it, with a short guided tour the first time.

### Where the folder has to be

The folder must sit under a location your organization's Defender policy excludes from the rule
that blocks programs Windows has not seen before (see [Requirements](#requirements)). The script
prints this reminder when it asks for the folder.

### Pin it

Preferences > Shortcuts has a **Pin to taskbar** button, which asks Windows to pin it (Windows
shows its own confirmation). Right-clicking its taskbar button and choosing **Pin to taskbar** does
the same.

The shortcuts point at the folder you installed from. If you move the folder, run the installer
again from the new location. Preferences > Shortcuts > **Add desktop shortcut** reads the
desktop shortcut it finds: it says so when it already points at this copy, and when it points at a
folder that is gone it offers to replace it.

```powershell
.\Start-ClaudeDeckApp.ps1                   # starts it; builds first if its source changed (close Claude Deck first for that)
.\Start-ClaudeDeckApp.ps1 -Install          # the full setup: checks and offers what is missing, builds, shortcuts, starts
.\Start-ClaudeDeckApp.ps1 -Yes -Install     # the same, answering Yes to every install question
.\Start-ClaudeDeckApp.ps1 -Build            # builds again, whether or not anything changed (close Claude Deck first)
.\Start-ClaudeDeckApp.ps1 -InstallStartup   # starts it each time you sign in (also Preferences > About > Start with Windows)
.\Start-ClaudeDeckApp.ps1 -RemoveStartup    # stops starting it at sign-in
.\Start-ClaudeDeckApp.ps1 -InstallShortcut  # makes the shortcuts again
```

## Moving from the browser version

Claude Deck 2.0.0 retired the browser version (the Node server in an Edge window). On a PC that
ran it, update the copy first (`git pull` in your Claude-Deck folder), then run the script there
(see [Install](#install)). The installer stops the browser version if it is still running, and removes its **Start Claude Deck**
shortcuts and its **Claude Deck** sign-in task. Your preferences, History folders and names, and
settings backups carry over: the app reads the same data folder (`%LOCALAPPDATA%\ClaudeDeck`). If
you installed the browser version as an app from Edge, remove it from `edge://apps`.

The browser version's **Start Claude Deck** shortcuts and its sign-in task ran
`Start-ClaudeDeck.ps1`, which Claude Deck 2.6.0 removed, so they stop working until the install
command has run once.

## Update

Claude Deck checks GitHub for a newer version each time its window opens, and says so only when
there is one: **Claude Deck X is available**, with **Update and restart**. That updates the folder,
closes the window (ending its sessions, which you can resume), rebuilds Claude Deck and opens it
again; if the rebuild fails, its window stays open with the reason, which is also saved in
`%LOCALAPPDATA%\ClaudeDeck\update-error.log`. To check right away, choose **Preferences → About → Check for updates**; if Git is
missing, that offers to install it with `winget`. It updates only a copy on `main` with no changes of its own,
and leaves any other copy as it is. To update by hand:

```powershell
cd <your Claude-Deck folder>
git pull
.\Start-ClaudeDeckApp.ps1    # close Claude Deck first; it rebuilds since the source changed
```

**Checking a copy.** Each [release](https://github.com/BPT-CIPP/Claude-Deck/releases) has a
`claude-deck-vX.Y.Z-manifest.json` listing every file with its size and SHA-256. To confirm a
folder holds exactly that release (**Preferences → About → Version** shows which one you're
running), download the manifest and run, from the folder (this needs Node.js):

```powershell
node tools\release-manifest.js verify <path to the manifest>
```

It names any file that's missing or different, and ignores files that aren't part of Claude Deck
(the built program, logs, your `CLAUDE.local.md`). A clone of `main` can be ahead of the latest
release; to check one release exactly, `git checkout vX.Y.Z` first.

### Updating Claude Code

Claude Deck uses whichever Claude Code is installed, and notices within a minute when that changes.
Claude Code also updates itself in the terminal sessions it runs. Every 6 hours Claude Deck looks
up the newest Claude Code, and when there is one says **Claude Code X is available** with **Update
now**, which runs Claude Code's own `claude update`. **Preferences → Claude Code** shows the version
and **Update Claude Code now**. Sessions already running keep the version they started with; if
Claude Code is in use and can't be replaced, end the sessions running it and update again.

## Uninstall

From your Claude-Deck folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeckApp.ps1 -Uninstall
```

This removes the shortcuts and the start-with-Windows entry, and anything the browser version left
behind. It keeps your Claude Deck data
(`%LOCALAPPDATA%\ClaudeDeck`), the built program and Claude Code's own files; delete the data
folder and the Claude-Deck folder to remove those too.

## Using Claude Deck

**New session** (Ctrl+N) asks for a folder and options (model, effort, permission mode and more,
with presets you can save); **Ctrl+Shift+N** starts one in your default folder. The session is
Claude Code itself: every key goes to it except the few the window keeps
([Keyboard shortcuts](#keyboard-shortcuts)), so `/` commands, permission prompts, plan mode,
Shift+Tab, Esc Esc and the rest work as in its terminal. Take the guided tour again any time from
**Preferences → About → Take the tour**.

| Area | What you get |
| --- | --- |
| **Sessions** | The session list by lane (*Needs you*, *Working*, *Idle*, *Ended*), each with its status lamp, and the selected session's terminal beside it. A trash can on Idle and Ended rows closes a session in two steps: on an idle row it ends the session and moves it to *Ended*, and on an ended row it removes it from the list; **Delete** does the same for the selected row. Right-click a session for its actions: resume or end, remove, changes, open folder, rename, tag, copy. Sessions started in other terminals are listed too: read their conversation in the formatted reader, end them, or continue them in the window. Drop files or images onto a session's terminal and their paths are typed into the prompt for you to review. Idle sessions can end themselves after a time you choose, optionally compacting first (**Preferences → Sessions list**), and move to *Ended* with their conversation intact; one with a background subagent or command still running is left alone. Ended sessions leave the list after a number of days you choose (same place); their conversations stay in History. |
| **Session menu** | **More** in the session's header holds everything that isn't a button there (and, as the window narrows, the buttons it no longer has room for, Open folder first): rename, tag, copy, **Copy last reply**, **Export...**, **Redraw screen**, hide details, and Claude Code's own controls for the session: **Model** and **Effort** (pick one and it's set), **Rewind...**, **Plugins...**, **MCP servers...** and **Config...** (they open Claude Code's own screens). Those type the command into the session's Claude Code, so they work while it's idle; a draft you'd started comes back with **Up**. |
| **Session facts** | Under the header: folder, branch, model and tokens (click **Tokens** for the breakdown), a context meter with **Compact** from 70%, and an "N subagents" pill that opens a read-only inspector of the session's subagents. |
| **Tags** | Name and color your sessions and conversations. The seven built-in tags can be renamed, recolored (with a color picker), reset or deleted, and you can add your own: in **Preferences → Tags**, or with **New tag...** at the end of any tag menu. Deleting a tag leaves what had it untagged. |
| **History** | Every past conversation, by folder, by date or by tag, with search. Read one in the formatted reader (Markdown, tool calls, find), resume or fork it, or **Export...** it as Markdown or plain text; check several to move, tag or delete them together, with Undo, or drag them onto a folder heading. The folder filter opens as a tree of the folders holding conversations, each with its count. |
| **Changes** | The files Claude changed in each turn, with diffs. Restore the files to before a turn, and Undo the restore. |
| **Claude Code settings** | Your user and project `settings.json` files and `CLAUDE.md`, plugins (turn them on and off, browse and install), plugin marketplaces, and MCP servers. Every save backs up the previous file first, and a save is refused if Claude Code changed the file since you opened it. |
| **Plan usage** | Your 5-hour limit at a glance, and the weekly limits a click away: the same numbers as `/usage` in Claude Code, with the conversations that used the most tokens this week. |
| **Notifications** | A Windows notification (and optional sound) when a session needs you or finishes. The mascot on the taskbar button and in the title bar sweats while a session works and gets an amber dot when one needs you. |
| **Search** | **Ctrl+K**: jump to a session, open a conversation or run a command. Claude Code settings and Preferences each have their own search box (**/** or **Ctrl+F** goes to it): Settings suggests matching settings and pages and opens them, and Preferences shows only the matching rows. |
| **Preferences** | Six themes (Match Windows, Light, Dark, High contrast, Warm paper, Claude), text, heading and code fonts, whether the mascot animates, your default folder, notifications, ending idle sessions automatically, desktop and taskbar shortcuts (buttons that add them), and start with Windows. |

## Keyboard shortcuts

Press **?** outside the terminal for the full list.

| Keys | Does |
|---|---|
| **Ctrl+N** | New session |
| **Ctrl+Shift+N** | Start a session right away in your default folder |
| **Ctrl+Tab** / **Ctrl+Shift+Tab** | Next / previous session |
| **Ctrl+K** | Search sessions, history and commands |
| **Alt+1** … **Alt+4** | Sessions, History, Claude Code settings, Preferences |
| **Alt+1** or **F6** on Sessions | Leave the terminal for the session list, and go back |
| **F2** | Rename |
| **Shift+Enter** | In a session's prompt: a line break, without sending |
| **Ctrl+V** / **Ctrl+Shift+V** | In a session's terminal: paste text (an image on the clipboard is attached) |
| **Ctrl+Shift+C** | In a session's terminal: copy the selection |

Every other key in a session's terminal is Claude Code's own.

## Cost, privacy and your files

- **No API calls of its own.** Claude Deck reads what Claude Code writes and runs your own
  `claude`. It makes three network requests by itself: the plan-usage check (account metadata from
  `api.anthropic.com`, the request Claude Code's `/usage` makes; no model runs), which reads your
  Claude sign-in token, never changes it, and sends it nowhere else; the update check, a `git fetch`
  from GitHub as the window opens and when you click **Check for updates**, which changes nothing
  unless you choose to update; and the newest Claude Code version from npm's public list of
  releases, every 6 hours, skipped when Claude Code's own updates or its non-essential network
  traffic are turned off.
- **Reading Claude Code's model list.** When the installed Claude Code version is new to Claude
  Deck, it starts Claude Code once in the background to read the models it offers, then closes it.
  No prompt is sent and no MCP servers start.
- **Your Claude plan only.** Claude Deck starts a session only when Claude Code will use your plan.
  It looks for what would make Claude Code bill an Anthropic API account or a cloud provider
  instead (an API key or token, an `apiKeyHelper`, or a Bedrock or Vertex switch) in the
  environment and in Claude Code's settings (managed, user, the project's own, and a `--settings`
  argument), and says what it found. The only way past it is **Preferences → Billing → Allow API
  billing**, which is off by default and asks again before it turns on.
- **Claude Deck's data** is in `%LOCALAPPDATA%\ClaudeDeck`: preferences, the session list, the
  History index, your tags (`tags.json`), the folders, names and tags you gave conversations, the window's layout,
  settings backups, undo copies, files you dropped on a session (`attachments`), its trash and its log (`logs\claude-deck.log`).
- **Claude Code's files** (`%USERPROFILE%\.claude`) change only when you save in the settings
  editor (after a backup) or delete a conversation from History (moved to Claude Deck's trash, kept
  for 30 days). **Restore** in Changes changes your project files, after saving their current
  versions for Undo.
- **Plugins, marketplaces and MCP servers** are changed by Claude Code itself (`claude plugin ...`,
  `claude mcp ...`), only when you ask.

## Troubleshooting

**"Running scripts is disabled on this system."** Use the full installer command above; it runs the
script with `-ExecutionPolicy Bypass` for that one run, without changing your PC's policy. If you
downloaded a ZIP instead of cloning, unblock the files first: `Get-ChildItem -Recurse | Unblock-File`.

**"Access is denied" when Claude Deck starts.** Defender blocked the program built on your PC: the
folder is outside a location your organization's Defender policy excludes. Move or clone it into
one, then run `-Install` again.

**The .NET 8 SDK is missing.** Run `-Install` and answer **Yes** when it offers to install it. If
that isn't offered (no `winget` on the PC) or fails, install it from
[dotnet.microsoft.com](https://dotnet.microsoft.com/download), open a *new* PowerShell window, and
run the installer again.

**"Claude Code was not found."** Check that `claude --version` works in a terminal. If Claude Code is
installed somewhere unusual, set its location under **Preferences → Claude Code**.

**No notifications.** Check they're on under **Preferences → Notifications**, and use **Send a
test**: Windows shows them only when notifications are on for Claude Deck in Windows Settings.

**Plan usage is empty.** It needs Claude Code signed in with a Claude plan. API-key setups have no
plan limits to show.

**Something went wrong and you want to know why.** Claude Deck keeps a log: **Preferences → About →
Data folder → Open**, then `logs\claude-deck.log`. Errors can name folders and files, so read it
over before attaching it to an issue.

## Contributing

Changes go through feature branches and pull requests; see
[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md). How it works: [docs/NATIVE-APP.md](docs/NATIVE-APP.md).
Testing: [docs/TESTING.md](docs/TESTING.md). Instructions for AI coding agents are in
[CLAUDE.md](CLAUDE.md).

## License

[MIT](LICENSE) © Bastionpoint Technology.

Includes [xterm.js](https://github.com/xtermjs/xterm.js) (MIT, `public/vendor/xterm/LICENSE`) for
the terminal pane, and a snapshot of
[SchemaStore's Claude Code settings schema](https://json.schemastore.org/claude-code-settings.json)
(Apache-2.0) for the settings editor.

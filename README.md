# Claude Deck

One window for all your Claude Code sessions on Windows. Start sessions in any folder, see what
every session is doing at a glance, reply to them, approve what they want to do, watch their
subagents, review and undo the files they changed, and pick up old conversations from history. It
also edits your Claude Code settings.

- **No extra cost.** Claude Deck never calls the Claude API. Everything it shows comes from files
  Claude Code already writes, and your sessions run your own `claude` with your sign-in, so they use
  your plan exactly as any Claude Code session does.
- **Nothing extra to install.** No npm packages, no new executables. It runs on Node.js, Windows
  Terminal, Microsoft Edge, Git and your existing Claude Code, so it works on managed PCs that block
  unfamiliar executables.
- **Private to your PC.** It listens on `127.0.0.1` only, behind a per-install token.

## Contents

- [The native app](#the-native-app)
- [Requirements](#requirements)
- [Install](#install)
- [Pin it to the taskbar](#pin-it-to-the-taskbar)
- [Update](#update)
- [Uninstall](#uninstall)
- [Using Claude Deck](#using-claude-deck)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [Cost, privacy and your files](#cost-privacy-and-your-files)
- [Troubleshooting](#troubleshooting)
- [Known limits](#known-limits)
- [Contributing](#contributing)
- [License](#license)

## The native app

Claude Deck is also a native Windows program: one window, built with WinUI 3, in which every
session is Claude Code's own terminal interface. It keeps the session list with its status lamps,
notifications, History, the change timeline, the Claude Code settings editor, plan usage, the
Ctrl+K search and Preferences, and it reads the same data folder as the browser version described
in the rest of this file. Use one or the other at a time.

**It needs:** Windows 11 (or Windows 10 version 2004 or later), the .NET 8 SDK (which builds it),
Claude Code, and the Microsoft Edge WebView2 Runtime (part of Windows 11). The stand-in used by its
tests needs Node.js; running the app does not.

**Where the folder has to be.** The program is built on your own PC, and many managed PCs run a
Microsoft Defender rule that blocks programs Windows has not seen before. Keep this folder under a
location your organization's Defender policy excludes from that rule. If Windows answers "Access is
denied" when Claude Deck starts, the folder is outside such a location: move or clone it into one,
then install again. Whoever manages Defender on your PC can tell you which folders those are.

```powershell
.\Start-ClaudeDeckApp.ps1 -Install          # checks what it needs, builds, makes the shortcuts, starts it
.\Start-ClaudeDeckApp.ps1                   # starts it; builds first if it hasn't been built or its source changed
                                            # (close Claude Deck first for that; the shortcuts start it without building)
.\Start-ClaudeDeckApp.ps1 -Build            # builds again, whether or not anything changed (close Claude Deck first)
.\Start-ClaudeDeckApp.ps1 -InstallStartup   # starts it each time you sign in (also a switch in Preferences)
.\Start-ClaudeDeckApp.ps1 -Uninstall        # removes the shortcuts; keeps your data and the built program
```

**Using it.** *New session* (Ctrl+N) asks for a folder and options; Ctrl+Shift+N starts one in your
default folder. The session is Claude Code itself, so every key goes to it, except the few the
window keeps: Ctrl+Tab and Ctrl+Shift+Tab (next and previous session), Ctrl+K (search), Ctrl+Shift+N,
Alt+1 to Alt+4 (the views), F2 (rename), and Alt+1 or F6 on Sessions to leave the terminal for the
session list and go back. Press ? outside the terminal for the full list. Sessions started in
other terminals are listed too, with their status, and can be ended or continued in the window.

How it is put together: [docs/NATIVE-APP.md](docs/NATIVE-APP.md).

## Requirements

| Needed | Why | Get it |
|---|---|---|
| **Windows 10 or 11** | Claude Deck is Windows-only | |
| **Node.js 22 or newer**, on PATH | runs the Claude Deck server | [nodejs.org](https://nodejs.org) (LTS), or `winget install OpenJS.NodeJS.LTS` |
| **Claude Code**, signed in | the sessions themselves | [Claude Code docs](https://code.claude.com/docs). Check that `claude` works in a terminal first. |
| **Windows Terminal** | sessions you run in a terminal tab (in-app chats work without it) | built into Windows 11; otherwise `winget install Microsoft.WindowsTerminal` |
| **Microsoft Edge** | the app window and taskbar pin (otherwise it opens in your default browser) | built into Windows |
| **Git** | to download and update Claude Deck (Claude Deck offers to install it if it's missing when it checks for updates) | `winget install Git.Git` |

The GitHub CLI isn't needed: the repository is public. Only a copy cloned from a private fork
needs it, signed in (`gh auth login`), and Claude Deck offers to install it if GitHub asks for a
sign-in.

No administrator rights are needed on a standard Windows setup. Tested with Claude Code 2.1.284 and
Node.js 24 on Windows 11. Newer Claude Code versions usually work; see
[Troubleshooting](#troubleshooting) if something stops updating.

## Install

1. **Download it.** In PowerShell, from the folder you want it in (anywhere you like, for example
   your user folder):
   ```powershell
   git clone https://github.com/BPT-CIPP/Claude-Deck.git
   cd Claude-Deck
   ```
2. **Run the installer**, as the Windows user who will use Claude Deck:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeck.ps1 -Install
   ```
   It checks for Node.js 22+, Windows Terminal, Claude Code and Edge. It offers to install a missing
   Node.js or Windows Terminal with `winget`, and a missing Claude Code with its official installer;
   a missing Edge gets a warning. If Claude Code isn't signed in, it starts Claude Code's sign-in
   (`claude auth login`) so you can finish it in your browser. Then it:
   - creates **Start Claude Deck** shortcuts on the desktop and in the Start menu;
   - registers a **Claude Deck** scheduled task that starts the server when you sign in, as you;
   - starts the server and opens the dashboard, with a short guided tour the first time.
3. **Install it as an app and pin it** (next section), so it gets its own taskbar icon.

The shortcuts and the sign-in task point at the folder you installed from. If you move the folder,
run the installer again from the new location.

**About the sign-in task.** A scheduled task, not a Windows service, because the server has to run
as you in your desktop session to use your Claude sign-in and open terminal tabs and Edge windows.
It restarts the server if it crashes (giving up after 5 crashes in 10 minutes), and leaves it
stopped if you stop it on purpose. It runs with no window: PowerShell under Windows' own console
host (`conhost.exe --headless`), since a hidden PowerShell window still shows as a Windows Terminal
tab when Terminal is your default terminal app. Some managed PCs restrict scheduled tasks, and some
security tools flag a new hidden PowerShell task at sign-in; tell your IT team before rolling Claude
Deck out. You can skip the task entirely and just use the shortcut ([Troubleshooting](#troubleshooting)).

## Pin it to the taskbar

Opened as a plain Edge window, a taskbar pin turns into Edge. Installed as an app, Claude Deck gets
its own name, icon and taskbar button:

1. Open **Claude Deck Preferences → Taskbar app → Install Claude Deck**. If that button isn't
   offered, choose **Open in Edge to install**, then in that Edge tab select the install icon at the
   right end of the address bar (or **…** → **Apps** → **Install Claude Deck**).
2. Right-click the Claude Deck taskbar icon → **Pin to taskbar**.
3. Keep **Start with Windows** on (same section; the installer turns it on), so the server is running
   whenever you click the pin. If it isn't, the app shows *Claude Deck isn't running* with how to
   start it.

After that, the shortcuts and `Start-ClaudeDeck.ps1` open the installed app too.

## Update

Claude Deck checks for a newer version each time its window opens. If GitHub has one, it asks
**Update found: would you like to update Claude Deck now?**, and if you say yes, gets it and
restarts on it. If Git isn't installed, it says so and offers **Install** (with `winget`; Windows
may ask for permission), then checks again. If the check can't run for any other reason (offline,
or a copy that isn't updated from here), it says nothing and Claude Deck carries on. To check right
away, and to see why a check fails, choose **Claude Deck Preferences → Dashboard → Check for
updates**. If GitHub has a newer version, Claude Deck asks, gets it and restarts on it. It needs
only Git (if GitHub asks for a sign-in, as for a private fork, it offers to install the GitHub CLI,
then you sign in with `gh auth login`), and it only updates a copy on `main` with no changes of its
own; otherwise it leaves the copy alone and gives the command to update it by hand (with **Copy
command**). To update by hand anyway:

```powershell
cd <your Claude-Deck folder>
git pull
```

Then choose **Claude Deck Preferences → Dashboard → Restart server**: the server stops, starts again
and the window reloads, with no need to reopen anything. (**Stop server now** stops it until you
start it again with the **Start Claude Deck** shortcut or `Start-ClaudeDeck.ps1`, or next sign in.
The taskbar pin opens the app window but can't start the server.) Open chats end
when the server stops; they come back as *Ended*, and **Resume** (or Enter) continues them. If an update only changed the page itself, reloading the window (Ctrl+R) is enough.

**Checking a copy.** Each [release](https://github.com/BPT-CIPP/Claude-Deck/releases) has a
`claude-deck-vX.Y.Z-manifest.json` listing every file with its size and SHA-256. To confirm a
folder holds exactly that release (**Claude Deck Preferences → Dashboard → Version** shows which one you're running),
download the manifest and run, from the folder:

```powershell
node tools\release-manifest.js verify <path to the manifest>
```

It names any file that's missing or different. Files that aren't part of Claude Deck (logs, your
`CLAUDE.local.md`) are ignored. A clone of `main` can be ahead of the latest release; to check one
release exactly, `git checkout vX.Y.Z` first.

### Updating Claude Code

Claude Deck uses whichever Claude Code version is installed, and notices within a minute when that
changes. Claude Code updates itself only from its own terminal interface (the Inlaid CLI, a Windows
Terminal tab or a terminal of your own), never from native chats. With an npm install, it also
can't update while any session is running it. So Claude Deck checks for a newer version itself, at
start and every 6 hours, and when there is one says **Claude Code X is out** with **Update now**.
That runs Claude Code's own `claude update`, which Claude Code may hold back for a while: Anthropic
releases each version gradually. An update takes from a few seconds to a minute; a note counts the
seconds until it's over, and says when it's trying again because npm was slow to answer. If
sessions are using Claude Code, the update can't replace it; end them (or **Restart server**), then
update again.

**Claude Deck Preferences → Claude Code** shows the version, whether it updates itself (it doesn't
if `DISABLE_AUTOUPDATER` or `DISABLE_UPDATES` is set, and then Claude Deck doesn't check either),
whether a newer one is out, and **Update Claude Code now**. Open chats keep the version they
started with; resume them to use the new one. New models (a new Sonnet, say) appear in the model
menus once Claude Code has updated.

## Uninstall

From your Claude-Deck folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeck.ps1 -Uninstall
```

This stops the server and removes the sign-in task and the shortcuts. It keeps your Claude Deck data
(`%LOCALAPPDATA%\ClaudeDeck`; delete that folder to remove it too) and never touches Claude Code's
own files. If you installed the app from Edge, remove it from `edge://apps`. Then delete the
Claude-Deck folder.

## Using Claude Deck

New to Claude Code? The first time Claude Deck opens, a two-minute guided tour lights up each part
of the page and explains it. Take it again any time from **Claude Deck Preferences → Dashboard →
Take the tour**, or **Ctrl+K → Take the guided tour**.

Each session runs in Claude Deck with one of two chat interfaces, picked under **Chat interface**
when you start it:

- **Claude Deck native** (the default). You read and reply in the dashboard, answer permission
  prompts and questions, stop a turn, or switch model or permission mode, then pick another
  session from the list.
- **Inlaid CLI.** Claude Code's own terminal interface, inside the dashboard window in place of
  the chat: every command, dialog and key exactly as in its terminal (`/config`, `/mcp`,
  `/login`, plan mode, Shift+Tab, Ctrl+B, Esc Esc, Ctrl+V for an image). The session list, lamps,
  notifications, History and Changes work as for a native chat. In the CLI, drag over text to
  copy it (Claude Code selects it and copies it when you let go, as in its terminal; turn that off
  in `/config`). Shift+drag selects without Claude Code, then **Ctrl+Shift+C** copies that
  selection; **Ctrl+Shift+V** pastes. Ctrl+Tab, Ctrl+Shift+N, F2 and Alt+1–4 stay
  Claude Deck's, every other key is Claude Code's. A big paste takes a moment: Windows' console
  takes pasted text at about 10 KB a second (as in Windows Terminal), and Claude Code shows it
  once it's all in; a note says it's on its way. For very large pastes, a native chat takes them
  at once.

**Claude Deck Preferences → New sessions → Chat interface** sets the one New session starts on,
and the one Ctrl+Shift+N, *Resume here* and *Continue here* use. A conversation can also continue
in a **Windows Terminal tab** (the full terminal interface, one tab per session in a shared
window): **Resume in terminal** in History, or **Continue in terminal** in a session's menu. The
dashboard tracks the tab, and **Open terminal** brings it forward.

Any kind can switch to another (**Continue in terminal** / **Continue here** / **Continue as a
chat**) and keep the same conversation. Claude sessions you started elsewhere show up too, and
**Continue here** takes them over.

| Area | What you get |
| --- | --- |
| **Sessions** | The session list on the left, grouped by what each needs: *Needs you* (a permission prompt or question), *Working*, *Idle*, *Ended*. The selected session is in full on the right; an ended chat shows its conversation so far, even after Claude Deck restarts. The trash button on a row ends the session, or removes it once it has ended; **Clear all**, beside *Ended*, removes every ended session listed there at once (after asking). An ended session also leaves the list on its own once it has been ended for 14 days, and its conversation stays in History; change the number of days, or turn this off, under **Claude Deck Preferences → Dashboard → Ended sessions**. |
| **Chat** | Each reply appears whole once Claude has finished it, with its Markdown laid out as Claude Code's terminal shows it (headings, lists, tables, quotes, rules, code blocks, bold, italics and links), while a spinner (with Claude Code's playful verbs and the elapsed time) shows it's working. Tool calls expand to show their input and result. **Enter** sends and **Shift+Enter** adds a line. A long paste (over 800 characters, or more than two line breaks) shows as *[Pasted text #1 +123 lines]*, as in Claude Code, and the full text is sent; paste it again straight after to expand it in the box. Your message in the conversation shows the placeholder too (click it to show the text), and **Claude** marks where Claude's side starts. While Claude works, **Enter** queues your message (marked *Queued* until Claude picks it up) and **Interrupt** stops Claude and sends it now. As in Claude Code's terminal, **↑** in an empty reply box takes queued messages back out of the queue to edit (images included), or otherwise brings back your previous messages, for example the one you just interrupted; **↓** steps forward again. Above the title: the status, how many subagents are running, the folder (copy it, or open it in Explorer) and the session ID. **▾** beside the title opens the session menu: **Rename**, **Tag color**, **Changes**, **Continue in terminal**, **Subagents** and **Config…**, which shows Claude Code's `/config` options (theme, editor mode, auto-compact and the rest) with their current values and changes them through the chat's own Claude Code. One row below changes the model, effort, permission mode, plugins and MCP servers (taking effect from Claude's next step), and shows *Context* (how full Claude's context window is, with **Compact** to summarize the conversation so far), *Current cost* and *Current total tokens* (both for the current conversation, which `/clear` starts afresh), with **End session** at the end. Each finished reply shows how long it took and the tokens it used, including how many were its subagents'. |
| **Slash commands** | Type **/** anywhere in the reply box, as in Claude Code, to list the session's commands and skills; **Enter**, **Tab** or a click fills one in (a command typed out in full is sent). A command at the start of a message runs as a command; one later in the message asks Claude to run it. `/clear` starts a new conversation and, as Claude Code clears its screen, also clears the chat's messages (queued messages stay, and **↑** still recalls your earlier ones). Turn that off under **Claude Deck Preferences → Appearance → /clear**. |
| **Models** | The model menu (in a chat's header, New session and Claude Code Settings) has a flyout for each model, named with its version as your Claude Code reports it: *Opus 5.5 ▸*, *Sonnet 5.5 ▸*, *Fable 5.1 ▸*, *Haiku 4.5 ▸*. Each lists first the choices that follow the newest version: the latest (for example `sonnet`, which moves to the next Sonnet when Claude Code does), the latest with a 1M-token context, and for Opus, Opus while planning. Under *Specific versions* come the versions by model ID, newest first (`claude-opus-5-5`, `claude-opus-4-8`, …), which stay on that version; hover one for its name. **Other model ID…** takes any other. New models appear once Claude Code has updated ([Updating Claude Code](#updating-claude-code)). |
| **Plugins** | **Plugins** in a chat's header lists Claude Code's plugins. *Installed* has a checkbox to turn each one on or off; *Marketplace* lists what your marketplaces offer, grouped by the categories the marketplace gives them (Database, Development, Productivity and so on), with search and **Install**. Changes apply to all your Claude Code sessions, as `/plugin` does, and the chat you're in picks them up right away. If a change would reset Claude's prompt cache mid-conversation (a plugin that adds tools), you're asked first. A plugin that installs by running a command shows you the command before anything runs. |
| **Terminal keys** | The reply box works like Claude Code's prompt. **Ctrl+Enter**, or **Ctrl+X** then **Ctrl+S**, is Claude Code's *send now*: while Claude works, it takes your message next instead of after the turn (Claude Code stops what it's doing to make way; anything queued ahead of it still goes first), and with nothing typed, what's already queued goes now. **Send now** beside the reply box does the same while Claude works. **@** lists files in the chat's folder. **!command** runs a command at once in PowerShell, in the chat's folder, and Claude sees it and its output with your next message. **/btw question** asks Claude something aside, answered above the reply box and kept out of the conversation. **Slash commands**: the ones Claude Code runs in a chat go to it as typed; the ones it runs only in its terminal, Claude Deck does itself where it can (**/status**, **/hooks**, **/permissions**, **/memory**, **/skills**, **/diff**, **/export**, **/copy**, **/plan**, **/add-dir**, **/branch**, **/fork**, **/rewind**, **/tasks**, **/resume**, **/exit**, **/help**), and offers the rest in the Inlaid CLI. **/focus** switches focus view on and off: each turn shows just your prompt, a one-line summary of Claude's steps, and its reply. Every command and what happens to it: [docs/SLASH-COMMANDS.md](docs/SLASH-COMMANDS.md). **Shift+Tab** steps through ask before edits, accept edits and plan mode; at the end of plan mode Claude's plan is shown in full to approve (with or without asking before each edit) or send back. **Ctrl+B** sends what Claude is waiting on to the background (listed above the reply box, with Stop). **Esc Esc** goes back to before one of your messages, optionally putting files back too, and returns that message to the reply box; the conversation as it was stays in History. **Ctrl+R** searches your earlier prompts from Claude Code's own prompt history. Claude Code's suggested next prompt, when it offers one, shows in the empty box (**Tab** takes it). In the conversation, edits show their diff and thinking shows as a collapsed line; Claude's to-do list shows above the reply box when Claude Code has its to-do tools on. **Fast mode** in the header is billed as extra usage on top of your plan, so it needs **Allow API billing**. **Ultracode** beside it (shown when Claude Code offers it: dynamic workflows on, and a model that supports it) lets Claude run multi-agent workflows on its own, at any effort level, for that chat only. The **Config** window lists Claude Code's /config options in alphabetical order. |
| **MCP servers** | **MCP servers** in a chat's header says how many of the chat's MCP servers are connected, and lists them as `/mcp` does: each one's status (*Connected*, with how many tools and the server's version; *Connecting…*; *Failed*, with why; *Needs sign-in*; *Off*) and where it's set up (user, project, claude.ai, a plugin). The checkbox turns a server on or off; like `/mcp`, Claude Code remembers that for the folder, so new sessions there start the same way. **Reconnect** tries a failed server again, and **Sign in** opens the sign-in page of a server that needs it; the list updates once it connects. |
| **Images and files** | Paste images with **Ctrl+V** or **Alt+V** (as in Claude Code), drop image files on the reply box, or use **Image**. Large images are scaled down to fit the API's limits. Drop any other file (a PDF, say, up to 40 MB) on the reply box and its path goes in your message at the cursor, as dropping a file into Claude Code's terminal does. Claude reads it from a copy kept in Claude Deck's data folder, under `attachments\`; the first time, Claude may ask permission to read outside the project folder. A file dropped anywhere else in the window is ignored. |
| **Permission prompts** | *Allow once*, Claude's own suggestion (for example *Always allow Bash(npm test:\*) in this project*), or *Deny*, optionally telling Claude what to do instead. |
| **Questions** | When Claude asks a multiple-choice question, pick one or more options or type your own answer. |
| **Subagents** | When Claude starts a subagent, a panel opens above the conversation listing the subagents it started, from the moment each starts: type, model, time, current step, tool calls and tokens. Click one for everything it did, live: its instructions, every step with results, and token usage (input, output, cache). **Stop** ends a running one. **✕** closes the panel until another subagent starts; **Subagents** in the session menu opens it again. |
| **Changes** | **Changes** in the session menu shows the files Claude changed in each turn, with line counts and diffs. **Restore to before this turn** puts those files back (it lists what it will do first), and **Undo** reverses the restore. The conversation itself isn't changed. |
| **New session** | The chat interface (Claude Deck native or Inlaid CLI), folder (browse, pinned, recent), name, color, new or continue-latest, model, effort, permission mode, git worktree, extra folders, extra arguments and a first prompt. Shows the exact `claude` command. Save setups as presets. |
| **History** | Every past conversation, filed by folder: one folder per working directory, as Claude Code keeps them, most recently active first. Click a folder to open it in place and see its conversations; drag a conversation onto another folder to move it there (Claude Code's own files aren't touched, and it still resumes from the folder it was started in; a moved conversation says where it came from, with a button to put it back). The folder button on a conversation moves it to any folder on the PC, chosen in Claude Deck's folder picker. **Reorganize**, History's third view beside **Folders** and **List**, shows History as a map of bubbles: a large bubble for each folder (folders inside another hang off it, always radiating outward from it) and a small one for each conversation around its folder. Drag a conversation onto a folder's bubble, or pick conversations, pick a folder and choose **Move**; pick a folder alone and **Add subfolder** makes a new folder inside it. **Show empty folders** puts every folder on the PC within reach as a place to move to: the map starts at the drives, double-clicking a folder opens or closes it, and a folder with more than 16 inside shows them a page at a time, with letter tabs (A-C, D-J, ...) to pick the page. An empty folder with nothing open under it is a hollow bubble with its name written along its line, so it packs as closely as a conversation. **Spacing** sets how long the lines between folders may be: lowering it draws the longest lines in first, each folder sliding in along its line only as far as it goes without touching anything (all the way right leaves the lines as laid out). **Delete** deletes the picked conversations (to the trash, with **Undo delete**), or, with only a folder picked, moves that folder on disk to the Windows Recycle Bin after a confirmation showing its full path; folders Windows, Claude Code or Claude Deck need, drives, and folders a session is open in are refused. Scroll zooms, dragging the background pans, and **Fit** shows the whole map. A session renamed in Sessions is listed under that name here. The pencil at the end of a folder's line (or **F2** on it) gives the folder a name in History, such as *Client work* for a long path; the folder on disk keeps its own name, and an empty name shows the path again. **List** shows everything in one list by day instead; the choice is remembered. Search and the folder filter work in both, and find folders by their names too. Drag the line between the list and the preview to make the list wider or narrower, as in Sessions (double-click it to go back to the usual width). Preview a conversation, then **Resume here**, **Resume in terminal** or **Fork a copy**. The trash button deletes a conversation you don't need (with **Undo**; open conversations can't be deleted). |
| **Plan usage** | On the bar across the top: your current session and weekly limits, the same numbers as `/usage` in Claude Code. Click for every limit and reset time. **Most tokens this week**, at the bottom of that dropdown, lists the conversations that used the most (subagents included) since your plan's weekly limit reset, or in the last 7 days; **Show all** lists every one. |
| **Notifications** | A desktop notification (and optional chime) when a session needs you or finishes. The taskbar icon's mascot sweats while anything is working and gets an amber dot when a session needs you. |
| **Claude Code Settings** | Edits your user, project and project-local `settings.json`, and your user and project `CLAUDE.md`, with a form for every setting, plus raw JSON. Every save backs up the previous file first, and a save is refused if Claude Code changed the file since you opened it. **Plugin marketplaces** lists where Claude Code finds plugins, and adds, updates or removes them. **MCP servers** lists the servers Claude Code is set up to start, for every project and (with a project folder chosen) that project's shared `.mcp.json` ones and your own for it, and adds or removes them through Claude Code's own `claude mcp` commands. A command server takes a command, arguments and environment variables; an HTTP or SSE server takes a URL and headers. Environment variable and header values are never shown. |
| **Search everything** | **Ctrl+K**: jump to a session, resume a conversation or run a command. |
| **Themes and fonts** | **Claude Deck Preferences → Appearance**: Match Windows, Dark and Light, plus twelve more (Claude, Midnight, Graphite, Nord, Dracula, Forest, Ocean, Solarized Dark, High Contrast, Sepia, Solarized Light, Rose). **Text font** (messages, lists, controls, names and paths, across every view), **Label font** (the capitals on plates and labels) and **Code font** (code, diffs, commands, settings editors and the Inlaid CLI; fixed-width fonts only) pick from fonts that come with Windows; one this PC doesn't have is shown but can't be picked. |

## Keyboard shortcuts

Press **?** in Claude Deck for this list.

| Keys | Does |
|---|---|
| **Ctrl+Shift+N** | Start a new chat right away in your default folder (Claude Deck Preferences → New sessions), with Claude Code's own settings for model, effort and permissions. Works from anywhere in Sessions, even while typing a reply |
| **F2** | Rename the selected session, even while typing a reply |
| **↑ ↓ ← →** | Move between sessions |
| **Enter** | Open the selected session; resume it if it's an ended chat |
| **Esc** in an empty reply box | To the session list |
| **↑** / **↓** in an empty reply box | Take queued messages back to edit; otherwise step through your earlier messages |
| **Ctrl+Enter**, or **Ctrl+X** then **Ctrl+S** | Send now: while Claude works, it takes your message next (Claude Code's send-now key) |
| **Ctrl+Tab** / **Ctrl+Shift+Tab** | Next / previous session, even while typing a reply |
| **Ctrl+W** | End the selected chat or terminal in the window (with Undo). On an ended one, remove it. Asks first if Claude is mid-task. |
| **Ctrl+Shift+C** / **Ctrl+Shift+V** in a terminal here | Copy a Shift+drag selection / paste (a plain drag is copied by Claude Code itself). Every other key in the terminal is Claude Code's own, except Ctrl+Tab, Ctrl+Shift+N, F2 and Alt+1–4 |
| **Ctrl+K** | Search sessions, history and commands |
| **/** | Filter |
| **Alt+1** … **Alt+4** | Sessions, History, Claude Code Settings, Claude Deck Preferences |
| **Ctrl+B** | Narrow the session list to its lamps, or widen it again |
| **Ctrl+S** | Save Claude Code Settings |

Ctrl+Tab and Ctrl+W work in the installed Claude Deck app window. In a plain Edge tab, Edge keeps
them for its own tabs.

## Cost, privacy and your files

- **No API calls, no extra cost.** Claude Deck reads what Claude Code writes and relays what you
  type to your own `claude`. The one network request it makes on its own is the plan-usage check
  (account metadata from `api.anthropic.com`, the same request Claude Code's `/usage` makes; no
  model runs). It reads your Claude sign-in token for that, never changes it, and sends it nowhere
  else. The update check fetches from GitHub with `git` (no sign-in: the repository is public), when the
  window opens and when you click **Check for updates**, and only for a copy cloned from GitHub on
  `main`. It changes nothing unless you choose to update. And at start and every 6 hours it reads
  the newest Claude Code version from npm's public list of releases (no sign-in, nothing sent
  about you), to tell you when there's an update; it's skipped if Claude Code's own updates are off
  or `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC` is set.
- **Reading Claude Code's model list.** When there's no list yet for the installed Claude Code
  version, Claude Deck starts Claude Code once in the background, reads the models it offers from
  its startup handshake, and closes it. No prompt is sent, so no model runs, no MCP servers are
  started, and Claude Code's non-essential network traffic is turned off for that run. **Update Claude Code now** runs Claude Code's own `claude update`, only when you click it.
- **Your Claude plan only.** Claude Deck won't start a session if Claude Code is set up to bill an
  Anthropic API account or a cloud provider instead of your plan: an `ANTHROPIC_API_KEY` or similar,
  an `apiKeyHelper`, or a Bedrock or Vertex switch. It looks in Claude Deck's own environment and
  Windows' stored user and machine environment (what terminal tabs get), and in Claude Code's
  settings: managed (`managed-settings.json`, its `managed-settings.d` folder and the `ClaudeCode`
  registry policy), your user settings, the project's `.claude\settings.json` and
  `.claude\settings.local.json`, and a `--settings` file or JSON in a session's extra arguments. It
  shows a warning saying what it found. The only way past it is **Claude Deck Preferences → Billing →
  Allow API billing**, which is off by default and warns again before it turns on.
- **Local only.** The server listens on `127.0.0.1:47821` (or another free port) and requires a
  per-install token, so other web pages and other PCs can't use it.
- **Claude Deck's data** is in `%LOCALAPPDATA%\ClaudeDeck`: preferences, open chats, settings
  backups, undo copies, its trash, Claude Code's model list, where you've moved conversations in
  History's folder view (`history-folders.json`), the names you gave folders there
  (`history-folder-names.json`) and the names you gave sessions (`history-titles.json`), and copies of files you dropped on a chat
  (`attachments\`).
- **Claude Code's files** (`%USERPROFILE%\.claude`) are changed only when you save in the settings
  editor (after a backup) or delete a conversation from History (moved to Claude Deck's trash, kept
  for 30 days). **Restore to before this turn** changes your project files, after saving their
  current versions for Undo.
- **Plugins** are installed, turned on or off, and their marketplaces added, updated or removed
  by Claude Code itself (`claude plugin ...`), only when you ask. Installing or updating downloads
  from the marketplace's source, usually GitHub. Claude Deck doesn't touch the plugin files.
- **`!` commands** run on this PC, in Windows PowerShell in the chat's folder, only when you type one.
  **Ctrl+R** reads Claude Code's prompt history (`history.jsonl` and its paste cache) without
  changing it.
- **MCP servers** are turned on or off, or reconnected, by the chat's own Claude Code, and added or
  removed in Settings by Claude Code's own `claude mcp add-json` / `claude mcp remove`, only when
  you ask. Their keys (environment variable and header values) stay with Claude Code and never
  reach the page.

## Troubleshooting

**"Running scripts is disabled on this system."** Use the full installer command above; it runs the
script with `-ExecutionPolicy Bypass` for that one run, without changing your PC's policy. If you
downloaded a ZIP instead of cloning, unblock the files first: `Get-ChildItem -Recurse | Unblock-File`.

**"Node.js was not found on PATH."** Run the installer (`-Install`) and answer **Yes** when it offers
to install Node.js. If that isn't offered (no `winget` on the PC) or fails, install Node.js 22 or
newer yourself, then open a *new* PowerShell window (an existing one won't see the updated PATH) and
run the installer again.

**"Claude Code was not found."** Check that `claude --version` works in a terminal. If Claude Code is
installed somewhere unusual, set its location under **Claude Deck Preferences → Claude Code → Program**.

**The sign-in task couldn't be created, or your security tool flags it.** Claude Deck works without
it: start it with the **Start Claude Deck** shortcut, and leave **Start with Windows** off. To create
only the shortcuts: `powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeck.ps1 -InstallShortcut`.

**A PowerShell or Windows Terminal window keeps printing "Claude Deck is already running".** That's
the sign-in task's supervisor, from before 1.9.0, when it could show a window. Closing it is safe.
Turn **Start with Windows** off and on again (**Claude Deck Preferences → Taskbar app**), or run
`powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeck.ps1 -InstallStartup`, to update the
task so it runs with no window.

**A new model isn't in the model menu.** The menu lists what your Claude Code offers. Update Claude
Code (**Claude Deck Preferences → Claude Code → Update Claude Code now**), then open the menu again.

**MCP servers often show as failed in chats ("connection timed out after 30000ms").** Claude Code
gives each MCP server 30 seconds to start. Servers run through `npx` or `uvx` (especially with
`@latest`, which asks the registry every time) can take longer, most often on the first start in
a while. A sign-in task set up by an earlier Claude Deck made it worse: it ran the server, and so every chat
and MCP server, at Windows' background priority (low CPU, disk and memory priority). Claude Deck
asks to fix it when its window opens (and **Claude Deck Preferences → Taskbar app** offers **Update
the task**); then sign out of Windows and back in (Restart server keeps the old priority). Until you
do, it reminds you once per window. Reconnect a server from a chat's **MCP servers** menu.
To give servers longer, set `MCP_TIMEOUT` (milliseconds) in Claude Code's settings `env`.

**Update Claude Code says npm didn't answer in time.** `claude update` gives npm 5 seconds to name
the newest version, and npm's first run in a while can take longer. Claude Deck tries three times;
if all three time out, wait a few minutes and try again, or run `claude update` in PowerShell. This
has nothing to do with your Claude sign-in, whatever Claude Code's own hint about `npm whoami` says.

**Something went wrong and you want to know why.** Claude Deck keeps a log: **Claude Deck
Preferences → Dashboard → Data folder → Open**, then `logs\claude-deck.log` (older entries in
`claude-deck.1.log` to `.3.log`; about 4 MB at most). It has the server's starts and stops, errors,
Claude Code version changes, and everything **Update Claude Code now** printed. It holds Claude
Deck's own messages, not your conversations, and leaves out Claude Deck's access token; errors can
name folders and files, so read it over before attaching it to an issue.

**The window says "Claude Deck isn't running".** Start it with the **Start Claude Deck** shortcut,
then choose **Try again**. To see the server's own messages, run
`powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeck.ps1 -Foreground` (Ctrl+C stops it).

**The installed app can't connect, but the shortcut works.** The installed app expects port 47821.
If another program took that port, Claude Deck moves to a different one. Close the other program (or
find it with `Get-NetTCPConnection -LocalPort 47821`), then stop and restart Claude Deck.

**The taskbar pin opens a plain Edge window.** Install the app first ([Pin it to the
taskbar](#pin-it-to-the-taskbar)), then pin the Claude Deck icon that appears.

**Ctrl+Tab or Ctrl+W doesn't work.** They only reach Claude Deck in the installed app window.

**No desktop notifications.** Turn them on under **Claude Deck Preferences → Notifications** and allow them when
Edge asks. Keep the Claude Deck window open (minimized is fine).

**Plan usage is empty.** It needs Claude Code signed in with a Claude plan. API-key setups have no
plan limits to show. If it says the sign-in expired, it renews the next time a Claude session runs.

**Terminal sessions don't open.** Windows Terminal is missing (`wt.exe`). Install it, or use chats.

**Terminal sessions stay at "Starting" after a Claude Code update.** Claude Deck reads status files
Claude Code doesn't document, and an update may have changed them. Chats aren't affected. Report it
([Contributing](#contributing)).

## Known limits

- **Chats don't have the terminal's full-screen pickers** (for example `/config` or `/resume`). Use
  **Continue in terminal** for those.
- **Some of Claude's longer mid-task notes don't appear in chats.** Claude Code saves them only as
  short "thinking" summaries, which Claude Deck doesn't show. Final answers always appear.
- **Tab order.** In the shared terminal window, **Open terminal** picks the tab by launch order.
  Dragging tabs around can land it on the wrong one; **Claude Deck Preferences → Windows Terminal** can open a
  separate window per session instead.
- **Outside sessions** (started in your own terminals) can't be brought to the front. **Continue
  here** stops them there and continues the conversation as a chat.
- **After a restart**, images in earlier messages show as "1 image attached", the Subagents list
  starts fresh, and **Changes** is empty for turns from before Claude Deck started tracking them.
- **Dropped files stay with their chat.** The copies under `%LOCALAPPDATA%\ClaudeDeck\attachments`
  are kept while the chat is listed (so it can be resumed), and removed when it's removed from the
  list.

## Contributing

Changes go through feature branches and pull requests; see
[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md). How it works: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
Testing, including a throwaway sandbox that uses the real Claude Code with no API cost:
[docs/TESTING.md](docs/TESTING.md). Instructions for AI coding agents are in [CLAUDE.md](CLAUDE.md).

## License

[MIT](LICENSE) © Bastionpoint Technology.

Includes a snapshot of [SchemaStore's Claude Code settings schema](https://json.schemastore.org/claude-code-settings.json)
(Apache-2.0) for the settings editor, a trash icon from [Heroicons](https://heroicons.com) (MIT), and
spinner verbs from [claude-code-spinner-verbs](https://github.com/wynandw87/claude-code-spinner-verbs),
which declares no license.

# CLAUDE.md

Guidance for Claude Code working in this repository.

> **Personal overrides:** if `CLAUDE.local.md` is present in the repo root, read it first. It holds
> one contributor's machine-specific setup (GitHub account, auth, local workflow notes), is
> gitignored, and takes precedence for that contributor.

## Project overview

Claude Deck is a Windows program for Claude Code sessions: C#, .NET 8, a WinUI 3 window, whose
sessions are Claude Code's own terminal interface (in a pseudo-console, drawn by a vendored xterm.js
in the window's one WebView2 pane), plus the session list, History, a change timeline and a Claude
Code settings editor. It is installed from the signed MSI (`installer/`), or built on the PC from
this repo. **Read [docs/NATIVE-APP.md](docs/NATIVE-APP.md) before working on it.**

- `ClaudeDeck.sln`: `src/ClaudeDeck.Core` (logic, each file with its tests), `src/ClaudeDeck.App`
  (the window), `test/ClaudeDeck.Tests` (xunit). `Start-ClaudeDeckApp.ps1`, the one launcher
  script, takes a PC from nothing to a running program (it downloads the repo when run alone,
  checks and offers Git, the .NET SDK, WebView2 and Claude Code) and builds, starts, updates and
  removes it. NuGet packages: the Windows App SDK, and xunit for tests. Ask before adding any.
- Node.js is a development tool here, not part of the program: the stand-in for `claude.exe` the
  C# tests use (`test/fixtures/fake-claude.js`), the repo's checks, and the release tooling.
  `package.json` holds the version (the program's build and its update check read it there).
- The browser version (a Node server and an Edge page) was retired in 2.0.0. Its code is in git
  history, at tag `v1.25.0`. `Start-ClaudeDeckApp.ps1 -Install` (and `-Uninstall`) clears what it
  left on a PC: a running server, its shortcuts and its sign-in task. Data files keep the shapes
  it wrote.

## Where everything is

This file is loaded into every session, so it holds only what a task needs before you know what the
task is. Read the one that matches the work:

| Doing | Read |
|---|---|
| Anything relying on files Claude Code writes, or on how it behaves | **[docs/CLAUDE-CODE-INTERNALS.md](docs/CLAUDE-CODE-INTERNALS.md)**, the reverse-engineering record. Not optional; see below. |
| Understanding how the pieces fit, where code lives, why it's built this way, the design rules | **[docs/NATIVE-APP.md](docs/NATIVE-APP.md)** |
| Running the checks, or a live probe of Claude Code | **[docs/TESTING.md](docs/TESTING.md)** |
| Cloning, branching, committing, versioning, opening a pull request | **[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md)** |
| Installing, using or troubleshooting Claude Deck | **[README.md](README.md)** |

## Commands

```
dotnet test ClaudeDeck.sln                          # the C# tests (the stand-in for claude.exe needs Node.js)
powershell -NoProfile -File tools\smoke-app.ps1     # runs the real window unattended against a throwaway data
                                                    # folder and saves pictures of it; sends no prompt, clicks nothing
npm run verify     # syntax + changelog + the Node tests. A Stop hook runs it when .js/.json/.html/.css/.ps1 changed.
npm run syntax     # parse every .js file, and the launcher script with Windows PowerShell 5.1
npm run changelog  # package.json's version is semver and CHANGELOG.md has a section for it
npm test           # the node:test suite, test/*.test.js (the repo's tools and hooks)
node tools/release-manifest.js build [ref] | verify <manifest> [folder]   # the file list each release carries
node tools/make-icons.js   # regenerate public/icons/claude-deck.ico after changing the mascot grid
.\Start-ClaudeDeckApp.ps1 -Build                    # builds the program into app\ (close Claude Deck first)
.\Start-ClaudeDeckApp.ps1                           # starts it, building first when the source changed since the last build;
                                                    # a copy never built gets the full first-time setup
.\Start-ClaudeDeckApp.ps1 -Install [-Yes]           # first-time setup: prerequisites (offered with winget), build, shortcuts, start
                                                    # (-Yes answers every install question; the script run alone downloads the repo first)
```

## Non-negotiables

- **Never commit to `main`.** Feature branch and pull request, always. A PreToolUse hook
  (`.claude/hooks/guard-git-push.js`) refuses any push to `main` and any force-push, however it's
  written, backed by deny rules in `.claude/settings.json`. Commits on `main` aren't blocked; don't
  make them.
- **One program of Claude Deck's own, and no others: installed from the signed MSI, or built on
  the PC from source.** The MSI (`installer/`, built and signed by hand for each release, see
  docs/CONTRIBUTING.md) is the normal install. For a source build, managed PCs commonly run
  Defender's attack surface reduction rule that blocks programs Windows has not seen before (event
  1121, rule `01443614-cd74-433a-b99e-2ecdc07bfc25`), and a program built on the PC is always one.
  So it is built under a folder the organization's Defender policy excludes from that rule;
  anywhere else the freshly built program is refused with "Access is denied". Never work around
  that block; build in an excluded folder. Signing credentials never enter the repo or its
  workflows: the owner signs the files by hand outside it. The program starts only `claude.exe`, `git` (and `gh`
  only as git's credential helper), `winget.exe` on a yes, `explorer.exe` and Windows PowerShell
  (docs/NATIVE-APP.md). Third-party files are vendored as plain files only (`public/vendor/`:
  xterm.js, the settings schema); ask before adding any.
- **Claude Deck makes no Claude API calls.** It reads files Claude Code writes and runs Claude
  Code's own interface. Tests and checks never hit the real API: use `test/fixtures/fake-claude.js`,
  or the real `claude.exe` against `test/fixtures/mock-anthropic-api.js` (docs/TESTING.md).
- **Three outbound requests happen on their own: the plan-usage call (`Usage`), the update check as
  the window opens (`Update`), and Claude Code's newest version (`ClaudeProgram`).** The last is
  npm's public list of Claude Code release channels, skipped when Claude Code's updates or
  non-essential traffic are off; it only offers `claude update`, never runs it unasked. `Usage`
  reads the sign-in token from `.credentials.json`, never refreshes or rewrites it (Claude Code owns
  it), and sends it only to that endpoint. The update check of a source copy runs `git fetch` from
  GitHub for a clean copy on `main` only, and only fast-forwards after the user says yes. An
  installed copy (`installed-from-msi.txt` beside the program, `Update.Kind`) instead makes one
  public GET for GitHub's latest release (`Update.CheckRelease`, no token) and offers a button that
  opens that release's page; the program downloads and installs nothing. `tools/smoke-app.ps1`
  makes none of them, and tests make none.
- **Sessions use the Claude plan, never per-use billing.** `Billing.RequirePlan` refuses to start a
  session when Claude Code would bill an Anthropic API or cloud account (an API key, a key helper,
  or a cloud-provider switch, from the environment or Claude Code's settings). The only way past it
  is *Allow API billing* in Preferences, off by default. Every new way of starting Claude Code must
  call it.
- **Never write to Claude Code's files** except through `SettingsFiles` (backup first, refused if
  the file changed since it was read) and `Trash` (deleting a conversation the user chose: moved to
  the trash, never deleted outright). Plugins, marketplaces and MCP servers change only through
  Claude Code's own CLI (`Plugins`, `McpConfig`).
- **Never close, restart or rebuild the Claude Deck that is in use.** Its sessions are its child
  processes, so that ends them, possibly including the session doing the work. Check changes with
  `dotnet test`, `dotnet build` and `tools/smoke-app.ps1` (a throwaway data folder), and leave
  rebuilding the real one to the user.
- **`Start-ClaudeDeckApp.ps1` keeps its name, its place in the repo root and its `-Update`,
  `-WaitFor`, `-Build`, `-Install`, `-Uninstall`, `-InstallShortcut`, `-InstallStartup` and
  `-RemoveStartup` switches.** Every installed copy's "Update and restart" runs
  `Start-ClaudeDeckApp.ps1 -Update -WaitFor <pid>` with the old program, and `-Update` never asks a
  question. It installs or downloads nothing without a Yes (or `-Yes`).
- **`Start-ClaudeDeckApp.ps1` stays Windows PowerShell 5.1 compatible and plain ASCII** (5.1
  misreads UTF-8 without a BOM). `npm run syntax` parses it with 5.1.
- **Nothing machine-specific in the repo.** No usernames, absolute paths, tokens or one PC's
  quirks. Resolve locations at run time (`DeckPaths`, `ClaudeLocator`); personal notes go in
  `CLAUDE.local.md`.
- **The terminal pane's page builds no HTML from text** (no `innerHTML`): what Claude Code draws is
  untrusted. Its content security policy allows inline styles only because xterm.js needs them.

## The Claude Code internals rule: not optional

Claude Code's files and behavior are undocumented and change between versions.
[docs/CLAUDE-CODE-INTERNALS.md](docs/CLAUDE-CODE-INTERNALS.md) is the record, tagged ✅ verified /
⚠️ inferred.

1. **Before** relying on anything Claude Code writes or does, **read the relevant section.**
2. **Whenever you discover, verify or disprove** a file layout, message, field or behavior, **record
   it there in the same change set**, with the Claude Code version you checked against. A change
   built on new Claude Code internals without updating the record is incomplete.

## Conventions

- C#: match the surrounding code. Every Core class has its tests in `test/ClaudeDeck.Tests`.
- The window's look is in `src/ClaudeDeck.App/Themes/DesignTokens.xaml` (every color, size and
  text style) and its design rules in docs/NATIVE-APP.md, "Design". Change it through those.
- User-facing copy: sentence case, plain verbs; errors say what happened and what to do.
- Status lamps mean status only: amber needs you (flashing), working, green idle, a hollow ring
  ended, red with a cross failed.
- The remaining JavaScript (tools, hooks, test stand-ins, the terminal pane's script): CommonJS
  where it's Node, `'use strict'`, 2-space indent, single quotes.
- The mascot is a 14x10 grid in `tools/make-icons.js` and the same grid in
  `src/ClaudeDeck.App/MascotIcons.cs`; change both.
- `public/vendor/claude-code-settings.schema.json` is a snapshot of SchemaStore's Claude Code
  settings schema (Apache-2.0); refresh it by downloading
  `https://json.schemastore.org/claude-code-settings.json` over the file.

## Lessons this repo paid for

Short, because a long list gets ignored. They apply to changes of any kind:

- **Measure before you fix.** "The chat is choppy" had two plausible causes. A read-only probe of the
  live event stream found the real one in minutes, after a first fix aimed at the wrong one.
- **A mock that answers in one piece can't show a streaming or timing problem.** Every test passed
  while real replies behaved differently. Say when a check only ran against the mock.
- **Similar-looking events aren't the same thing.** Long shell commands arrive as the same task
  messages as subagents and were listed as subagents until someone read `task_type`.
- **Reusing an action reuses all of it.** Ctrl+W first reused *End*, which also removes the chat, and
  its Undo could never have worked. Exercising the shortcut caught it; reading the code hadn't.
- **A check you've never seen fail proves nothing.** Before trusting a new check, make it fail on
  purpose; the syntax check was trusted only after it caught a planted broken file.

## Versioning and commits

`package.json` `version` is the single source of truth: semver, bumped in the same change set
(`fix:` PATCH, `feat:` MINOR, `feat!:` / `BREAKING CHANGE:` MAJOR). Work out the bump from
`origin/main` at push time. Every bump adds its `CHANGELOG.md` section (`npm run verify` checks);
merging a new version to `main` tags and releases it automatically, so never tag by hand. Commits
follow [Conventional Commits](https://www.conventionalcommits.org/): `type: subject`, no scope,
imperative, saying what and why. Details:
[docs/CONTRIBUTING.md](docs/CONTRIBUTING.md).

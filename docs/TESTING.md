# Testing

Nothing here calls the Claude API or costs anything: the tests use a stand-in for Claude Code, and
probes of the real `claude.exe` run it against a local mock of the API.

## The checks

```powershell
dotnet test ClaudeDeck.sln                        # the program's logic (test/ClaudeDeck.Tests, xunit)
powershell -NoProfile -File tools\smoke-app.ps1   # the real window, unattended (below)
npm run verify    # the three below
npm run syntax    # parse every .js file, and the launcher scripts with Windows PowerShell 5.1
npm run changelog # package.json's version is semver and CHANGELOG.md has a section for it
npm test          # the node:test suite (test/*.test.js): the repo's tools and hooks
```

They run in three places, so they can't disagree about what "green" means:

- **You**, before committing.
- **Claude Code's Stop hook** (`.claude/hooks/verify-on-stop.js`, registered in
  `.claude/settings.json`) runs `npm run verify` before a session can end, but only when a `.js`,
  `.json`, `.html`, `.css` or `.ps1` file has changed, and not again for a tree that already
  passed. If it blocked the last stop and nothing has changed since, it lets the session end rather
  than block forever.
- **GitHub Actions** (`.github/workflows/checks.yml`) on every pull request and every push to
  `main`, on Windows: `npm run verify`, then `dotnet test` and a Release build of the window.

The C# tests need the .NET 8 SDK and Node.js (for the stand-in). The Node checks need Node.js 22 or
newer: `node --test` accepts file patterns like `test/*.test.js` only from Node 21 on.

## The program's tests

`test/ClaudeDeck.Tests`, one test class per Core class. `Box.cs` points `CLAUDE_CONFIG_DIR` and
`CLAUDE_DECK_DATA` at throwaway folders, so a test never touches the real `~/.claude` or Claude
Deck's own data; touch it first in a test class.

`test/fixtures/fake-claude.js` stands in for `claude.exe`. In terminal mode it writes the status
file and transcript lines Claude Code would, on a fixed schedule (busy, needs you, busy, idle). The
prompts it reacts to are listed at the top of the file.

## The Node tests

`test/*.test.js`, using `node:test`. Any new `test/<area>.test.js` is picked up automatically;
there's no list to add it to. `test/tools.test.js` covers the push guard hook
(`.claude/hooks/guard-git-push.js`), and `test/release-manifest.test.js` the release manifest.
`sandbox()` from `test/helpers.js` gives a test a throwaway folder.

## The window: `tools/smoke-app.ps1`

**Never test on the Claude Deck you're using.** Its sessions are its child processes, so closing or
rebuilding it ends every open session, possibly including the Claude Code session making the
change. The smoke run starts the real window against a throwaway data folder instead:

```powershell
powershell -NoProfile -File tools\smoke-app.ps1 [-View sessions|history|settings|preferences|changes] [-Theme <id>]
```

`-Program <path to ClaudeDeck.exe>` runs another built copy as it is (the installer's program
folder, or an MSI extracted with `msiexec /a`), which shows that a packaged layout starts.

It runs the real `claude.exe` in the pane, sends no prompt and makes no outbound request, and saves
a picture of the view and of the whole window. It clicks nothing: say so when a change was only seen
in a picture.

More switches set up a state to look at: `-Size 900,650` resizes the window first (the window has a
minimum size, so a smaller request is raised to it); `-Select outside` shows the outside session with
the longest title and `-Select ended` ends the started session and shows it; `-Switch` starts a second
session, shows it and then the first again, as clicking away and back does; `-Claude <file>` runs a
stand-in for `claude.exe` in the pane, such as `test/fixtures/redraw-claude.js`, which draws the
prompt's rules and footer once and then writes far more than the 512 KB kept.

`-Keys "<steps>"` types into the pane through the browser's own key events (the DevTools protocol's
`Input.dispatchKeyEvent`, so the page's handlers and the browser's default paste run as for a physical
key), then the picture shows the result. Steps are separated by `|`: `type:abc`, `key:shift+enter`,
`key:ctrl+v`, `clip:text` and `clipimage:file.png` (put on the clipboard; its text is put back at the
end, after a pause for Claude Code's own image read), `raw:\e\r` (bytes straight to the session) and
`wait:ms`. The steps start 8 seconds after the pane is ready; `-After <seconds>` waits longer before the pictures. With `-Claude test/fixtures/keys-claude.js`
the pane lists the bytes each key sent, which is how Ctrl+V's `16` and Shift+Enter's `0d` were seen; with
the real `claude.exe` and `-Folder` a folder it already trusts, the prompt box shows what Claude Code made
of them. No prompt is submitted. Only unattended capture runs read the steps.

## Probing Claude Code directly

To check how Claude Code behaves (a new message, field or file) without any cost, run it against the
mock with a throwaway config folder:

```powershell
$env:CLAUDE_CONFIG_DIR = "$env:TEMP\claude-probe"
$env:ANTHROPIC_BASE_URL = 'http://127.0.0.1:47990'
$env:ANTHROPIC_API_KEY = 'sk-ant-mock-not-a-real-key'
$env:CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC = '1'
node test\fixtures\mock-anthropic-api.js 47990    # in another window
claude
```

The mock's scripted prompts are listed at the top of `test/fixtures/mock-anthropic-api.js`.
**Prompts that run a shell command run it for real**: on Windows that's Git Bash, and `bash.exe`
starts Git's `locale.exe`, which Defender's attack surface reduction rule for uncommon executables
blocks and reports on a managed PC. Where that rule is on, use the prompts that only reply. Record
what you learn in [CLAUDE-CODE-INTERNALS.md](CLAUDE-CODE-INTERNALS.md), with the Claude Code
version.

## What the tests can't tell you

- **The mock is simpler than the real API.** It sends most replies in one piece, never thinks for
  long, and has no rate limits. A behavior that depends on timing or on how the real API streams can
  look fine in every test. Say so when a check only ran against the mock.
- **A new Claude Code.** The stand-in writes what Claude Code wrote when it was made; a Claude Code
  update can change a file Claude Deck reads. Check against the installed `claude.exe` when a change
  relies on its files.
- **How it looks and feels.** Rendering, focus and keys need eyes on the running window: for
  anything visual, check a light theme and a dark theme in the smoke run's pictures, and say what
  you didn't try by hand.

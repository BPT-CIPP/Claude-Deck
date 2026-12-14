# Setup and git workflow

First-time setup for a contributor, and the feature-branch and pull-request cycle. `main` is shared;
never commit to it directly.

## First-time setup

1. **Install the prerequisites** listed in the [README](../README.md#requirements) (the .NET 8 SDK,
   Git, Claude Code), plus Node.js 22+, which the checks and the tests' stand-in for Claude Code
   run on.
2. **Clone the repo** somewhere outside a synced folder if you can (OneDrive and similar can lock
   files inside `.git`):
   ```powershell
   git clone https://github.com/BPT-CIPP/Claude-Deck.git
   cd Claude-Deck
   ```
3. **Configure git for the team workflow**, once per clone:
   ```powershell
   git config pull.rebase true
   git config rebase.autoStash true
   ```
4. **Check that everything passes** before you change anything: `dotnet test ClaudeDeck.sln` and
   `npm run verify`.
5. **Run it.** To use your clone as your everyday Claude Deck, run
   `powershell -ExecutionPolicy Bypass -File .\Start-ClaudeDeckApp.ps1 -Install` (see the README),
   from a folder Defender's policy allows programs to be built in. To try changes, use the smoke
   run instead ([TESTING.md](TESTING.md)).
6. *(Optional)* Add a `CLAUDE.local.md` in the repo root for anything specific to you or your
   machine (GitHub account, auth, local notes). It's gitignored; `CLAUDE.md` tells Claude Code to
   read it first, and it takes precedence for you.

## Standard change cycle

1. Start from the latest `main`:
   ```powershell
   git checkout main
   git pull --rebase origin main
   ```
2. Branch per logical unit of work:
   ```powershell
   git checkout -b feature/<short-description>   # or fix/<...>, docs/<...>
   ```
3. Work in small, focused commits whose messages say *what and why* (see
   [Commit messages](#commit-messages)).
4. **Verify**: `dotnet test ClaudeDeck.sln` and `npm run verify`, plus the smoke run for anything
   that changes the window ([TESTING.md](TESTING.md)). If you learned something new about Claude
   Code's internals, record it in [CLAUDE-CODE-INTERNALS.md](CLAUDE-CODE-INTERNALS.md) in the same change.
5. Bump the version in `package.json` and add its section to `CHANGELOG.md`
   ([Versioning and releases](#versioning-and-releases)), re-sync onto the newest `main`, then
   publish:
   ```powershell
   git pull --rebase origin main
   git push -u origin feature/<short-description>
   ```
6. Open a pull request on GitHub. Say what changed, why, and how you checked it (what ran, what you
   only read, what you assumed). Another contributor reviews when feasible; merge once the checks are
   green.
7. Delete the branch after merge.

## Rules

- **Never commit to `main`, never force-push `main`,** and never push a stale snapshot. A rejected
  (non-fast-forward) push means you're behind: `git pull --rebase` and retry, don't force.
- **Rebase, not merge,** when syncing (`pull.rebase=true`, set in first-time setup).
- **Conflicts:** resolve the marked files, `git add` them, then `git rebase --continue`; bail out
  with `git rebase --abort`. If it's code you don't fully understand, stop and ask its author rather
  than guessing.
- **One logical change per pull request.** Unrelated fixes you notice go in their own branch.
- **Don't commit local or personal files.** `CLAUDE.local.md`, `.claude/settings.local.json`, logs
  and editor folders are gitignored; keep it that way. The shared `.claude/settings.json` and
  `.claude/hooks/` *are* committed on purpose: they're how the checks are enforced.

## Commit messages

[Conventional Commits](https://www.conventionalcommits.org/): a `type: subject` line, no scope,
imperative mood. Say *what and why*, in the body when it helps.

- **Types:** `feat:` (new feature), `fix:` (bug fix), `docs:`, `refactor:`, `style:`, `perf:`,
  `test:`, `chore:`.
- **Breaking changes:** add `!` after the type (`feat!: ...`) and a `BREAKING CHANGE: ...` footer
  saying what breaks and how to migrate (for example, a renamed preference and how existing values
  carry over).

```
feat: add Ctrl+Tab to cycle through sessions
fix: keep subagent token counts from dropping mid-run
docs: explain the smoke run in TESTING.md
feat!: move preferences to a new file format

BREAKING CHANGE: prefs.json is converted on first start; older versions can't read the new file.
```

## Versioning and releases

`package.json` `version` is the single source of truth: [semver](https://semver.org/), bumped in
the same change set.

| Commit type | Version bump |
|---|---|
| `fix:` | PATCH |
| `feat:` | MINOR |
| `feat!:` / `BREAKING CHANGE:` | MAJOR |
| `docs:`, `refactor:`, `chore:`, `style:`, `test:`, `perf:` | usually PATCH, or none |

**Work out the bump from `origin/main` when you push, not from when you branched.** `main` moves
while you work, and resolving that conflict the wrong way lowers the version.

**Every version bump gets a `CHANGELOG.md` section** in the same change set: a
`## [X.Y.Z] - YYYY-MM-DD` heading, entries under `### Added` / `### Changed` / `### Fixed` /
`### Removed` written for the people using Claude Deck, and an `[X.Y.Z]: <compare link>` line at the
bottom. `npm run verify` (and so CI) fails without it. A change that doesn't bump the version
(docs-only, for example) doesn't need a section.

**Releases are automatic.** When a merge brings a new version to `main` and the checks have passed
on that merge commit, `.github/workflows/release.yml` tags it `vX.Y.Z` and publishes a GitHub release whose
notes are that version's changelog section followed by a fixed "Install or update" section with the
one-line install command (`node tools/changelog.js notes X.Y.Z` prints them; `CHANGELOG.md` itself
has no install section), with
the release manifest attached: `claude-deck-vX.Y.Z-manifest.json`, every file in that commit with
its size and SHA-256, from `node tools/release-manifest.js build <commit>`. It's built from git, not
a working folder, so it describes exactly what was tagged; `verify` checks a copy against it (see
the README). If a merge bumps to a version that's already tagged on another commit (two pull
requests chose the same number), the release fails with a message saying so: bump again in a new
pull request, so those changes get a release of their own.
Don't create tags or releases by hand. **Preferences → About → Version** shows the version a
Claude Deck was built from.

## Getting a change to everyone

There's nothing to package: each PC builds Claude Deck from its own clone. After a pull request
merges, teammates are offered the update the next time their Claude Deck window opens, or choose
**Preferences → About → Check for updates**. **Update and restart** updates a clean copy on `main`,
closes the window (ending its sessions, which can be resumed), rebuilds Claude Deck with
`Start-ClaudeDeckApp.ps1 -Update` and opens it again. A copy on another branch, or with changes of
its own, is left alone. Or update the clone by hand, close Claude Deck, and start it again:

```powershell
git checkout main
git pull --rebase origin main
.\Start-ClaudeDeckApp.ps1    # rebuilds first, since the source changed
```

---

*Part of the [CLAUDE.md](../CLAUDE.md) instruction set. CLAUDE.md is the always-loaded index; this
file is read when a task calls for it.*

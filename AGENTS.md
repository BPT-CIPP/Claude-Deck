# AGENTS.md

This repository's agent instructions live in **[CLAUDE.md](CLAUDE.md)**. Read that first.

This file exists so that agent tools which look for `AGENTS.md` by convention find a pointer
rather than nothing. It's deliberately a pointer, not a second copy: two instruction files for one
repo drift apart.

## The short version, if you read nothing else

- **One program of its own, built on each PC** (C#, WinUI 3), under a folder Defender's policy
  excludes from the rule that blocks programs Windows hasn't seen before. No other executables;
  ask before adding a NuGet package.
- **Verify before you finish:** `dotnet test ClaudeDeck.sln` and `npm run verify`. A Claude Code
  Stop hook runs the latter for you when code changed, and CI runs both on every pull request.
- **No Claude API calls, ever,** from the app or its tests. Tests use a stand-in for Claude Code;
  never test against the Claude Deck that is in use (its sessions are its child processes).
- **`docs/CLAUDE-CODE-INTERNALS.md` is the record of Claude Code's undocumented behavior.** Read the
  relevant section before relying on it, and add to it in the same change when you learn something.
- **Feature branches and pull requests only.** Never commit to `main`.

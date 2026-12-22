# Hygiene & Zero-Token Automation (`AGENTSflow`)

Operational automation scripts live in `scripts/` inside the `AGENTSflow` repository (local checkout folder `AGENTSflow`) and consume **zero LLM tokens** during routine checks, repository cleanup, and Kanban self-healing.

---

## 1. Lossless Git Worktree & Branch Hygiene (`scripts/Invoke-RepoHygiene.ps1`)

Safely removes only **clean, SHA-verified integrated** Git worktrees and local branches across `MOBAflow` (`C:\Repo\ahuelsmann\MOBAflow`) and `AGENTSflow` (`C:\Repo\ahuelsmann\AGENTSflow`).

### Safety Guarantees
- **Hard Dirty Guard:** Runs `git -C <worktree> status --porcelain` on every non-`main` worktree. Worktrees with any uncommitted edits or untracked files (such as prototype sandboxes) are recorded under `PreservedDirty` and are **never** removed.
- **Hard SHA-Verified Integration Proof (strict ancestry only):** The remote main commit (`origin/main`, falling back to `github/main`) is pinned once per run; without it nothing is pruned (`no-remote-main-ref`). A clean worktree or local branch is only removed when the **exact current commit SHA** of that worktree `HEAD` / branch ref is an ancestor of it: `git merge-base --is-ancestor <sha> <remote-main>` exits `0` (`ancestor-of-origin/main`).

  Patch-equivalence (`git cherry`) is **not** accepted: it skips merge commits and ignores whitespace, so a branch with a cherry-picked commit plus a local merge/conflict resolution would look integrated although the resolution never reached `main`. Branch names, `pr<N>` / `wt-<N>` tags, merged-PR metadata (`gh pr list --state merged`) and file-content diffs are **never** accepted as deletion proof either, so such branches are always preserved (`unmerged-local-branch`). Any unexpected `git` exit code fails closed (`ancestry-check-failed`).
- **Fresh Worktrees:** A worktree whose `HEAD` equals the pinned remote main tip and whose branch has no commits of its own (its reflog holds only `branch: Created from ...`; missing or unreadable reflog counts as "has commits") is never removed (`fresh-at-main-tip`). Such a worktree trivially passes the ancestry proof, so without this guard agents lost worktrees they had just created.
- **Recent-Activity Grace:** A worktree is never removed while its directory, its gitdir `index`, `HEAD` or `logs/HEAD` changed within `-WorktreeGraceHours` (default `6`; `0` disables) (`recently-active-within-<n>h`). Both guards run before `git status` (which can rewrite the index) and are listed under `PreservedActive` with their reason. SwarmBus locks and sessions are not consulted because the script has no bus access.
- **Detached Worktrees:** A worktree on a detached `HEAD` is never removed (`detached-head`), because a commit reachable only from that `HEAD` would lose its only ref and reflog.
- **Race-Free Re-Verification:** Right before `git worktree remove` (never `--force`), both the worktree `HEAD` and `refs/heads/<branch>` must still equal the verified SHA and `git status` must be clean (`changed-since-verification` otherwise). Because the worktree is on a named branch, a commit racing in after that check stays reachable from the branch ref, which worktree removal never deletes.
- **Native Safe Branch Deletion:** A local branch is only deleted when its verified SHA is also an ancestor of local `main` (`local-main-behind-remote` otherwise, until local `main` is fast-forwarded) and of the primary checkout's `HEAD` (`primary-head-missing-commit` otherwise). After re-resolving `refs/heads/<branch>` (`ref-moved-since-verification`) and the worktree checkout list, the script runs `git branch -d <branch>` (lowercase `-d`, never `-D`). Git itself refuses branches checked out in any worktree and tips that are not merged, and removes the `branch.<name>` config together with the ref; no separate `git config --remove-section` is run.
- **Protected Refs:** `main`, `claude/review-from-start`, branches backing open PRs, and branches currently checked out in any remaining worktree are always preserved. Never deletes remote GitHub branches (`git push --delete` is never invoked).

### Usage

```powershell
# Preview safely without modifying anything
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-RepoHygiene.ps1 -DryRun

# Execute lossless cleanup
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-RepoHygiene.ps1

# Emit machine-readable JSON
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-RepoHygiene.ps1 -Json
```

---

## 2. Zero-Token Swarm Watchdog (`scripts/Invoke-SwarmWatchdog.ps1`)

Checks live readiness and board synchronization via `gh` CLI and the read-only local Dashboard API (`http://127.0.0.1:5179`) without spending Claude/Codex/Gemini tokens.

### Capabilities
- **Auto Repo Hygiene:** Runs `Invoke-RepoHygiene.ps1 -Json` (disable with `-SkipHygiene`).
- **Kanban Self-Healing (`-AutoHealBoard`):** Moves any `CLOSED` Issue or `MERGED`/`CLOSED` Pull Request still stuck in `Ready`, `In progress`, or `In review` on GitHub Project #1 directly to `Done`.
- **Work Queue & `code_wip` Sync (`-SyncQueue`, implied by `-DispatchEvents`):** Paginates all Project #1 items (`pageInfo { hasNextPage endCursor }`), verifies `$boardReadSucceeded` and Project #1 `Priority`/`Risk class` schema before mutating state (preserving existing `work_queue` and `meta.code_wip` intact on any GraphQL/API error), upserts `Status == "Ready"` issues (`P0`→`0`..`P3`→`3`, default `2`, plus `risk_class`) into `work_queue` while preserving active `'claimed'` leases, preserves `'claimed'` leases while issues remain open (`In progress` / `In review`) without a linked open PR (transitioning to `'done'` once a linked open PR carries WIP or the issue closes/`Done`), marks non-Ready `'queued'` items `'removed'`, and computes `meta.code_wip` from open `ahuelsmann/MOBAflow` PRs whose changed files are not all under `docs/`, `specs/`, or `plans/`.
- **Event-Driven Deduplicated Dispatcher (`-DispatchEvents`, `-ResetEventState`):** Detects concrete PR and head transitions (`CiOrSonarFailed`, `AllChecksGreenReady`, `PrMerged` → `NextWorkAvailable` carrying the top eligible queued item, and `HeadIdleWake` waking Codex once per `issue_number` when idle `> 30m` with `code_wip < 3` and `state != 'rate_limited'`, forwarding `-CodexThreadId`), persists a 24-hour deduplication map in `%LOCALAPPDATA%\AGENTSflow\watchdog-state.json` (plus `%LOCALAPPDATA%\AGENTSflow\watchdog-alerts.log`) so identical events never re-fire, routes `codex/*` events directly to `codex.exe queue` / `bus_send --wake`, and logs alerts with zero LLM tokens.
- **Actionable Readiness Signals:**
  - `FastPathOrReviewCandidates`: Lists open PRs whose CI/Sonar checks are all green (`BEHIND` or `Draft`) ready for `Disjoint main-Sync Fast-Path` promotion/auto-merge.
  - `FailedChecksPrs`: Lists any open PR with failing CI or SonarCloud checks and its target owner.
  - `ReadyIntakeAvailable` / `ReadyColumnOverloaded`: Flags whether Code WIP (`< 3`) has capacity and warns when `Ready` exceeds the target `2–3` issues.
- **Fail-Closed SwarmBus v2.2 Access:** Queue/`code_wip` sync and event dispatch use **only** the `.NET` SwarmBus CLI (`%LOCALAPPDATA%\AGENTSflow\bin\AGENTSflow.SwarmBus.Mcp\AGENTSflow.SwarmBus.Mcp.exe`, read-compatible fallback to the not-yet-republished `%LOCALAPPDATA%\MOBAdev\bin\AiSwarmX.SwarmBus.Mcp\AiSwarmX.SwarmBus.Mcp.exe`, then the local `Release` build), all targeting `swarm-bus-v2.db`. Resolution and a live health probe (`--cli status`, which must exit `0` and return a JSON object) run **first**, before `-ResetEventState` touches the deduplication state, before repo hygiene, and before any `gh` board mutation. If no binary is found (`SwarmBusCliMissing`) or the probe fails because the binary cannot start, exits non-zero or returns no valid JSON (`SwarmBusCliUnhealthy`), the watchdog logs the alert, prints the error (plus a `FailClosed` JSON object with `-Json`) and exits with code `2` without any of those side effects; it never falls back to the retired Node v1 bus or its `swarm-bus.db`.
- **Exact Kickoff Guidance:** Prints the recommended Root Head owner (honoring `Claude Opus 5.6` quota-pause failover to `Claude Opus 5.6 (Fallback)` *(currently unavailable)*) and ready-to-paste kickoff prompt.

### Usage

```powershell
# Run once with Kanban self-healing, queue sync, and deduplicated event dispatch
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-SwarmWatchdog.ps1 -AutoHealBoard -DispatchEvents -SyncQueue

# Dry-run queue sync without running repo hygiene or event dispatch
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-SwarmWatchdog.ps1 -SkipHygiene -SyncQueue -Json

# Reset 24h event deduplication state
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-SwarmWatchdog.ps1 -SkipHygiene -DispatchEvents -ResetEventState

# Optional: register a local Windows Scheduled Task (runs every 10 min, hidden, -AutoHealBoard -DispatchEvents -SyncQueue, zero LLM tokens)
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-SwarmWatchdog.ps1 -RegisterScheduledTask -IntervalMinutes 10

# Optional: remove the Scheduled Task
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-SwarmWatchdog.ps1 -UnregisterScheduledTask
```

---

## 3. Detached Dashboard & Auto-Start (`dashboard/Start-Dashboard.ps1`)

Keeps the read-only local Dashboard (`http://127.0.0.1:5179`, or optional `-Lan` read-only RFC-1918 Home-Wi-Fi mode on `0.0.0.0:5179` with streamlined Mobile Companion view) alive windowlessly (`CREATE_NO_WINDOW` / `CreateNoWindow`) independently of Antigravity server restarts, and starts it automatically on Windows logon as well as on Antigravity session startup (`agents/antigravity/rules/agentsflow-agent-network.md`).

```powershell
# Launch detached & windowless (loopback-only default, idempotent, 0 LLM tokens)
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -Background

# Launch detached & windowless for read-only Home-Wi-Fi smartphone access (RFC-1918 allowlist)
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -Lan -Background

# Register per-user Windows logon task (AGENTSflow-Dashboard-AutoStart; add -Lan for Home-Wi-Fi read-only autostart)
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -RegisterAutoStart
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -RegisterAutoStart -Lan

# Optional: one-time Windows Firewall rule (elevated PowerShell) if a Home-Wi-Fi phone cannot reach port 5179
New-NetFirewallRule -DisplayName "AGENTSflow Dashboard LAN (5179)" -Direction Inbound -Protocol TCP -LocalPort 5179 -Profile Private -Action Allow

# Remove Windows logon task
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -UnregisterAutoStart
```

---

## 4. Ephemeral Claude CLI Worker (Option A — `scripts/Invoke-ClaudeEphemeralWorker.ps1`)

Invokes `claude.exe --print --no-session-persistence` for bounded, one-shot `Architect`/`Builder` reviews (`-Mode Review`, read-only `--permission-mode plan`) or isolated worktree fixes (`-Mode ScopedFix`, `--permission-mode acceptEdits`, refusing `MOBAflow` root and guarding against concurrent `busy` Desktop COO runs unless `-Force` is passed).

- **No session forks:** Uses `--no-session-persistence` rather than `--resume` against the running Claude Desktop session so any open Level Human `AGENTSflow Monitor` session stays intact.
- **Audit trail:** Appends every run (UTC timestamp, `TargetLabel`, `Mode`, `Model`, exit code, duration, output preview) to `%LOCALAPPDATA%\AGENTSflow\claude-workers.log`.

```powershell
# Run an independent read-only Architect review inside an isolated PR worktree
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-ClaudeEphemeralWorker.ps1 `
  -Mode Review -Model claude-opus-5-6 `
  -WorkingDirectory C:\Repo\ahuelsmann\MOBAflow\artifacts\worktrees\issue-510-helptopics-s1 `
  -TargetLabel "PR#540-Architect-Review" -Json -Prompt "Perform Architect review..."
```

---

## 5. Cross-Tool SwarmBus v2.2 (single source of truth)

The `.NET` SwarmBus v2.2 (`AGENTSflow.SwarmBus.Mcp`, MCP server name `mobai-swarm-bus`) is the only bus runtime. It owns `%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db` and connects **Claude Code / Desktop**, **ChatGPT Codex** and **Antigravity** through MCP stdio and a zero-token `--cli` interface. [ADR-0003](adr/0003-dotnet-swarmbus-v2-single-source-of-truth.md)

- **Retired Node v1 bus:** `bus/mobai-swarm-bus.mjs` and its tests were removed in RF-01 Slice 5 ([#71](https://github.com/ahuelsmann/AGENTSflow/issues/71)). No client writes the legacy `swarm-bus.db`; its rows reach `swarm-bus-v2.db` only through the explicit read-only `.NET` import.
- **MCP Tools (`mobai-swarm-bus`):** `bus_send`, `bus_inbox`, `bus_ack`, `bus_locks`, `bus_start_work`, `bus_status`, `bus_sessions`, `bus_project_sync`, `bus_ideas`, `bus_review_claim`, `bus_queue` and `bus_wait`, all scoped by an explicit `workspace_id`.
- **Claude Code Hook (`bus/claude-swarm-bus-hook.mjs`):** Configured on `SessionStart`, `UserPromptSubmit`, `PreToolUse`, `PostToolUse` and `Stop` in `~/.claude/settings.json` (on Windows Git Bash, use a quoted forward-slash command such as `node --no-warnings "C:/Repo/ahuelsmann/AGENTSflow/bus/claude-swarm-bus-hook.mjs"` so bash never strips unquoted backslashes); opens the bus strictly read-only, excludes the reader's own `all` broadcasts and `claude-opus*` locks, and injects unread `claude-opus`/`all` messages plus active foreign path locks for the inferred workspace (emitting 0 output when nothing is pending, or a single `[Swarm Bus] inbox unavailable: <reason>` stderr diagnostic on error without blocking the turn). Explicit `AGENTSFLOW_SWARM_BUS_HOOK_DB`, `AGENTSFLOW_SWARM_BUS_V2_DB` and `AGENTSFLOW_SWARM_BUS_DB` overrides (and their deprecated `MOBADEV_*` names) win; otherwise the hook resolves only `swarm-bus-v2.db` under `%LOCALAPPDATA%\AGENTSflow` (or an existing `%LOCALAPPDATA%\MOBAdev` folder) and stays silent until that file exists. It never falls back to the legacy `swarm-bus.db`. Workspace inference recognizes `mobaflow`, `civitas`, the `agentsflow` and `moneyflow` alias groups as path segments (including nested `artifacts\worktrees\<slug>` checkouts) and otherwise uses the leaf folder of a git checkout.
- **Dashboard Live Feed (`Communication` Tab):** Exposed read-only at `GET /api/bus` and rendered in the dedicated **Communication** tab (`SwarmBusCard.tsx`, with status filters and unread header counter) on `http://127.0.0.1:5179`.

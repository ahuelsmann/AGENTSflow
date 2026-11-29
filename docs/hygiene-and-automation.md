# Hygiene & Zero-Token Automation (`AGENTSflow`)

Operational automation scripts live in `scripts/` inside the `AGENTSflow` repository (local checkout folder `AGENTSflow`) and consume **zero LLM tokens** during routine checks, repository cleanup, and Kanban self-healing.

---

## 1. Lossless Git Worktree & Branch Hygiene (`scripts/Invoke-RepoHygiene.ps1`)

Safely removes only **clean, provably merged/redundant** Git worktrees and local branches across `MOBAflow` (`C:\Repo\ahuelsmann\MOBAflow`) and `AGENTSflow` (`C:\Repo\ahuelsmann\AGENTSflow`).

### Safety Guarantees
- **Hard Dirty Guard:** Runs `git -C <worktree> status --porcelain` on every non-`main` worktree. Worktrees with any uncommitted edits or untracked files (such as prototype sandboxes) are recorded under `PreservedDirty` and are **never** removed.
- **Hard Merged Verification:** Only removes a clean worktree or local branch when at least one lossless proof holds:
  1. Commit is already an ancestor of `origin/main` (`git merge-base --is-ancestor`).
  2. Branch name or commit SHA matches a merged GitHub PR (`gh pr list --state merged`).
  3. Branch tag (`pr<N>` / `wt-<N>`) corresponds to a merged PR.
  4. All files modified relative to `origin/main` have zero remaining diff against `origin/main` (`squash-content-identical-to-origin/main`).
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
  - `QuietWindowOpenForRf30`: True when `OpenCodePrCount == 0` and Issue `#452` (`RF-30`) is open in `In progress`.
  - `FastPathOrReviewCandidates`: Lists open PRs whose CI/Sonar checks are all green (`BEHIND` or `Draft`) ready for `Disjoint main-Sync Fast-Path` promotion/auto-merge.
  - `FailedChecksPrs`: Lists any open PR with failing CI or SonarCloud checks and its target owner.
  - `ReadyIntakeAvailable` / `ReadyColumnOverloaded`: Flags whether Code WIP (`< 3`) has capacity and warns when `Ready` exceeds the target `2–3` issues.
- **Exact Kickoff Guidance:** Prints the recommended Root Head owner (honoring `Claude Opus 5.5` quota-pause failover to `Claude Opus 5.5 (Fallback)`) and ready-to-paste kickoff prompt.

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

Keeps the read-only local Dashboard (`http://127.0.0.1:5179`) alive independently of Antigravity server restarts and starts it automatically on Windows logon as well as on Antigravity session startup (`agents/antigravity/rules/mobaflow-agent-network.md`).

```powershell
# Launch detached if not already running (idempotent, 0 LLM tokens)
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -Background

# Register per-user Windows logon task (AGENTSflow-Dashboard-AutoStart)
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -RegisterAutoStart

# Remove Windows logon task
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\dashboard\Start-Dashboard.ps1 -UnregisterAutoStart
```

---

## 4. Ephemeral Claude CLI Worker (Option A — `scripts/Invoke-ClaudeEphemeralWorker.ps1`)

Invokes `claude.exe --print --no-session-persistence` for bounded, one-shot `P1`/`P4` reviews (`-Mode Review`, read-only `--permission-mode plan`) or isolated worktree fixes (`-Mode ScopedFix`, `--permission-mode acceptEdits`, refusing `MOBAflow` root and guarding against concurrent `busy` Desktop COO runs unless `-Force` is passed).

- **No session forks:** Uses `--no-session-persistence` rather than `--resume` against the running Claude Desktop session so any open Level Human `AGENTSflow Monitor` session stays intact.
- **Audit trail:** Appends every run (UTC timestamp, `TargetLabel`, `Mode`, `Model`, exit code, duration, output preview) to `%LOCALAPPDATA%\AGENTSflow\claude-workers.log`.

```powershell
# Run an independent read-only P1 review inside an isolated PR worktree
pwsh -NoProfile -File C:\Repo\ahuelsmann\AGENTSflow\scripts\Invoke-ClaudeEphemeralWorker.ps1 `
  -Mode Review -Model claude-opus-5-5 `
  -WorkingDirectory C:\Repo\ahuelsmann\MOBAflow\artifacts\worktrees\issue-510-helptopics-s1 `
  -TargetLabel "PR#540-P1-Review" -Json -Prompt "Perform P1 review..."
```

---

## 5. Legacy Cross-Tool Swarm Bus (`bus/mobai-swarm-bus.mjs`, superseded by `SwarmBus v2.2`)

Local WAL-mode SQLite MCP stdio server (`%LOCALAPPDATA%\AGENTSflow\swarm-bus.db`) plus zero-token `--cli` interface connecting **Claude Code / Desktop**, **ChatGPT Codex**, **Antigravity**, and `Invoke-SwarmWatchdog.ps1`:

- **MCP Tools (`mobai-swarm-bus`):** `bus_send` (with atomic recipient-scoped `state` deduplication, `wake_state` `'pending'|'ok'|'failed'` + `wake_attempt_expires_at_utc` 120s atomic wake reservation, and `wake: true` -> `codex.exe queue`), `bus_inbox`, `bus_ack` (threaded replies), `bus_locks` (cross-tool prefix-overlap path lock detection & TTL expiry), `bus_status`, `bus_review_claim` (canonical 40-char lowercase SHA single-holder review leases with `action: 'claim' | 'complete' | 'release' | 'list'` and `ttl_minutes` defaulting `60`), and `bus_queue` (`list`, `next` with 4h lease resume/renewal & `effectiveCodeWip = code_wip + activeClaimedCodeCount >= 2` `L`-only gate treating unclassified items as code, `release`, `done`, `upsert`, `sync-meta`).
- **Claude Code Hook (`bus/claude-swarm-bus-hook.mjs`):** Configured on `SessionStart` and `UserPromptSubmit` in `~/.claude/settings.json`; injects unread `claude-opus`/`all` Swarm Bus messages and active foreign path locks cleanly into Claude's turn context (emitting 0 output when nothing is pending).
- **Dashboard Live Feed (`Communication` Tab):** Exposed read-only at `GET /api/bus` and rendered in the dedicated **Communication** tab (`SwarmBusCard.tsx`, with status filters and unread header counter) on `http://127.0.0.1:5179`.

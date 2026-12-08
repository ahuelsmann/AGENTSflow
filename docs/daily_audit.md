# Daily Audit Checklist (All Active Workspaces)

Run this 8-point operational check across every configured workspace in `swarm.config.json` (and verify `:5179` health) to keep delivery zero-drift:

1. **`CHANGELOG.md` & Version Parity:** Verify the latest released version matches synchronously across `CHANGELOG.md`, `Directory.Build.props`, `src/AGENTSflow.Dashboard.Web/package.json`, `package-lock.json`, and `http://127.0.0.1:5179/api/snapshot` (`changelogVersion`).
2. **GitHub Actions CI & CodeQL:** Confirm the latest runs on `main` across all active repositories are `success` (zero failed or stuck workflows, zero open CodeQL alerts).
3. **GitHub Project Board Drift (`= 0`):** Verify `In progress` / `In review` items have valid `Writer`, `Risk class`, and `Locked areas`, and that no `Closed` or `Merged` items linger outside `Done`.
4. **Git & Governance Hygiene (`= 0`):** Run `scripts/Invoke-RepoHygiene.ps1` (or inspect Dashboard `Hygiene` & `Governance Matrix`) so stale worktrees `= 0`, stale branches `= 0`, and `governance.driftCount = 0`.
5. **`SwarmBus` Locks, Inbox & Live `:5179`:** Confirm no orphaned `bus_locks` remain from completed work (`bus_finish_work`), unread handoff messages are acknowledged, and `http://127.0.0.1:5179/api/health` is `healthy`.
6. **Holistic System Audit Cadence (`<= 8` commits):** Check each workspace's `CommitsSinceLastAudit` / `AuditDue` badge; trigger a cold-eye `system-auditor` round (`skills/swarm-system-audit/SKILL.md`) whenever `>= 8` commits landed on `main` or before a release cut.
7. **Documentation Drift & Link Integrity (`= 0` broken links):** Verify `README.md` and `docs/` exist in each workspace, check `README.md` / `CHANGELOG.md` / `docs/` freshness against recent `src/` commits, and verify local relative Markdown links resolve to existing files or directories.
8. **`SwarmBus` Communication-Stau Check (`<= 24h` unread backlog):** Run `agentsflow audit --daily` to detect stale `unread` messages older than 24 hours across all workspaces in `swarm-bus-v2.db` (such as legacy recipients, unacked `all` broadcasts, or closed-slice handoffs). Clear verified stale items via `agentsflow maintenance --ack-stale-hours 24` (or `bus_ack`) so retention pruning can reclaim them and communication backlogs never pile up unnoticed.

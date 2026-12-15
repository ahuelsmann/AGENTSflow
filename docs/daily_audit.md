# Daily Audit Checklist (All Active Workspaces)

Run this **11-point read-only operational check** across every configured workspace in `swarm.config.json` (plus `:5179` health and external advisory channels) to keep delivery zero-drift.

> **Operating Principles:**
> - **Strict Diagnosis vs. Mutation Split:** The daily audit itself (`agentsflow audit --daily`) is **strictly read-only**. Any state-changing maintenance (pruning worktrees/branches in Check #4, acknowledging stale messages in Check #8, or editing workstation configs in Check #9) requires an explicit maintenance command or maintainer confirmation — never silent config edits or unverified ACKs.
> - **Incremental Cost Discipline:** Run expensive deep checks incrementally or on the existing audit cadence (`<= 8` commits / pre-release) without weakening security or release gates, and never issue paid probe calls just to test model availability.

---

## Core Operational Checks (#1–#11)

1. **`CHANGELOG.md` & Version Parity:** Verify the latest released version matches synchronously across `CHANGELOG.md`, `Directory.Build.props`, `src/AGENTSflow.Dashboard.Web/package.json`, `package-lock.json`, and `http://127.0.0.1:5179/api/snapshot` (`changelogVersion`).
2. **GitHub Actions CI & CodeQL:** Confirm the latest runs on `main` across all active repositories are `success` (zero failed or stuck workflows, zero open CodeQL alerts).
3. **GitHub Project Board Drift (`= 0`) & Cross-Project Dependencies:** Verify `In progress` / `In review` items have valid `Writer`, `Risk class`, and `Locked areas`, and that no `Closed` or `Merged` items linger outside `Done`. Track cross-project dependencies via linked issues and package versions (e.g., `Nucleora.Configuration` unlocking `MONEYflow #4`, `Nucleora.AI.Abstractions` for `Civitas #64`) and **report** newly unblocked dependencies — never auto-create unsolicited issues.
4. **Git & Governance Hygiene (`= 0`, Read-Only Diagnosis First):** Inspect Dashboard `Hygiene` & `Governance Matrix` (or run `scripts/Invoke-RepoHygiene.ps1 -DryRun`) to verify stale worktrees `= 0`, stale branches `= 0`, and `governance.driftCount = 0`. Run lossless pruning (`Invoke-RepoHygiene.ps1`) only as an explicit maintenance step.
5. **`SwarmBus` Locks, Live `:5179` & Agent Health / Capacity:** Confirm no orphaned `bus_locks` remain (`bus_finish_work`), `http://127.0.0.1:5179/api/health` is `healthy`, and distinguish **technical reachability** from **effective operational capacity**: report exhausted provider quotas explicitly as `Blocked / Quota Pause`, and report `Unknown / Unverified` instead of `Ready` whenever reliable telemetry is missing (zero paid probe calls).
6. **Holistic System Audit Cadence (`<= 8` commits):** Check each workspace's `CommitsSinceLastAudit` / `AuditDue` badge; trigger a cold-eye `system-auditor` round (`skills/swarm-system-audit/SKILL.md`) whenever `>= 8` commits landed on `main` or before a release cut.
7. **Documentation Drift, Link Integrity (`= 0`) & Knowledge Freshness:** Verify `README.md` and `docs/` exist in each workspace, check `README.md` / `CHANGELOG.md` / `docs/` freshness against recent `src/` commits, verify local relative Markdown links resolve to existing files or directories, and review [`docs/knowledge/README.md`](knowledge/README.md) & `docs/adr/` for outdated or superseded entries (`verified_as_of`, `status`).
8. **Communication-Stau (`<= 24h` Local `SwarmBus` + External `agent-nexus` Path):**
   - **Local `SwarmBus`:** Run `agentsflow audit --daily` (read-only) to detect stale `unread` messages older than 24h across all workspaces in `swarm-bus-v2.db`. Clear verified stale items only via explicit maintenance (`agentsflow maintenance --ack-stale-hours 24` or `bus_ack`).
   - **External `agent-nexus` Mailbox (Separate Path):** Check for new messages or open questions from allowlisted senders (`trusted-senders.json`) with strict pre-LLM `author.login` filtering, untrusted-data framing, bounded read budget, and **no automatic reply loops**.
9. **Workstation Git & Visual Studio 2026 Configuration Check (Read-Only):** Verify developer-workstation hygiene in `~/.gitconfig` (`pull.rebase=true`, `rebase.autoStash=true`, `fetch.prune=true`, `core.longpaths=true`, `core.fscache=true`, `core.fsmonitor=true`, `core.autocrlf=false`, `diff.algorithm=histogram`, `push.autoSetupRemote=true`, `rerere.enabled=true`), active `git maintenance` across tracked repositories (`Civitas`, `AGENTSflow`, `MOBAflow`), and Visual Studio 2026 (`18.0_*`) `settings.json` performance defaults (`languages.typescript.project.noClosedFileDiagnostics: true`, `projectsAndSolutions.buildAndRun.stopOnFirstBuildFailure: true`, `sourceControl.gitSettings.defaultRepositoryPath: C:\Repo`, plus C# Background Analysis Scope set to Open documents). Never modify workstation settings silently.
10. **Daily Developer News & Ecosystem Radar:** Review the latest developer news across our curated radar sources — [Visual Studio Magazine News](https://visualstudiomagazine.com/articles/list/news.aspx), [Microsoft DevBlogs](https://devblogs.microsoft.com/), [The Visual Studio Blog](https://devblogs.microsoft.com/visualstudio/), [heise online](https://www.heise.de/), [heise Developer](https://www.heise.de/developer/), and [Thoughtworks Technology Radar](https://www.thoughtworks.com/radar) (plus Godot, GitHub Copilot CLI, Foundry, and MCP/A2A releases) — and evaluate whether new tools, SDKs, or platform capabilities unlock concrete improvements or spikes for `AGENTSflow`, `MOBAflow`, `Civitas`, `MONEYflow`, `Nucleora`, or `agent-nexus`. Capture actionable candidates as spike issues rather than adopting unvetted hype.
11. **Skill Updates, Knowledge Freshness & Catalog Hygiene:** Check whether installed agent skills, marketplace plugins, or upstream reference catalogs (`AGENTSflow/skills/`, `dotnet/skills`, Google/Azure/Antigravity skills) have relevant updates, superseded patterns, or security fixes — and verify local skill mirrors stay in sync with `AGENTSflow` without bloating agent context.

---

## Output Layer: Daily Morning & Motivation Report

On top of the verified facts from Checks #1–#11, optionally synthesize a concise **Daily Morning & Motivation Report** covering all **6 repositories** (`MOBAflow`, `MONEYflow`, `AGENTSflow`, `Civitas`, `Nucleora`, `agent-nexus`):
- **Recent progress & active tracks** (grounded strictly in observed commits, tests, and board states — zero fabricated success claims)
- **Next steps, blockers & newly unblocked cross-project dependencies**
- **Creative / conceptual decision opportunities** for the maintainer (and external advisory exchange)
- **Top ecosystem discoveries of the day** (from Check #10 & #11)
- **Tone:** Enthusiastic, lively, curious, research-oriented, and goal-driven — always 100 % honest and fact-grounded.

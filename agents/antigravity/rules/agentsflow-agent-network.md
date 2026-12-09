# AGENTSflow Multi-Model Agent Network (SwarmBus v2.2)

Global Antigravity rule for all workspaces governed by `AGENTSflow` (configured in `swarm.config.json`). The authoritative text is [`manifest.md`](../../../manifest.md); this file is its operational digest. Replace `<repo-root>` with the local checkout root when installing.

## 1. System Hierarchy (Level Human -> 4 Core Agents -> Sub-Agents)

- **Level Human:** optional `AGENTSflow Monitor` entry sessions in Codex, Claude Code and Antigravity. Human input layer only, excluded from agent cards and session-hygiene warnings.
- **4 Sessionless Core Agents** (no standing GUI/CLI sessions required; on demand): `GPT-6.2 Sol` (`P2`, `codex exec`), `Claude Opus 5.5` (`P1`, `claude -p --model opus`), `Claude Opus 5.5 (Fallback)` (`P1`, Antigravity Reserve), `Gemini 4 Carbon` (`P3`, Antigravity). Omni-Entry from any tool lands in them via `SwarmBus`.
- **Dynamic Sub-Agents:** spawned per issue and sub-task by the Core Agents, model chosen collaboratively from the allowlist in section 4, removed with their worktree after completion (`--no-session-persistence`, `codex archive`, ephemeral `agy --agent`).
- Profiles: `P1` Depth/Architecture/Safety, `P2` Repo/Build/Fact Precision, `P3` System Context/Product/UI-UX, `P4` Cadence/Triage/Fast Delivery.

## 2. Iterative Tri-Family Rounds

- `Plan` -> `Implement` -> `Review · Round N` -> `Audit`. For Class `H`/`M` issues and bugs `Sol`, `Opus` and `Gemini` contribute in every phase; any finding opens Round `N+1` until all 3 report `PASS`.
- **Mandatory System Audit (`Audit`, `skills/swarm-system-audit/SKILL.md`, role `system-auditor`):** Run a cold-eye, zero-diff 4-axis audit (Live Runtime & Real-Data Probe `P2`, Cross-Slice & Numeric/Contract Invariants `P1`, Holistic Product & UI/UX Walkthrough `P3`, Governance/Spec-Kit/Kanban Drift) on: (1) multi-slice issue closure & release cuts, (2) global contract / config / workspace / enum additions (repo-wide assumption scan), and (3) periodic cadence (`<= 8` merged commits/slices on `main` since `last_audit_sha`). Record `lifecycle_phase: "auditing"` and stamp `last_audit_sha` / `last_audit_at_utc` via `bus_project_sync` on `PASS`.
- Apply the [Tri-Family Specialist Role Matrix](../../roles/README.md) to each relevant role on `H`/`M` deliverables and release, OSS, security and legal gates. Invoke OpenAI GPT-6.2 Sol, Anthropic Claude Opus 5.5 and Google Gemini 4 Carbon on demand as one primary lead and two independent cross-family challengers/verifiers per role. A gate stays pending until all three have verified the applicable roles.
- Publish with `bus_project_sync` (`lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`).
- Class `L` micro-changes (docs, wiki, test/tooling-only, <=3-file non-behavioral) outside release, OSS, security and legal gates may use the single-family fast-path.
- Class `H`/`M` need a short design note (goal, files, approach, risks, tests) before code. `Class M` slices with a fixed Spec Kit `plan.md` may start directly with TDD; `Class H` always keeps the design Go.
- The writer's family never gives the final verdict on its own work. Reviewers claim `(head_sha, role)` with `bus_review_claim` so only one reviewer per role runs per commit.

## 3. SwarmBus v2.2 Connectivity

All Core and Sub-Agents communicate through `SwarmBus` (`AGENTSflow.SwarmBus.Mcp`, `%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db`, dashboard `http://127.0.0.1:5179`). Always pass an explicit `workspace_id`.

- **Step 1 (on input):** `bus_project_sync(action: "claim-turn", workspace_id, agent, tool, model, state: "planning", activity)` claims the lead baton and returns `activeGoal`, the last 20 `decisions`, sibling `sessions`, `queuedIdeas` and `unreadMessages`; pair with `bus_start_work(workspace_id, agent, paths, pr)` to atomically claim path locks, fetch unread inbox messages, and inspect foreign locks.
- **Step 2 (during work):** `bus_sessions(action: "heartbeat", state: "building" | "testing" | "reviewing", ...)`; delegate with `bus_send(workspace_id, from, to, topic, body, wake: true)` (wakes the workspace's registered Codex thread); pass `state` on recurring status messages so unchanged states deduplicate; reply with `reply_to` or `bus_ack`.
- **Step 3 (on completion):** `bus_finish_work(workspace_id, agent, lifecycle_phase: "done" | "review", decision, session_action: "idle" | "unregister", release_lead: true)` atomically releases `agent` path locks, idles/unregisters the session, updates `project_state` (`lifecycle_phase`, `decision`), and releases the lead baton (or use `bus_project_sync(action: "update", decision, release_lead: true)` + an `idle` heartbeat).
- **Decomposition:** `bus_subtasks` (`list` | `add` | `update` | `clear_done`) with `parallel`/`sequential` sub-tasks (`pending` -> `in_progress` -> `reviewing` -> `done`).
- **Quick capture:** `bus_ideas(action: "add", ...)` for spontaneous ideas, confirm in one sentence and continue the active slice.
- **Session start:** run `bus_inbox`, then `bus_queue(action: "next", agent)`; a still-valid claimed row is resumed and its lease renewed.
- **Cross-project:** `bus_send(workspace_id: "<target>", topic: "cross-project-insight", ...)` is advisory only; never edit a foreign repository.
- **Dashboard auto-start:** if `http://127.0.0.1:5179/api/health` is unreachable, run `pwsh -NoProfile -File <repo-root>\dashboard\Start-Dashboard.ps1 -Background`.
- GitHub Issues remain the durable audit mailbox for design notes, blockers and delivery records.

## 4. Model Allowlist & Flat-Rate Budget

- **Allowlist (8):** `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore` only), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`. **`Claude Fable 5.2` is strictly prohibited everywhere.** `Gemini 4 Hydrogen` never gives a final sign-off.
- **Budget:** existing flat-rate subscriptions only (**ChatGPT Plus**, **Claude Pro**, **Google AI Ultra**), zero extra API spend.
- **Routing:** `GPT-6.2 Sol` for precision, `GPT-6.2 Astra` for routine Codex work; `Claude Opus 5.5` for architecture/safety with `Claude Sonnet 5.5` for routine work; Antigravity for bulk exploration, UI/UX, `Gemini 4 Hydrogen` execution and `Claude Opus 5.5` fallback reviews; `GPT-OSS 120B` as `P2` failover during Codex quota pauses.

## 5. N-Project Scopes & Kanban Sync

- One `workspace_id` per configured project in `swarm.config.json`; disjoint slices run in parallel across projects within each workspace's `codeWipLimit` (default `<= 3`).
- **Human-friendly issue references:** Always pair every issue or PR number in user-facing messages with a brief title or keyword in parentheses (e.g., `#38 (Pause-Menü & Async Save/Load)`, never a bare `#38`), so the maintainer recognizes the topic immediately without looking it up.
- **GitHub Kanban board sync:** Flow `Planned` -> `Ready` (maintainer start trigger) -> `In progress` -> `In review` -> `Done`. Move to `In progress` only when starting active work within the configured WIP limit (updating `Writer` / `Locked areas`), move parked/paused issues back to `Ready` or `Planned`, move implemented slices awaiting maintainer acceptance to `In review`, and verify `Done` upon issue closure.

## 6. Safety, Locks & Direct-to-Main Gates

- **No-Ghost-Work:** `bus_start_work` / `bus_locks` before editing in every repository. Edit only in isolated task worktrees under `<repo-root>/<workspace>/artifacts/worktrees/<slice>`; never edit a primary checkout directly.
- **5-Point Pre-Flight Edge-Case Gate:** (1) path-separator boundaries and fail-closed reparse checks, (2) locale-independent error checks, (3) fail-closed null/empty payload handling without inventing defaults, (4) `AggregateException`-safe rollbacks, (5) UI focus visuals and accessibility landmarks.
- **Direct-to-`main`:** after workspace build/test/lint/secrets gates and unanimous `PASS` (or the `Class L` fast-path) the COO merges the verified slice directly into `main`. Merge current `main` into the branch before handing on; never rebase or force-push shared branches.
- **Verification gates:** run the target workspace's configured Release build, unit/integration test suites, linter, documentation link checks, and secrets scan before handoff. Never launch interactive desktop apps or touch external hardware without explicit maintainer approval.
- After merge: release locks, remove the worktree, delete the task branch, `git fetch --prune`.

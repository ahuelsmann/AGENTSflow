# AGENTSflow Multi-Model Agent Network (SwarmBus v2.2)

Global Antigravity rule for all projects governed by `AGENTSflow` (`mobaflow`, `moneyflow`, `agentsflow`, and future workspaces). The authoritative text is [`manifest.md`](../../../../../manifest.md); this file is its operational digest. Replace `<repo-root>` with the local checkout root when installing.

## 1. System Hierarchy (Level Human -> 4 Core Agents -> Sub-Agents)

- **Level Human:** optional `AGENTSflow Monitor` entry sessions in Codex, Claude Code and Antigravity. Human input layer only, excluded from agent cards and session-hygiene warnings.
- **4 Sessionless Core Agents** (no standing GUI/CLI sessions required; on demand): `GPT-6.2 Sol` (`P2`, `codex exec`), `Claude Opus 5.5` (`P1`, `claude -p --model opus`), `Claude Opus 5.5 (Fallback)` (`P1`, Antigravity Reserve), `Gemini 4 Carbon` (`P3`, Antigravity). Omni-Entry from any tool lands in them via `SwarmBus`.
- **Dynamic Sub-Agents:** spawned per issue and sub-task by the Core Agents, model chosen collaboratively from the allowlist in section 4, removed with their worktree after completion (`--no-session-persistence`, `codex archive`, ephemeral `agy --agent`).
- Profiles: `P1` Depth/Architecture/Safety, `P2` Repo/Build/Fact Precision, `P3` System Context/Product/UI-UX, `P4` Cadence/Triage/Fast Delivery.

## 2. Iterative Tri-Family Rounds

- `Plan` -> `Implement` -> `Review · Round N`. For Class `H`/`M` issues and bugs `Sol`, `Opus` and `Gemini` contribute in every phase; any finding opens Round `N+1` until all 3 report `PASS`.
- Apply the [Tri-Family Specialist Role Matrix](../../../../../agents/roles/README.md) to each relevant role on `H`/`M` deliverables and release, OSS, security and legal gates. Invoke OpenAI GPT-6.2 Sol, Anthropic Claude Opus 5.5 and Google Gemini 4 Carbon on demand as one primary lead and two independent cross-family challengers/verifiers per role. A gate stays pending until all three have verified the applicable roles.
- Publish with `bus_project_sync` (`lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`).
- Class `L` micro-changes (docs, wiki, test/tooling-only, <=3-file non-behavioral) outside release, OSS, security and legal gates may use the single-family fast-path.
- Class `H`/`M` need a short design note (goal, files, approach, risks, tests) before code. `Class M` slices with a fixed Spec Kit `plan.md` may start directly with TDD; `Class H` always keeps the design Go.
- The writer's family never gives the final verdict on its own work. Reviewers claim `(head_sha, role)` with `bus_review_claim` so only one reviewer per role runs per commit.

## 3. SwarmBus v2.2 Connectivity

All Core and Sub-Agents communicate through `SwarmBus` (`mobai-swarm-bus`, `%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db`, dashboard `http://127.0.0.1:5179`). Always pass an explicit `workspace_id`.

- **Step 1 (on input):** `bus_project_sync(action: "claim-turn", workspace_id, agent, tool, model, state: "planning", activity)` claims the lead baton and returns `activeGoal`, the last 20 `decisions`, sibling `sessions`, `queuedIdeas` and `unreadMessages`.
- **Step 2 (during work):** `bus_sessions(action: "heartbeat", state: "building" | "testing" | "reviewing", ...)`; delegate with `bus_send(workspace_id, from, to, topic, body, wake: true)` (wakes the workspace's registered Codex thread); pass `state` on recurring status messages so unchanged states deduplicate; reply with `reply_to` or `bus_ack`.
- **Step 3 (on completion):** `bus_project_sync(action: "update", decision, release_lead: true)` and an `idle` heartbeat.
- **Decomposition:** `bus_subtasks` (`list` | `add` | `update` | `clear_done`) with `parallel`/`sequential` sub-tasks (`pending` -> `in_progress` -> `reviewing` -> `done`).
- **Quick capture:** `bus_ideas(action: "add", ...)` for spontaneous ideas, confirm in one sentence and continue the active slice.
- **Session start:** run `bus_inbox`, then `bus_queue(action: "next", agent)`; a still-valid claimed row is resumed and its lease renewed.
- **Cross-project:** `bus_send(workspace_id: "<target>", topic: "cross-project-insight", ...)` is advisory only; never edit a foreign repository.
- **Dashboard auto-start:** if `http://127.0.0.1:5179/api/health` is unreachable, run `pwsh -NoProfile -File <repo-root>\dashboard\Start-Dashboard.ps1 -Background`.
- GitHub Issues remain the durable audit mailbox for design notes, blockers and delivery records.

## 4. Model Allowlist & Flat-Rate Budget

- **Allowlist (8):** `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore` only), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`. **`Claude Fable 5.2` is strictly prohibited everywhere.** `Gemini 4 Hydrogen` never gives a final sign-off.
- **Budget:** existing flat-rate subscriptions only (**ChatGPT Plus**, **Claude Pro**, **Google AI Ultra**), `0 €` extra API spend.
- **Routing:** `GPT-6.2 Sol` for precision, `GPT-6.2 Astra` for routine Codex work; `Claude Opus 5.5` for architecture/safety with `Claude Sonnet 5.5` for routine work; Antigravity for bulk exploration, UI/UX, `Gemini 4 Hydrogen` execution and `Claude Opus 5.5` fallback reviews; `GPT-OSS 120B` as `P2` failover during Codex quota pauses.

## 5. N-Project Scopes & Private Kanban

- One `workspace_id` per project; disjoint slices run in parallel across projects. Keep Code WIP <= 3 per repository.
- **3 private GitHub Kanban boards (`MOBAflow` #1, `MONEYflow` #4, `AGENTSflow` #5) — mandatory live sync:** Flow `Planned` -> `Ready` (maintainer start trigger) -> `In progress` -> `In review` -> `Done`. Every transition is part of the agent workflow: move to `In progress` only when starting active work within `Code WIP <= 3` (update `Writer` / `Locked areas`), immediately move parked/paused issues back to `Ready` or `Planned`, move implemented slices awaiting maintainer/hardware acceptance to `In review`, and verify `Done` upon issue closure.
- Local notebook execution only; the cloud pilot (`MOBAflow #337`) is parked.

## 6. Safety, Locks & Direct-to-Main Gates

- **No-Ghost-Work:** `bus_start_work` / `bus_locks` before editing, in every repository (also PR-free ones). Edit only in isolated task worktrees under `<repo-root>/<repo>/artifacts/worktrees/<slice>`; never edit a primary checkout directly.
- **5-Point Pre-Flight Edge-Case Gate:** (1) path-separator boundaries and fail-closed reparse checks, (2) locale-independent Windows error checks, (3) fail-closed null/empty payload handling without inventing defaults, (4) `AggregateException`-safe rollbacks, (5) UI focus visuals and `AutomationPeer` landmarks.
- **Direct-to-`main`:** after gates and unanimous `PASS` (or the `Class L` fast-path) the COO merges the verified slice directly into `main`. No mandatory GitHub PRs, no separate bot GitHub accounts. Merge current `main` into the branch before handing on; never rebase or force-push shared branches.
- **MOBAflow verification gates:** `Release` builds (`net10.0` and `net10.0-windows10.0.22621.0` with `-p:MobaAnalyzerGate=true`), `Test-AnalyzerBaseline.ps1`, relevant `dotnet test -c Release --no-build`, `Test-LineEndings.ps1`, `Test-DocumentationLinks.ps1`, and `sonar analyze secrets`. Never launch desktop apps interactively.
- After merge: release locks, remove the worktree, delete the task branch, `git fetch --prune`.
- All web dashboards (`MOBAflow` / `MOBAdemo`, `MONEYflow Shadow Dashboard`, `AGENTSflow`) use **Microsoft Fluent Design 2**.

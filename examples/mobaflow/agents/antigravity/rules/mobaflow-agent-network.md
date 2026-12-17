# AGENTSflow Multi-Model Agent Network (SwarmBus v2.2)

Global Antigravity rule for all projects governed by `AGENTSflow` (`mobaflow`, `moneyflow`, `agentsflow`, `civitas`, and future workspaces). The authoritative text is [`manifest.md`](../../../../../manifest.md); this file is its operational digest. Replace `<repo-root>` with the local checkout root when installing.

## 1. Smart 4+4 Multi-Model Role Architecture (No Single-Model Lock-In)

> **Multi-Model Invariant ("Affinity, Not Lock-In"):** No single role may ever depend on only one AI model or fixed family. Any of the 3 model families (`Anthropic`, `OpenAI`, `Google`) may staff any of the 4 canonical roles (`Architect`, `Systems`, `Creative`, `Builder` — `12` valid combinations) based on configurable family affinities and quota headroom.

- **Level Human:** optional `AGENTSflow Monitor` entry sessions in Codex, Claude Code, and Antigravity. Human input layer only, excluded from agent cards and session-hygiene warnings.
- **4 Daily Core Roles** (sessionless, invoked on demand):
  1. `orchestrator` (`Gemini 4 Carbon` / `Claude Opus 5.5` / `GPT-6.2 Sol`)
  2. `slice-builder` (`Gemini 4 Hydrogen` / `Claude Sonnet 5.5` / `GPT-6.3 Astra`; `Builder` is NOT a "lower intelligence" label; `Gemini 4 Hydrogen` never gives final sign-off on `Class M`/`H` gates)
  3. `cross-family-reviewer` (`GPT-6.2 Sol` / `Claude Opus 5.5` / `Gemini 4 Carbon`)
  4. `system-auditor` (`Gemini 4 Carbon` / `Claude Opus 5.5` / `GPT-6.2 Sol`)
- **4 On-Demand Gate Specialists** (invoked ONLY for release, design, OSS, security, legal, or doc gates — NOT daily feature churn):
  5. `security-auditor` (`GPT-6.2 Sol` / `Claude Opus 5.5`)
  6. `legal-and-licensing` (`Claude Opus 5.5` / `Gemini 4 Carbon`)
  7. `head-of-ui-ux` (`Gemini 4 Carbon` / `Claude Opus 5.5`)
  8. `technical-writer` (`Claude Opus 5.5` / `Gemini 4 Carbon`)
- **Canonical Roles** *(replacing legacy `P1`–`P4`)*: `Architect` *(architecture, security, concurrency, invariants)*, `Systems` *(build-graph, protocols, specs, migrations, technical integration)*, `Creative` *(UI/UX, Accessibility gate, 3D/visuals, critical user/player perspective, holistic audit)*, `Builder` *(fast, efficient slice implementation, tests & routine)*.

## 2. Mandatory Cross-Family Review & Iterative Tri-Family Rounds

- **Hard Invariant #1 — Writer-Based Cross-Family Review before every `Class M`/`H` commit:** `Plan` -> `Implement` -> `Review · Round N` -> `Audit`. **The model family that wrote ANY part of the change NEVER gives its final verdict** (regardless of whether `Builder`, `Architect`, `Systems`, or `Creative` wrote code; fallbacks never bypass this; `Unknown` is never independent). Before creating a `Class M`/`H` commit, a fresh read-only `cross-family-reviewer` from a foreign model family checks the working diff (`bus_send`). Any finding opens Round `N+1` until all **eligible non-writing Frontier Families** (`GPT-6.2 Sol`, `Claude Opus 5.5`, `Gemini 4 Carbon` outside writer families) report `PASS` (Max-Round-Breaker: `3` rounds or `2` failed fix attempts on the same finding; full 3-family `PASS` applies across holistic `Audit` runs).
- **Hard Invariant #2 — Minimum Tier Floor Per Role:** Family affinity is flexible across all `12` `(family, role)` combinations, while minimum tier floors remain mandatory (`Gemini 4 Hydrogen` and routine `Builder`-tier models never give final sign-off on `Class M`/`H` gates).
- Apply the [Smart 4+4 Multi-Model Role Matrix](../../../../../agents/roles/README.md) to applicable on-demand gates (`Release`, `OSS`, `Security`, `Legal`, major `UI/UX`, `Docs`).
- **Mandatory System Audit (`Audit`, `skills/swarm-system-audit/SKILL.md`, `system-auditor`):** cold-eye 4-axis audit on multi-slice closure/releases, global contract/config/workspace additions, and every `<= 8` merged commits on `main` (`last_audit_sha`).
- Publish with `bus_project_sync` (`lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`) and claim committed revision slots via `bus_review_claim` (`head_sha`, `role` — write `creative-verification`, reading legacy `p3-verification` as an alias).
- `Class L` micro-changes (docs, wiki, test/tooling-only, <=3-file non-behavioral) outside release, OSS, security, and legal gates may use the single-family fast-path.
- `Class H`/`M` need a short design note (goal, files, approach, risks, tests) before code (`Class M` with a fixed Spec Kit `plan.md` may start TDD directly; `Class H` always keeps the design Go).

## 3. SwarmBus v2.2 Connectivity

All Core and Sub-Agents communicate through `SwarmBus` (`mobai-swarm-bus`, `%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db`, dashboard `http://127.0.0.1:5179`). Always pass an explicit `workspace_id`.

- **Step 1 (on input):** `bus_project_sync(action: "claim-turn", workspace_id, agent, tool, model, state: "planning", activity)` claims the lead baton and returns `activeGoal`, recent `decisions`, sibling `sessions`, `queuedIdeas`, and `unreadMessages`; pair with `bus_start_work` for atomic path locks.
- **Step 2 (during work):** `bus_sessions(action: "heartbeat", state: "building" | "testing" | "reviewing", ...)`; delegate with `bus_send(workspace_id, from, to, topic, body, wake: true)`; pass `state` on recurring status messages so unchanged states deduplicate; reply with `reply_to` or `bus_ack`.
- **Step 3 (on completion):** `bus_finish_work(workspace_id, agent, lifecycle_phase: "done" | "review", decision, session_action: "idle" | "unregister", release_lead: true)` atomically releases locks, updates session/project state, and releases the lead baton.
- **Decomposition & Capture:** `bus_subtasks` (`list` | `add` | `update` | `clear_done`); `bus_ideas(action: "add", ...)`; `bus_inbox` + `bus_queue(action: "next", agent)` at start; `bus_send(workspace_id: "<target>", topic: "cross-project-insight", ...)` advisory only.
- **Dashboard auto-start:** if `http://127.0.0.1:5179/api/health` is unreachable, run `pwsh -NoProfile -File <repo-root>\dashboard\Start-Dashboard.ps1 -Background`.
- GitHub Issues remain the durable audit mailbox for design notes, blockers, and delivery records.

## 4. Model Allowlist & Flat-Rate Budget

- **Allowlist (8):** `GPT-6.2 Sol`, `GPT-6.3 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore` only), `Gemini 4 Carbon` (`Creative` default affinity, active Frontier Gemini model), `Gemini 4 Hydrogen` (`Builder` active fast-delivery `slice-builder` model; never gives final sign-off on `Class M`/`H` gates), `GPT-OSS 120B` (`Systems` failover). **`Gemini 4 Neon` (Orchestrator Alias)** (`Orchestrator (Neon)` / `gemini-4-neon` / `gemini-pro-orchestrator-neon`) is a **permitted / active** Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` in telemetry & dashboard catalogs — **NOT forbidden**. **ONLY `Claude Fable 5.2` is strictly prohibited everywhere.**
- **Budget:** existing flat-rate subscriptions only (**ChatGPT Plus**, **Claude Pro**, **Google AI Ultra**), `0 €` extra API spend.
- **Quota-Resilient Rotation:** Every role defines `>= 2` eligible model families so work rotates cleanly across subscriptions during quota pauses while preserving cross-family review independence.

## 5. N-Project Scopes & Private Kanban

- One `workspace_id` per project; disjoint slices run in parallel across projects. Keep `Code WIP <= 3` per repository.
- **Human-friendly issue references:** Always pair every issue or PR number in user-facing messages with a brief title or keyword in parentheses (e.g., `#84 (smart 4+4 multi-model roles)`, never a bare `#84`).
- **Private GitHub Kanban boards (`MOBAflow` #1, `MONEYflow` #4, `AGENTSflow` #5, `Civitas` #6) — mandatory live sync:** Flow `Planned` -> `Ready` (maintainer start trigger) -> `In progress` -> `In review` -> `Done`. Move to `In progress` only within `Code WIP <= 3` (update `Writer` / `Locked areas`), move parked/paused issues back to `Ready` or `Planned`, move completed slices awaiting acceptance to `In review`, and verify `Done` upon closure.
- Local notebook execution only; the cloud pilot (`MOBAflow #337`) is parked.

## 6. Safety, Locks & Direct-to-Main Gates

- **No-Ghost-Work:** `bus_start_work` / `bus_locks` before editing, in every repository. Edit only in isolated task worktrees under `<repo-root>/<repo>/artifacts/worktrees/<slice>`; never edit a primary checkout directly.
- **5-Point Pre-Flight Edge-Case Gate:** (1) path-separator boundaries and fail-closed reparse checks, (2) locale-independent Windows error checks, (3) fail-closed null/empty payload handling without inventing defaults, (4) `AggregateException`-safe rollbacks, (5) UI focus visuals and `AutomationPeer` landmarks.
- **Direct-to-`main`:** after gates and `PASS` from all eligible non-writing Frontier families (or the `Class L` fast-path; full 3-family `PASS` across holistic `Audit` runs) integrate the verified slice directly into `main`. Merge current `main` into the branch before handing on; never rebase or force-push shared branches.
- **MOBAflow verification gates:** `Release` builds (`net10.0` and `net10.0-windows10.0.22621.0` with `-p:MobaAnalyzerGate=true`), `Test-AnalyzerBaseline.ps1`, relevant `dotnet test -c Release --no-build`, `Test-LineEndings.ps1`, `Test-DocumentationLinks.ps1`, and `sonar analyze secrets`. Never launch desktop apps interactively.
- After merge: release locks, remove the worktree, delete the task branch, `git fetch --prune`.
- All web dashboards (`MOBAflow` / `MOBAdemo`, `MONEYflow Shadow Dashboard`, `AGENTSflow`) use **Microsoft Fluent Design 2**.

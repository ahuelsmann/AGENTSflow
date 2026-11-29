# AGENTSflow agent workflow manifesto

**Status:** Active manifesto across **Claude Code**, **ChatGPT Codex** and **Antigravity** for every project governed by `AGENTSflow` (`MOBAflow`, `MONEYflow`, `AGENTSflow`, and future workspaces).
**Decision history:** small batches on `main` (2026-11-16), slice teams (2026-11-17), multi-model agent network ([MOBAflow Issue #482](https://github.com/ahuelsmann/MOBAflow/issues/482)), PR-free direct-to-`main` merges, then the sessionless Core Council and iterative Tri-Family rounds (`AGENTSflow v4.2.0`, see [CHANGELOG.md](CHANGELOG.md)).

The product-specific rule set for MOBAflow lives in its [master coordination instructions](https://github.com/ahuelsmann/MOBAflow/blob/main/.github/instructions/master-coordination.instructions.md). The external GitHub repository `ahuelsmann/AGENTSflow` versions only the sanitized AI configuration (agents, rules, skills, docs, dashboard, SwarmBus). Related documents: [delivery workflow](docs/delivery-workflow.md), [Omni-Entry protocol](docs/omni-entry-virtual-masters.md), [allowed models](docs/allowed-models.md), [versioned agents](agents/README.md).

## 1. System Hierarchy (Level Human -> 4 Core Agents -> Sub-Agents)

- **Level Human:** Optional `AGENTSflow Monitor` entry sessions in Codex, Claude Code and Antigravity. They are the human input layer only; they are not AI agents, never appear as agent cards and never trigger session-hygiene warnings.
- **4 Sessionless Core Agents (no standing GUI/CLI tool sessions required):**

  | Core Agent | Tool / invocation | Profile | Role |
  | --- | --- | --- | --- |
  | `GPT-6.2 Sol` | ChatGPT Codex, `codex exec` | `P2` | Technical Director: repo, build graph, Spec Kit precision |
  | `Claude Opus 5.5` | Claude Code, `claude -p` | `P1` | COO: architecture, safety invariants, synthesis, intake |
  | `Claude Opus 5.5 (Fallback)` | Antigravity (Reserve) | `P1` | Fallback COO and quota reserve |
  | `Gemini 4 Carbon` | Antigravity | `P3` | System context, product, UI/UX, orchestration |

  Omni-Entry from any tool lands in the Core Agents through `SwarmBus`.
- **Dynamic Sub-Agents:** Spawned per issue and per sub-task by the 4 Core Agents with a model from the allowlist in section 4, and removed (with their worktree) when the task completes. Roles (`Writer`, `Companion Reviewer`, `Final Reviewer`, `Head of UI/UX`, `Head of MOBAnews`, `Security`, `DevOps`) survive model updates (`Role != single model`).
- **Capability profiles:** `P1` Depth, Architecture & Safety; `P2` Repo, Build & Fact Precision; `P3` System Context, Product & UI/UX; `P4` Cadence, Triage & Fast Delivery.
- **Maintainer authority:** The maintainer owns product goals, priorities, material UX/architecture decisions, new costs and app/device/hardware authorization. The Core Agents steer slice cutting, risk classes and the design Go; the COO is the sole intake owner and technical merge owner. If a finding survives two failed fix attempts, or a topic exceeds ten agent messages, the COO triggers the circuit breaker and brings the smallest decision to the maintainer with a recommendation.

## 2. Iterative Tri-Family Rounds

- **Lifecycle:** `Plan` -> `Implement` -> `Review · Round N`. Class `H` and `M` issues and bugs involve all 3 Frontier families (`Sol`, `Opus`, `Gemini`) in every phase. Any finding opens Round `N+1`; the loop ends only when all 3 families report `PASS`.
- **Publishing:** `bus_project_sync` with `lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`.
- **Risk classes:**
  - `H` (Z21, runtime, concurrency, persistence, ESP32, protocol dependencies) and `M` (UI, features, TrackPlan, speech, MOBAnews, UI/feature dependencies): design note (10–20 lines: goal, files, approach, risks, tests) before code, full Tri-Family rounds.
  - `L` (docs, wiki, test/tooling-only dependencies, <=3-file non-behavioral fixes): single-family fast-path; intent is stated in the commit and bus handoff. Review-fix rounds keep their slice's class.
- **Cross-family diversity:** The writer's family never provides the final verdict on its own work. Final reviews are fresh sessions on the exact head.
- **Fast-Start:** `Class M` slices whose scope, locks and acceptance tests are fixed in an approved Spec Kit `plan.md` may start directly with TDD (failing tests first, then implementation). `Class H` safety slices and unspecified features always need the design Go first.

## 3. SwarmBus v2.2 Connectivity

- Core **and** Sub-Agents all communicate via `SwarmBus` (`mobai-swarm-bus` MCP, `%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db`, `workspace_id` isolation, read-only dashboard on `http://127.0.0.1:5179`): `bus_send`, `bus_inbox`, `bus_ack`, `bus_subtasks`, `bus_locks`, `bus_start_work`, `bus_project_sync`, `bus_sessions`, `bus_ideas`, `bus_queue`, `bus_review_claim`. Nothing stays in private subagent context.
- **Turn lifecycle (`Lead-on-Input`):** `bus_project_sync(action="claim-turn")` on input, `bus_sessions` heartbeats while working, `bus_project_sync(action="update", release_lead=true)` plus an `idle` heartbeat on completion.
- **Decomposition:** every `H`/`M` issue is split with `bus_subtasks` into `parallel`/`sequential` sub-tasks (`pending` -> `in_progress` -> `reviewing` -> `done`).
- **Quick capture:** spontaneous ideas go to `bus_ideas` without interrupting the active slice.
- **Traceability:** GitHub Issues remain the durable audit mailbox. Cross-project insights use `topic="cross-project-insight"` and are advisory only.

## 4. Model Allowlist & Flat-Rate Budget

- **8-model positive allowlist** ([allowed-models.md](docs/allowed-models.md)): `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore` only), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`. **`Claude Fable 5.2` is strictly prohibited everywhere.**
- **Budget:** strictly inside the existing flat-rate subscriptions (**ChatGPT Plus**, **Claude Pro**, **Google AI Ultra**), `0 €` extra API spend.
- **Quota routing:** Codex focuses `GPT-6.2 Sol` on precision work and delegates routine work to `GPT-6.2 Astra`; Claude preserves its rolling window for `Claude Opus 5.5` architecture and safety work, with routine work on `Claude Sonnet 5.5`; Antigravity absorbs bulk exploration, UI/UX and fresh `Claude Opus 5.5` fallback reviews. During a quota pause the remaining families continue with strict cross-family diversity.

## 5. N-Project Scopes & Private Kanban

- Work is scoped per `workspace_id` (`mobaflow`, `moneyflow`, `agentsflow`, and future repositories). Disjoint slices run in parallel across all projects and quota pools.
- **3 private GitHub Kanban boards:** `MOBAflow` (#1), `MONEYflow` (#4), `AGENTSflow` (#5). Status flow `Planned` -> `Ready` -> `In progress` -> `In review` -> `Done`; keep `Ready` to the top 2–3 slices. Moving an issue to `Ready` is the maintainer's start trigger.
- **Local execution only** on the notebook. The cloud pilot (`MOBAflow #337`) is parked and not part of the active workflow.
- Keep Code WIP at most 3 per repository; epics stay separate from single-slice issues; `needs-specification` issues start with analysis and a recommendation.

## 6. Safety, Locks & Direct-to-Main Gates

- **No-Ghost-Work:** claim path locks (`bus_start_work` / `bus_locks`, explicit `workspace_id`) before editing, including repositories without PRs; respect foreign locks. Edit only in isolated task worktrees.
- **5-Point Pre-Flight Edge-Case Gate** before review: (1) path-separator boundaries and fail-closed reparse/symlink checks; (2) locale-independent Windows error handling; (3) fail-closed handling of null/empty external payloads (keep last-known-good caches); (4) `AggregateException`-safe rollbacks; (5) WinUI focus visuals and `AutomationPeer` landmarks for UI changes.
- **Direct-to-`main` verified slice merges (PR-free):** small slices (about 25 files / 400 lines at most) on task branches; merge current `main` into the branch before handing on (never rebase or force-push shared branches); after build/test gates and the Tri-Family `PASS` (or the `Class L` fast-path), the COO merges directly to `main`. No mandatory GitHub PRs and no separate bot GitHub accounts.
- A pure `main` sync that leaves the slice diff untouched does not require another review round; re-verify only the automated checks.
- **After merge:** release locks, remove the worktree, delete the task branch, `git fetch --prune`, and record documentation impact.
- App, device and hardware actions need explicit maintainer authorization. The dashboard stays strictly read-only.

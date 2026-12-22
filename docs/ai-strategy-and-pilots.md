# AI Strategy and Orchestration Pilots

The **`orchestrator`** core role (rotating across `Gemini 4 Carbon` `Creative`, `Claude Opus 5.6` `Architect`, and `GPT-6.2 Sol` `Systems` under the Smart `4+4` Multi-Model Role Architecture and "Affinity, Not Lock-In") evaluates and refines the multi-model agent network across **Antigravity**, **Claude Code** and **ChatGPT Codex** under the maxim **"Quality, Quality, Quality"**. It guards [manifest.md](../manifest.md) and keeps sanitized setup backups versioned in `ahuelsmann/AGENTSflow`.

## 1. System Hierarchy (Level Human -> 4 Core Agents -> Sub-Agents)

- **Level Human:** optional `AGENTSflow Monitor` sessions in Codex, Claude Code and Antigravity (human input layer only).
- **4 Sessionless Core Agents** (no standing GUI/CLI sessions; invoked on demand; default affinities): `GPT-6.2 Sol` (`Systems`, `codex exec`), `Claude Opus 5.6` (`Architect`, `claude -p`), `Claude Opus 5.6 (Fallback)` *(currently unavailable)* (`Architect`, Antigravity Reserve), `Gemini 4 Carbon` (`Creative`).
- **Dynamic Sub-Agents:** spawned per issue and sub-task from the [8-model allowlist](allowed-models.md), archived or removed with their worktree on completion (`--no-session-persistence`, `codex archive`, ephemeral `agy --agent`).
- The `orchestrator` role (with cross-family `cross-family-reviewer` input) applies the scorecard in section 2 whenever a new model, reasoning tier or orchestration mode is considered.

## 2. Iterative Tri-Family Rounds (evaluation scorecard)

1. **Delegation boundary:** does `Gemini 4 Carbon` keep architectural and strategic judgment while delegating only bounded inspection or execution work to `Gemini 4 Hydrogen`?
2. **Quality impact:** are real defects, setup drift or missing backups detected accurately across Tri-Family rounds without regressions?
3. **Latency & responsiveness:** does multi-step turn completion improve compared with single-model runs?
4. **Quota efficiency:** how does the mode affect the shared rolling and weekly quotas of the three plans?

**Review integrity guardrails (Hard Invariants #1 & #2):** formal `Creative` UX/code sign-off, `Systems` verification, and `Architect` `H` safety judgments run on Frontier models (`Gemini 4 Carbon`/`Neon`, `Claude Opus 5.6`, `GPT-6.2 Sol`) from a model family that wrote NO part of the change. A final verdict is never delegated to `Gemini 4 Hydrogen` or any routine `Builder` execution model, and `Unknown` is never treated as independent.

## 3. SwarmBus v2.2 Connectivity

Strategy work, pilots and evaluations are recorded on the bus (`bus_project_sync` decisions, `bus_send`, `bus_ideas`) and, when a durable audit trail is needed, as GitHub Issue comments. Discussion does not authorize implementation: repository changes still need a lock, a task worktree and the applicable rounds.

## 4. Model Allowlist & Flat-Rate Budget

- **Claude ceiling:** **ONLY `Claude Fable 5.2` is strictly prohibited** across all tools and roles because of disproportionate token and budget burn. The maximum Claude tier is Frontier `Claude Opus 5.6` (`Architect`/`Systems`/`Creative`); `Claude Sonnet 5.6` serves `Builder` slice work; `Claude Haiku 4.5` is read-only `Explore` only.
- **Budget:** existing flat-rate plans only (**ChatGPT Plus**, **Claude Pro**, **Google AI Ultra**), `0 €` extra API spend. New subscriptions or pay-as-you-go spend need explicit maintainer approval.
- **Quota shield and failover ("Affinity, Not Lock-In"):** Any of the 3 Frontier families may rotate across `Architect`, `Systems`, and `Creative` based on quota headroom, while bulk `Builder` slices use `GPT-6.3 Astra`, `Gemini 4 Hydrogen`, and `Claude Sonnet 5.6` (explicitly fast delivery, NOT "lower intelligence"). During a Claude Code quota pause, `Claude Opus 5.6 (Fallback)` *(currently unavailable)* in Antigravity covers `Anthropic` Frontier work (except reviewing `Anthropic`-authored changes), `GPT-OSS 120B` serves `Systems` failover, and writer-independent review gates stay enforced.
- **Model decision record:** `Gemini 4 Carbon` (`Creative` default affinity) is the active Frontier Gemini core model (`orchestrator`, `cross-family-reviewer`, `system-auditor`, On-Demand specialists) on the existing Google AI Ultra plan; `Gemini 4 Neon` (Orchestrator alias) is a **permitted / active** Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` in telemetry and dashboard catalogs (**NOT forbidden**); `Gemini 4 Hydrogen` (`Builder`) is the active fast-delivery `slice-builder` model (never gives final sign-off on `Class M`/`H` gates); legacy superseded models (`Gemini 4 Argon`, `GPT-6 Astra`, `GPT-6.1 Sol`) are not selected for new runs.

## 5. N-Project Scopes & Private Kanban

- **Intake:** the maintainer moves an issue from `Planned` to `Ready` on the project's private Kanban board (`MOBAflow` #1, `MONEYflow` #4, `AGENTSflow` #5) and addresses the Core Agents from any tool. `Claude Opus 5.6` (`COO`) is the single intake owner, checks Code WIP (`< 3`) and locks, moves the issue to `In progress` and drives `In review` -> `Done`. Single ownership avoids intake races across tools.
- **Local pull-polling only:** workstations stay loopback-only (`127.0.0.1`, no inbound ports or tunnels), GitHub state checks are pull-based filtered GraphQL, and the dashboard stays read-only. The zero-token watchdog is described in [hygiene-and-automation.md](hygiene-and-automation.md).
- **Parked cloud pilot (`MOBAflow #337`):** cloud-hosted agent teams (Codex Cloud, Claude Web / GitHub Actions, Gemini cloud runners) are **parked**, not active. Local notebook execution is the only operating mode; physical Z21/ESP32/WinUI device acceptance stays local under maintainer authorization anyway.
- **Rejected for Kanban intake:** Claude Desktop `GitHub-Ereignis` triggers (Project v2 board moves emit `projects_v2_item`, not repository `issues` events; unfiltered triggers burn quota; cloud sandboxes lack local `gh` scopes, worktrees and CLI channels). A Windows Task Scheduler pre-check that starts a Core Agent only when `Ready > 0` remains an optional future upgrade. Codex `automation.toml` stays a read-only observer, and Antigravity cron sidecars are limited to strategy/hygiene checks; neither creates competing intake triggers.

## 6. Safety, Locks & Direct-to-Main Gates

- **Disjoint `main`-sync fast-path:** after a pure `origin/main` merge that leaves the slice's locked areas and diff untouched (`0` conflict edits in slice files), re-verify CI, SonarCloud and mutation gates only; do not burn another review round.
- Verified slices merge directly into `main` (PR-free); locks, worktree isolation and the 5-point pre-flight gate in [manifest.md](../manifest.md) apply to every pilot.

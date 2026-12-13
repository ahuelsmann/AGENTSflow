# Omni-Entry Protocol (`SwarmBus v2.2`)

This document defines how work enters the system from any tool and how the **4 Sessionless Core Agents** and their **Dynamic Sub-Agents** coordinate over `SwarmBus`: the hierarchy, Tri-Family rounds, bus connectivity, quota routing, project scopes and safety rules. It follows the section order of the [manifest](../manifest.md).

---

## 1. System Hierarchy (Level Human -> 4 Core Agents -> Sub-Agents)

### 1.1 Level Human

Andreas's optional `AGENTSflow Monitor` sessions (also `AiSmarmX Monitor` / `Monitor`) in Codex, Claude Code and Antigravity are the human input layer. They are not Core Agents: the dashboard never shows them as agent cards, never counts them as Core sessions and never flags them as `Extra Session` hygiene warnings.

### 1.2 4 Sessionless Core Agents

The Core Agents run **on demand** (`codex exec`, `claude -p --model opus`, Antigravity HTTP / sub-agents). **No standing GUI/CLI tool session is required.** Omni-Entry from any tool or window lands in them through `bus_project_sync(action="claim-turn", ...)`.

| Seat (`monitor id`) | Display name | Profile | Tool | Role |
| :--- | :--- | :--- | :--- | :--- |
| `codex-monitor` | `GPT-6.2 Sol` | `P2` | ChatGPT Codex | Technical Director & Architecture |
| `claude-monitor` | `Claude Opus 5.5` | `P1` | Claude Code | Chief Operating Officer & Synthesis |
| `antigravity-opus-head` | `Claude Opus 5.5 (Fallback)` | `P1` | Antigravity | Fallback COO · Quota Reserve |
| `antigravity-monitor` | `Gemini 4 Carbon` | `P3` | Antigravity | System Context, UI/UX & Orchestration |

The dashboard reports a seat as `idle` (`Ready · On-Demand`, `Standby · Fallback` for the Antigravity Opus fallback) whenever the tool's home directory exists and no quota pause is active, and `offline` only when that directory is missing. Legacy session names (`AGENTSflow Claude Opus`, `Claude Head`, ...) are still recognized by the dashboard.

### 1.3 Dynamic Sub-Agents

The 4 Core Agents decide collaboratively, per issue and per sub-task, which specialized sub-agents are spawned and which model from the positive allowlist is assigned (see section 4). The decision and its rationale are recorded on the bus (`bus_subtasks` `assigned_family` / `assigned_model` / `role`, plus `bus_project_sync` `decision`).

Issues are decomposed with `bus_subtasks` (`action`: `list` | `add` | `update` | `clear_done`; CLI: `--cli subtasks`). Each sub-task has an `execution_mode` (`parallel` | `sequential`), `status` (`pending` | `in_progress` | `reviewing` | `done`), `assigned_family` (`openai` | `claude` | `gemini`), optional `assigned_model`, `role`, `owner_agent` and `risk_class` (`H` | `M` | `L`).

---

## 2. Iterative Tri-Family Rounds

`Class H` and `Class M` issues and bugs involve **all 3 Frontier families** (`OpenAI` + `Claude` + `Gemini`) across Assessment/Architecture, Implementation, Context/UI/UX and Independent Review. Lifecycle: `Plan` -> `Implement` -> `Review · Round N`. `Sol`, `Opus` and `Gemini` contribute in **every phase**; any finding opens Round `N+1` up to the Max-Round-Breaker (`3` rounds or `2` failed fix attempts on the same finding, see [ADR-0002](adr/0002-pr-free-worktree-slices-and-round-breaker.md)), and an unblocked slice lands only when all 3 report `PASS`. `Class L` micro-changes may use the single-family fast-path. The dashboard project cards show the family strip (`OpenAI` · `Claude` · `Gemini`, or `Class L · Fast-Path`).

Agents publish the active round on the bus:

```text
bus_project_sync(action="update", workspace_id="<project>", agent="<agent>",
                 lifecycle_phase="plan|implement|review|done", round_number=N,
                 sol_status="pending|active|pass|findings",
                 opus_status="pending|active|pass|findings",
                 gemini_status="pending|active|pass|findings")
# CLI: --cli project-sync --action update --lifecycle-phase review --round-number 2 --sol-status pass --opus-status findings --gemini-status active
```

Omitted fields keep their stored value (defaults: `plan`, round `1`, all `pending`). The dashboard renders the **Tri-Family Iterative Round Strip** (phase stepper + `Sol` · `Opus` · `Gemini` pills) in every project card.

---

## 3. SwarmBus v2.2 Connectivity

Every Core Agent **and** every Sub-Agent communicates through `SwarmBus` (`bus_send`, `bus_subtasks`, `bus_locks`, `bus_project_sync`, `bus_ideas`). Sub-task start, cross-family handoffs, review findings and completion are reported to the shared bus so nothing stays in private subagent context.

### 3.1 Omni-Entry (`Lead-on-Input`) Turn Lifecycle

Whoever receives user input first runs this lifecycle; it does not matter which tool spoke last.

**Step 1 — On user input (`<10 ms` sync and baton claim):**

```text
bus_project_sync(
  action: "claim-turn",
  workspace_id: "<project>",
  agent: "<self>",
  session_id: "<thread-or-conv-id>",   # optional
  tool: "<tool>",
  model: "<model>",
  state: "planning",
  activity: "<short summary>"
)
```

It atomically transfers the lead baton (recording `previousLeadAgent` if another lease was active), synchronizes `activeGoal` and up to the last **20** `decisions`, and returns sibling `sessions`, `queuedIdeas` and `unreadMessages` in one roundtrip.

**Step 2 — During execution:**

```text
bus_sessions(action: "heartbeat", workspace_id: "<project>", agent: "<self>",
             state: "building" | "testing" | "reviewing",
             activity: "<live step>", issue_number: <n>, branch: "<branch>")

bus_send(workspace_id: "<project>", from: "<self>",
         to: "codex" | "claude-opus" | "antigravity-gemini",
         topic: "<topic>", body: "<concise handoff>", wake: true)
```

`wake: true` resolves `agent_sessions` for `(workspace_id, "codex")` and wakes that workspace's registered Codex thread. Pass `state` on recurring status messages so identical `(sender, topic, pr, issue, state)` messages deduplicate.

**Step 3 — On turn completion:**

```text
bus_project_sync(action: "update", workspace_id: "<project>", agent: "<self>",
                 current_slice: "...", decision: "...", release_lead: true)
bus_sessions(action: "heartbeat", workspace_id: "<project>", agent: "<self>", state: "idle")
```

### 3.2 Quick-Capture Idea Queue (`WIP = 1` Protection)

When the maintainer drops a spontaneous idea (for example `"Idee: ..."`) while a slice is in flight, persist it without switching context:

```text
bus_ideas(action: "add", workspace_id: "<project>", agent: "<self>",
          title: "...", details: "...", priority: 0..3)
```

Confirm in one sentence and continue. Review with `bus_ideas(action: "list", ...)` and promote with `bus_ideas(action: "update", id: <id>, workspace_id: "<project>", status: "promoted", issue_number: <n>)` once WIP clears.

### 3.3 Advisory Cross-Project Bridge

```text
bus_send(workspace_id: "<target-project>", from: "<self>", to: "<target-agent-or-all>",
         topic: "cross-project-insight", body: "<reusable pattern, API contract, or feature request>")
```

Strictly advisory: an agent **never** edits files inside a foreign repository; the target workspace claims its own locks and implements the change itself.

---

## 4. Model Allowlist & Flat-Rate Budget

Sub-agents come only from the **8-model positive allowlist** ([allowed-models.md](allowed-models.md)): `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore` only), `Gemini 4 Carbon` (`P3` active Frontier Gemini model; `Gemini 4 Neon` is a **permitted / active** `P3` Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` in telemetry & dashboard catalogs — **NOT forbidden**), `Gemini 4 Hydrogen` (`P4` active fast-delivery `slice-builder` model; never gives final sign-off on `Class M`/`H` gates), `GPT-OSS 120B`. **ONLY `Claude Fable 5.2` is strictly prohibited everywhere.**

All work stays inside the existing flat-rate subscriptions with **`0 €` extra API spend**:

| Subscription | Client & pool | Primary routing focus | Quota-preservation strategy |
| :--- | :--- | :--- | :--- |
| **`Google AI Ultra`** | Antigravity (`Gemini 4 Carbon`, `Claude Opus 5.5 (Fallback)`) | Bulk context exploration, UI/UX, `Gemini 4 Hydrogen` sub-agent builds, fresh `Claude Opus 5.5` fallback reviews | Absorbs bulk exploration; `GPT-OSS 120B` covers `P2` failover |
| **`ChatGPT Plus`** | ChatGPT Codex (`GPT-6.2 Sol`) | Precision repo/build-graph/Spec Kit work and Technical Director reviews | Routine edits, tests and searches go to `GPT-6.2 Astra` |
| **`Claude Pro`** | Claude Code (`Claude Opus 5.5`) | Architecture, concurrency/safety invariants, COO intake, high-stakes reviews | Routine work to `Claude Sonnet 5.5`, read-only `Explore` to `Claude Haiku 4.5` |

---

## 5. N-Project Scopes & Private Kanban

Every configured workspace (`mobaflow`, `moneyflow`, `agentsflow`, and future repositories; legacy aliases `mobadev` / `aiswarmx` map to `agentsflow` and `sentix` maps to `moneyflow`) is isolated by `workspace_id` in `swarm.config.json` and the bus database. The same Core Agents serve all of them; there are no per-project standing sessions.

Planning uses **3 private GitHub Kanban boards**: `MOBAflow` #1, `MONEYflow` #4, `AGENTSflow` #5. Execution is local on the notebook; the cloud pilot (`MOBAflow #337`) is parked.

Optional launcher for Level Human monitors (`scripts/Start-ProjectMasters.ps1`) opens one titled Windows Terminal tab per project and tool (`pwsh -NoExit` in the repo root):

```powershell
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -DryRun                       # preview only
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1                               # all tabs, shell only
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -Project MONEYflow -Tool Claude  # one tab
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -AutoLaunchCli                # also run `claude` / `codex`
```

Parameters: `-Project All|MOBAflow|MONEYflow|AGENTSflow`, `-Tool Both|Claude|Codex`, `-AutoLaunchCli`, `-DryRun`. Safe by default: without `-AutoLaunchCli` only the shell opens and no secrets are read or passed. Repo paths come from `presets/mobaflow.swarm.json`; `${SWARM_REPOS_ROOT}` is taken from the environment or inferred as the nearest ancestor containing `AGENTSflow`. Paths that are unresolved, contain shell metacharacters or `..`, do not exist, or fall outside the repos root are skipped with a warning. Requires `wt.exe`.

---

## 6. Safety, Locks & Direct-to-Main Gates

- **No-Ghost-Work rule:** claim overlap-checked repo-relative path locks via `bus_start_work` or `bus_locks(action: "claim", workspace_id: "<project>", agent: "<self>", paths: [...])` **before** editing — also in PR-free repositories (`MONEYflow`, `AGENTSflow`).
- **Direct-to-`main`:** verified slices merge directly into `main` after the gates and unanimous `PASS` (or the `Class L` fast-path). No mandatory GitHub PRs and no separate bot GitHub accounts; GitHub Issues stay the durable audit mailbox.
- **Dashboard** (`http://127.0.0.1:5179`) is strictly read-only; all web dashboards use Microsoft Fluent Design 2.
- Full gate list: [manifest](../manifest.md), [AGENTS.md](../AGENTS.md), and [delivery workflow section 6](delivery-workflow.md#6-safety-locks--direct-to-main-gates).

# Omni-Entry Virtual Project Master Protocol (`SwarmBus v2.2`, Issue #68)

This document defines the standing **3×3 Virtual Project Master Matrix**, **Omni-Entry (`Lead-on-Input`) Turn Lifecycle**, **Quick-Capture Idea Queue**, **Subscription-Aware Quota Routing**, and **Advisory Cross-Project Bridge** across **ChatGPT Codex**, **Claude Code**, and **Antigravity**.

---

## 1. 3×3 Virtual Project Master Matrix

Each configured workspace (`mobaflow`, `sentix`, and `mobadev` / `aiswarmx`) maintains **3 standing project master sessions** across the 3 tool and model families:

| Workspace (`workspace_id`) | `codex` (ChatGPT Codex · `P2`) | `claude-opus` (Claude Code · `P1`) | `antigravity-gemini` (Antigravity · `P3`) |
| :--- | :--- | :--- | :--- |
| **`mobaflow`** | `GPT-6.2 Sol` (`gpt-6.2-sol`) + `GPT-6.2 Astra` (`gpt-6.2-astra`) | `Claude Opus 5.5` (`claude-opus-5-5`) + `Claude Sonnet 5.5` (`P4`) | `Gemini 4 Carbon` (`gemini-4-carbon-medium`) + `Gemini 4 Hydrogen` (`P4`) |
| **`sentix`** | `GPT-6.2 Sol` (`gpt-6.2-sol`) + `GPT-6.2 Astra` (`gpt-6.2-astra`) | `Claude Opus 5.5` (`claude-opus-5-5`) + `Claude Sonnet 5.5` (`P4`) | `Gemini 4 Carbon` (`gemini-4-carbon-medium`) + `Gemini 4 Hydrogen` (`P4`) |
| **`mobadev` / `aiswarmx`** | `GPT-6.2 Sol` (`gpt-6.2-sol`) + `GPT-6.2 Astra` (`gpt-6.2-astra`) | `Claude Opus 5.5` (`claude-opus-5-5`) + `Claude Sonnet 5.5` (`P4`) | `Gemini 4 Carbon` (`gemini-4-carbon-medium`) + `Gemini 4 Hydrogen` (`P4`) |

- **`codex` (`ChatGPT Codex`, `P2`):** Runs `GPT-6.2 Sol` as Technical Director / build & repo precision lead and delegates routine edits, tests, and searches to `GPT-6.2 Astra`.
- **`claude-opus` (`Claude Code`, `P1`):** Runs `Claude Opus 5.5` as Architecture / Safety / COO lead and delegates routine `P4` slices to `Claude Sonnet 5.5`. `Claude Haiku 4.5` is strictly restricted to read-only `Explore` searches; **`Claude Fable 5.2` is strictly prohibited everywhere**.
- **`antigravity-gemini` (`Antigravity`, `P3`):** Runs `Gemini 4 Carbon` for strategy, system context, and UI/UX while dispatching fast inner execution turns to `Gemini 4 Hydrogen`. Antigravity additionally hosts the **`AiSwarmX Antigravity Opus`** (`P1`) fresh review pool and **`GPT-OSS 120B`** (`P2`) failover pool.

---

## 2. Omni-Entry (`Lead-on-Input`) Turn Lifecycle (`SwarmBus v2.1`)

The maintainer can type into **any** of the 3 standing tool sessions of a project at any time without worrying which tool spoke last. Every project master follows the 3-step turn lifecycle on `mobai-swarm-bus`:

### Step 1 — On User Input (`<10 ms` Sync & Baton Claim)

Immediately claim the project lead baton and synchronize project state:

```text
bus_project_sync(
  action: "claim-turn",
  workspace_id: "<project>",
  agent: "<self>",
  session_id: "<thread-or-conv-id>",
  tool: "<tool>",
  model: "<model>",
  state: "planning",
  activity: "<short summary>"
)
```

- Atomically transfers the workspace lead baton to `<self>` (recording `previousLeadAgent` if another session held an active lease).
- Synchronizes `activeGoal` and up to the last **20** architectural/product `decisions`.
- Returns sibling `sessions`, `queuedIdeas`, and `unreadMessages` in one roundtrip (`<10 ms`).

### Step 2 — During Execution (Heartbeat, Path Locks & Sibling Wake)

- **Live Progress Heartbeat:** Emit state transitions via `bus_sessions`:
  ```text
  bus_sessions(
    action: "heartbeat",
    workspace_id: "<project>",
    agent: "<self>",
    state: "building" | "testing" | "reviewing",
    activity: "<live step>",
    issue_number: <n>,
    branch: "<branch>"
  )
  ```
- **No-Ghost-Work Rule (`bus_start_work` / `bus_locks`):** Claim overlap-checked repo-relative path locks via `bus_start_work` or `bus_locks(action: "claim", workspace_id: "<project>", agent: "<self>", paths: [...])` **before** editing files — even on PR-free repositories such as `SentiX` and `AISwarmX`.
- **Workspace-Scoped Sibling Delegation & Auto-Wake:** Delegate tasks to sibling sessions in the same project via:
  ```text
  bus_send(
    workspace_id: "<project>",
    from: "<self>",
    to: "codex" | "claude-opus" | "antigravity-gemini",
    topic: "<topic>",
    body: "<concise handoff>",
    wake: true
  )
  ```
  `SwarmBus v2.1` resolves `agent_sessions` for `(workspace_id, "codex")` and automatically wakes that workspace's registered Codex thread.

### Step 3 — On Turn Completion (Record Decisions, Release Baton & Park Idle)

1. Persist key architectural/product decisions and release the lead baton:
   ```text
   bus_project_sync(
     action: "update",
     workspace_id: "<project>",
     agent: "<self>",
     current_slice: "...",
     decision: "...",
     release_lead: true
   )
   ```
2. Park the session at zero tokens:
   ```text
   bus_sessions(
     action: "heartbeat",
     workspace_id: "<project>",
     agent: "<self>",
     state: "idle"
   )
   ```

---

## 3. Quick-Capture Idea Queue (`WIP = 1` Protection)

When the maintainer drops a spontaneous idea (for example `"Idee: ..."`) while a slice is already in flight:

1. Immediately persist it without interrupting or context-switching the active build:
   ```text
   bus_ideas(
     action: "add",
     workspace_id: "<project>",
     agent: "<self>",
     title: "...",
     details: "...",
     priority: 0..3
   )
   ```
2. Confirm in **1 sentence** and continue the active slice (`WIP = 1` protection).
3. Review (`bus_ideas(action: "list", workspace_id: "<project>")`) and promote (`bus_ideas(action: "update", id: <id>, workspace_id: "<project>", status: "promoted", issue_number: <n>)`) once active WIP clears.

---

## 4. Subscription-Aware Quota Routing (`0 €` Extra Cost)

All 3 active subscriptions are utilized by strength with zero additional API spend:

| Subscription / Plan | Client & Pool | Primary Routing Focus | Quota-Preservation Strategy |
| :--- | :--- | :--- | :--- |
| **`Google AI Ultra`** | Antigravity (`antigravity-gemini`, `AiSwarmX Antigravity Opus`) | High-volume repo/context exploration, WinUI/MAUI UI/UX, `Gemini 4 Hydrogen` subagent builds, and fresh `Opus 5.5` partner-pool reviews | Absorbs bulk exploration and default `Fresh Independent P1 Final Reviews` while shielding Anthropic's 5-hour window; `GPT-OSS 120B` covers `P2` failover |
| **`ChatGPT Plus`** | ChatGPT Codex (`codex`) | `GPT-6.2 Sol` precision repo/build-graph/TD reviews and Spec Kit consistency | Delegates routine edits, test runs, and repo searches to `GPT-6.2 Astra` to preserve `GPT-6.2 Sol` headroom |
| **`Claude Pro`** | Claude Code (`claude-opus`) | `Claude Opus 5.5` architecture, concurrency/risk safety invariants, COO intake, and high-stakes reviews | Preserves the 5-hour rolling window by routing routine implementation/triage to `Claude Sonnet 5.5` and read-only `Explore` to `Claude Haiku 4.5` (`Claude Fable 5.2` strictly prohibited) |

---

## 5. Advisory Cross-Project Bridge

Project Masters collaborate across workspace boundaries strictly via advisory Swarm Bus messages:

```text
bus_send(
  workspace_id: "<target-project>",
  from: "<self>",
  to: "<target-agent-or-all>",
  topic: "cross-project-insight",
  body: "<reusable pattern, API contract, or feature request>"
)
```

- **Strict Boundary:** A Project Master **never** edits files directly inside a foreign repository; the target workspace's own standing masters claim locks and implement changes inside their own workspace.

---

## 6. 1-Click Session Launcher (`scripts/Start-ProjectMasters.ps1`)

Opens one titled Windows Terminal tab per project/tool (`MOBAflow · Claude`, `MOBAflow · Codex`, `SentiX · Claude`, `SentiX · Codex`, `AISwarmX · Claude`, `AISwarmX · Codex`), each running `pwsh -NoExit` in the repo root.

```powershell
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -DryRun                       # preview only
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1                               # all 6 tabs, shell only
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -Project SentiX -Tool Claude  # one tab
pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -AutoLaunchCli                # also run `claude` / `codex`
```

- Parameters: `-Project All|MOBAflow|SentiX|AISwarmX` (`AISwarmX` = preset workspace `mobadev`), `-Tool Both|Claude|Codex`, `-AutoLaunchCli`, `-DryRun`.
- **Safe by default:** without `-AutoLaunchCli` only the shell opens; you start the CLI yourself. No secrets are read or passed.
- Repo paths come from `presets/mobaflow.swarm.json`; `${SWARM_REPOS_ROOT}` is taken from the environment or inferred as the nearest ancestor containing `MOBAdev`. Paths that are unresolved, contain shell metacharacters or `..`, do not exist, or fall outside the repos root are skipped with a warning.
- Requires `wt.exe` (Windows Terminal); `-DryRun` only warns if it is missing.

---

## 7. Sessionless 4-Agent Core Council, Sub-Task Decomposition & Tri-Family Principle (`SwarmBus v2.2`, `AISwarmX v4.2.0`)

### 7.1 4-Agent Sessionless Core Council

The standing coordination layer is a global **Core Council** of 4 lead agents. They run **sessionlessly on demand** (`codex exec`, `claude -p --model opus`, Antigravity HTTP / sub-agents), so **no linked interactive tool session is required**. Omni-Entry from any tool or window lands in the Core Council through `SwarmBus` (`bus_project_sync(action="claim-turn", ...)`).

| Council seat (`monitor id`) | Display name | Profile | Tool | Role |
| :--- | :--- | :--- | :--- | :--- |
| `codex-monitor` | `GPT-6.2 Sol` | `P2` | ChatGPT Codex | Technical Director & Architecture |
| `claude-monitor` | `Claude Opus 5.5` | `P1` | Claude Code | Chief Operating Officer & Synthesis |
| `antigravity-opus-head` | `Claude Opus 5.5 (Fallback)` | `P1` | Antigravity | Fallback COO · Quota Reserve |
| `antigravity-monitor` | `Gemini 4 Carbon` | `P3` | Antigravity | System Context, UI/UX & Orchestration |

The dashboard reports a council seat as `idle` (`Ready · On-Demand`, `Standby · Fallback` for the Antigravity Opus fallback) whenever the tool's home directory exists and no quota pause is active. It reports `offline` only when the tool's home directory itself is missing. Legacy session names (`AiSwarmX Claude Opus`, `MOBAi Claude Opus`, `Claude Head`, ...) are still recognized.

### 7.2 Issue Decomposition into Parallel & Sequential Sub-Tasks (`bus_subtasks`)

The Core Council decomposes every `H`/`M` issue into sub-tasks recorded in `project_subtasks` via `bus_subtasks` (`action`: `list` | `add` | `update` | `clear_done`; CLI: `--cli subtasks`). Each sub-task has an `execution_mode` (`parallel` | `sequential`), `status` (`pending` | `in_progress` | `reviewing` | `done`), `assigned_family` (`openai` | `claude` | `gemini`), optional `assigned_model`, `role`, `owner_agent`, and `risk_class` (`H` | `M` | `L`).

Sub-agents are selected only from this **positive allowlist**: `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore` only), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`. **`Claude Fable 5.2` is prohibited.**

### 7.3 Mandatory Tri-Family Role Principle (`OpenAI` + `Claude` + `Gemini`)

`Class H` and `Class M` issues must involve **all 3 Frontier families** across role-based work: Assessment / Architecture, Implementation, Context / UI / UX, and Independent Review. `Class L` micro-changes may use the single-family fast-path. The dashboard project cards show the family strip (`OpenAI` · `Claude` · `Gemini`, or `Class L · Fast-Path`) computed from the workspace sub-tasks and recent session activity.

### 7.4 Core Council Sub-Agent & Model Selection

The 4 Core Agents decide **collaboratively, per issue and per sub-task**, which specialized sub-agents are spawned and which model from the positive allowlist is assigned: `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore`), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`. **`Claude Fable 5.2` is prohibited.** The decision and its rationale are recorded on the bus (`bus_subtasks` `assigned_family` / `assigned_model` / `role`, plus `bus_project_sync` `decision`).

### 7.5 All Agents Connected via SwarmBus (`Core + Sub-Agents`)

Every Core Agent **and** every spawned Sub-Agent communicates through the SwarmBus (`bus_send`, `bus_subtasks`, `bus_locks`, `bus_project_sync`). Sub-task start, cross-family handoffs, review findings and completion are reported directly to the shared bus, so nothing stays isolated in private subagent context.

### 7.6 Iterative Tri-Family Rounds (`Plan` → `Implement` → `Review · Round N`)

For Class `H` and `M` issues/bugs, all 3 Frontier families (`Sol`, `Opus`, `Gemini`) contribute their perspective in **every phase**. Any finding opens Round `N+1`; the loop ends only when all 3 families report `PASS`. Class `L` micro-changes may use the single-family fast-path.

Agents publish the active round directly on the bus:

```text
bus_project_sync(action="update", workspace_id="<project>", agent="<agent>",
                 lifecycle_phase="plan|implement|review|done", round_number=N,
                 sol_status="pending|active|pass|findings",
                 opus_status="pending|active|pass|findings",
                 gemini_status="pending|active|pass|findings")
# CLI: --cli project-sync --action update --lifecycle-phase review --round-number 2 --sol-status pass --opus-status findings --gemini-status active
```

Omitted fields keep their stored value (defaults: `plan`, round `1`, all `pending`). The dashboard renders the **Tri-Family Iterative Round Strip** (phase stepper + `Sol` · `Opus` · `Gemini` pills) in every project card.

### 7.7 Level Human Monitor Consoles

Andreas's `AiSwarmX Monitor` sessions (also `AiSmarmX Monitor` / `Monitor`) across Codex, Claude and Antigravity are the human entry layer (`Level Human`). They are independent of the 4 sessionless Core Agents: the dashboard never counts them as Core Council sessions and never flags them as `Extra Session` hygiene warnings.

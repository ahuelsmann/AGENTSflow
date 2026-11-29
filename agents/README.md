# Versioned Agents and Rules

This folder stores sanitized, versioned backups of custom agents and rules across **Antigravity** and **Claude Code**. Machine-local paths, session IDs, thread UUIDs, and credentials are intentionally excluded.

## Target installation paths

| Tool | Source in `MOBAdev` | Target directory on machine |
| --- | --- | --- |
| Antigravity custom agents | `agents/antigravity/agents/*.md` | `~/.gemini/config/agents/` |
| Antigravity global rules | `agents/antigravity/rules/*.md` | `~/.gemini/config/rules/` |
| Claude Code custom agents | `agents/claude/agents/*.md` | `~/.claude/agents/` |

When copying `agents/antigravity/agents/head-of-ai-strategy.md` or `agents/antigravity/rules/mobaflow-agent-network.md` to a local machine, replace `<repo-root>/MOBAflow` with your local `MOBAflow` checkout path if desired.

For **`Claude Monitor` (`COO`) Kanban `Ready` intake** (maintainer `Planned` → `Ready` + manual ping in the standing local `Claude Monitor` session), see the kickoff playbook and prompt template in [`docs/claude-ready-intake-task.md`](../docs/claude-ready-intake-task.md).

For the **3×3 Omni-Entry Virtual Project Master Protocol (`SwarmBus v2.1`, Issue #68)** — covering standing `codex` / `claude-opus` / `antigravity-gemini` masters per workspace (`mobaflow`, `sentix`, `mobadev` / `aiswarmx`), `Lead-on-Input` turn lifecycle (`bus_project_sync`, `bus_sessions`, `bus_start_work` / `bus_locks` No-Ghost-Work rule, workspace-scoped `bus_send(..., wake: true)`), `WIP = 1` quick-capture (`bus_ideas`), subscription-aware quota routing (`ChatGPT Plus` · `Claude Pro` · `Google AI Ultra`), and the advisory cross-project bridge (`cross-project-insight`) — see [`docs/omni-entry-virtual-masters.md`](../docs/omni-entry-virtual-masters.md).

## Antigravity frontmatter rule

Do **not** add a raw `model: <model-id>` field (such as `gemini-pro-orchestrator-neon`) to the YAML frontmatter of `.md` files in `~/.gemini/config/agents/`. The Antigravity loader silently ignores agent files with explicit model IDs in frontmatter. Instead, select the model in the Antigravity UI picker or via CLI flag (`agy --agent <name> --model <model-id>`).

## Verify Antigravity discovery

Run on Windows PowerShell:

```powershell
& "$env:LOCALAPPDATA\agy\bin\agy.exe" agents
```

Expected output lists `head-of-ai-strategy`, `head-of-mobanews`, and `head-of-ui-ux`.

## Core Council, sub-tasks and tri-family governance (`AiSwarmX v4.2.0`)

The standing agents form a **4-Agent Sessionless Core Council** (`GPT-6.2 Sol`, `Claude Opus 5.5` [Claude Code], `Claude Opus 5.5` [Antigravity Fallback], `Gemini 4 Carbon`). They are invoked on demand, so no linked tool sessions are required and Omni-Entry from any tool lands in the Council through `SwarmBus`.

- Issues are decomposed into parallel and sequential sub-tasks with `bus_subtasks` (`list` | `add` | `update` | `clear_done`) using only the positive-allowlist sub-agents: `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (`Explore`), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B` (`Fable 5.2` is prohibited).
- Class `H` and `M` issues must cover all 3 Frontier families (`OpenAI` + `Claude` + `Gemini`); Class `L` may use the single-family fast-path.

- **Sub-agent & model selection:** the 4 Core Agents decide collaboratively per issue and per sub-task which specialized sub-agents are spawned and which allowlisted model is assigned (`GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore`), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`; `Claude Fable 5.2` prohibited).
- **Everything on the bus (`Core + Sub-Agents`):** every Core Agent and every spawned Sub-Agent communicates via SwarmBus (`bus_send`, `bus_subtasks`, `bus_locks`, `bus_project_sync`) and reports sub-task start, cross-family handoffs, review findings and completion to the shared bus; nothing stays in private subagent context.
- **Iterative Tri-Family rounds (`Plan` -> `Implement` -> `Review · Round N`):** for Class `H`/`M` issues and bugs `Sol`, `Opus` and `Gemini` contribute in every phase; iterate Round `N+1` on any finding until all 3 report `PASS` (publish with `bus_project_sync` `lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`). Class `L` may use the single-family fast-path.
- **`Level Human` Monitor consoles:** Andreas's `AiSwarmX Monitor` sessions in Codex, Claude and Antigravity are the human entry layer, independent of the 4 sessionless Core Agents.

See [Omni-Entry protocol](../docs/omni-entry-virtual-masters.md) for the full rules.

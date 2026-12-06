# Versioned Agents and Rules

This folder stores sanitized, versioned backups of custom agents and rules across **Antigravity** and **Claude Code**. Machine-local paths, session IDs, thread UUIDs, and credentials are intentionally excluded.

## Software-product specialists

The [Tri-Family Specialist Role Matrix](roles/README.md) defines the eleven software-product roles, their primary leads, and the two challenger/verifier assignments per role. It also indexes the Antigravity and Claude Code role cards and describes how to dispatch the same role in Codex.

For each relevant role on Class `H`/`M` work and on release, OSS, security or legal gates, invoke OpenAI GPT-6.2 Sol, Anthropic Claude Opus 5.5 and Google Gemini 4 Carbon on demand. These assignments use the existing Core Agents and require zero extra standing sessions.

## Target installation paths

| Tool | Source in `AGENTSflow` | Target directory on machine |
| --- | --- | --- |
| Antigravity custom agents | `agents/antigravity/agents/*.md` | `~/.gemini/config/agents/` |
| Antigravity global rules | `agents/antigravity/rules/*.md` | `~/.gemini/config/rules/` |
| Claude Code custom agents | `agents/claude/agents/*.md` | `~/.claude/agents/` |

When copying `agents/antigravity/agents/head-of-ai-strategy.md` or `agents/antigravity/rules/agentsflow-agent-network.md` to a local machine, replace `<repo-root>` with your local checkout root if desired.

Kanban `Ready` intake: the maintainer moves an issue from `Planned` to `Ready` on the project board and addresses the Core Agents from any tool (`Level Human` monitor or plain Omni-Entry); `Claude Opus 5.5` (`COO`) claims the turn via `SwarmBus`. See the [delivery workflow](../docs/delivery-workflow.md).

For the **Omni-Entry Protocol (`SwarmBus v2.2`)** — covering the 4 Sessionless Core Agents and Dynamic Sub-Agents across all configured workspaces (`swarm.config.json`), the `Lead-on-Input` turn lifecycle (`bus_project_sync`, `bus_sessions`, `bus_start_work` / `bus_locks` No-Ghost-Work rule, workspace-scoped `bus_send(..., wake: true)`), `WIP = 1` quick-capture (`bus_ideas`), subscription-aware quota routing (`ChatGPT Plus` · `Claude Pro` · `Google AI Ultra`), and the advisory cross-project bridge (`cross-project-insight`) — see [`docs/omni-entry-virtual-masters.md`](../docs/omni-entry-virtual-masters.md).

## Antigravity frontmatter rule

Do **not** add a raw `model: <model-id>` field (such as `gemini-pro-orchestrator-neon`) to the YAML frontmatter of `.md` files in `~/.gemini/config/agents/`. The Antigravity loader silently ignores agent files with explicit model IDs in frontmatter. Instead, select the model in the Antigravity UI picker or via CLI flag (`agy --agent <name> --model <model-id>`).

## Verify Antigravity discovery

Run on Windows PowerShell:

```powershell
& "$env:LOCALAPPDATA\agy\bin\agy.exe" agents
```

Expected output lists the Antigravity entries in the [role card index](roles/README.md#on-demand-role-cards).

## Hierarchy, sub-tasks and Tri-Family governance (`AGENTSflow v4.2.0`, `SwarmBus v2.2`)

The system has **4 Sessionless Core Agents** (`GPT-6.2 Sol`, `Claude Opus 5.5` [Claude Code], `Claude Opus 5.5 (Fallback)` [Antigravity Reserve], `Gemini 4 Carbon`). They are invoked on demand, so no standing GUI/CLI tool sessions are required and Omni-Entry from any tool lands in them through `SwarmBus`.

- Issues are decomposed into parallel and sequential sub-tasks with `bus_subtasks` (`list` | `add` | `update` | `clear_done`) using only the positive-allowlist sub-agents: `GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (`Explore`), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B` (`Fable 5.2` is prohibited).
- **Dynamic Sub-Agents & model selection:** the 4 Core Agents decide collaboratively per issue and per sub-task which specialized sub-agents are spawned and which allowlisted model is assigned (`GPT-6.2 Sol`, `GPT-6.2 Astra`, `Claude Opus 5.5`, `Claude Sonnet 5.5`, `Claude Haiku 4.5` (read-only `Explore`), `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`; `Claude Fable 5.2` prohibited).
- **Everything on the bus (`Core + Sub-Agents`):** every Core Agent and every spawned Sub-Agent communicates via SwarmBus (`bus_send`, `bus_subtasks`, `bus_locks`, `bus_project_sync`) and reports sub-task start, cross-family handoffs, review findings and completion to the shared bus; nothing stays in private subagent context.
- **Iterative Tri-Family rounds (`Plan` -> `Implement` -> `Review · Round N` -> `Audit`):** for Class `H`/`M` issues and bugs `Sol`, `Opus` and `Gemini` contribute in every phase; iterate Round `N+1` on any finding until all 3 report `PASS` (publish with `bus_project_sync` `lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`). Class `L` micro-changes outside release, OSS, security and legal gates may use the single-family fast-path. Trigger a cold-eye `system-auditor` `Audit` (`skills/swarm-system-audit/SKILL.md`) on multi-slice closure/releases, global contract/config/workspace/enum additions, and every `<= 8` merged commits on `main` (`last_audit_sha`).
- **`Level Human` monitors:** optional `AGENTSflow Monitor` sessions in Codex, Claude Code and Antigravity are the human input layer only, independent of the 4 Core Agents and excluded from agent cards and session-hygiene warnings.

See [Omni-Entry protocol](../docs/omni-entry-virtual-masters.md) for the full rules.

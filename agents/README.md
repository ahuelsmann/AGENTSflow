# Versioned Agents and Rules

This folder stores sanitized, versioned backups of custom agents and rules across **Antigravity** and **Claude Code**. Machine-local paths, session IDs, thread UUIDs, and credentials are intentionally excluded.

## Smart `4+4` Multi-Model Role Architecture (`4 Core + 4 On-Demand`)

> **Core Invariant:** No single role may ever depend on only one AI model. Every role specifies **at least 2 eligible frontier/worker model families** across Google Gemini, Anthropic Claude, and OpenAI GPT/Codex.

The [Smart 4+4 Multi-Model Role Matrix](roles/README.md) defines:

- **4 Daily Core Roles:** `orchestrator`, `slice-builder`, `cross-family-reviewer`, `system-auditor`
- **7 On-Demand Gate Specialists:** `security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`, plus permanent Game-Design specialists `game-art-director`, `game-mechanics-designer`, `graphics-performance-engineer`

Before every `Class M`/`H` commit and at release, OSS, security, or legal gates, dispatch `cross-family-reviewer` from a foreign model family relative to `slice-builder` (the writer's family never gives the final verdict on its own work).

## Target installation paths

| Tool | Source in `AGENTSflow` | Target directory on machine |
| --- | --- | --- |
| Antigravity custom agents | `agents/antigravity/agents/*.md` | `~/.gemini/config/agents/` |
| Antigravity global rules | `agents/antigravity/rules/*.md` | `~/.gemini/config/rules/` |
| Claude Code custom agents | `agents/claude/agents/*.md` | `~/.claude/agents/` |

When copying `agents/antigravity/rules/agentsflow-agent-network.md` to a local machine, replace `<repo-root>` with your local checkout root if desired.

For the **Omni-Entry Protocol (`SwarmBus v2.2`)** — covering sessionless multi-model dispatch across all configured workspaces (`swarm.config.json`), the `Lead-on-Input` turn lifecycle (`bus_project_sync`, `bus_sessions`, `bus_start_work` / `bus_locks` No-Ghost-Work rule, `bus_finish_work`, workspace-scoped `bus_send(..., wake: true)`), `WIP = 1` quick-capture (`bus_ideas`), subscription-aware quota routing (`ChatGPT Plus` · `Claude Pro` · `Google AI Ultra`), and the advisory cross-project bridge (`cross-project-insight`) — see [`docs/omni-entry-virtual-masters.md`](../docs/omni-entry-virtual-masters.md) and [`docs/delivery-workflow.md`](../docs/delivery-workflow.md).

## Frontmatter & Model Selection Rule

Do **not** add a raw `model: <model-id>` field (such as `gemini-pro-orchestrator-neon`) to the YAML frontmatter of `.md` files in `~/.gemini/config/agents/` or lock a role card to a single `model:`. The Antigravity loader silently ignores agent files with explicit model IDs in frontmatter, and single-model frontmatter violates the multi-model invariant. Instead, declare `tier` (`core` or `on-demand`) and `eligibleModels` (`>= 2` model families) and select the active model in the UI picker or CLI flag (`agy --agent <name> --model <model-id>`).

## Verify Antigravity discovery

Run on Windows PowerShell:

```powershell
& "$env:LOCALAPPDATA\agy\bin\agy.exe" agents
```

Expected output lists the 11 Antigravity entries in the [role card index](roles/README.md#role-cards-antigravity--claude-code).

## Hierarchy, sub-tasks and Cross-Family governance (`SwarmBus v2.2`)

- **Level Human monitors:** optional `AGENTSflow Monitor` sessions in Codex, Claude Code, and Antigravity are the human input layer only, independent of sessionless execution and excluded from agent cards and session-hygiene warnings.
- **Sessionless multi-model roles (`4 Core + 7 On-Demand`):** roles are invoked on demand from the 8-model allowlist (`GPT-6.2 Sol`, `GPT-6.3 Astra`, `Claude Opus 5.6`, `Claude Sonnet 5.6`, `Claude Haiku 4.5` (read-only `Explore`), `Gemini 4 Neon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`; `Claude Fable 5.2` prohibited; `Gemini 4 Hydrogen` never gives a final sign-off).
- **Everything on the bus:** every role and spawned sub-agent communicates via `SwarmBus` (`bus_send`, `bus_subtasks`, `bus_locks`, `bus_start_work`, `bus_finish_work`, `bus_review_claim`, `bus_project_sync`).
- **Iterative rounds (`Plan` -> `Implement` -> `Review · Round N` -> `Audit`):** for `Class H`/`M` and Release/OSS/Security/Legal gates, iterate Round `N+1` on any finding until all **eligible non-writing Frontier Families** (`GPT-6.2 Sol`, `Claude Opus 5.6`, `Gemini 4 Neon` outside writer families) report `PASS` (or hit the Max-Round-Breaker; writing families contribute implementation/test seat evidence and never self-approve). Trigger cold-eye `system-auditor` `Audit` (`skills/swarm-system-audit/SKILL.md`, full 3-family `PASS`) on multi-slice closure/releases, global contract/config/workspace additions, and every `<= 8` merged commits on `main`.

See [Omni-Entry protocol](../docs/omni-entry-virtual-masters.md) for the full rules.

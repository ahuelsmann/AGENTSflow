# Allowed AI Models (`AGENTSflow`)

**Status:** Binding allowlist across **ChatGPT Codex**, **Claude Code**, and **Antigravity** (the 4 Sessionless Core Agents and all spawned Dynamic Sub-Agents, as well as new projects adopting this governance). Budget: existing flat-rate subscriptions only (**ChatGPT Pro 100**, **Claude Max / Ultra**, **Google AI Ultra**), `0 €` extra API spend.

Only the **8 approved AI models** listed in this catalog may be selected or dispatched (in addition to Codex's internal `codex-auto-review` Guardian model). Unlisted or superseded models require explicit maintainer approval and an update to this document before use.

---

## Approved Models

| Model | Identifier / Alias | Family | Profile | Permitted Tools | Primary Responsibility |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`GPT-6.2 Sol`** | `gpt-6.2-sol` | OpenAI (`X`) | `P2` | ChatGPT Codex (`codex exec`) | Technical Director & CPM, repo/build-graph/Spec-Kit precision, complex `X`-family implementation & cross-family reviews |
| **`GPT-6.3 Astra`** | `gpt-6.3-astra` | OpenAI (`X`) | `P2` / `P4` Workhorse | ChatGPT Codex | Fast, quota-efficient routine code, test, and repo-search sub-agents preserving `GPT-6.2 Sol` quota *(plus Codex's internal `codex-auto-review` Guardian model)* |
| **`Opus 5.5`** | `claude-opus-5-5` / `Claude Opus 5.5` | Anthropic (`C`) | `P1` | Claude Code (`claude -p`), Antigravity (Fallback) | COO / Fallback COO, deep architecture, concurrency/safety invariants; Antigravity `Opus 5.5` (Google AI plan) handles Fresh Independent `P1` Final Reviews by default when quota is available to shield the Claude Code quota (Anthropic plan), failing back to Claude Code when Antigravity partner quota hits `0%` |
| **`Sonnet 5.5`** | `claude-sonnet-5-5` / `Claude Sonnet 5.5` | Anthropic (`C`) | `P4` | Claude Code, Antigravity | Fast routine code/test/doc slices and triage |
| **`Claude Haiku 4.5`** | `claude-haiku-4-5` | Anthropic (`C`) | `P4` Read-Only Explore | Claude Code | **Strictly read-only repository search & `Explore` triage only — never permitted for code edits or reviews** |
| **`Gemini 4 Neon`** | `gemini-4-neon` / `Gemini 4 Neon` *(alias: `Orchestrator (Neon)` / `gemini-pro-orchestrator-neon` / `Gemini 4 Carbon` / `gemini-4-carbon-medium`)* | Google (`G`) | `P3` | Antigravity | Active Frontier Gemini model (`orchestrator`, `cross-family-reviewer`, `system-auditor`, On-Demand specialists); primary `P3` Frontier Orchestrator model (**NOT forbidden**; legacy `Gemini 4 Carbon` identifiers remain accepted as aliases in telemetry & dashboard catalogs) |
| **`Gemini 4 Hydrogen`** | `gemini-4-hydrogen-xhigh` | Google (`G`) | `P4` | Antigravity | Active fast-delivery `slice-builder` model for inner execution turns, bounded inspections, and routine worker tasks *(never gives final sign-off on `Class M`/`H` gates)* |
| **`GPT-OSS 120B`** | `gpt-oss-120b` | Open-weight (`X`-family failover) | `P2` (Failover) | Antigravity | Cross-family `P2` failover verification and worker tasks inside Antigravity during ChatGPT Codex quota pauses |

---

## Core Agent Mapping (sessionless, on demand)

| Core Agent | Tool | Profile | Default / Permitted Model(s) |
| :--- | :--- | :--- | :--- |
| `GPT-6.2 Sol` | ChatGPT Codex (`codex exec`) | `P2` | `GPT-6.2 Sol` *(spawns `GPT-6.2 Sol` / `GPT-6.3 Astra` sub-agents)* |
| `Claude Opus 5.5` | Claude Code (`claude -p`) | `P1` | `Opus 5.5` *(lean COO intake & steering on Anthropic plan; spawns `Opus 5.5` / `Sonnet 5.5`, plus `Claude Haiku 4.5` for read-only `Explore`)* |
| `Claude Opus 5.5 (Fallback)` | Antigravity (Reserve) | `P1` | `Opus 5.5` *(fresh `P1` final review & fallback COO pool on Google AI plan; spawns `Opus 5.5` / `Sonnet 5.5`)* |
| `Gemini 4 Neon` | Antigravity | `P3` | `Gemini 4 Neon` *(execution turns via `Gemini 4 Hydrogen`; failover pool within allowed list incl. `GPT-OSS 120B`)* |

> **Bidirectional `Opus 5.5` Failover:** When Antigravity's third-party partner quota (`Opus 5.5` / `Sonnet 5.5` / `GPT-OSS 120B`) reaches `0%`, `Fresh Independent P1 Final Reviews` route cleanly via a fresh `Opus 5.5` sub-agent in Claude Code (separate Anthropic plan), and vice versa during Anthropic quota pauses.

---

## Quota-Aware Balanced Utilization Policy (Mandatory)

In **all** orchestration, implementation, review, and audit decisions across every repository, the swarm MUST actively respect the individual usage limits of all three flat-rate plans (**OpenAI `ChatGPT Pro 100`**, **Anthropic `Claude Max / Ultra`**, **Google `Google AI Ultra`**) so the three ~100 € monthly subscriptions are utilized **meaningfully and evenly over each month**:

1. **Balanced Tri-Family Load:** Distribute parallel delivery slices, spikes, and reviews across all three families rather than burning through one subscription while leaving the other two under-utilized.
2. **Smart Model Tiering:** Use quota-efficient `P4` workhorses (`Gemini 4 Hydrogen`, `Sonnet 5.5`, `GPT-6.3 Astra`) for routine implementation, test writing, and bounded edits, reserving frontier `P1`–`P3` models (`Opus 5.5`, `GPT-6.2 Sol`, `Gemini 4 Neon`) for orchestration, complex architecture, and independent cross-family reviews.
3. **Proactive Limit Respect:** Check remaining quota posture before launching large parallel waves and shift eligible work to the family with the healthiest remaining monthly headroom — always preserving mandatory cross-family review independence and `0 €` extra API spend.

---

## Prohibited Model & Permitted Aliases

- **ONLY `Claude Fable 5.2` is strictly prohibited everywhere:** Never use `Claude Fable 5.2` (`claude-fable-5-2`) anywhere. `Opus 5.5` is the maximum permitted Claude tier (`P1`), `Sonnet 5.5` covers `P4`, and `Claude Haiku 4.5` is restricted solely to Claude Code read-only `Explore` searches.
- **`Gemini 4 Neon` (`P3`, Primary Frontier Gemini Model) — Active (NOT forbidden):** `Gemini 4 Neon` (`Orchestrator (Neon)`, `gemini-4-neon`, `gemini-pro-orchestrator-neon`) is the **primary active** `P3` Frontier Gemini model. Existing `Gemini 4 Carbon` (`gemini-4-carbon-medium`) identifiers remain accepted as aliases in telemetry and dashboard catalogs (`SubAgentModelCatalog`, `ActiveAgentsStrip`, `FlowDeckModelAllowlist`).
- **Superseded Legacy Identifiers:** Legacy models outside the 8-model table above (e.g., `Gemini 4 Argon`, `GPT-6 Astra`, `GPT-6.1 Sol`) are superseded (`Gemini 4 Argon` -> `Gemini 4 Neon`; `GPT-6 Astra` / `GPT-6.1 Sol` -> `GPT-6.3 Astra` / `GPT-6.2 Sol`) and are not selected for new sessions, sub-agents, or reviews unless explicitly added to this allowlist by the maintainer.

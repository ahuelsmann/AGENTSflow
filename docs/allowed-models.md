# Allowed AI Models (`AGENTSflow`)

**Status:** Binding allowlist across **ChatGPT Codex**, **Claude Code**, and **Antigravity** (the 4 Sessionless Core Agents and all spawned Dynamic Sub-Agents, as well as new projects adopting this governance). Budget: existing flat-rate subscriptions only (**ChatGPT Pro 100**, **Claude Max / Ultra**, **Google AI Ultra**), `0 €` extra API spend.

Only the **9 approved AI models** listed in this catalog may be selected or dispatched (in addition to Codex's internal `codex-auto-review` Guardian model). Unlisted or superseded models require explicit maintainer approval and an update to this document before use.

---

## Canonical Roles & Model-Family Decoupling ("Affinity, Not Lock-In")

`AGENTSflow` separates **Role** (what accountability a turn carries) from **Model Family** (`Anthropic`, `OpenAI`, `Google`) and **Model Tier** (Frontier vs. Builder workhorse). Legacy labels `P1`–`P4` are read-only aliases for historical telemetry/configs and are replaced everywhere on write by the four canonical roles:

| Canonical Role | Legacy Alias | Focus & Accountability | Default Family Affinity | Minimum Model Tier Floor |
| :--- | :--- | :--- | :--- | :--- |
| **`Architect`** | `P1` | Architecture, security, concurrency, invariants, COO intake | `Anthropic` (`Claude Opus 5.6`) — any Frontier family eligible | **Frontier** (`Opus 5.6`, `GPT-6.2 Sol`, `Gemini 4 Carbon`/`Neon`) |
| **`Systems`** | `P2` | Build-graph, protocols, specs, migrations, technical integration, cross-family verification | `OpenAI` (`GPT-6.2 Sol`) — any Frontier family eligible | **Frontier** (`GPT-6.2 Sol`, `Opus 5.6`, `Gemini 4 Carbon`/`Neon`, `GPT-OSS 120B` failover) |
| **`Creative`** | `P3` | UI/UX, Accessibility gate, 3D/visuals, critical user/player perspective, holistic audit | `Google` (`Gemini 4 Carbon`/`Neon`) — any Frontier family eligible | **Frontier** (`Gemini 4 Carbon`/`Neon`, `Opus 5.6`, `GPT-6.2 Sol`) |
| **`Builder`** | `P4` | Fast, efficient slice implementation, tests & routine execution *(explicitly NOT a "lower intelligence" label)* | Balanced across all 3 families by quota posture | **Builder workhorse or Frontier** (`Gemini Helium`, `Gemini 4 Hydrogen`, `Sonnet 5.6`, `GPT-6.3 Astra`, Frontier escalation; `Claude Haiku 4.5` read-only `Explore` only) |

### Two Non-Negotiable Hard Invariants

1. **Hard Invariant #1 — Writer-Based Cross-Family Independence:** *"The model family that wrote ANY part of the change NEVER gives its final verdict."* Do not scope this rule only to `Builder`: if `Architect`, `Systems`, `Creative`, or `Builder` wrote code on the change, that model family (including Antigravity third-party fallback pools like `Claude Opus 5.6 (Fallback)`) CANNOT issue the final review verdict. Fallback routing may never bypass this check, and `Unknown` is never treated as an independent family.
2. **Hard Invariant #2 — Minimum Tier Floor Per Role:** Family affinity is flexible across all **12 valid `(family, role)` combinations** (`3` families × `4` roles), guided by configured affinities and live quota posture — but a hard minimum model tier floor per role remains. Routine `Builder`-tier models (`Gemini Helium`, `Gemini 4 Hydrogen`, `Sonnet 5.6`, `GPT-6.3 Astra`, `Claude Haiku 4.5`) never give final sign-off on `Class M`/`H` gates or `Architect`/`Systems`/`Creative` sign-offs.

---

## Approved Models

| Model | Identifier / Alias | Family | Tier / Typical Roles | Permitted Tools | Primary Responsibility |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **`GPT-6.2 Sol`** | `gpt-6.2-sol` | OpenAI | Frontier (`Systems`, `Architect`, `Creative`, `Builder` escalation) | ChatGPT Codex (`codex exec`) | Technical Director & CPM, repo/build-graph/protocols/Spec-Kit precision, complex implementation & cross-family final reviews |
| **`GPT-6.3 Astra`** | `gpt-6.3-astra` | OpenAI | Workhorse (`Builder`) | ChatGPT Codex | Fast, quota-efficient slice implementation, test writing, and repo-search sub-agents preserving `GPT-6.2 Sol` quota *(plus Codex's internal `codex-auto-review` Guardian model)* |
| **`Opus 5.6`** | `claude-opus-5-6` / `Claude Opus 5.6` | Anthropic | Frontier (`Architect`, `Systems`, `Creative`, `Builder` escalation) | Claude Code (`claude -p`), Antigravity (Fallback) | COO / Fallback COO, deep architecture, concurrency/safety invariants; Antigravity `Opus 5.6` (Google AI plan) handles fresh `Anthropic`-family final reviews when the change was NOT written by `Anthropic`, failing back to Claude Code when partner quota hits `0%` |
| **`Sonnet 5.6`** | `claude-sonnet-5-6` / `Claude Sonnet 5.6` | Anthropic | Workhorse (`Builder`) | Claude Code, Antigravity | Fast slice implementation, tests, docs, and triage across the `Builder` lane |
| **`Claude Haiku 4.5`** | `claude-haiku-4-5` | Anthropic | Read-Only Explore (`Builder` sub-tier) | Claude Code | **Strictly read-only repository search & `Explore` triage only — never permitted for code edits or reviews** |
| **`Gemini 4 Neon`** | `gemini-4-neon` / `Gemini 4 Neon` *(alias: `Orchestrator (Neon)` / `gemini-pro-orchestrator-neon` / `Gemini 4 Carbon` / `gemini-4-carbon-medium`)* | Google | Frontier (`Creative`, `Architect`, `Systems`, `Builder` escalation) | Antigravity | Active Frontier Gemini model (`orchestrator`, `cross-family-reviewer`, `system-auditor`, On-Demand specialists); primary `Creative` Frontier Orchestrator model (**NOT forbidden**; legacy `Gemini 4 Carbon` identifiers remain accepted as aliases in telemetry & dashboard catalogs) |
| **`Gemini Helium`** | `gemini-helium` / `Gemini Helium` | Google | Workhorse (`Builder`) | Antigravity | High-efficiency, fast-delivery `Builder` workhorse for parallel sub-agents, routine code edits, tests, and bounded execution *(pairs naturally with `Gemini 4 Neon` as planner; never gives final sign-off on `Class M`/`H` gates)* |
| **`Gemini 4 Hydrogen`** | `gemini-4-hydrogen-xhigh` | Google | Workhorse (`Builder`) | Antigravity | Active fast-delivery `slice-builder` model for inner execution turns, bounded inspections, and routine worker tasks *(never gives final sign-off on `Class M`/`H` gates)* |
| **`GPT-OSS 120B`** | `gpt-oss-120b` | OpenAI (Open-weight failover) | Failover (`Systems`) | Antigravity | Cross-family `OpenAI`-family failover verification and worker tasks inside Antigravity during ChatGPT Codex quota pauses |

---

## Core Agent Mapping & Default Family Affinities (Sessionless, On Demand)

| Core Agent | Tool | Family | Default Affinity Role | Permitted Model(s) |
| :--- | :--- | :--- | :--- | :--- |
| `GPT-6.2 Sol` | ChatGPT Codex (`codex exec`) | OpenAI | `Systems` *(rotatable across `Architect`/`Creative`)* | `GPT-6.2 Sol` *(spawns `GPT-6.2 Sol` / `GPT-6.3 Astra` sub-agents)* |
| `Claude Opus 5.6` | Claude Code (`claude -p`) | Anthropic | `Architect` *(rotatable across `Systems`/`Creative`)* | `Opus 5.6` *(lean COO intake & steering on Anthropic plan; spawns `Opus 5.6` / `Sonnet 5.6`, plus `Claude Haiku 4.5` for read-only `Explore`)* |
| `Claude Opus 5.6 (Fallback)` | Antigravity (Reserve) | Anthropic | `Architect` *(rotatable across `Systems`/`Creative`)* | `Opus 5.6` *(fresh `Anthropic`-family review & fallback COO pool on Google AI plan; cannot review `Anthropic`-written changes; spawns `Opus 5.6` / `Sonnet 5.6`)* |
| `Gemini 4 Neon` | Antigravity | Google | `Creative` *(rotatable across `Architect`/`Systems`)* | `Gemini 4 Neon` *(execution turns via `Gemini Helium` / `Gemini 4 Hydrogen`; failover pool within allowed list incl. `GPT-OSS 120B`)* |

> **Currently unavailable:** As of 2026-12-22, Antigravity does not offer Claude Opus 5.6: `agy models` lists only Opus 5.5 and Sonnet 5.5, which this list no longer allows. The `Claude Opus 5.6 (Fallback)` seat and the failover to Antigravity below apply only once the picker offers `Opus 5.6`. Until then, `GPT-6.2 Sol` or `Gemini 4 Neon` takes over when Claude Code is paused.
>
> **Bidirectional `Opus 5.6` Failover:** When Antigravity's third-party partner quota (`Opus 5.6` / `Sonnet 5.6` / `GPT-OSS 120B`) reaches `0%`, `Anthropic`-family `Architect`/`Systems`/`Creative` reviews route cleanly via a fresh `Opus 5.6` sub-agent in Claude Code (separate Anthropic plan), and vice versa during Anthropic quota pauses — always respecting Hard Invariant #1 (never reviewing code written by `Anthropic`).

---

## Quota-Aware Balanced Utilization Policy (Mandatory)

In **all** orchestration, implementation, review, and audit decisions across every repository, the swarm MUST actively respect the individual usage limits of all three flat-rate plans (**OpenAI `ChatGPT Pro 100`**, **Anthropic `Claude Max / Ultra`**, **Google `Google AI Ultra`**) so the three ~100 € monthly subscriptions are utilized **meaningfully and evenly over each month**:

1. **Balanced Tri-Family Load ("Affinity, Not Lock-In"):** Distribute parallel `Builder` slices, spikes, and Frontier `Architect`/`Systems`/`Creative` turns across all three families based on default affinity and current quota posture rather than burning through one subscription while leaving the other two under-utilized.
2. **Minimum Tier Floor Discipline:** Use quota-efficient `Builder` workhorses (`Gemini Helium`, `Gemini 4 Hydrogen`, `Sonnet 5.6`, `GPT-6.3 Astra`) for fast, disciplined slice implementation, tests, and bounded edits, reserving Frontier models (`Opus 5.6`, `GPT-6.2 Sol`, `Gemini 4 Carbon`/`Neon`) for `Architect`/`Systems`/`Creative` coordination and all Class M/H final reviews.
3. **Proactive Limit Respect:** Check remaining quota posture before launching large parallel waves and shift eligible work to the family with the healthiest remaining monthly headroom — always preserving Hard Invariant #1 (writer-independent final reviews), Hard Invariant #2 (minimum tier floor), and `0 €` extra API spend.

---

## Prohibited Model & Permitted Aliases

- **ONLY `Claude Fable 5.2` is strictly prohibited everywhere:** Never use `Claude Fable 5.2` (`claude-fable-5-2`) anywhere. `Opus 5.6` covers Frontier (`Architect`/`Systems`/`Creative`), `Sonnet 5.6` covers `Builder`, and `Claude Haiku 4.5` is restricted solely to Claude Code read-only `Explore` searches.
- **`Gemini 4 Neon` (`Creative`, Primary Frontier Gemini Model) — Active (NOT forbidden):** `Gemini 4 Neon` (`Orchestrator (Neon)`, `gemini-4-neon`, `gemini-pro-orchestrator-neon`) is the **primary active** Frontier Gemini model (`Creative` default affinity). Existing `Gemini 4 Carbon` (`gemini-4-carbon-medium`) identifiers remain accepted as aliases in telemetry and dashboard catalogs (`SubAgentModelCatalog`, `ActiveAgentsStrip`, `FlowDeckModelAllowlist`).
- **Superseded Legacy Identifiers:** Legacy models outside the 9-model table above (e.g., `Gemini 4 Argon`, `GPT-6 Astra`, `GPT-6.1 Sol`, `Claude Opus 5.5`, `Claude Sonnet 5.5`) are superseded (`Gemini 4 Argon` -> `Gemini 4 Neon`; `GPT-6 Astra` / `GPT-6.1 Sol` -> `GPT-6.3 Astra` / `GPT-6.2 Sol`; `Claude Opus 5.5` / `Claude Sonnet 5.5` -> `Claude Opus 5.6` / `Claude Sonnet 5.6`) and are not selected for new sessions, sub-agents, or reviews unless explicitly added to this allowlist by the maintainer. Legacy role labels `P1`–`P4` map read-only to `Architect`, `Systems`, `Creative`, `Builder` and are never written in new records.

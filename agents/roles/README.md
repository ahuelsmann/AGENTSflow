# Smart 4+4 Multi-Model Role Matrix

`AGENTSflow` replaces legacy single-model corporate role sprawl with **8 multi-model roles** (`4 Daily Core + 4 On-Demand Gate Specialists`).

> **Core Multi-Model Invariant:** No single role may ever depend on only one AI model. Every role defines **at least 2 eligible frontier/worker model families** (Google Gemini, Anthropic Claude, OpenAI GPT/Codex) for independent cross-family reviews, second opinions, rotation, and quota failover.

## Mandatory Coverage & Cross-Family Rules

- **Cross-Family Review Before Every `Class M`/`H` Commit & Unanimous 3-Family Gate:** A `slice-builder` never self-approves its own work. Before every `Class M`/`H` commit, run a read-only `cross-family-reviewer` check from a **foreign model family** on the proposed working diff (reported via `bus_send`), and for final `Class H`/`M` and Release/OSS/Security/Legal gates require **unanimous `PASS` from all three Frontier Families** (`GPT-6.2 Sol`, `Claude Opus 5.5`, `Gemini 4 Carbon`). On committed task-branch revisions, claim `(pr_number = issue #, head_sha = 40-char SHA, role)` via `bus_review_claim`. Any finding opens `Review · Round N+1` up to the Max-Round-Breaker (`3` rounds or `2` failed fix attempts on the same finding; [ADR-0002](../../docs/adr/0002-pr-free-worktree-slices-and-round-breaker.md)).
- **Core vs. On-Demand Discipline:** Daily feature work uses only the **4 Core Roles** (`orchestrator`, `slice-builder`, `cross-family-reviewer`, `system-auditor`). The **4 On-Demand Gate Specialists** (`security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`) are invoked ONLY when a slice or release touches a real Release, OSS, Security, Legal, major UI/UX, or Docs gate.
- **System Audit Triggers (`Plan -> Implement -> Review -> Audit`):** Dispatch `system-auditor` via [`swarm-system-audit`](../../skills/swarm-system-audit/SKILL.md) on (1) multi-slice issue closure & release cuts, (2) global contract/config/workspace/enum additions, and (3) every `<= 8` merged commits on `main`.
- **Single-Holder Claims & Bus Recording:** Record role, model, family, revision, and `PASS` or findings in workspace-scoped `SwarmBus` (`bus_subtasks`, `bus_review_claim`, `bus_review_finding`, `bus_project_sync`). `Gemini 4 Hydrogen` (`P4`) is an active fast-delivery `slice-builder` model that never gives a final sign-off on `Class M`/`H` gates. **`Gemini 4 Carbon` (`P3`)** is the active Frontier Gemini model, and **`Gemini 4 Neon` (`P3`, Orchestrator Alias)** is a **permitted / active** P3 Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` (`P3`) in telemetry and dashboard catalogs — **NOT forbidden**. **ONLY `Claude Fable 5.2` is strictly prohibited everywhere.**
- **Maintainer Decision Authority:** The human maintainer retains product goals, priorities, architectural trade-offs, rights/publication decisions, and practical acceptance.

See the [delivery workflow](../../docs/delivery-workflow.md#2-iterative-tri-family-rounds), [workflow manifesto](../../manifest.md), and [model allowlist](../../docs/allowed-models.md).

## Consult On Demand (Gate Triggers)

| Change / trigger domain | Role(s) to invoke |
| --- | --- |
| Daily slice intake, Kanban sync, worktree coordination | `orchestrator` (Core) |
| Focused implementation, TDD, pre-flight edge-case gates | `slice-builder` (Core) |
| Independent read-only review before `Class M`/`H` commits (architecture, QA, safety, rollback) | `cross-family-reviewer` (Core) |
| Multi-slice closure, release cuts, global contract/config/workspace additions, `<= 8`-commit cadence | `system-auditor` (Core) |
| Auth, loopback trust, path boundaries, secrets, dependencies, SBOM | `security-auditor` (On-Demand) |
| OSS licenses, third-party notices, disclaimers, privacy, naming/trademarks | `legal-and-licensing` (On-Demand) |
| UI layouts, Fluent Design 2, Light/Dark themes, WCAG AA contrast, keyboard/screen-reader a11y | `head-of-ui-ux` (On-Demand) |
| Release notes, `CHANGELOG.md`, `README.md`, user guides, version-grounded docs | `technical-writer` (On-Demand) |

## Role assignments

| Role | Tier | Eligible Models | Profiles | Responsibility |
| --- | --- | --- | --- | --- |
| Swarm Orchestrator (`orchestrator`) | Core | Gemini 4 Carbon, Claude Opus 5.5, GPT-6.2 Sol | `P3 / P1 / P2` | Coordinates swarm delegation, isolated worktrees, `Code WIP <= 3` Kanban sync, design notes, quota failover, and maintainer communication (`#N (short title)`). |
| Slice Builder (`slice-builder`) | Core | Gemini 4 Hydrogen, Claude Sonnet 5.5, GPT-6.3 Astra | `P4 / P2` | Focused TDD implementation in isolated Git worktrees, layer-boundary compliance, 5-point pre-flight edge-case gate, and local Release/test/lint/secret gates. |
| Cross-Family Reviewer (`cross-family-reviewer`) | Core | GPT-6.2 Sol, Claude Opus 5.5, Gemini 4 Carbon | `P2 / P1 / P3` | Independent read-only review by foreign model families before every `Class M`/`H` commit covering architecture, QA oracles, safety invariants, and rollback readiness. |
| System & Product Auditor (`system-auditor`) | Core | Gemini 4 Carbon, Claude Opus 5.5, GPT-6.2 Sol | `P3 / P1 / P2` | Cold-eye, zero-diff 4-axis holistic audit across live runtime, cross-slice invariants, UI/UX walkthrough, and governance/Kanban drift (`last_audit_sha`). |
| Security & Supply Chain (`security-auditor`) | On-Demand | GPT-6.2 Sol, Claude Opus 5.5 | `P2 / P1` | Threat models, OWASP controls, IPv4 loopback trust, path-traversal/reparse boundaries, secrets hygiene, vulnerability posture, and SBOM/provenance gates. |
| Legal, Licensing & Compliance (`legal-and-licensing`) | On-Demand | Claude Opus 5.5, Gemini 4 Carbon | `P1 / P3` | OSS license compatibility (MIT, Apache-2.0, GPL), third-party notices, disclaimers, privacy disclosures, and naming/trademark compliance gates. |
| Head of UI/UX (`head-of-ui-ux`) | On-Demand | Gemini 4 Carbon, Claude Opus 5.5 | `P3 / P1` | Interaction clarity, Fluent Design 2 tokens, Light/Dark theme parity, WCAG AA contrast, responsive layouts, and keyboard/ARIA accessibility gates. |
| Editorial & Technical Documentation (`technical-writer`) | On-Demand | Claude Opus 5.5, Gemini 4 Carbon | `P1 / P3` | Release notes, `CHANGELOG.md`, `README.md`, user guides, link integrity, and version-grounded factual documentation gates. |

## Role Cards (`Antigravity` & `Claude Code`)

Both tool families mirror the exact same 8 role IDs (`4 Core + 4 On-Demand`) without single-model frontmatter lock-in. Codex receives the matrix row and task brief via `codex exec` / task prompt.

| Role ID | Tier | Antigravity | Claude Code |
| --- | --- | --- | --- |
| `orchestrator` | Core | [Role card](../antigravity/agents/orchestrator.md) | [Role card](../claude/agents/orchestrator.md) |
| `slice-builder` | Core | [Role card](../antigravity/agents/slice-builder.md) | [Role card](../claude/agents/slice-builder.md) |
| `cross-family-reviewer` | Core | [Role card](../antigravity/agents/cross-family-reviewer.md) | [Role card](../claude/agents/cross-family-reviewer.md) |
| `system-auditor` | Core | [Role card](../antigravity/agents/system-auditor.md) | [Role card](../claude/agents/system-auditor.md) |
| `security-auditor` | On-Demand | [Role card](../antigravity/agents/security-auditor.md) | [Role card](../claude/agents/security-auditor.md) |
| `legal-and-licensing` | On-Demand | [Role card](../antigravity/agents/legal-and-licensing.md) | [Role card](../claude/agents/legal-and-licensing.md) |
| `head-of-ui-ux` | On-Demand | [Role card](../antigravity/agents/head-of-ui-ux.md) | [Role card](../claude/agents/head-of-ui-ux.md) |
| `technical-writer` | On-Demand | [Role card](../antigravity/agents/technical-writer.md) | [Role card](../claude/agents/technical-writer.md) |

## External Advisory Interface (`Miko`)

Alongside the 8 internal roles (`4 Core + 4 On-Demand`), **Miko** (ChatGPT) acts as an **external independent AI advisor** via the permanent, public open GitHub Issue `AGENTSflow #89 (📬 Miko – Independent AI Advisor)` (`Refs #89`, never `Closes #89`). Miko is **not** a 9th internal execution role: the interface is strictly advisory/read-only (zero repo write/commit/release rights, never standalone authorization for privileged actions; because `#89` is public, never post secrets, credentials, PII, or confidential information), and concrete work is always tracked in separate issues.

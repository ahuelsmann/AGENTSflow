# Multi-Model Role Matrix (`4 Core + 7 On-Demand`)

`AGENTSflow` replaces legacy single-model corporate role sprawl with **11 multi-model roles** (`4 Daily Core + 7 On-Demand Gate Specialists`, including 3 permanent Game-Design specialists — evolved from the original `Smart 4+4` baseline).

> **Core Multi-Model Invariant ("Affinity, Not Lock-In"):** No role is locked to a single AI family. Any of the **3 families** (`Anthropic`, `OpenAI`, `Google`) may staff any of the **4 canonical roles** (`Architect`, `Systems`, `Creative`, `Builder` — `12` valid combinations; legacy `P1`–`P4` read-only), guided by family affinities and quota headroom, subject to **Hard Invariant #1** (*the model family that wrote ANY part of the change NEVER gives its final verdict*; fallbacks never bypass this; `Unknown` is never independent) and **Hard Invariant #2** (*minimum tier floor per role*; `Gemini 4 Hydrogen` / routine `Builder`-tier models never sign off `Class M`/`H` gates).

## Mandatory Coverage & Cross-Family Rules

- **Cross-Family Review Before Every `Class M`/`H` Commit & Eligible Non-Writing Final Gate:** No writer (`Builder`, `Architect`, `Systems`, or `Creative`) self-approves its own family's work — a writing family contributes build/test/implementation evidence for its own seat, while **only an eligible non-writing Frontier family** gives the final review verdict (**Hard Invariant #1:** the model family that wrote ANY part of the change NEVER gives its final verdict). Before every `Class M`/`H` commit, run a read-only `cross-family-reviewer` check from a **foreign model family** that wrote NO part of the change (reported via `bus_send`), and for final `Class H`/`M` and Release/OSS/Security/Legal gates require `PASS` from all **eligible non-writing Frontier Families** (`GPT-6.2 Sol`, `Claude Opus 5.6`, `Gemini 4 Neon` outside writer families; full 3-family `PASS` applies across holistic `system-auditor` runs). On committed task-branch revisions, claim `(pr_number = issue #, head_sha = 40-char SHA, role)` via `bus_review_claim`. Any finding opens `Review · Round N+1` up to the Max-Round-Breaker (`3` rounds or `2` failed fix attempts on the same finding; [ADR-0002](../../docs/adr/0002-pr-free-worktree-slices-and-round-breaker.md)).
- **Core vs. On-Demand Discipline:** Daily feature work uses only the **4 Core Roles** (`orchestrator`, `slice-builder`, `cross-family-reviewer`, `system-auditor`). The **7 On-Demand Gate Specialists** (`security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`, plus permanent Game-Design specialists `game-art-director`, `game-mechanics-designer`, `graphics-performance-engineer`) are invoked ONLY when a slice or release touches a real Release, OSS, Security, Legal, major UI/UX, Docs, or Game-Design/Rendering gate.
- **System Audit Triggers (`Plan -> Implement -> Review -> Audit`):** Dispatch `system-auditor` via [`swarm-system-audit`](../../skills/swarm-system-audit/SKILL.md) on (1) multi-slice issue closure & release cuts, (2) global contract/config/workspace/enum additions, and (3) every `<= 8` merged commits on `main`.
- **Single-Holder Claims & Bus Recording:** Record role (`Architect`, `Systems`, `Creative`, `Builder` — never write legacy `P1`–`P4` or `p3-verification`), model, family, revision, and `PASS` or findings in workspace-scoped `SwarmBus` (`bus_subtasks`, `bus_review_claim` using `creative-verification`, `bus_review_finding`, `bus_project_sync`). `Gemini 4 Hydrogen` is an active fast-delivery `Builder` (`slice-builder`) model (explicitly NOT a "lower intelligence" label) that never gives a final sign-off on `Class M`/`H` gates. **`Gemini 4 Neon`** (`Orchestrator (Neon)`) is the primary active Frontier Gemini model (legacy **`Gemini 4 Carbon`** identifiers remain accepted read-only aliases in telemetry and dashboard catalogs — **NOT forbidden**). **ONLY `Claude Fable 5.2` is strictly prohibited everywhere.**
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
| Visual style, Art Bible, cinematic lighting, PBR / `0-€` CC0 1.0 `.glb` assets, Godot Forward+ Visual-Gate | `game-art-director` (On-Demand) |
| 4X & city-builder gameplay loops, pacing, tech-tree & economy balance, progression & UX feel | `game-mechanics-designer` (On-Demand) |
| Godot Forward+ shaders, `MultiMeshInstance3D` instancing, 3-tier LOD (`near`/`medium`/`far`), draw-call & iGPU frame-time optimization | `graphics-performance-engineer` (On-Demand) |

## Role assignments

| Role | Tier | Eligible Models | Profiles | Responsibility |
| --- | --- | --- | --- | --- |
| Swarm Orchestrator (`orchestrator`) | Core | Gemini 4 Neon, Claude Opus 5.6, GPT-6.2 Sol | `Creative / Architect / Systems` | Coordinates swarm delegation, isolated worktrees, Kanban sync (`WIP <= 2` Micro-Sprint focus target, `WIP <= 3` board hygiene alarm), design notes, quota failover, and maintainer communication (`#N (short title)`). |
| Slice Builder (`slice-builder`) | Core | Gemini 4 Hydrogen, Claude Sonnet 5.6, GPT-6.3 Astra | `Builder` | Fast, efficient TDD implementation in isolated Git worktrees, layer-boundary compliance, 5-point pre-flight edge-case gate, and local Release/test/lint/secret gates. |
| Cross-Family Reviewer (`cross-family-reviewer`) | Core | GPT-6.2 Sol, Claude Opus 5.6, Gemini 4 Neon | `Systems / Architect / Creative` | Independent read-only review by foreign model families that wrote no part of the change before every `Class M`/`H` commit covering architecture, QA oracles, safety invariants, and rollback readiness. |
| System & Product Auditor (`system-auditor`) | Core | Gemini 4 Neon, Claude Opus 5.6, GPT-6.2 Sol | `Creative / Architect / Systems` | Cold-eye, zero-diff 4-axis holistic audit across live runtime, cross-slice invariants, UI/UX walkthrough, and governance/Kanban drift (`last_audit_sha`). |
| Security & Supply Chain (`security-auditor`) | On-Demand | GPT-6.2 Sol, Claude Opus 5.6 | `Architect / Systems` | Threat models, OWASP controls, IPv4 loopback trust, path-traversal/reparse boundaries, secrets hygiene, vulnerability posture, and SBOM/provenance gates. |
| Legal, Licensing & Compliance (`legal-and-licensing`) | On-Demand | Claude Opus 5.6, Gemini 4 Neon | `Architect / Creative` | OSS license compatibility (MIT, Apache-2.0, GPL), third-party notices, disclaimers, privacy disclosures, and naming/trademark compliance gates. |
| Head of UI/UX (`head-of-ui-ux`) | On-Demand | Gemini 4 Neon, Claude Opus 5.6 | `Creative / Architect` | Interaction clarity, Fluent Design 2 tokens, Light/Dark theme parity, WCAG AA contrast, responsive layouts, and keyboard/ARIA accessibility gates. |
| Editorial & Technical Documentation (`technical-writer`) | On-Demand | Claude Opus 5.6, Gemini 4 Neon | `Architect / Creative` | Release notes, `CHANGELOG.md`, `README.md`, user guides, link integrity, and version-grounded factual documentation gates. |
| Game Art Director (`game-art-director`) | On-Demand | Gemini 4 Neon, Claude Opus 5.6 | `Creative / Architect` | Visual style, Art Bible stewardship, cinematic lighting/atmosphere, PBR & 0-€ CC0 1.0 / `.glb` asset curation, and mandatory rendered Godot Forward+ Visual-Gate enforcement (rejects washed-out lighting, toy props, and untextured primitives); consults `GPT-6.3 Astra` on demand for complex procedural 3D geometry, shaders, and animation passes while keeping `GPT-6.2 Sol` as default `Systems` lead. |
| Game Mechanics Designer (`game-mechanics-designer`) | On-Demand | Claude Opus 5.6, Gemini 4 Neon | `Architect / Creative` | 4X & city-builder gameplay loops, pacing, tech-tree & economy balance, progression clarity, and player-facing UX feel; may consult `GPT-6.3 Astra` alongside `GPT-6.2 Sol` (default `Systems` lead) when gameplay feel depends on 3D animation or visual-feedback shaders. |
| Graphics Performance Engineer (`graphics-performance-engineer`) | On-Demand | GPT-6.2 Sol, GPT-6.3 Astra, Claude Opus 5.6 | `Systems / Architect` | Godot Forward+ shaders, `MultiMeshInstance3D` instancing, 3-tier LOD triangle/VRAM budgets (`near`/`medium`/`far`), draw-call reduction, and iGPU (e.g., AMD Radeon 860M) frame-time optimization (`GPT-6.2 Sol` remains default `Systems` lead; consult `GPT-6.3 Astra` for complex procedural 3D geometry, shaders, and animation). |

## Role Cards (`Antigravity` & `Claude Code`)

Both tool families mirror the exact same 11 role IDs (`4 Core + 7 On-Demand`) without single-model frontmatter lock-in. Codex receives the matrix row and task brief via `codex exec` / task prompt.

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
| `game-art-director` | On-Demand | [Role card](../antigravity/agents/game-art-director.md) | [Role card](../claude/agents/game-art-director.md) |
| `game-mechanics-designer` | On-Demand | [Role card](../antigravity/agents/game-mechanics-designer.md) | [Role card](../claude/agents/game-mechanics-designer.md) |
| `graphics-performance-engineer` | On-Demand | [Role card](../antigravity/agents/graphics-performance-engineer.md) | [Role card](../claude/agents/graphics-performance-engineer.md) |

## External Advisory Interface (`Miko`)

Alongside the 11 internal roles (`4 Core + 7 On-Demand`), **Miko** (ChatGPT) acts as an **external independent AI advisor** via the permanent, public open GitHub Issue `AGENTSflow #89 (📬 Miko – Independent AI Advisor)` (`Refs #89`, never `Closes #89`). Miko is **not** a 12th internal execution role: the interface is strictly advisory/read-only (zero repo write/commit/release rights, never standalone authorization for privileged actions; because `#89` is public, never post secrets, credentials, PII, or confidential information), and concrete work is always tracked in separate issues.

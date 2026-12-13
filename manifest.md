# AGENTSflow Agent Workflow Manifesto

## Human Intelligence First — Nothing Works Without Humans

AGENTSflow is built on a simple conviction: **software development never works without human intelligence, and no human should fear or shy away from AI.**

- **Humans set purpose, ethics, and acceptance.** AI agents accelerate research, implementation, verification, and cross-checking, while the human maintainer owns product direction, architectural trade-offs, legal and publication decisions, practical hardware/UX acceptance, and final accountability.
- **No black boxes, no intimidation.** Every plan, lock, sub-task, review finding, and SwarmBus message stays plain-language, inspectable, and reversible. AI acts as a transparent, calm teammate alongside humans—never as an opaque authority that overrides human judgment.
- **Human-in-the-Loop gates stay mandatory.** High-impact actions—such as switching a repository from `PRIVATE` to `PUBLIC`, financial/trading execution sign-off, naming/trademark decisions, or final product acceptance—always require explicit human confirmation.

## Core Operating Principles

1. **Three Model Families Over Single-Model Blind Spots:** Class `H`/`M` work and critical gates (`Release`, `OSS`, `Security`, `Legal`, `System Audit`) combine **OpenAI GPT-6.2 Sol**, **Anthropic Claude Opus 5.5**, and **Google Gemini 4 Carbon** across `Plan` -> `Implement` -> `Review · Round N` -> `Audit` until all three report `PASS`.
   - **Gemini Catalog & Prohibition Clarity:** `Gemini 4 Carbon` (`P3`) is the active Frontier Gemini model (`orchestrator`, `cross-family-reviewer`, `system-auditor`, On-Demand specialists). `Gemini 4 Neon` (`P3`, Orchestrator Alias) is a **permitted / active** `P3` Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` (`P3`) in telemetry & dashboard catalogs — **NOT forbidden**. `Gemini 4 Hydrogen` (`P4`) is the active fast-delivery `slice-builder` model (never gives final sign-off on `Class M`/`H` gates). **ONLY `Claude Fable 5.2` is strictly prohibited everywhere.**
2. **Smart `4+4` Multi-Model Role Architecture (No Single-Model Lock-In):** Daily work runs through 4 Core roles (`orchestrator`, `slice-builder`, `cross-family-reviewer`, `system-auditor`), consulting the 4 On-Demand gate specialists (`security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`) only for real release, OSS, security, legal, UI/UX, or doc gates. Every role specifies `>= 2` eligible model families in the [Smart 4+4 Multi-Model Role Matrix](agents/roles/README.md).
3. **Cold-Eye System Audits:** Diff-scoped slice reviews are complemented by zero-diff `Audit` passes (`skills/swarm-system-audit/SKILL.md`) triggered on multi-slice issue closure/release cuts, global contract/config/workspace/enum additions, and every `<= 8` merged commits/slices on `main`.
3. **Small Batches & Disjoint Ownership:** Work lands in small, verified slices directly to `main` using isolated worktrees and disjoint `SwarmBus` path locks.
4. **Evidence Before Claims:** Every `PASS`, status transition, or release claim must cite observed test, build, CI, or manual verification evidence.

Use the [agent instructions](AGENTS.md) for operating rules, including the review round limits, and the [architecture decision records](docs/adr/README.md) for their rationale.

See [README.md](README.md), the [delivery workflow](docs/delivery-workflow.md), and the [Tri-Family Specialist Role Matrix](agents/roles/README.md).

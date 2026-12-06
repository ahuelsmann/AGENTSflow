# AGENTSflow Agent Workflow Manifesto

## Human Intelligence First — Nothing Works Without Humans

AGENTSflow is built on a simple conviction: **software development never works without human intelligence, and no human should fear or shy away from AI.**

- **Humans set purpose, ethics, and acceptance.** AI agents accelerate research, implementation, verification, and cross-checking, while the human maintainer owns product direction, architectural trade-offs, legal and publication decisions, practical hardware/UX acceptance, and final accountability.
- **No black boxes, no intimidation.** Every plan, lock, sub-task, review finding, and SwarmBus message stays plain-language, inspectable, and reversible. AI acts as a transparent, calm teammate alongside humans—never as an opaque authority that overrides human judgment.
- **Human-in-the-Loop gates stay mandatory.** High-impact actions—such as switching a repository from `PRIVATE` to `PUBLIC`, financial/trading execution sign-off, naming/trademark decisions, or final product acceptance—always require explicit human confirmation.

## Core Operating Principles

1. **Three Model Families Over Single-Model Blind Spots:** Class `H`/`M` work and critical gates (`Release`, `OSS`, `Security`, `Legal`, `System Audit`) combine **OpenAI GPT-6.2 Sol**, **Anthropic Claude Opus 5.5**, and **Google Gemini 4 Carbon** across `Plan` -> `Implement` -> `Review · Round N` -> `Audit` until all three report `PASS`.
2. **Consult Specialists on Demand:** Builders and sub-agents stay lean during execution and consult the [Tri-Family Specialist Role Matrix](agents/roles/README.md) whenever a change touches architecture, product scope, UI/UX & accessibility, QA, security, DevOps/release, legal/licensing, product marketing, documentation, or holistic system auditing (`system-auditor`).
3. **Cold-Eye System Audits:** Diff-scoped slice reviews are complemented by zero-diff `Audit` passes (`skills/swarm-system-audit/SKILL.md`) triggered on multi-slice issue closure/release cuts, global contract/config/workspace/enum additions, and every `<= 8` merged commits/slices on `main`.
3. **Small Batches & Disjoint Ownership:** Work lands in small, verified slices directly to `main` using isolated worktrees and disjoint `SwarmBus` path locks.
4. **Evidence Before Claims:** Every `PASS`, status transition, or release claim must cite observed test, build, CI, or manual verification evidence.

Use the [agent instructions](AGENTS.md) for operating rules, including the review round limits, and the [architecture decision records](docs/adr/README.md) for their rationale.

See [README.md](README.md), the [delivery workflow](docs/delivery-workflow.md), and the [Tri-Family Specialist Role Matrix](agents/roles/README.md).

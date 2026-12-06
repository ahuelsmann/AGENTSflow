# Tri-Family Specialist Role Matrix

These eleven specialist roles are reusable across software products. Assign the roles relevant to the slice or gate. The matrix gives each role a primary lead and two independent cross-family challengers/verifiers.

## Mandatory coverage

- Use **OpenAI GPT-6.2 Sol**, **Anthropic Claude Opus 5.5** and **Google Gemini 4 Carbon** for every applicable role on each Class `H` or `M` deliverable and each release, open-source software (OSS), security or legal gate. These gates require all three even on a Class `L` slice. Class `L` micro-changes outside those gates may use the single-family fast-path.
- Dispatch all three models as sessionless, on-demand assignments through the existing Core Agents. Use Codex `codex exec`, Claude Code `claude -p --no-session-persistence` (or Antigravity's Opus reserve), and Antigravity with Carbon selected at invocation. Close the assignments after handoff. The Opus reserve is the same Anthropic seat. A missing required model leaves the gate pending, including during quota pauses.
- In **Plan**, the primary leads the specialist scope and acceptance evidence. Both challengers test the assumptions and criteria. In **Implement**, the assigned slice writer owns edits, while all three contribute to the role's evidence and the challengers flag gaps. In **Review**, use fresh, read-only sessions for the recorded head and base or exact release artifact revision. The writing family's result contributes evidence. An independent reviewer from another family issues the final verdict. In **Audit**, run a cold-eye, zero-diff System Audit (`Plan -> Implement -> Review -> Audit`) via [`swarm-system-audit`](../../skills/swarm-system-audit/SKILL.md) whenever a trigger fires.
- Record the role, actual model and family, assignment, reviewed revision, evidence, and findings or `PASS` in workspace-scoped SwarmBus. Record assignments with `bus_subtasks`, claim reviewer slots with `bus_review_claim` where applicable, and publish the round with `bus_project_sync`. Any finding opens another round up to the Max-Round-Breaker (`3` rounds or `2` failed fix attempts on the same finding, see [ADR-0002](../../docs/adr/0002-pr-free-worktree-slices-and-round-breaker.md)), after which automated looping stops and escalates to the maintainer. A family reports `PASS` only after its checks for all applicable roles pass for the reviewed revision.
- The maintainer retains product, architecture, rights, publication and practical acceptance decisions. The COO owns intake and integration. A specialist gate records evidence and unresolved decisions for those owners.

See the [delivery workflow](../../docs/delivery-workflow.md#2-iterative-tri-family-rounds), [workflow manifesto](../../manifest.md), and [model allowlist](../../docs/allowed-models.md).

## Consult on demand by sub-agents

Builders and sub-agents do not keep all eleven specialist roles permanently active. Instead, they **consult** the relevant specialist role(s) on demand whenever a slice or review touches that domain, using all three model families for Class `H`/`M` changes and release, OSS, security, or legal gates:

| Change / trigger domain | Specialist role(s) to consult |
| --- | --- |
| Scope, acceptance criteria, roadmap priority, go/no-go | `product-manager` |
| Domain boundaries, API/schema contracts, migrations, tech debt | `software-architect` |
| UI layouts, Fluent 2, themes, keyboard/Narrator/accessibility | `head-of-ui-ux` |
| Test strategy, mutation/regression coverage, flaky/race risks | `qa-test-engineer` |
| Auth, loopback/endpoints, path escapes, secrets, dependencies, SBOM | `security-auditor` |
| CI/CD, Docker/systemd, cutovers, health checks, rollback runbooks | `devops-release-engineer` |
| OSS licenses, third-party notices, disclaimers, privacy, naming/trademarks | `legal-and-licensing` |
| README pitch, product positioning, launch/release messaging | `product-marketing` |
| User guides, wiki, changelogs, release notes | `technical-writer` |
| Multi-model routing, quota resilience, SwarmBus governance | `head-of-ai-strategy` |
| Multi-slice closure, release cuts, global contract/config/workspace additions, periodic holistic runtime & UX audit (`<= 8` merged slices) | `system-auditor` |

## Role assignments

| Specialist role | Responsibility | OpenAI GPT-6.2 Sol | Anthropic Claude Opus 5.5 | Google Gemini 4 Carbon |
| --- | --- | --- | --- | --- |
| Product Management (`product-manager`) | Scope, acceptance criteria, roadmap priorities, release criteria and go/no-go evidence. | **Challenger / verifier** — Challenge feasibility, trace criteria to tests and verify dependencies. | **Challenger / verifier** — Challenge scope, safety and readiness assumptions. Record residual risks. | **Primary lead** — Lead roadmap and scope decisions for maintainer review. Define measurable acceptance and release criteria. |
| Software Architecture (`software-architect`) | Domain boundaries, API and schema contracts, maintainability and technical debt. | **Challenger / verifier** — Verify contracts, migrations, compatibility and integration evidence. | **Primary lead** — Lead design and trade-offs. Define invariants and technical debt treatment. | **Challenger / verifier** — Challenge coupling and evaluate downstream impact, including clients and operators. |
| UI/UX & Accessibility (`head-of-ui-ux`) | Interaction clarity, Microsoft Fluent Design 2 where adopted, accessibility and responsive layouts. | **Challenger / verifier** — Verify implementation and tests for keyboard focus, accessible names and responsive behavior. | **Challenger / verifier** — Challenge inaccessible or unsafe flows and verify the manual acceptance criteria. | **Primary lead** — Lead interaction design. Evaluate navigation, visual hierarchy, layouts, themes and assistive-technology use. |
| QA & Test Engineering (`qa-test-engineer`) | Unit, integration, end-to-end, mutation, performance and regression gates. | **Primary lead** — Lead risk-based coverage, test selection, thresholds and test evidence. | **Challenger / verifier** — Challenge test oracles, boundary cases and failure paths. | **Challenger / verifier** — Verify end-to-end journeys and identify gaps in realistic user and operator scenarios. |
| Security & Supply Chain (`security-auditor`) | Threat models, applicable OWASP guidance, auth, loopback trust, path escapes, secrets, SBOM and provenance. | **Challenger / verifier** — Verify trust-boundary controls and correlate dependency, secrets and artifact evidence with the reviewed revision. | **Primary lead** — Lead threat and supply-chain assessment. Record findings, residual risk and gate criteria. | **Challenger / verifier** — Challenge deployment and user trust assumptions. Verify cross-component and operator mitigations. |
| DevOps & Release Engineering (`devops-release-engineer`) | CI/CD, containers and systemd where used, zero-downtime cutovers, observability and rollback. | **Primary lead** — Lead pipeline and release design. Verify reproducibility, rollout, telemetry and rollback evidence. | **Challenger / verifier** — Challenge deployment permissions, migration ordering, recovery dependencies and rollback safety. | **Challenger / verifier** — Verify operator workflows, user continuity during cutover and usefulness of alerts and handoffs. |
| Legal, Licensing & Compliance (`legal-and-licensing`) | OSS license compatibility (including MIT, Apache-2.0 and applicable GPL versions), third-party notices, disclaimers, privacy, naming and trademarks. | **Challenger / verifier** — Verify component inventory, license identifiers, distribution artifacts and notice coverage. | **Primary lead** — Lead license and distribution review. Flag unresolved obligations, privacy and rights decisions for the maintainer. | **Challenger / verifier** — Check public-facing notices, privacy disclosures and names against product usage and distribution context. |
| Product Marketing & Positioning (`product-marketing`) | Value proposition, positioning, README and landing-page pitch, launch and release messaging. | **Challenger / verifier** — Verify all product claims against shipped behavior and approved release evidence. | **Challenger / verifier** — Challenge claims, commitments and rights or disclosure risks. | **Primary lead** — Lead audience, value proposition and positioning. Draft and validate launch and release messaging. |
| Editorial & Technical Documentation (`technical-writer`) | User guides, wiki, changelog, release notes and editorial content. | **Challenger / verifier** — Verify commands, links, workflows and version-specific facts against sources. | **Challenger / verifier** — Review accuracy, safety-critical instructions, permissions and factual caveats. | **Primary lead** — Lead information structure, plain-language editing and reader-focused examples. |
| AI Strategy & Orchestration (`head-of-ai-strategy`) | Multi-model routing, quota resilience and SwarmBus governance. | **Challenger / verifier** — Verify routing, observed models, reproducibility and bus evidence. | **Challenger / verifier** — Challenge governance, independent review and quota/fallback assumptions. | **Primary lead** — Lead model routing, shared governance and evaluation of quota-resilient orchestration. |
| System & Product Auditor (`system-auditor`) | Cold-eye, zero-diff holistic audit across live runtime, repo-wide invariants, product UI/UX, and governance/Kanban drift (`Plan -> Implement -> Review -> Audit`). | **Challenger / verifier** — Live Runtime & Real-Data Probe (`P2`): verify running builds, endpoints, logs, and realistic runtime data paths. | **Challenger / verifier** — Cross-Slice & Contract/Numeric Invariants (`P1`): repo-wide grep for version, counter, scope, schema, and boundary parity. | **Primary lead** — Lead Holistic Product & UI/UX Walkthrough (`P3` + Browser) and Governance/Kanban Drift audit across tabs, Light/Dark themes, viewports, semantic colors, and keyboard a11y. |

## On-demand role cards

Use the same role ID when dispatching through any tool. Codex receives the matrix row and the slice or gate brief in its task prompt. When a role card is installed outside the checkout, pass the canonical matrix row with the task brief so the role can apply the shared gate rules.

| Role ID | Antigravity | Claude Code |
| --- | --- | --- |
| `product-manager` | [Role card](../antigravity/agents/product-manager.md) | [Role card](../claude/agents/product-manager.md) |
| `software-architect` | [Role card](../antigravity/agents/software-architect.md) | [Role card](../claude/agents/software-architect.md) |
| `head-of-ui-ux` | [Role card](../antigravity/agents/head-of-ui-ux.md) | [Role card](../claude/agents/head-of-ui-ux.md) |
| `qa-test-engineer` | [Role card](../antigravity/agents/qa-test-engineer.md) | [Role card](../claude/agents/qa-test-engineer.md) |
| `security-auditor` | [Role card](../antigravity/agents/security-auditor.md) | [Role card](../claude/agents/security-auditor.md) |
| `devops-release-engineer` | [Role card](../antigravity/agents/devops-release-engineer.md) | [Role card](../claude/agents/devops-release-engineer.md) |
| `legal-and-licensing` | [Role card](../antigravity/agents/legal-and-licensing.md) | [Role card](../claude/agents/legal-and-licensing.md) |
| `product-marketing` | [Role card](../antigravity/agents/product-marketing.md) | [Role card](../claude/agents/product-marketing.md) |
| `technical-writer` | [Role card](../antigravity/agents/technical-writer.md) | [Role card](../claude/agents/technical-writer.md) |
| `head-of-ai-strategy` | [Role card](../antigravity/agents/head-of-ai-strategy.md) | [Role card](../claude/agents/head-of-ai-strategy.md) |
| `system-auditor` | [Role card](../antigravity/agents/system-auditor.md) | [Role card](../claude/agents/system-auditor.md) |

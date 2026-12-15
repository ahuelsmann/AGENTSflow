# Collective Knowledge Index (`docs/knowledge/`)

A lightweight, **pointer-only** index of curated, verified cross-project decisions, architectural lessons learned, and operational skills across the portfolio.

> **Principles (Zero Duplication · Provenance · Zero-Trust):**
> - **Pointers, not copies:** Full rationale lives in the linked ADR or `SKILL.md`; this index never duplicates content.
> - **Explicit provenance & freshness:** Every entry records `Source`, `Status`, `Verified As Of`, and `Evidence` (`empirical` vs. `architectural` vs. `operational`).
> - **No automatic ingestion:** Advisory impulses from external mailboxes (`agent-nexus`) enter this index only after explicit human curation or cross-family verification.

---

## Architecture Decisions & Empirical Findings

| Topic | Pointer | Source | Status | Verified As Of | Evidence |
| --- | --- | --- | --- | --- | --- |
| **Sessionless Tri-Family & Smart-Council** | [ADR-0001](../adr/0001-sessionless-tri-family-and-smart-council.md) | `AGENTSflow` | Accepted | 2026-12 | Operational |
| **PR-Free Worktree Slices & Round Breaker** | [ADR-0002](../adr/0002-pr-free-worktree-slices-and-round-breaker.md) | `AGENTSflow` | Accepted | 2026-12 | Operational |
| **.NET SwarmBus v2.2 Single Source of Truth** | [ADR-0003](../adr/0003-dotnet-swarmbus-v2-single-source-of-truth.md) | `AGENTSflow #71` | Accepted | 2026-12 | Empirical |
| **FlowDeck Opt-In Loopback Mutation Gate** | [ADR-0004](../adr/0004-flowdeck-opt-in-mutation-gate.md) | `AGENTSflow #70` | Accepted | 2026-12 | Architectural |
| **Shared Modular .NET Framework (`Nucleora`)** | [ADR-0005](../adr/0005-shared-modular-dotnet-framework-spike.md) | `AGENTSflow #88` / `agent-nexus#2` | Accepted | 2026-12-15 | Cross-Repo Audit |
| **VS 18.12+ BYOM (`MCP-only`) & Fusion Review Ban** | [ADR-0006](../adr/0006-vs-byom-copilot-sdk-adapter-spike.md) | `AGENTSflow #75` | Accepted | 2026-12-15 | Architectural |
| **SwarmBus MQTT 5 Team Federation & Home-Authority Locks** | [ADR-0007](../adr/0007-swarmbus-mqtt-team-federation-design.md) | `AGENTSflow #72` | Accepted | 2026-12-15 | Architectural |
| **A2A v1.0 Envelope & 3-Layer Protocol Consolidation** | [ADR-0008](../adr/0008-a2a-protocol-consolidation-spike.md) | `AGENTSflow #82` | Accepted | 2026-12-15 | Architectural |
| **Portfolio Baseline: Stay on `.NET 10 LTS` (Defer `.NET 11` / C# 15 Unions)** | `MONEYflow` `ADR-008` (`#3`, `AGENTSflow #76`, `Civitas #7`) | `MONEYflow #3` | Accepted | 2026-12-15 | Empirical (`.NET SDK 11.0.101`, Coverlet `75%` branch drift) |
| **Local AI First Hybrid Game AI (`Ollama` Phase 1 + `Nucleora.AI.Abstractions`)** | `Civitas` `ADR-0005` (`Civitas #64`) | `Civitas #64` | Accepted | 2026-12-15 | Architectural |

---

## Curated Operational Skills & Checklists

| Capability | Pointer | Status | Verified As Of |
| --- | --- | --- | --- |
| **Delivery Handoff Protocol** | [`skills/swarm-delivery-handoff/SKILL.md`](../../skills/swarm-delivery-handoff/SKILL.md) | Active | 2026-12 |
| **Threat Modeling Gate** | [`skills/swarm-threat-modeling/SKILL.md`](../../skills/swarm-threat-modeling/SKILL.md) | Active | 2026-12 |
| **Practical Acceptance Gate** | [`skills/swarm-practical-acceptance/SKILL.md`](../../skills/swarm-practical-acceptance/SKILL.md) | Active | 2026-12 |
| **11-Point Daily Audit, News Radar & Skill Updates** | [`docs/daily_audit.md`](../daily_audit.md) | Active | 2026-12-15 |

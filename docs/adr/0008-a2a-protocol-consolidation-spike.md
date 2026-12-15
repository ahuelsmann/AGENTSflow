# ADR-0008: A2A Protocol Consolidation & Minimalist Agent Harness Spike

- **Status:** Accepted (`2026-12-15`)
- **Date:** 2026-12-15
- **Tracking:** `AGENTSflow #82` (`Closes #82`), cross-referenced with `AGENTSflow #72` ([ADR-0007](0007-swarmbus-mqtt-team-federation-design.md)), `AGENTSflow #75` ([ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md)), `AGENTSflow #88` ([ADR-0005](0005-shared-modular-dotnet-framework-spike.md)), [ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md), [ADR-0004](0004-flowdeck-opt-in-mutation-gate.md), and [`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus)

---

## 1. Context

`AGENTSflow` coordinates local multi-model swarms through `SwarmBus v2.2` (`swarm-bus-v2.db`, SQLite WAL + `mobai-swarm-bus` MCP `stdio`) and `FlowDeck` sessionless turn adapters (`IAgentTurnAdapter` in [AgentTurnContracts.cs](../../src/AGENTSflow.SwarmBus.Core/FlowDeck/AgentTurnContracts.cs)). Recent ecosystem and roadmap tracks intersect on cross-agent and cross-machine communication:

- **`#72` (`ADR-0007`):** Real-time multi-machine team federation via an optional MQTT 5 bridge (`AGENTSflow.SwarmBus.Federation.Mqtt`, `Proposed — Awaiting Maintainer Go`).
- **`#75` (`ADR-0006`):** Visual Studio `18.12+` BYOM / Copilot CLI / Copilot SDK 2.0 boundary evaluation (`Accepted`: `MCP-only` now via `.mcp.json`, Copilot CLI adapter deferred, Copilot SDK 2.0 rejected/deferred).
- **`agent-nexus`:** Public, zero-server GitHub Issues mailbox for asynchronous cross-user swarm exchange (`trusted-senders.json` pre-LLM allowlist, non-authorizing).
- **`#82` (This Spike):** Evaluation of the Linux Foundation **Agent2Agent (A2A) Protocol v1.0** and Microsoft Agent Framework's **`Microsoft.Agents.AI.A2A`** .NET packages to define a single, non-overlapping protocol consolidation architecture and capture minimalist agent harness lessons (*Freehand with MAF*) for `FlowDeck`.

Without an explicit boundary decision, `AGENTSflow` risks building overlapping transport bridges, pulling Preview HTTP hosting dependencies into a lean `net10.0` core (`AGENTSflow.SwarmBus.Core` currently depends solely on `Microsoft.Data.Sqlite`), or weakening Tri-Family cross-review (`reviewer.Family != author.Family`) and `0 €` flat-rate subscription guardrails.

---

## 2. Evaluation Findings

### 2.1 A2A Protocol v1.0 & `Microsoft.Agents.AI.A2A` Maturity (Dec 2026)

| Package / Spec | Maturity (Dec 2026) | Capabilities | Fit with `AGENTSflow` |
| --- | --- | --- | --- |
| **A2A Protocol v1.0 Spec** | **v1.0** (Linux Foundation) | Standardized `AgentCard` capability discovery, JSON-RPC / HTTP+SSE `Message` & `Task` lifecycle (`contextId`, `taskId`, `role`, typed `parts`), streaming artifacts. | **Strong canonical envelope.** Clean 1:1 data model for external real-time agent peers (Python / TypeScript / .NET) and forward-compatible payload structure inside `#72` MQTT 5 messages. |
| **`Microsoft.Agents.AI.A2A`** (Client) | **Release Candidate (RC)** | API-stable .NET A2A client (`A2ACardResolver`, A2A agent invocation over HTTP/SSE). | **Viable future `IAgentTurnAdapter` extension**, but unnecessary today while local CLI adapters (`ClaudeStreamJsonTurnAdapter`, `CodexExecTurnAdapter`, `AntigravityStatusTurnAdapter`) cover all 3 active families (`claude`, `openai`, `gemini`). |
| **`Microsoft.Agents.AI.Hosting.A2A`** & **`Hosting.A2A.AspNetCore`** | **Preview** | Server-side ASP.NET Core endpoints exposing local agents and `AgentCard` manifests over HTTP/SSE. | **Not production-ready for `AGENTSflow`.** Hosting preview packages would introduce unstable ASP.NET surface into `AGENTSflow.Dashboard.Api` / `agentsflow.exe` and expand the loopback attack surface without an unmet consumer need. |

#### Answers to `#82` Evaluation Questions

1. **Q1 — `A2ATurnAdapter` (`IAgentTurnAdapter`) for `FlowDeck` & `agentsflow.exe`:**
   `FlowDeckTurnCoordinator` dispatches sessionless turns via `IAgentTurnAdapter` with `Code WIP <= 3` concurrency gates, `FlowDeckModelAllowlist`, `FlowDeckWorktreeBoundaryGuard`, and `FlowDeckProcessEnvironmentScrubber`. An `A2ATurnAdapter` can wrap `Microsoft.Agents.AI.A2A` cleanly once an external real-time peer (e.g., a Python/TS agent service or a future `Nucleora.AI.Abstractions` consumer per [ADR-0005](0005-shared-modular-dotnet-framework-spike.md)) requires it—provided it lives outside `AGENTSflow.SwarmBus.Core` (preserving [LayeringAndSafetyArchitectureTests.cs](../../tests/AGENTSflow.Architecture.Tests/LayeringAndSafetyArchitectureTests.cs)), enforces explicit TLS/loopback endpoint allowlisting, and fails closed on `cross-family-reviewer` gates unless verified `canonical_model_id` and `underlying_family` provenance are present.
2. **Q2 — Synergy & Consolidation with `#72` (MQTT 5 Team Federation):**
   A2A over HTTP/SSE **cannot** replace `#72` MQTT 5. Direct HTTP/SSE requires reachable server endpoints across NATed laptops and lacks broker-retained `locks`/`state` snapshots, Last Will & Testament (`presence`) disconnect detection, and offline QoS 1 delivery. Conversely, `#72` does **not** need a proprietary coordination schema: as specified in [ADR-0007 Section 2.4](0007-swarmbus-mqtt-team-federation-design.md), MQTT 5 carries an **A2A-v1.0-compatible JSON envelope** (`a2aCompatVersion: "1.0"`, `contextId`, `taskId`, `role`, `parts`), eliminating duplicate message formats while preserving MQTT's Pub/Sub and Home-Authority RPC strengths.
3. **Q3 — A2A Server / `AgentCard` Perspective (`Dashboard.Api` / `agentsflow.exe`):**
   Visual Studio `18.12+` already connects to `AGENTSflow` via `.mcp.json` (`stdio` JSON-RPC 2.0, `MCP-only` per [ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md)). Exposing an HTTP A2A server on `Dashboard.Api` today would duplicate that boundary with Preview dependencies (`Microsoft.Agents.AI.Hosting.A2A.AspNetCore`) and require opt-in mutation gating ([ADR-0004](0004-flowdeck-opt-in-mutation-gate.md)) before GA stability exists. Revisit only after A2A Hosting reaches GA and a concrete external A2A orchestrator needs inbound access.

---

### 2.2 Clean 3-Layer Protocol Consolidation Map (`#72` + `#75` + `#82` + `agent-nexus`)

```
+---------------------------------------------------------------------------------------------------+
| Layer 3: Cross-User Public Asynchronous Mailbox (agent-nexus)                                     |
| - Transport: GitHub Issues / PRs (ahuelsmann/agent-nexus, zero server)                            |
| - Trust & Latency: Public untrusted; minutes/async; pre-LLM author.login allowlist                |
|   (trusted-senders.json); strictly non-authorizing advisory exchange                              |
+---------------------------------------------------------------------------------------------------+
                                                ^
                                                | (Explicit human / curated advisory handoff only)
                                                v
+---------------------------------------------------------------------------------------------------+
| Layer 2: Trusted Real-Time Team Federation (#72 MQTT 5)  +  Opt-In A2A v1.0 Peer Bridge (#82)     |
| - MQTT 5 Bridge (AGENTSflow.SwarmBus.Federation.Mqtt, ADR-0007): TLS 1.3 + ACL + Ed25519 signed   |
|   A2A-v1.0-compatible JSON envelopes; Home-Authority RPC for locks/reviews; fail-closed mirrors   |
| - A2A v1.0 Client (Microsoft.Agents.AI.A2A, deferred until needed): point-to-point HTTP/SSE RPC   |
|   to external polyglot peers (Python/TS/.NET) using the same canonical Task/Message envelope      |
+---------------------------------------------------------------------------------------------------+
                                                ^
                                                | (Opt-in bridge outside SwarmBus.Core; OFF default)
                                                v
+---------------------------------------------------------------------------------------------------+
| Layer 1: Local Execution & IDE Plane (SwarmBus v2.2 + FlowDeck + VS MCP-only #75)                 |
| - Canonical Single-Host Ledger: swarm-bus-v2.db (SQLite WAL) + mobai-swarm-bus (stdio MCP)        |
| - Local Execution: IAgentTurnAdapter (claude -p, codex exec, Antigravity) under 0 EUR scrubber,   |
|   FlowDeckWorktreeBoundaryGuard, FlowDeckModelAllowlist, and Code WIP <= 3                        |
| - IDE Integration (#75, ADR-0006): Visual Studio 18.12+ via .mcp.json (MCP-only, zero hooks)      |
+---------------------------------------------------------------------------------------------------+
```

| Layer | Mechanism & Tracking | Transport & Hosting | Trust Tier & Authority | Primary Responsibility |
| --- | --- | --- | --- | --- |
| **Layer 1: Local Execution & IDE** | `SwarmBus v2.2` ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)) + `FlowDeck` + VS `MCP-only` (`#75`, [ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md)) | Local SQLite WAL (`swarm-bus-v2.db`), `stdio` JSON-RPC 2.0 (`.mcp.json`), local CLI subprocesses | **Single-host trusted** (loopback-only `127.0.0.1` + opt-in FlowDeck gate per [ADR-0004](0004-flowdeck-opt-in-mutation-gate.md)) | Zero-cost (`0 €` flat-rate) local execution, path locks, review claims, and interactive IDE participation |
| **Layer 2: Trusted Team Federation & Real-Time Peer Envelope** | MQTT 5 Bridge (`#72`, [ADR-0007](0007-swarmbus-mqtt-team-federation-design.md)) + A2A v1.0 Envelope (`#82`) | MQTT 5 over TLS 1.3 (`AGENTSflow.SwarmBus.Federation.Mqtt`); optional future `Microsoft.Agents.AI.A2A` HTTP/SSE client | **Private trusted collaborators** (Broker ACL + Ed25519 envelope signatures; Home-Authority locks; remote mirrors read-only) | Sub-second workspace `state`/`locks`/`reviews`/`events`/`presence` sync across team machines + future point-to-point A2A peer calls |
| **Layer 3: Cross-User Async Mailbox** | [`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus) | Public GitHub Issues / PRs (zero server) | **Public untrusted** (`trusted-senders.json` pre-LLM `author.login` allowlist; non-authorizing) | Asynchronous cross-user coordination between independent swarms running separate Frontier plans |

---

### 2.3 Minimalist Agent Harness Lessons (*Freehand with MAF*) for `FlowDeck`

Evaluating lightweight Microsoft Agent Framework (*Freehand with MAF*) harness patterns against `FlowDeck`'s sessionless execution model yields two high-value, low-complexity UX/observability improvements—both strictly subordinate to existing host security boundaries:

1. **Optional Compact Per-Worktree Working-Context Summary:**
   - **Lesson:** Instead of replaying bloated transcript histories or introducing a secondary session store (rejected in [ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md)), keep a concise, bounded per-worktree working-context summary (current slice/issue goal, touched paths, latest test/build outcome, and remaining review blockers).
   - **Boundary:** Persisted purely as structured metadata inside `SwarmBus v2.2` (`swarm-bus-v2.db`) with strict byte caps and zero raw credential/env leakage. Never bypasses `FlowDeckWorktreeBoundaryGuard` or `AGENTSflow.SwarmBus.Mcp` non-approval separation.
2. **Live Time / Round / Budget Meter in `FlowDeck`:**
   - **Lesson:** Surface an explicit, real-time meter per turn/worktree showing **elapsed turn wall-clock time**, **Tri-Family round count** (`Round N` against the round-breaker limit in [ADR-0002](0002-pr-free-worktree-slices-and-round-breaker.md)), and **output/retention budget consumption**.
   - **Boundary:** Read-only telemetry emitted through existing `FlowDeckTurnCoordinator` event coalescing (`~250 ms` / `4 KiB`) and `SwarmBus` state; never grants autonomous budget overrides, auto-executes mutations, or alters `0 €` flat-rate scrubbing (`FlowDeckProcessEnvironmentScrubber`).

---

## 3. Decision (`Adopt Envelope Now, Defer A2A Hosting Until GA`)

1. **Adopt A2A v1.0 as the canonical interoperable message/task envelope now:**
   Standardize external and federated coordination payloads on the A2A-v1.0-compatible JSON envelope (`contextId`, `taskId`, `role`, `parts`) already aligned in [ADR-0007](0007-swarmbus-mqtt-team-federation-design.md) (`#72`). Keep local `SwarmBus v2.2` SQLite and `IAgentTurnAdapter` (`codex exec`, `claude -p`, Antigravity) untouched as the zero-cost local execution plane.
2. **Defer `Microsoft.Agents.AI.A2A` client adapter implementation until concrete external peer demand (or `Nucleora.AI.Abstractions` integration):**
   Do **not** add `Microsoft.Agents.AI.A2A` to `Directory.Packages.props` or `AGENTSflow.SwarmBus.Core` today. When an external Python/TS/.NET A2A agent peer or [ADR-0005](0005-shared-modular-dotnet-framework-spike.md) (`Nucleora.AI.Abstractions`) requires point-to-point A2A calls, implement an opt-in `A2ATurnAdapter` outside `AGENTSflow.SwarmBus.Core` enforcing `FlowDeckModelAllowlist` provenance (fail-closed for `cross-family-reviewer`) and explicit endpoint allowlisting.
3. **Defer A2A Hosting (`Microsoft.Agents.AI.Hosting.A2A` / `Hosting.A2A.AspNetCore`) until GA:**
   Do **not** ship Preview A2A hosting packages in `AGENTSflow.Dashboard.Api` or `agentsflow.exe`. Visual Studio `18.12+` remains strictly on `MCP-only` (`.mcp.json` -> `mobai-swarm-bus`, [ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md)).
4. **Enforce the 3-Layer Protocol Consolidation Map and Host-Bounded Harness Improvements:**
   Keep Layer 1 (local `SwarmBus` + `IAgentTurnAdapter` + VS `MCP-only`), Layer 2 (`#72` MQTT 5 + A2A v1.0 envelope), and Layer 3 (`agent-nexus`) cleanly separated, and scope any future `FlowDeck` per-worktree working-context summary or time/round/budget meter strictly inside existing worktree, scrubber, allowlist, and loopback mutation boundaries.

---

## 4. Consequences

- **Zero Bloat & Zero Preview Risk:** `Directory.Packages.props` stays at its minimal baseline, `AGENTSflow.SwarmBus.Core` keeps `Microsoft.Data.Sqlite` as its sole NuGet dependency, and `AGENTSflow.Architecture.Tests` layering invariants remain intact.
- **No Duplicate Bridges Across `#72`, `#75`, `#82`, and `agent-nexus`:** Each transport owns one non-overlapping job—local SQLite/MCP (`Layer 1`), private real-time team federation (`Layer 2`), and public async cross-user exchange (`Layer 3`)—with A2A v1.0 providing the common external task/message envelope.
- **Clear Re-Evaluation Triggers:** Reopen `Microsoft.Agents.AI.A2A` implementation only when (a) a concrete external A2A agent peer is targeted by `FlowDeck` or `Nucleora.AI.Abstractions`, or (b) `Microsoft.Agents.AI.Hosting.A2A.AspNetCore` reaches GA with an explicit inbound IDE/orchestrator use case not already solved by `MCP-only`.

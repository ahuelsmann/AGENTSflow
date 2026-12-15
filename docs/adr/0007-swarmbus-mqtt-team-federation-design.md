# ADR-0007: SwarmBus v2.2 Multi-Machine & Team Federation via MQTT 5 (Design Note)

- **Status:** Accepted (Maintainer Go — Implemented in `AGENTSflow.SwarmBus.Federation.Mqtt`, `Closes #72`)
- **Date:** 2026-12-15
- **Risk Class:** `Class H` (Design Note + Explicit Maintainer Go Required Before Implementation)
- **Tracking:** `AGENTSflow #72` (`Refs #72`), cross-referenced with `AGENTSflow #82` (`Microsoft.Agents.AI.A2A` protocol spike), `AGENTSflow #89` (`Miko`), [ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md), [ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md), and [`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus)

---

## 1. Context & Problem Statement

`AGENTSflow` coordinates multi-model swarms across Claude Code, Codex CLI, Antigravity, and Visual Studio using `SwarmBus v2.2` ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)), where [`SwarmBusStore`](../../src/AGENTSflow.SwarmBus.Core/Store/SwarmBusStore.cs) persists messages, path locks (`locks`), review leases (`review_claims`), work queues (`work_queue`), sessions (`agent_sessions`), and project state (`project_state`) in a local SQLite WAL database (`swarm-bus-v2.db`, resolved via [`AgentsFlowEnvironment`](../../src/AGENTSflow.SwarmBus.Core/Contracts/AgentsFlowEnvironment.cs)).

Today this architecture is strictly single-host:
- All agents share one local SQLite file (`%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db`).
- The Dashboard (`AGENTSflow.Dashboard.Api`) binds to `127.0.0.1:5179` (with optional read-only Home-LAN mobile view via `-Lan`).
- External async collaboration with other users' swarms exists only via GitHub issues (`AGENTSflow #89` for `Miko`, and [`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus) for cross-user mailbox exchange).

**Goal (`#72`):** Enable trusted collaborators (e.g., the maintainer and a colleague bringing their own frontier subscriptions and local agents) across **multiple machines** (including a Linux VM and developer workstations) to coordinate shared workspaces in near real time—without sacrificing local offline resilience, SQLite transactional integrity, or zero-trust prompt-injection boundaries.

**Non-Goal (This ADR):** No federation code, NuGet dependency, or SQLite schema migration is implemented yet. This ADR defines the target architecture, security boundary, A2A v1.0 alignment, and open decisions requiring explicit **Maintainer Go**.

---

## 2. Architecture Decision Overview

```
+---------------------------------------+         MQTT 5 (TLS 1.3 + ACL)         +---------------------------------------+
| Host A: Home Authority (e.g. Linux VM)| <====================================> | Host B: Collaborator Workstation      |
|                                       |    agentsflow/{team}/{ws}/{kind}       |                                       |
|  Local Agents (MCP / CLI / FlowDeck)  |                                        |  Local Agents (MCP / CLI / FlowDeck)  |
|                 |                     |        +----------------------+        |                 |                     |
|                 v                     |        |   MQTT 5 Broker      |        |                 v                     |
|    AGENTSflow.SwarmBus.Core           | <----> |  (Mosquitto / EMQX)  | <----> |    AGENTSflow.SwarmBus.Core           |
|    (swarm-bus-v2.db, SQLite WAL)      |        |  - TLS 1.3 (8883)    |        |    (swarm-bus-v2.db, SQLite WAL)      |
|                 ^                     |        |  - Per-user Topic ACL|        |                 ^                     |
|                 |                     |        |  - Retained / QoS 1  |        |                 |                     |
|                 v                     |        +----------------------+        |                 v                     |
|  AGENTSflow.SwarmBus.Federation.Mqtt  |                                        |  AGENTSflow.SwarmBus.Federation.Mqtt  |
|  (Authoritative for Locks & Claims)   |                                        |  (Mirror + Fail-Closed Req/Resp Client)|
+---------------------------------------+                                        +---------------------------------------+
```

### 2.1 Local-First SQLite + Optional MQTT 5 Bridge

1. **Local-First SQLite Remains Canonical Locally:**
   - Every participant retains their local transactional SQLite `swarm-bus-v2.db` ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)).
   - Local MCP tools (`AGENTSflow.SwarmBus.Mcp`), CLI turns, and the loopback Dashboard continue operating with zero network latency and full offline capability for un-federated or local-only work.
   - SQLite files are **never** placed on SMB/NFS/cloud-synced folders; cross-machine state moves exclusively as explicit, schema-validated messages.

2. **Dedicated Optional Bridge (`AGENTSflow.SwarmBus.Federation.Mqtt`):**
   - Federation is implemented as an **opt-in, standalone bridge process / host service** (`AGENTSflow.SwarmBus.Federation.Mqtt`, `net10.0`), leaving `AGENTSflow.SwarmBus.Core` strictly local/SQLite-only (preserving the layering invariants enforced in [`LayeringAndSafetyArchitectureTests.cs`](../../tests/AGENTSflow.Architecture.Tests/LayeringAndSafetyArchitectureTests.cs)).
   - Default configuration keeps federation **disabled (`OFF`)**. Only explicitly allowlisted `workspace_id` values participate in MQTT mirroring.

3. **MQTT 5 Topic Hierarchy & Protocol Primitives:**

   Canonical topic root: `agentsflow/{team}/{workspace}/{kind}`

   | `{kind}` | MQTT 5 Features | Purpose & Semantics |
   | --- | --- | --- |
   | `state` | **Retained Message**, QoS 1 | Latest workspace coordination summary (`project_state` projection: active goal/slice, `lifecycle_phase`, `round_number`, Tri-Family statuses, shared-memory Git commit SHA pointer). |
   | `locks` | **Retained Message**, QoS 1 | Read-only mirror snapshot of active `bus_locks` leases (`path_pattern`, `owner`, `lease_epoch`, `expires_at_utc`) published solely by the workspace's Home Authority. |
   | `reviews` | **Retained Message**, QoS 1 | Read-only mirror snapshot of `bus_review_claim` slots (`pr_number` / `issue_number`, `head_sha`, `role`, `status`, `verdict`) published solely by the Home Authority. |
   | `events` | **QoS 1 + Persistent Session** (`CleanStart = false`, bounded `SessionExpiryInterval`) | Append-only coordination events (e.g., review verdicts, handoff signals, `work_queue` notifications) delivered reliably to offline/reconnecting participants within retention bounds. |
   | `presence` | **Last Will & Testament (LWT)** + Retained Message | Per-node/per-agent online/offline presence (`agentsflow/{team}/{workspace}/presence/{nodeId}`), replacing cross-machine heartbeat polling of `agent_sessions`. |
   | `authority/req` & `authority/resp/{nodeId}` | **Correlation Data + Response Topic** (MQTT 5 Request/Response), QoS 1, non-retained | Synchronous/timeout-bounded RPC channel for lock and review-claim mutations routed to the workspace's Home Authority. |
   | `queue` (optional) | **Shared Subscriptions** (`$share/{group}/agentsflow/{team}/{workspace}/queue`) | Opt-in distributed worker claim notifications for `work_queue` items (still finalized via Home Authority lease confirmation). |

4. **Transport Security:**
   - Mandatory **TLS 1.3** (`mqtts://`, port `8883`; plain `mqtt://` rejected except explicit loopback test harnesses).
   - **Per-user Topic ACLs** enforced at the broker: participants can publish only under their authenticated identity (`presence/{nodeId}`, `events`, `authority/req`), while **only the designated Home Authority identity** has `PUBLISH` permission on `locks`, `reviews`, and `state` authoritative snapshots.

---

### 2.2 Distributed Locks & Claims (Home-Authority Model)

MQTT 5 provides ordered per-connection delivery and retained state, **not** distributed ACID transactions or atomic multi-path compare-and-set. Meanwhile, [`SwarmBusStore`](../../src/AGENTSflow.SwarmBus.Core/Store/SwarmBusStore.Locks.cs) guarantees atomic overlap detection across glob/prefix `path_pattern` entries (`UNIQUE(workspace_id, path_pattern)`) and single-holder review slots (`UNIQUE(workspace_id, pr_number, head_sha, role)` in [`SwarmBusStore.ReviewClaims.cs`](../../src/AGENTSflow.SwarmBus.Core/Store/SwarmBusStore.ReviewClaims.cs)) using local SQLite `BEGIN IMMEDIATE` transactions.

To preserve those invariants without distributed consensus complexity (Raft/etcd):

1. **One Home Authority per Federated Workspace:**
   - Each federated `workspace_id` designates exactly **one Home Authority node** (for example, the maintainer's Linux VM or primary host) in workspace federation config.
   - The Home Authority's local `swarm-bus-v2.db` is the sole canonical ledger for `bus_locks` and `bus_review_claim` in that workspace.

2. **MQTT 5 Request/Response Mutation Flow:**
   - When a remote node calls `bus_locks(claim | release)` or `bus_review_claim(claim | complete | release)` on a federated workspace, its local bridge sends a signed request to `agentsflow/{team}/{workspace}/authority/req` with MQTT 5 `ResponseTopic = agentsflow/{team}/{workspace}/authority/resp/{nodeId}` and a unique `CorrelationData` token.
   - The Home Authority executes the request inside `SwarmBusStore`'s `BEGIN IMMEDIATE` transaction, increments a monotonic `lease_epoch` / fencing token, replies via `ResponseTopic`, and republishes the updated retained snapshot on `locks` or `reviews`.

3. **Read-Only Mirrors & Fail-Closed Disconnect Behavior:**
   - Remote nodes store incoming `locks` and `reviews` snapshots locally as **read-only mirrored projections** (tagged with `authority_node`, `lease_epoch`, and `mirrored_at_utc`—never writable locally).
   - **Fail-Closed Rule:** If a remote node cannot reach the broker or the Home Authority does not acknowledge within the bounded RPC timeout (e.g., `5s`), lock and review-claim mutations **fail closed** (error returned to the agent; work on shared federated paths does not proceed silently). Remote nodes **never** self-promote to authority on disconnect, preventing split-brain overlapping edits.
   - **Lease TTL Recovery:** All distributed locks and review claims carry bounded TTLs (`ttl_minutes`, clamped to existing `SwarmBusConstants` bounds) so crashed remote nodes expire deterministically at the Home Authority without manual DB surgery.

---

### 2.3 Zero-Trust Security & Anti-Prompt-Injection Boundary

Aligned with [`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus) and [manifest.md](../../manifest.md):

1. **Strict Metadata-Only Default Allowlist:**
   - By default, the MQTT bridge shares **only structured coordination metadata**:
     - `workspace` (`workspace_id`), `issueNumber`, `prNumber`, `headSha`, `status` / `lifecyclePhase`, `lockedPaths`, `verdict` (`PASS` / `FAIL` / `BLOCKED`), `roundNumber`, `role`, `sender` (`nodeId` + `actor`), `timestampUtc`, `leaseEpoch`.
   - **Strictly Excluded (Never Transmitted by Default):**
     - Raw LLM prompts, chat transcripts, or tool traces.
     - Credentials, API keys, PATs, `.env*` files, private keys, or local home-directory paths.
     - Unapproved private repository file contents, patches, or diffs (code moves via Git push/fetch to authorized remotes, never via MQTT payloads).

2. **Pre-LLM Envelope Verification & Sanitization:**
   - Every inbound MQTT payload passes deterministic validation **before** entering SQLite or any LLM context:
     1. **Broker ACL + Identity Binding:** Broker enforces mTLS / user ACL per topic.
     2. **Cryptographic Envelope Signature:** Payload carries `senderId`, `keyId`, `issuedAtUtc`, `nonce`, and a detached signature (e.g., Ed25519 over canonical JSON) verified against a local `trusted-peers` key allowlist; expired or replayed nonces are dropped.
     3. **Strict Schema & Size Cap:** Bounded JSON payload size (e.g., `<= 16 KiB` for coordination events), strict allowlisted fields, and rejection of unknown properties or raw Markdown/instruction smuggling fields.

3. **Foreign Messages Are Untrusted Advisory Data:**
   - All mirrored messages from foreign machines/users are persisted and surfaced to agents inside an explicit untrusted envelope (`origin: "federated-peer"`, `authoritative: false`).
   - Foreign messages **never** auto-execute shell commands, edit local files, merge to `main`, change `swarm.config.json`, or bypass local human-in-the-loop gates.
   - **Shared Agent Memory (`#72` 2026-12-14 Note):** Canonical shared rules and maintainer/team preferences stay versioned in Git repositories (e.g., `AGENTS.md`, `docs/developer/MAINTAINER-PREFERENCES.md`, `manifest.md`), keeping personal preferences separate from shared team rules. MQTT may carry only lightweight sync pointers (e.g., `preferencesSha`), never raw private tool memory blobs.

4. **Cross-Family Governance Parity (`ADR-0006` Alignment):**
   - Any federated `reviews` claim or `verdict` contributing toward `Class M`/`H` Tri-Family gates MUST carry explicit `canonical_model_id` and `underlying_family` provenance (preventing opaque `"auto"` / `"fusion"` aliases, consistent with [ADR-0006](0006-vs-byom-copilot-sdk-adapter-spike.md)), and the local workspace policy decides whether remote collaborator reviews satisfy local gate requirements.

---

### 2.4 A2A Protocol v1.0 & `agent-nexus` Convergence

`AGENTSflow #82` evaluates **Linux Foundation A2A Protocol v1.0** (`Microsoft.Agents.AI.A2A` RC / `Microsoft.Agents.AI.Hosting.A2A.AspNetCore` preview). Rather than creating competing message formats, the MQTT 5 bridge adopts an **A2A-aligned JSON envelope** while keeping transport responsibilities cleanly separated:

#### Three-Way Architecture Separation

| Mechanism | Transport & Hosting | Latency & Trust Tier | Primary Role |
| --- | --- | --- | --- |
| **`agent-nexus`** ([repo](https://github.com/ahuelsmann/agent-nexus)) | GitHub Issues / PRs (zero server, public repo) | Minutes / asynchronous; **public untrusted** (`trusted-senders.json` pre-LLM allowlist) | Cross-user advisory mailbox for external swarms running their own plans |
| **MQTT 5 Bridge (`#72`)** | MQTT 5 Broker over TLS 1.3 (`AGENTSflow.SwarmBus.Federation.Mqtt`) | Sub-second + QoS 1 offline queue; **private trusted collaborators** (ACL + signed envelopes) | Real-time multi-machine coordination (`state`, `locks`, `reviews`, `events`, `presence`) |
| **A2A Protocol v1.0 (`#82`)** | HTTP / SSE + `AgentCard` (`Microsoft.Agents.AI.A2A`) | Synchronous / streaming RPC; **point-to-point agent invocation** | Standardized `Agent <-> Agent` task delegation & `FlowDeck` adapter contract (`IAgentTurnAdapter`) |

#### Forward-Compatible MQTT JSON Payload Envelope

Payloads use an A2A-compatible envelope so coordination events and future A2A `Task`/`Message` artifacts share one canonical schema without forcing an HTTP server onto every workstation:

```json
{
  "specVersion": "agentsflow.fed.v1",
  "a2aCompatVersion": "1.0",
  "messageId": "01946a10-7b2e-7c4d-9e11-3a4b5c6d7e8f",
  "correlationId": "01946a10-7b2e-7c4d-9e11-000000000001",
  "kind": "coordination-event",
  "workspace": "agentsflow",
  "team": "core",
  "issuedAtUtc": "2026-12-15T12:30:00Z",
  "sender": {
    "nodeId": "vm-linux-01",
    "actor": "cross-family-reviewer",
    "modelFamily": "openai",
    "canonicalModelId": "gpt-6.2-sol",
    "keyId": "ed25519:team-key-01"
  },
  "a2a": {
    "contextId": "agentsflow/issue-72",
    "taskId": "review-72-round-1",
    "role": "agent",
    "parts": [
      {
        "kind": "data",
        "mimeType": "application/vnd.agentsflow.coord+json",
        "data": {
          "eventType": "review-verdict",
          "issueNumber": 72,
          "prNumber": null,
          "headSha": "0123456789abcdef0123456789abcdef01234567",
          "status": "In review",
          "verdict": "PASS",
          "roundNumber": 1,
          "lockedPaths": ["docs/adr/0007-*"],
          "leaseEpoch": 42
        }
      }
    ]
  },
  "signature": "base64url-ed25519-signature"
}
```

**Why MQTT + A2A Envelope (instead of A2A HTTP/SSE alone for `#72`):**
A2A v1.0 over HTTP/SSE requires reachable server endpoints and does not natively provide broker-retained `locks`/`state` snapshots, LWT disconnect detection, or offline QoS 1 fan-out across NATed developer laptops. Embedding A2A `contextId` / `taskId` / `parts` inside MQTT 5 messages gives immediate Pub/Sub resilience while making future `Microsoft.Agents.AI.A2A` bridging (`#82`) a direct 1:1 mapping.

---

## 3. Open Decisions Required for Maintainer Go (`Class H` Gate)

No implementation slices will start until the maintainer confirms the four decisions below:

| # | Decision Topic | Options Evaluated | Recommended Default | Maintainer Choice |
| --- | --- | --- | --- | --- |
| **D1** | **MQTT 5 Broker Location & Software** | **A.** Self-hosted **Eclipse Mosquitto** on maintainer Linux VM (Docker + TLS 1.3 + dynamic security / ACL file)<br>**B.** Self-hosted **EMQX** on Linux VM (richer built-in dashboard/ACL UI, heavier footprint)<br>**C.** Managed cloud MQTT broker (e.g., HiveMQ Cloud) | **Option A (Mosquitto on Linux VM)** for minimal footprint, zero external SaaS cost, and full ACL/TLS control (upgradeable to EMQX later with zero protocol change) | `Pending` |
| **D2** | **Shared Payload Scope** | **A.** **Coordination metadata only** (`workspace`, `issueNumber`, `status`, `lockedPaths`, `verdict`, `headSha`, `roundNumber`)<br>**B.** Metadata + **opt-in sanitized handoff summaries** (short plain-text review notes, no raw prompts/diffs) per workspace flag | **Option A (Metadata only)** by default in Slice 1–2; revisit **B** only via explicit per-workspace opt-in | `Pending` |
| **D3** | **Colleague GitHub & Kanban (`Project #5`) Permissions** | **A.** Colleague added as **GitHub Collaborator** (write to feature branches + `Project #5` status updates directly via `gh`)<br>**B.** Colleague works on **fork / PRs** while the Home Authority's local automation syncs `Project #5` status | **Option A** for trusted 2-person core team (matches `direct-to-main` / shared project board); **Option B** for external/occasional contributors | `Pending` |
| **D4** | **Peer Authentication & Envelope Signing** | **A.** TLS 1.3 server cert + per-user MQTT credentials + **Ed25519 signed envelopes** (`trusted-peers.json`)<br>**B.** Mutual TLS (**mTLS** client certs) + Ed25519 signed envelopes | **Option A** for fast onboarding (username/password over TLS 1.3 + Ed25519 app-layer keys), with **mTLS** optional hardening | `Pending` |

---

## 4. Proposed Phased Implementation Plan (Post-Go Only)

Once Maintainer Go is recorded on `#72`:

1. **Slice 1 — Contracts, Envelope & Security Gate (`AGENTSflow.SwarmBus.Federation.Mqtt`):**
   - Introduce `FederationEnvelope`, strict metadata allowlist validator, Ed25519 signature verifier, and pre-LLM untrusted wrapping, with unit tests for injection/spoofing/oversized payload rejection.
2. **Slice 2 — Home-Authority Lock & Review-Claim RPC:**
   - Implement MQTT 5 Request/Response (`CorrelationData` / `ResponseTopic`) lock & review-claim forwarding into `SwarmBusStore`, read-only mirror tables/projections, lease epoch fencing, and fail-closed timeout tests.
3. **Slice 3 — Bridge Daemon & Broker Operations:**
   - Wire `AGENTSflow.SwarmBus.Federation.Mqtt` into `agentsflow` CLI / daemon (`src/AGENTSflow.Cli` / `AGENTSflow.Scheduler.Core`) with `presence` LWT, QoS 1 persistent sessions, and a hardened TLS 1.3 + ACL Mosquitto reference setup.
4. **Slice 4 — Read-Only Dashboard Federation Indicator:**
   - Surface peer connection state (`Connected` / `Disconnected — Fail-Closed`), Home Authority identity, and `[Federated Mirror]` badges in `AGENTSflow.Dashboard.Api` / `Web` without altering local loopback-first defaults.

---

## 5. Consequences

- **Zero Risk Before Go:** `SwarmBusStore`, `swarm-bus-v2.db` schema v4, and `AGENTSflow.SwarmBus.Core` remain completely untouched until Maintainer Go resolves `D1`–`D4`.
- **Clean Architectural Boundaries:** Keeping MQTT out of `AGENTSflow.SwarmBus.Core` preserves zero-network deterministic unit tests and `LayeringAndSafetyArchitectureTests.cs`.
- **Unified Ecosystem Story:** Clearly positions `agent-nexus` (public async mailbox), `#72` MQTT 5 (real-time team coordination plane), and `#82` A2A v1.0 (agent invocation protocol & shared envelope semantics) without duplicate bridges.

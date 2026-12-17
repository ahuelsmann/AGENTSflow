# ADR-0006: Visual Studio BYOM, Copilot CLI, and Copilot SDK 2.0 Adapter Spike

- **Status:** Accepted (`2026-12-15`)
- **Date:** 2026-12-15
- **Tracking:** `AGENTSflow #75`

## Context

Visual Studio 2026 (`18.12+`) transitioned Copilot Chat / Agent Mode onto the shared **Microsoft Copilot SDK** harness and introduced General Availability for **Bring Your Own Model (BYOM)**, **Copilot Fusion** dynamic model orchestration (`Single` / `Cascade` / `Critique` routing across effort levels), and **Microsoft Copilot SDK 2.0** (a Rust-backed multi-tenant runtime hosting isolated persistent sessions). In parallel, **GitHub Copilot CLI** (`1.0.126-4` class releases; `1.0.104-3` verified locally) supports non-interactive `-p` execution, `--output-format json` (JSONL), BYOK/BYOM environment configuration (`COPILOT_PROVIDER_*`), and local OpenTelemetry file export.

`AGENTSflow` already connects Visual Studio `18.12+` Agent Mode to `mobai-swarm-bus` via standard `.mcp.json` (`stdio` JSON-RPC 2.0; see [Visual Studio MCP integration](../visual-studio-mcp.md)). This architecture spike evaluates whether Visual Studio BYOM, Copilot CLI, or Copilot SDK 2.0 should be added as an optional `FlowDeck` provider adapter (`IAgentTurnAdapter` in [AgentTurnContracts.cs](../../src/AGENTSflow.SwarmBus.Core/FlowDeck/AgentTurnContracts.cs)) without compromising:

1. The sessionless Tri-Family (`Architect` / `Systems` / `Creative` across Anthropic, OpenAI, and Google; legacy `P1`/`P2`/`P3` aliases) quorum model ([ADR-0001](0001-sessionless-tri-family-and-smart-council.md)).
2. `SwarmBus v2.2` SQLite as the single source of truth ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)).
3. Loopback-only / `0 €` flat-rate privacy and spend guardrails ([ADR-0004](0004-flowdeck-opt-in-mutation-gate.md)).

---

## Evaluation Findings

### 1. Local Telemetry: Can VS 18.12+ / Copilot SDK 2.0 / Copilot CLI expose reliable Dashboard telemetry without invasive hooks?

| Surface | Local Telemetry / Storage Mechanism | Reliability for `AGENTSflow` Dashboard | Verdict |
| --- | --- | --- | --- |
| **Visual Studio `18.12+` Agent Mode (GUI)** | Embedded Copilot harness writes internal state to `%LOCALAPPDATA%\Microsoft\VisualStudio\CopilotCli\` (`session-state\*\events.jsonl`, `session-store.db`, `logs\`) and IDE traces to `%TEMP%\VSGitHubCopilotLogs\`. | **Unreliable / Brittle.** No documented, versioned local REST/IPC status API exists for external monitors without an invasive VSIX extension. `session-store.db` WAL locks and internal `events.jsonl` layout are undocumented internal implementation details. | **Do NOT scrape VS internals.** |
| **GitHub Copilot CLI (`1.0.126-4` / `1.0.104-3`)** | (a) Non-interactive `stdout` JSONL via `copilot -p ... --output-format json` + `--usage-output-file <path>`; (b) local OTel file exporter (`COPILOT_OTEL_ENABLED=true`, `COPILOT_OTEL_EXPORTER_TYPE=file`, `COPILOT_OTEL_FILE_EXPORTER_PATH=<path>`); (c) internal `~/.copilot/session-state/*/events.jsonl`. | **Parseable only for FlowDeck-owned CLI turns.** `stdout` JSONL and OTel file export work cleanly without prompt-content capture (`OTEL_INSTRUMENTATION_GENAI_CAPTURE_MESSAGE_CONTENT` defaults to off). Known `1.0.126` caveats: terminal `result.usage` omits granular token counts (requiring OTel for token telemetry), and aggressive secret-redaction filters can alter JSON fields (e.g., `sessionId` / `"Bearer "` snippets). | **Usable only inside a managed subprocess adapter.** |
| **Microsoft Copilot SDK 2.0** | In-process SDK session event callbacks and lifecycle hooks inside the host process (Rust-backed shared runtime + `session-store.db`). | **No out-of-process feed.** Telemetry is observable only if `AGENTSflow` hosts the SDK runtime directly or a host bridges callbacks into `SwarmBus`. | **Not a passive Dashboard source.** |
| **Visual Studio via `.mcp.json` (`mobai-swarm-bus`)** | Explicit SwarmBus tool telemetry (`bus_project_sync`, `bus_start_work`, `bus_sessions`, `bus_finish_work`, `bus_review_claim`) stored in `swarm-bus-v2.db`. | **100% reliable, zero-hook, schema-governed.** Already monitored by `Dashboard.Api` (`1s` SignalR live telemetry loop). | **Primary telemetry boundary.** |

**Answer to Q1:** Visual Studio `18.12+` Agent Mode GUI cannot expose reliable, contract-stable local status telemetry to the `AGENTSflow` Dashboard without invasive VSIX hooks or brittle scraping of `%LOCALAPPDATA%\Microsoft\VisualStudio\CopilotCli\`. Reliable local telemetry comes either from **MCP tool calls into `mobai-swarm-bus`** (for interactive VS sessions) or from **Copilot CLI `--output-format json` / OTel file export** when `FlowDeck` itself spawns a headless turn.

---

### 2. Cross-Family Independence: How do BYOM and Copilot Fusion interact with `reviewer.Family != author.Family`?

`AGENTSflow` governance ([agentsflow-agent-network.md](../../agents/antigravity/rules/agentsflow-agent-network.md), [allowed-models.md](../allowed-models.md)) enforces two non-negotiable invariants:
- A `cross-family-reviewer` must belong to a **different model family** (`openai`, `claude`, `gemini`) than the `slice-builder` (`reviewer.Family != author.Family`).
- Every `Class M`/`H` slice and release/OSS/security/legal gate requires `PASS` from all eligible non-writing Frontier families (`GPT-6.2 Sol`, `Claude Opus 5.5`, `Gemini 4 Carbon` outside writer families; writer family contributes implementation evidence and never self-approves), while `FlowDeckModelAllowlist` restricts dispatch to the **8 approved models** (and bans `Claude Fable 5.2` everywhere).

BYOM and Copilot Fusion introduce **three concrete integrity risks** if left unguarded:

1. **Disguised Same-Family Self-Review (`Copilot Fusion` / `--model auto`):** Copilot Fusion dynamically routes prompts across `Single`, `Cascade`, and `Critique` pipelines by effort level (`Standard` / `High` / `Max`) rather than pinning a single deterministic model family. An OpenAI-authored slice dispatched to Copilot `auto`/Fusion could silently be reviewed by an OpenAI model (or vice versa), violating cross-family independence behind an opaque `"copilot"` or `"auto"` label.
2. **Opaque BYOM Wire-Model Aliases (`COPILOT_PROVIDER_WIRE_MODEL` / Custom Endpoints):** BYOM allows arbitrary endpoints (`COPILOT_PROVIDER_BASE_URL`) and custom deployment names (`COPILOT_PROVIDER_WIRE_MODEL`, Azure deployments, or local Ollama/Foundry Local aliases). Without canonical mapping onto `FlowDeckModelAllowlist`, `FlowDeck` cannot determine the true `underlying_family` (`openai` vs. `claude` vs. `gemini`) or enforce the `Claude Fable 5.2` prohibition.
3. **`0 €` Flat-Rate Scrubber Bypass:** [FlowDeckProcessEnvironmentScrubber.cs](../../src/AGENTSflow.SwarmBus.Core/FlowDeck/FlowDeckProcessEnvironmentScrubber.cs) currently strips `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `GEMINI_API_KEY`, and `GOOGLE_API_KEY`. Copilot CLI BYOM uses separate variables (`COPILOT_PROVIDER_API_KEY`, `COPILOT_PROVIDER_BEARER_TOKEN`, `COPILOT_PROVIDER_API_KEY_COMMAND`, `COPILOT_PROVIDER_HEADERS`) that would bypass the existing scrubber unless explicitly added.

**Mandatory Guardrails for Any BYOM / Copilot Integration:**
- **Ban `auto` / Fusion on Review & Quorum Gates:** Copilot `auto` / Fusion routing MUST NEVER satisfy `cross-family-reviewer`, `bus_review_claim`, or Tri-Family quorum checks.
- **Strict Model-Family Provenance Tagging (Fail-Closed):** Any BYOM or Copilot turn claiming participation in `AGENTSflow` workflows MUST carry verified provenance (`canonical_model_id`, `underlying_family` in `{"openai", "claude", "gemini"}`, `provider_origin`, and `wire_model`). Unknown, aliased, `"auto"`, or `"fusion"` provenance MUST fail closed (`ineligible` for cross-family sign-off).
- **Scrubber Parity:** Any future Copilot CLI adapter MUST scrub `COPILOT_PROVIDER_API_KEY`, `COPILOT_PROVIDER_BEARER_TOKEN`, `COPILOT_PROVIDER_API_KEY_COMMAND`, and `COPILOT_PROVIDER_HEADERS` by default, permitting custom endpoints only when explicitly opted in for loopback local inference (e.g., `http://127.0.0.1:*` Ollama / Foundry Local).

---

### 3. Dispatch Boundary Comparison (`MCP-only` vs. `Copilot CLI` vs. `Copilot SDK 2.0`)

| Option | Boundary & Mechanism | Fit with `AGENTSflow` / `FlowDeck` | Decision |
| --- | --- | --- | --- |
| **A. `MCP-only` (`.mcp.json` -> `mobai-swarm-bus`)** | Visual Studio `18.12+` Agent Mode connects over `stdio` JSON-RPC 2.0 using [examples/visual-studio/.mcp.json](../../examples/visual-studio/.mcp.json) and [Export-VisualStudioMcpConfig.ps1](../../scripts/Export-VisualStudioMcpConfig.ps1). | **Exact fit today.** Zero new NuGet/native dependencies, zero invasive hooks, `workspace_id` isolation, loopback/local SQLite only, `0 €` extra spend. Interactive VS sessions participate as MCP clients without altering `FlowDeckTurnCoordinator`. | **Adopt now (Default)** |
| **B. Optional `GitHub Copilot CLI` `IAgentTurnAdapter`** | Headless subprocess adapter (`copilot -p ... --output-format json --no-custom-instructions --disable-builtin-mcps`) mirroring [ClaudeStreamJsonTurnAdapter.cs](../../src/AGENTSflow.SwarmBus.Core/FlowDeck/ClaudeStreamJsonTurnAdapter.cs) and [CodexExecTurnAdapter.cs](../../src/AGENTSflow.SwarmBus.Core/FlowDeck/CodexExecTurnAdapter.cs). | **Clean sessionless boundary, low immediate ROI.** Fits `IAgentTurnAdapter` + `FlowDeckWorktreeBoundaryGuard` + process-tree kill, provided explicit `--model` pinning (no `--model auto`), read-only tool allowlisting (`--available-tools` / `--deny-tool`), and extended env scrubbing are enforced. Redundant while Anthropic + Codex + Antigravity cover all 3 families across `Architect`, `Systems`, and `Creative`. | **Defer until needed** |
| **C. `Microsoft Copilot SDK 2.0` (`IAgentTurnAdapter`)** | In-process Rust-backed multi-tenant session runtime (`@github/copilot-sdk` / SDK 2.0 bindings) with its own `session-store.db`. | **Architectural mismatch.** Introduces heavy native/SDK coupling into `AGENTSflow.SwarmBus.Core`, creates a competing session database alongside `swarm-bus-v2.db` ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)), and optimizes for persistent multi-tenant sessions rather than `FlowDeck`'s sessionless per-turn subprocess model. | **Reject / Defer indefinitely** |

---

## Decision

1. **Adopt `MCP-only` now as the sole Visual Studio `18.12+` integration boundary:** Visual Studio Agent Mode (including interactive BYOM) integrates exclusively via `.mcp.json` -> `mobai-swarm-bus` (`AGENTSflow.SwarmBus.Mcp`), as documented in [docs/visual-studio-mcp.md](../visual-studio-mcp.md). Do not add Visual Studio local state scrapers or VSIX telemetry hooks to `Dashboard.Api`.
2. **Defer an optional `CopilotCliTurnAdapter` (`IAgentTurnAdapter`):** Keep `IAgentTurnAdapter` limited to the active Tri-Family adapters (`ClaudeStreamJsonTurnAdapter`, `CodexExecTurnAdapter`, `AntigravityStatusTurnAdapter`) until an explicit need arises (e.g., GitHub Copilot subscription failover or local `127.0.0.1` BYOM execution). When implemented, it MUST use sessionless `copilot -p` + `--output-format json`, forbid `--model auto` / Fusion, enforce read-only tool restrictions + `FlowDeckWorktreeBoundaryGuard`, and extend `FlowDeckProcessEnvironmentScrubber` for `COPILOT_PROVIDER_*` secrets.
3. **Reject `Microsoft Copilot SDK 2.0` inside `FlowDeck` / `SwarmBus.Core`:** Do not embed the Copilot SDK 2.0 runtime or duplicate session persistence outside `swarm-bus-v2.db`.
4. **Enforce strict model-family provenance tagging everywhere:** Any BYOM or Copilot-routed output presented to `AGENTSflow` MUST declare explicit `canonical_model_id` and `underlying_family` (`openai` / `claude` / `gemini`) provenance; `auto`, `fusion`, and unmapped BYOM aliases are fail-closed ineligible for `cross-family-reviewer` and Tri-Family quorum gates.

---

## Consequences

- **Zero churn on `AGENTSflow.SwarmBus.Core` and `FlowDeckTurnCoordinator`:** [FlowDeckTurnCoordinator.cs](../../src/AGENTSflow.SwarmBus.Core/FlowDeck/FlowDeckTurnCoordinator.cs) keeps its clean 3-family dispatch model, `Code WIP <= 3` gates, and `0 €` API-key scrubbing invariants without native SDK bloat.
- **Tri-Family independence remains airtight:** Disguised same-family self-review via Copilot Fusion or opaque BYOM deployment names cannot slip past `cross-family-reviewer` or `FlowDeckModelAllowlist`.
- **Clean upgrade path:** If a future slice enables `CopilotCliTurnAdapter`, the exact CLI flags, OTel local-file telemetry option, scrubber extensions, and provenance rules are already specified above without needing another discovery spike.

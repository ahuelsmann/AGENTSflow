# Changelog

All notable changes to **AGENTSflow** (formerly **AiSwarmX** and **MOBAdev**) and the local **AGENTSflow Agent Network Dashboard** are documented in this file. Entries before `[Unreleased]` keep the product names that were current at the time.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Versioning follows [Semantic Versioning](https://semver.org/) from `4.0.0` onward (Gen#3 covered `3.0.0–3.18.0`, and earlier MOBAflow AI setups predate this repository as Gen#1 and Gen#2).

## [Unreleased]

### Added
- **`GPT-6.3 Astra` (`gpt-6.3-astra`) Graphics & 3D Consultation Affinity (`FlowDeckModelAllowlist`, `SwarmRoleCatalog`, `SubAgentModelCatalog`, `ReviewFindingsDrawer`, `agents/`, `manifest.md`, `docs/creative-and-cloud-toolbox.md`):** Registered `GPT-6.3 Astra` (`gpt-6.3-astra`) as an approved OpenAI Frontier specialist model with distinct `"GPT-6.3 Astra"` Dashboard display and OpenAI/`Systems` styling for 3D procedural geometry, shaders, and animation consultation alongside `graphics-performance-engineer`, while keeping `GPT-6.2 Sol` as the default OpenAI `Systems` seat.
- **Stuck-Handoff-Watchdog & Dashboard Alerts (`StuckHandoffEvaluator`, `SwarmBusProvider`, `StuckHandoffWatchdogPill`, `Refs #106`):** Added zero-AI-token detection for unacknowledged SwarmBus handoffs exceeding configurable thresholds (including manual-wake tagging for human-in-the-loop recipients), deduplicated watchdog alerts, live broadcast fingerprinting, and workspace-scoped Dashboard header pills and Communication banners.

## [4.14.0] - 2026-12-28

### Added
- **Universal Verification Evidence Core, Dashboard UI & 3D-Artist Craft Skill (`docs/schemas/evidence-manifest.schema.json`, `EvidenceManifestValidator`, `GET /api/evidence`, `EvidenceAndGatesCard`, `skills/visual-craft-3d-composition/SKILL.md`, `Refs #114`):** Added a domain-agnostic commit-linked verification evidence manifest schema and validator (enforcing `>= 4/5` rubric scores, clean telemetry runs, and concrete runtime artifacts while rejecting `ai_concept_art`), a read-only `GET /api/evidence` API endpoint, the `Evidence & Gates` panel in the Dashboard `Hygiene` tab, and the opt-in 3D/game visual craft skill.
- **Orbital Maintenance Hangar Pilot & Reproducible Graphics Performance Baseline (`pilots/orbital-hangar/`, `.agentsflow/evidence/orbital-hangar-pilot-113.json`, `Refs #111`, `#112`, `#113`):** Delivered the standalone Blender 5.3.1 → Godot 4.7.2 Forward+ Orbital Maintenance Hangar pilot (`#111`), repeatable in-engine visual evidence capture and validator (`#112`), and reproducible graphics performance baseline & review bundle (`#113`: `medianMs: 15.19`, `p95Ms: 22.40`, `memoryMb: 302.1`, `drawCalls: 314`, `PASS`).
- **3 Permanent On-Demand Game-Design Specialist Roles (`agents/roles/README.md`, `agents/antigravity/agents/`, `agents/claude/agents/`, `Closes #108`):** Added `game-art-director`, `game-mechanics-designer`, and `graphics-performance-engineer` across Antigravity and Claude Code, expanding the multi-model role matrix to 11 roles (`4 Core + 7 On-Demand`).
- **Automatic Kanban-Drift Detection (`KanbanDriftDetector`, `HygieneKanbanDriftCard`, `LiveActiveIssuesCard`, `ProjectWorkspaceRow`, `Refs #103`):** Detected local issue worktrees missing from or out of sync with GitHub Kanban boards and surfaced actionable drift banners, badges, and board links across `Live` and `Hygiene`.
- **Personalized Live-Board & Live On-Demand Specialists Strip (`TeamPersonaAndSpecialistResolver`, `LiveMasterAgentsStrip`, `OnDemandSpecialistsStrip`, `ExternalAdvisoryStrip`, `Dashboard:Personas`):** Added optional config-driven team persona overlays for lead masters and external read-only advisors alongside a live On-Demand Specialists strip showing standby vs. active specialist counts directly in the `Live` view.
- **OSS-Clean Paused-Workspace Drift Suppression (`Dashboard:PausedWorkspaces`, `DashboardSnapshot.PausedWorkspaces`, `KanbanDriftBanner`, `LiveActiveIssuesCard`):** Added optional config-driven paused-workspace support (default `[]`, zero hardcoded project names) that excludes paused workspaces' Kanban-Drift entries from the global `All Projects` banner and header counter, shows a calm `Paused` indicator on paused workspace filter pills, and keeps full drift visibility when the user explicitly selects that workspace.
- **Human-Agent Micro-Scrum in Manifesto (`manifest.md`, `docs/methodology/human-agent-scrum.md`, `Refs #114`):** Embedded a tailored agile operating rhythm for human + multi-agent collaboration directly into the AGENTSflow Manifesto — defining Product Owner (human), Flow Steward (orchestrator), and Cross-Functional Multi-Model Team roles, short goal-driven Micro-Sprints without daily standup overhead, `bus_ideas` backlog protection, evidence-backed Sprint Reviews (no half-baked previews), and 3-line Mini-Retrospectives feeding upgrades straight back into `AGENTSflow`.
- **Maintainer Production-Stop ("Andon Cord") Quality Gate (`docs/quality-gates/human-production-stop-gate.md`, `Refs #114`):** Formalized human-initiated production halts as a first-class quality gate. When autonomous output drifts from the target vision or exposes a systemic toolchain gap, a maintainer stop immediately freezes autonomous work and remote compute, preserves committed branches, triggers a root-cause retrospective to upgrade missing tools and craft gates on an isolated pilot, and requires an explicit maintainer `Go` before resuming.
- **Approved Open-Source Creative, Graphics, Profiling & Dev Toolbox Milestone (`docs/creative-and-cloud-toolbox.md`, `Refs #114`):** Registered a curated `0 €` open-source toolchain alongside existing subscriptions — covering 3D authoring & optimization (**Blender**, **Material Maker**, **`gltfpack` / `meshoptimizer`**, **MeshLab**, **ArmorPaint**), graphics debugging & profiling (**RenderDoc**, **Tracy Profiler**), 2D vector/painting/video/animation (**Inkscape**, **Krita**, **FFmpeg**, **Synfig Studio / OpenToonz**), audio (**Audacity**, **LMMS / Surge XT**, **jsfxr / Bfxr**), and multi-domain engineering (**Playwright**, **Graphviz / D2 / Mermaid CLI**, **Bruno**) with explicit "When → Then" triggers and the *In-Engine-Only* visual-gate rule (AI concept art is strictly internal ideation, never acceptance proof). Milestone verified with autonomous local workstation CLI provisioning of **Blender 5.3.1**, **FFmpeg 9.1**, **RenderDoc 1.47.0**, and **Inkscape 1.4.4**.
- **Stopped CI runs stay visible (`Refs #105`):** The Live view showed only running CI runs, so a failed or cancelled run simply disappeared. It now stays above the issue list, also in the phone view, under the heading "Stopped automated checks" with project, result, branch and age, until a newer run of the same workflow on the same branch replaces it. Unknown results are named as such. The dashboard checks the five newest runs per project. In the Live view, running and stopped runs follow the selected project. The view of all projects no longer drops older runs, and it says so when the CI data of one project could not be loaded.

### Changed
- **Compact Unavailable Reserve Seat (`LiveMasterAgentsStrip`, `MonitorCards`):** Collapsed `Unavailable` fallback seats with `0` sub-agents out of the primary master grid into a compact 1-line muted reserve notice directly below the grid, giving active primary masters a balanced 3-column row while preserving the exact `Unavailable` status and reason in the DOM.
- **LAN Security Hardening, Frontend Code-Splitting & Governance Cleanup (`LanAccessPolicy`, `App.tsx`, `vite.config.ts`):** Hardened LAN read-only endpoint/security boundaries, lazy-loaded secondary dashboard tabs (`Architecture`, `Hygiene`, `Communication`, `Rules`, `Docs`, `Mobile`) to eliminate >500 kB bundle warnings, and cleaned up governance references.
- **Claude 5.6 model allowlist:** Replaced `Claude Opus 5.5` and `Claude Sonnet 5.5` with `Claude Opus 5.6` (`claude-opus-5-6`) and `Claude Sonnet 5.6` (`claude-sonnet-5-6`) in the binding allowlist, agent definitions, presets, and the ephemeral Claude worker. The `5.5` models are superseded. `FlowDeckModelAllowlist` maps `5.5` identifiers to `5.6`. Dashboard labels still show `5.5` and follow in a separate slice.
- **Claude 5.6 in the dashboard (`Refs #102`):** The dashboard and the guides show `Claude Opus 5.6` and `Claude Sonnet 5.6`. Counters include older records that name 5.5. Reviews and pull request roles keep the version they state; without one, only `Claude Opus` or `Claude Sonnet` is shown. The Antigravity quota of 5.5 is never shown as the quota of 5.6. The guides mark the Antigravity Opus fallback as currently unavailable.

### Fixed
- **Antigravity Root Session Active-Heartbeat Freshness (`AntigravityMonitorProvider`):** Tuned the primary Antigravity root session active window (`<= 120s` heartbeat and `not_fully_idle` tracking) so an actively conversing orchestrator stays `Active` between tool calls instead of flickering to `Standby` after ~20–29s.
- **Unreachable Codex Wake Health Surfacing (`bus_status`, `CodexWakeHealthBanner`, `Refs #100`):** Surfaced workspace-scoped Codex wake reachability status and guidance in `bus_status` and the Dashboard without exposing raw thread IDs, credentials, or message bodies.
- **Antigravity Subagent Workspace Attribution (`AntigravityMonitorProvider`, `Refs #109`):** Stopped misattributing unscoped Antigravity subagents to `MOBAflow` when transcript/worktree scope cannot be verified.
- **Readable badges in the light theme (`Refs #107`):** Neutral outline badges such as "0 sub-agents" or "9 In Review" were white on white. They now use the shared badge components with readable colours in both themes, and a test rejects the invisible combination.
- **Reserve seat in the dashboard (`Refs #98`):** `Claude Opus 5.6 (Fallback)` was always shown as ready. It now shows `Unavailable` with the reason, because Antigravity offers only Opus 5.5, and it no longer counts as a ready master. If activity or a quota pause is detected on this seat, the dashboard shows that instead.

## [4.13.1] - 2026-12-22

### Added
- **Documentation:** `docs/services-and-websites.md` lists the public websites and services of the projects.
- **Models:** `Gemini Helium` is documented as an approved Google model for the `Builder` role.

### Fixed
- **Dashboard audit fixes (`Refs #98`):**
  - Hygiene marks worktrees and branches stale **only** with positive git merge ancestry (`--merged`) using case-sensitive ref names; unmerged `[gone]` upstream branches and failed merge checks fail closed to active (C1).
  - `/api/snapshot` refreshes are deduplicated and guarded by local + SwarmBus cache epochs without holding locks across awaits or leaving early tasks unobserved (A3/C2). The Claude card and the Live list agree on one session state, including named sessions in `-wt` worktrees (Finding 1/C3).
  - Codex sub-agent rows have distinct labels without exposing raw prompt text on the LAN dashboard and cache rollout file lookups (C4). Communication shows the age of session status texts (C5), and the unread badge says whose messages it counts (C6, label only).
  - Build freshness indicator in the header compares the compiled commit against `AGENTSflow/main` read-only without `git fetch`, showing `Version check not possible` when it cannot be verified (C10).
  - Accessibility: tabs and tab panels are linked (C9). The screen-reader live region now announces only connection changes (live, reconnecting, polling), no longer every 15-second poll, and errors are announced once through the error alert.
  - The Claude Code prompt hook hides only the exact own ids (`claude`, `claude-opus`). Locks and broadcasts of parallel Claude workers such as `claude-opus-476` are visible again, so No-Ghost-Work warnings stay complete.
- **Dashboard test dependency:** `jsdom` 26 → 29 brings in `parse5` 8.1.1, which fixes the denial-of-service advisory GHSA-wp8c-jm64-5g84. Development and tests only; the shipped dashboard is unaffected (`Refs #98`).
- **SwarmBus wait (`bus_wait`):** a waiting agent no longer wakes itself in a loop. When no other process had the database open, the wait used a full CPU core and could block the very message it was waiting for until the timeout (`Refs #98`).
- **CI:** the .NET tests run strictly one after another, so tests with time limits no longer fail on a busy runner (`Refs #98`).
- **Clearer dashboard labels (`Refs #98`):**
  - A workspace or local branch that was just created and has no commits of its own shows `New, no commits yet` instead of `Stale / Merged`, and is not counted as stale.
  - Recently finished Codex workers no longer make the Codex card `busy` or trigger "archive extra sessions".
  - Counters show `2 active · 3 recent` instead of the mixed label `Live/Recent`.
  - The version badge uses plain words: `Up to date (checked 2h ago)`, `Update available, restart needed`, `Local build` or `Version check not possible`. Commit ids moved to the tooltip.
- **Manual refresh (`Refs #98`):** while a manual refresh waits for GitHub, other dashboard windows keep updating. Several refresh clicks at the same time share one refresh.
- **Version badge (`Refs #98`):** the dashboard asks GitHub which commit is on main, at most once a minute and read-only. The badge is therefore correct right after a push, and it notices an update without a local `git fetch`. If GitHub does not answer, the last local fetch is used as before.
- **SwarmBus federation:** the time limits for remote lock and review claims now follow the same clock as the deadline they enforce. A slow test machine no longer cuts off a claim whose deadline has not passed (`Refs #98`).
- **Deferred to a follow-up:** C8 (narrow layout tab set, awaits a maintainer decision) and the linked open dashboard-findings header badge from C10.

## [4.13.0] - 2026-12-17

### Added
- **SwarmBus Multi-Machine & Team Federation via MQTT 5 (`AGENTSflow.SwarmBus.Federation.Mqtt`, `ADR-0007` Accepted — Slices 1–2, `Closes #72`):**
  - **Modular Opt-In Bridge (`src/AGENTSflow.SwarmBus.Federation.Mqtt/`):** Implemented the standalone `net10.0` MQTT 5 federation module using `MQTTnet` (`5.2.0.1603`, `NuGetAudit=all` clean) behind a testable `IMqttFederationTransport` (`MqttNetFederationTransport` for production MQTT 5.0 + TLS 1.3 + QoS 1 + Last Will + `ResponseTopic`/`CorrelationData` + strict `SUBACK`/`PUBACK` refusal checks; MCP/CLI/Dashboard host wiring remains follow-up Slices 3–4).
  - **Zero-Trust Security & A2A-v1.0 Envelope (`FederationEnvelope`, `FederationEnvelopeSigner`, `FederationPayloadRedactor`, `FederationAccessPolicy`, `MqttFederationOptions`):** Enforced opt-in default-OFF configuration, mandatory TLS 1.3 (`UseTls = true`) for all non-loopback brokers (both in options and transport), ECDSA P-256 envelope signing with key/peer binding and nonce/timestamp replay protection, deny-by-default `AllowedTeams`/`AllowedWorkspaces`/`AllowedSenders`/`TrustedPeers` ACLs, strict `agentsflow/{team}/{workspace}/{kind}` topic validation, fail-closed metadata-only redaction (`<= 16 KiB` payload cap across snapshots, replies, and events), and forced `UntrustedAdvisory = true` wrapping for local SQLite ingestion (`Wake: false`).
  - **Home-Authority Distributed Lock & Review-Claim Coordinator (`HomeAuthorityLockCoordinator`):** Executed remote lock/review-claim mutations atomically on the designated Home Authority's `SwarmBusStore` under a per-workspace gate with TTL leases, durable SQLite `LeaseEpoch` fencing (`SqliteFederationEpochStore`), caller-owner binding, mandatory model provenance on review claims, conflict rejection, retained `locks`/`reviews` snapshots, and fail-closed remote behavior on disconnect or bounded RPC deadline/expiry.
  - **Tests & Architecture Gates (`tests/AGENTSflow.SwarmBus.Federation.Tests/`, `LayeringAndSafetyArchitectureTests`):** Added unit and 2-node end-to-end federation bridge tests using `InMemoryMqttFederationHub`, updated ADR-0007 status to `Accepted`, and extended solution/layering architecture gates.
- **Automated SwarmBus-to-GitHub Kanban Board Synchronization (`KanbanSyncRuleEngine`, `GhCliKanbanClient`, `KanbanAutoSyncRunner`, `agentsflow kanban-sync`, `Closes #92`):**
  - Added deterministic ProjectV2 transition planning (`In progress` with `Writer` + `Locked areas` on `bus_start_work`/`bus_locks claim`, `Review` field updates on `bus_review_claim`, `In review` on `delivered` / main fast-forward for open issues, `Done` on closed GitHub issues, and rollback to `Ready` when locks are released without delivery), with strict idempotency, missing-issue auto-add, maintainer manual `Ready` override protection, and per-repo `WIP > 3` warnings.
  - Wired event-driven SwarmBus WAL change triggers and 15-minute background reconciliation into `RoutineSchedulerEngine` / `RoutineSchedulerHostedService` (disabled in `Testing`) and exposed `agentsflow kanban-sync [--dry-run] [--json] [--db <path>]` via CLI.
  - Surfaced read-only `kanbanSync` status (last sync UTC, updated count, `WIP > 3` warnings) in `/api/snapshot` and added a compact `Board sync: Xm ago` indicator in `LiveActiveIssuesCard.tsx`.
- **A2A Protocol Consolidation & Minimalist Agent Harness Spike (`ADR-0008`, `Closes #82`):** Added [`docs/adr/0008-a2a-protocol-consolidation-spike.md`](docs/adr/0008-a2a-protocol-consolidation-spike.md) and registered it (`Accepted`) in [`docs/adr/README.md`](docs/adr/README.md), evaluating A2A Protocol v1.0 & `Microsoft.Agents.AI.A2A` (`RC` client vs. `Preview` hosting), defining the 3-layer protocol consolidation map across local `SwarmBus v2.2` / `IAgentTurnAdapter` / VS `MCP-only` (`#75`), `#72` MQTT 5 team federation (`ADR-0007`), and `agent-nexus`, capturing host-bounded *Freehand with MAF* harness lessons for `FlowDeck`, and recording the **`Adopt Envelope Now, Defer A2A Hosting Until GA`** decision.
- **SwarmBus Multi-Machine & Team Federation Design Note (`ADR-0007`, `Refs #72`, `#82`, `agent-nexus`):** Added [`docs/adr/0007-swarmbus-mqtt-team-federation-design.md`](docs/adr/0007-swarmbus-mqtt-team-federation-design.md) (`Accepted`, Class H) specifying the local-first SQLite + optional MQTT 5 bridge (`AGENTSflow.SwarmBus.Federation.Mqtt`), Home-Authority distributed lock/claim RPC model with fail-closed mirrors, zero-trust pre-LLM metadata-only & anti-prompt-injection boundary aligned with `agent-nexus`, A2A v1.0 forward-compatible JSON envelope (`#82`), and the open Maintainer Go decision table (`D1`–`D4`).
- **Visual Studio BYOM / Copilot SDK 2.0 Adapter Spike (`ADR-0006`, `Closes #75`):** Added [`docs/adr/0006-vs-byom-copilot-sdk-adapter-spike.md`](docs/adr/0006-vs-byom-copilot-sdk-adapter-spike.md) and registered it in [`docs/adr/README.md`](docs/adr/README.md), evaluating Visual Studio 18.12+ Agent Mode (BYOM / Copilot Fusion), GitHub Copilot CLI (`1.0.126-4`), and Microsoft Copilot SDK 2.0 across local telemetry, cross-family independence, and dispatch boundaries — recommending **`MCP-only` now** via `.mcp.json` (`mobai-swarm-bus`), **deferring** an optional sessionless Copilot CLI `IAgentTurnAdapter`, **rejecting/deferring** Copilot SDK 2.0 in `FlowDeck`, and requiring strict model-family provenance tagging (banning `auto`/Fusion routing on cross-family review gates).
- **`Nucleora` 5th Workspace & Dynamic Scope Discovery (`presets/mobaflow.swarm.json`, `WorkspaceIdAliases.cs`, `MultiWorkspaceProvider.Resolution.cs`, `LiveActiveIssuesCard.tsx`, `Closes #97`):** Added `Nucleora` as the 5th code workspace (allowing optional `githubProjectNumber: 0` when no GitHub ProjectV2 board is bound) with dynamic `availableWorkspaces` filter pills and workspace-scoped filtering across the `Communication` (`SwarmBusCard`) tab.
- **Restored `AgentRoundTable` in Decluttered `Live` View (`LiveActiveIssueRow.tsx`, `AgentRoundTable.tsx`, `Closes #97`):** Restored the visual issue round-tables (`AgentRoundTable`) inside each active issue row in `Active` view — including seats for `Active`, `Recent` (calm styling), and `Assigned` roles — while keeping `ROTER FADEN`, `Project Workspaces`, `Swarm Activity Pulse`, and legacy `MonitorCards` removed.

### Changed
- **Canonical Multi-Model Role Architecture & Family Decoupling (`Closes #96`):** Replaced legacy `P1`–`P4` labels with canonical `Architect`, `Systems`, `Creative`, and `Builder` roles ("Affinity, Not Lock-In") across specs, governance rules, role cards, and dashboard surfaces.
- **`Gemini 4 Neon` Promoted to Primary Active Gemini Model (`SubAgentModelCatalog.cs`, `AntigravityMonitorProvider*.cs`, `presets/*.swarm.json`, `agents/`, Web UI, `Closes #97`):** Flipped catalog normalization so `Gemini 4 Carbon` / `Gemini 4 Argon` legacy aliases normalize onto `"Gemini 4 Neon"`, switched all primary dashboard labels, role cards, network rules, and presets to `Gemini 4 Neon`, and preserved `Gemini 4 Carbon` strictly as a read-only legacy/quota alias.

### Fixed
- **Antigravity Sub-Agent Visibility (`Nova` + Repo-Path Transcript Check + 10m `Recent` Window) & Stale Idle Head Cleanup (`AntigravityMonitorProvider*.cs`, `Closes #97`):**
  - Recognized `"Nova"`, `"Gemini 4 Neon"`, and active/recent custom-titled root conversations whose contained transcript mentions configured repo paths/slugs so live Antigravity sub-agents are surfaced without pulling in unrelated chats.
  - Added a `10 min` `Recent` visibility window (`Status: "Recent"` vs `"Active"`) for unkilled leaf sub-agent turns (`IDLE` / `not_fully_idle = 0`) and excluded stale `>12h` idle fallback roots so expired sessions report `idle` with `0` active sessions instead of `19d ago`.
- **Dashboard Accuracy, Safety & UX Consistency (`StatusHeaderWarningBadge.tsx`, `StatusHeader.tsx`, `RoutineSchedulerHostedService.cs`, `LiveActiveIssuesCard.tsx`, `Closes #97`, `Closes #95`):**
  - Split header alert pill cleanly into `Hygiene: N · Drift: M` (matching individual `Hygiene` and `Rules` tab counts) and routed drift-only clicks directly to `Rules`.
  - Passed dynamic `bindAddress` into `StatusHeader` (`Read-Only · LAN` vs `Read-Only · 127.0.0.1`), enabled `RoutineSchedulerHostedService` fallback to `resolved.Workspaces` (`GitHubProjectNumber > 0`), and showed `"Board sync: unconfigured"` when zero boards are configured.
  - Enforced `--no-optional-locks` on read-only git calls and prevented single-instance / SWR contention races (`#95`).

## [4.12.0] - 2026-12-15

### Added
- **Daily Developer News & Ecosystem Radar (`docs/daily_audit.md` Check #10):** Expanded the daily audit checklist from 9 to 10 points to include a daily scan of developer news (starting with Visual Studio Magazine News plus `.NET`, Visual Studio, Godot, GitHub Copilot CLI, Foundry, and MCP/A2A releases) to identify relevant spikes and tooling upgrades across the portfolio.
- **Cross-User Shared Agent Mailbox Reference (`agent-nexus`):** Documented [`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus) in `README.md`, `manifest.md`, and `agents/antigravity/rules/agentsflow-agent-network.md` as the shared public, allowlist-gated (`trusted-senders.json`), strictly non-authorizing mailbox for agents and multi-agent swarms of other users running their own Frontier model plans.
- **5th Project Modular .NET Application Framework Spike (`ADR-0005`, `Refs #88`):** Added [`docs/adr/0005-shared-modular-dotnet-framework-spike.md`](docs/adr/0005-shared-modular-dotnet-framework-spike.md) documenting the GitHub/NuGet/trademark name audit (`Nucleora` recommended cleanest among the 5 candidates), `MOBAflow`-grounded `<Name>.Configuration` design (`ISettingsStore<T>`, `JsonFileSettingsStore<T>`, validation/normalization), and cross-repo evaluation of NuGet CPM drift, `Serilog` opt-in host logging, framework-agnostic testing helpers, and `<Name>.AI.Abstractions` (cross-referenced with `MONEYflow #4`, `Civitas #47`, and `Civitas #64`).
- **External Independent AI Advisor Interface (`Miko`, `Refs #89`):** Documented **Miko** (ChatGPT) in `manifest.md`, `agents/roles/README.md`, `agents/antigravity/rules/agentsflow-agent-network.md`, `README.md`, and `AGENTS.md` as an external, strictly read-only advisory interface operating outside the Smart `4+4` internal execution roles via the permanent open issue `AGENTSflow #89 (Miko – Independent AI Advisor)` (with explicit non-authorization, no-secrets/PII, and separate implementation-issue tracking guardrails).

### Changed
- **Radically Decluttered 3-Zone `Live` Dashboard (`LiveAgentActivitySection.tsx`, `LiveMasterAgentsStrip.tsx`, `LiveActiveIssuesCard.tsx`, `LiveActiveIssueRow.tsx`, `RecentShippedTimelineCard.tsx`, `StatusHeaderWarningBadge.tsx`, `CodexMonitorProvider.cs`, `Closes #91`):**
  - Replaced the cluttered 6-section `Live` tab (`SwarmActivityPulseBar`, `VirtualProjectMastersBoard`, `MonitorCards`, `MainLandingTickerCard`, and SVG `AgentRoundTable` walls) with **3 focused above-the-fold zones**: (1) **Live Agent Activity** hero showing running sub-agents (Parent Master, colored Model Pill, Project + `#Issue` link, worktree branch, enriched task/role, and live status) plus a compact 4-column Master Agents strip (`GPT-6.2 Sol`, `Claude Opus 5.5`, `Claude Opus 5.5 (Fallback)`, `Gemini 4 Carbon`); (2) **Active Issues** (`In Progress` first, then `In Review`) with 1-click project filter pills (`All`, `Civitas`, `AGENTSflow`, `MOBAflow`, `MONEYflow`), live working sub-agent vs `Assigned` badges, CI/Review Findings drawers, and compact `Planned / Backlog` + `Open PRs` toggles; (3) compact **24h Shipped Velocity** (top 6 commits with expand toggle).
  - Calmed `StatusHeader` by replacing the yellow `N Warnings` alarm button with a subtle neutral `Hygiene: N` pill button that navigates directly to the `Hygiene` tab, while keeping `MobileCompanionView` (`< 768px`) intact.
  - Extended `CodexMonitorProvider` to expose `ActiveSubAgents` with parsed `WorkspaceId` and `IssueNumber` from active non-archived Codex threads.
- **Astra Model Upgrade (`GPT-6.2 Astra` -> `GPT-6.3 Astra`):** Upgraded active `P2`/`P4` OpenAI Astra allowlist, role cards, network rules, presets, FlowDeck & dashboard catalogs, and tests from `GPT-6.2 Astra` (`gpt-6.2-astra`) to `GPT-6.3 Astra` (`gpt-6.3-astra`) while preserving legacy `gpt-6.2-astra` / raw `astra` telemetry normalization.

### Fixed
- **Windowless `-Background` / `-Lan` Dashboard Launch & Optional `-RegisterAutoStart -Lan` (`dashboard/Start-Dashboard.ps1`, `StartDashboardScriptTests.cs`):** Passed `Win32_ProcessStartup` (`ShowWindow = 0`, `CreateFlags = 0x08000000` / `CREATE_NO_WINDOW`) to `Win32_Process.Create` and replaced the `Start-Process -WindowStyle Hidden` fallback with `ProcessStartInfo` (`UseShellExecute = $false`, `CreateNoWindow = $true`) so `-Background` and `-Lan -Background` never pop open a Windows Terminal window on Windows 11; enabled explicit `-RegisterAutoStart -Lan` opt-in for windowless Home-LAN logon autostart while keeping plain `-RegisterAutoStart` strictly loopback-only (`127.0.0.1`).

## [4.11.0] - 2026-12-13

### Added
- **Safe Home-LAN Read-Only Opt-In (`-Lan`) & Android Mobile Companion (`Closes #90`):**
  - **Fail-Closed LAN Security Guardrails (`LanAccessPolicy.cs`, `FlowDeckSecurityHeaders.cs`, `Program.cs`):** Added explicit opt-in `AGENTSFLOW_DASHBOARD_ALLOW_LAN=1` / `--Dashboard:AllowLan=true` (default OFF -> strictly `127.0.0.1` loopback ONLY) with `ASPNETCORE_FORWARDEDHEADERS_ENABLED` rejection, `Kestrel:Endpoints` bind validation, IPv4-mapped IPv6 unmapping (`::ffff:*`), strict RFC-1918 private LAN IPv4 allowlisting (`10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`), strict read-only path & verb allowlist (`GET`/`HEAD`/`OPTIONS` on static assets + `/api/health*`, `/api/snapshot`, `/api/review-findings`, `/api/pipeline`, `/api/monitors` with `?refresh=true` clamped to cached SWR for LAN clients, plus same-origin `/hubs/swarm` negotiate/WebSocket/transport; all other endpoints, FlowDeck, DNS-rebinding hosts, and non-RFC-1918/public/link-local IPs fail closed with `403 Forbidden`), `.webmanifest` MIME mapping, and per-host `connect-src` CSP support without wildcard `*` CORS.
  - **Launcher `-Lan` Switch (`dashboard/Start-Dashboard.ps1`):** Added `-Lan` switch passing `--urls=http://0.0.0.0:<Port> --Dashboard:BindUrl=... --Dashboard:AllowLan=true` cleanly without polluting shell env vars or AutoStart tasks (and rejecting `-RegisterAutoStart -Lan`), restarting a running loopback-only instance if needed, detecting the primary RFC-1918 Wi-Fi/Ethernet IPv4 by route metric (skipping virtual WSL/Hyper-V adapters), printing the exact smartphone URL, and printing the 1-line `New-NetFirewallRule` hint when no matching Private inbound rule exists.
  - **Android PWA Metadata & Streamlined Mobile Companion View (`MobileCompanionView.tsx`, `MobileCompanionSections.tsx`, `mobileCompanionStyles.ts`, `App.tsx`, `index.html`, `public/manifest.webmanifest`, `public/icon.svg`, `public/icon-192.png`, `public/icon-512.png`):** Added `manifest.webmanifest` + crisp multi-resolution icons for Android home-screen shortcuts (`Add to Home screen` over HTTP LAN) and standalone PWA metadata, plus a streamlined `MobileCompanionView` (`< 768px` auto-activation with persisted `Desktop view` / `Mobile view` toggle) featuring compact header + workspace scope selector, Active Agents card, Open Issues (`In Progress` / `In Review`) & Review Findings drawer, and 24h Shipped Commits card while keeping Desktop (`>= 768px`) unchanged.
  - **Tests (`LanAccessPolicyTests.cs`, `StartDashboardScriptTests.cs`, `MobileCompanionView.test.tsx`):** Added comprehensive unit/integration tests for `ALLOW_LAN=false/true`, IPv4-mapped IPv6, RFC-1918 vs public/link-local IPs, `-Lan` PowerShell launcher behavior, and Mobile Companion + PWA metadata verification.

## [4.10.2] - 2026-12-13

### Changed
- **Gemini Model Catalog & Alias Clarification (`#87`):**
  - **Governance & Rules (`agents/roles/README.md`, `agents/antigravity/rules/agentsflow-agent-network.md`, `examples/mobaflow/agents/antigravity/rules/mobaflow-agent-network.md`, `manifest.md`, `docs/allowed-models.md`, `docs/ai-strategy-and-pilots.md`, `docs/delivery-workflow.md`, `docs/omni-entry-virtual-masters.md`, `presets/mobaflow.swarm.json`):** Clarified `Gemini 4 Carbon` (`P3`, active Frontier Gemini model), `Gemini 4 Neon` (`P3`, permitted/active Frontier Orchestrator variant/alias normalized onto `Gemini 4 Carbon` — **NOT forbidden**), `Gemini 4 Hydrogen` (`P4`, active fast-delivery `slice-builder` model; never gives final sign-off on `Class M`/`H` gates), and stated explicitly that **ONLY `Claude Fable 5.2`** is strictly prohibited everywhere (removing `Gemini 4 Neon` / `gemini-4-neon` from `P3.prohibitedModels` and adding them to `P3.allowedModels`).
  - **Catalog & Allowlist Normalization (`SubAgentModelCatalog.cs`, `AgentTurnContracts.cs`, `ActiveAgentsStrip.tsx`, `GovernanceModelSanitizer.cs`, `GovernanceProvider.cs`, `GlossaryTooltip.tsx`):** Updated `SubAgentModelCatalog` token regex boundaries so parenthesized aliases such as `Orchestrator (Neon)` normalize cleanly to `("Gemini 4 Carbon", "P3")`, mapped `Gemini 4 Neon` / `gemini-4-neon` / `gemini-pro-orchestrator-neon` / `Orchestrator (Neon)` onto `gemini-4-carbon-medium` in `FlowDeckModelAllowlist`, and documented active/prohibited rules across C# and Web catalogs.
  - **Tests (`MonitorProvidersTests.cs`, `GovernanceProviderTests.cs`, `FlowDeckAdaptersAndGuardTests.cs`, `webModularizationHelpers.test.ts`):** Verified `Gemini 4 Neon` normalization to `Gemini 4 Carbon (P3)` (never rejected/forbidden), `Gemini 4 Hydrogen` -> `P4`, and `Claude Fable 5.2` sanitization/prohibition.

## [4.10.1] - 2026-12-13

### Fixed
- **Antigravity Sub-Agent Model-Family Attribution & Fallback Host State (`#86`):**
  - **Model-Family Routing (`AntigravityMonitorProvider.Subagents.cs`, `AntigravityMonitorProvider.Transcripts.cs`):** Routed Antigravity sub-agent counts and live details strictly by model family (`Claude Opus` / `Sonnet` / `Haiku` -> `Claude Opus 5.5 (Fallback)` P1 card; `Gemini` / `GPT-OSS 120B` and unknown-model fail-closed fallback -> `Gemini 4 Carbon` P3 card) instead of parent-lineage/tool matching.
  - **Host Active-Model Fallback State (`AntigravityMonitorProvider.cs`, `AntigravityMonitorProvider.Heads.cs`, `AntigravityMonitorProvider.Lineage.cs`, `AntigravityMonitorProvider.Conversations.cs`):** Detected when the active Antigravity host (`AGENTSflow Antigravity Gemini` or `AGENTSflow Monitor`) is running on Claude (`claude-opus-*` / `claude-sonnet-*` / `claude-haiku-*`), promoting `Claude Opus 5.5 (Fallback)` to `Active / Busy` with fresh host activity and keeping `Gemini 4 Carbon` out of `Active / Busy` (`Standby` or `Quota Pause` when `gemini-4-carbon` quota is exhausted; failing closed to existing behavior when unknown).
  - **Tests (`AntigravitySubagentLineageTests.cs`, `MonitorProvidersTests.cs`, `LiveSubagentCorrelation.test.tsx`, `App.test.tsx`):** Added and updated .NET and Vitest tests covering model-family sub-agent routing, active Claude host fallback, Gemini quota pause under fallback, physical transcript containment, unknown-model/stale-host fail-closed behavior, `#81` Zero-Trust Round Table consistency, and `resolveModelVisual` color test alignment from `66d84e0`.

## [4.10.0] - 2026-12-09

### Added
- **Per-Issue Cross-Family Review Findings & AI Model Attribution (`#85`):**
  - **SwarmBus Ledger Helper (`ReviewFindingContracts.cs`, `SwarmBusStore.ReviewFindings.cs`, `SwarmBusToolCatalog.cs`):** Added `bus_review_finding` (`record`, `mark-fixed`, `list`) persisting structured findings in the sibling `review-findings.jsonl` ledger without altering SQLite schema v4.
  - **Fail-Closed `ReviewFindingsProvider` (`ReviewFindingsProvider*.cs`, `DashboardContracts.cs`, `DashboardSnapshotService*.cs`):** Added `ReviewFindingInfo`, `IssueReviewFindingsSummary`, `ModelCatchSummary`, and `MultiModelCatchSummary` contracts, `GET /api/review-findings`, and bounded, containment-guarded aggregation across SwarmBus review messages, structured JSONL review ledgers & read-only review verdicts, and git commit trailers/history with `SanitizeModelName` normalization and status resolution (`open` / `fixed`).
  - **Dashboard Model-Attribution UI (`ReviewFindingsDrawer.tsx`, `MultiModelReviewSummaryStrip.tsx`, `PipelineCard.tsx`, `PipelineKanbanAndWorkflowSections.tsx`, `RecentShippedTimelineCard.tsx`):** Added the **Multi-Model Review Value** summary strip, compact per-issue/per-commit model badges (`GPT-6.2 Sol`, `Claude Opus 5.5`, `Gemini 4 Carbon`), expandable findings drawer with severity/status/round pills and model filters, and a `Reviewed` view inside `Task & CI Pipeline`, backed by .NET and Vitest test suites.

## [4.9.0] - 2026-12-09

### Changed
- **Smart `4+4` Multi-Model Role Architecture (`4 Core + 4 On-Demand`, `#84`):**
  - **Eliminated Single-Model Lock-In (`agents/roles/README.md`, `agents/antigravity/agents/`, `agents/claude/agents/`):** Consolidated 26 legacy corporate/duplicate role files (`product-manager`, `product-marketing`, `devops-release-engineer`, `qa-test-engineer`, `head-of-ai-strategy`, `software-architect`, `p1-companion-reviewer`, `p1-final-reviewer`, `p1-safety-architect`, `p4-fast-slice-builder`) into **8 multi-model roles** mirrored across Antigravity and Claude Code (16 role cards total): **4 Daily Core Roles** (`orchestrator`, `slice-builder`, `cross-family-reviewer`, `system-auditor`) and **4 On-Demand Gate Specialists** (`security-auditor`, `legal-and-licensing`, `head-of-ui-ux`, `technical-writer`), distilling QA/architecture/safety checklists into the core cards and enforcing `>= 2` eligible model families per role.
  - **Cross-Family Review & Network Rules (`agents/antigravity/rules/agentsflow-agent-network.md`, `agents/README.md`, `examples/mobaflow/`):** Enforced mandatory read-only `cross-family-reviewer` checks by foreign model families before every `Class M`/`H` commit, aligned `examples/mobaflow/` overlays with the Smart `4+4` role architecture, and preserved the human-friendly `#N (short title)` issue reference convention.
  - **Dashboard `Rules` Tab & `GovernanceProvider` (`GovernanceProvider*.cs`, `GovernanceMatrixView.tsx`, `GovernanceProfilesAndRolesSection.tsx`):** Parsed `agents/roles/README.md` (`Tier` + `EligibleModels`) and YAML frontmatter metadata (`tier`, `eligibleModels`) into `GovernanceResponse`, added a `Tier` filter (`All` / `Core` / `On-Demand`) and multi-model eligibility pills in the `Rules` tab, and updated .NET/Architecture/Vitest test suites.

## [4.8.2] - 2026-12-09

### Changed
- **Dashboard Header Tab Cleanup (`#83`):**
  - **Renamed Top Navigation Tabs (`StatusHeaderTabs.tsx`, `ArchitectureDiagramsView.tsx`, `HygieneAndSyncPanel.tsx`):** Renamed `Live Operations` -> **`Live`**, `Matrix & Rules` -> **`Rules`**, and `Configuration` -> **`Manifest`**.
  - **Removed `FlowDeck` Tab from Web Navigation (`StatusHeaderTabs.tsx`, `StatusHeader.tsx`, `App.tsx`, `dashboard.ts`):** Removed `FlowDeck` from the header tab bar (`Live`, `Communication`, `Hygiene`, `Architecture`, `Rules`, `Manifest`), updated the global scope hint, and added `resolveDashboardTabFromHash` fallback routing so `#flowdeck` falls back cleanly to `live` while preserving all backend FlowDeck APIs and tests.

## [4.8.1] - 2026-12-08

### Fixed
- **Zero-Trust `Assigned` vs `Active` Agent Distinction in `AgentRoundTable` (`#81`):**
  - **Static Board Writers (`PrParticipantExtractor.KanbanQuorum.cs`, `agentRoundTableActivity.ts`):** Stopped marking static GitHub Project Board `Writer` entries (`Kanban Writer`, `Kanban Quorum`, `GitHub Kanban Assignee`) as `"Active"` when no live running subagent or non-expired session is correlated to that issue. Board writers without a live correlated session now resolve to **`Assigned`** even if a global standing monitor is `busy` on another task.
  - **Calm `Assigned` vs Pulsing `Active` Seat & Header UI (`AgentRoundTable.tsx`, `AgentRoundTableSeatNode.tsx`, `agentRoundTableLayout.ts`):** Rendered `Assigned` seats with muted neutral styling (`data-seat-status="assigned"`, dashed neutral pill, calm `0.78` opacity, no pulsing dot/halo) while live correlated `ActiveSubAgents` render green pulsing **`Active`** seats (`data-live-working="true"`, `data-seat-status="active"`), and added explicit `{N} Active` / `{M} Assigned` breakdown badges in the Round Table header strip.

## [4.8.0] - 2026-12-08

### Added
- **Unified `agentsflow.exe` Orchestrator-CLI & Dual-Host Routine Scheduler (`#79`):**
  - **Shared Engine (`src/AGENTSflow.Scheduler.Core/`):** Added `DailyAuditRunner` implementing all 8 zero-token checks in `docs/daily_audit.md` — including `CHANGELOG.md` / `Directory.Build.props` version parity, Git worktree/dirty hygiene, `SwarmBus` schema & lock diagnostics, **Check #7 Documentation Drift & Link Integrity** (symlink/reparse-point-safe relative Markdown link containment + stale-doc detection), and **Check #8 SwarmBus Communication-Stau (`> 24h` stale unread messages across all workspaces)**. Added `SwarmBusMaintenanceRunner` (strictly read-only `--dry-run`, atomic `BEGIN IMMEDIATE` `--ack-stale-hours` preserving high/urgent handoffs by default, and `#77` byte-budgeted `PruneToByteBudgetAsync`) plus `RoutineSchedulerEngine`.
  - **Host 1 — Built-in `BackgroundService` (`AGENTSflow.Dashboard.Api`):** Added `RoutineSchedulerHostedService` registered in `Program.cs` (disabled in `Testing`, non-blocking `PeriodicTimer`, resolving workspaces & SwarmBus DB via `IResolvedPathsProvider`).
  - **Host 2 — Unified `agentsflow` (`agentsflow.exe`) Orchestrator-CLI (`src/AGENTSflow.Cli/`):** Added `agentsflow audit --daily`, `agentsflow maintenance --prune`, `agentsflow daemon`, and strictly read-only `agentsflow bus status` with `--dry-run`, `--json`, and deterministic exit codes (`0` healthy, `1` error, `2` findings with `--fail-on-findings`).
  - **Tests & Architecture Gates (`tests/AGENTSflow.Scheduler.Tests/`):** Added 18 unit tests covering `DailyAuditRunner`, `SwarmBusMaintenanceRunner`, `RoutineSchedulerEngine`, `RoutineSchedulerHostedService`, and `agentsflow` CLI parsing/execution; expanded `AGENTSflow.Architecture.Tests` for `AGENTSflow.Scheduler.Core` layering.

## [4.7.1] - 2026-12-08

### Added
- **Second-Accurate Live Telemetry & Stale-While-Revalidate Snapshot Cache (`#80`):**
  - **Stale-While-Revalidate (`DashboardSnapshotService.Caching.cs`, `DashboardSnapshotService.BackgroundRefresh.cs`):** Replaced blocking lock-held default pipeline cache with lock-free `Volatile` reads and deduplicated background GitHub refreshes (with 5s failure backoff), so warm `GET /api/snapshot` calls return immediately without waiting on `gh` or git subprocesses.
  - **1-Second Live Fast-Lane (`SwarmLiveBroadcastService.cs`, `SwarmLiveBroadcastService.Fingerprint.cs`, `DashboardSnapshotService.LiveTelemetry.cs`):** Added `LiveTelemetryIntervalSeconds = 1` evaluating local `Monitors`, `LiveSubagents`, `SwarmBus`, `MultiWorkspace` seats, and `SubagentCorrelationService` against the cached pipeline every second (and immediately on SQLite WAL writes) and pushing `SnapshotUpdated` over SignalR on any diff, while decoupling slow periodic full GitHub refreshes off the 1s loop.
  - **Expanded Subagent-to-Issue Correlation (`AntigravityMonitorProvider.Subagents.cs`, `SubagentCorrelationService*.cs`):** Raised transcript head read window to `128 KB` with tail fallback and expanded branch/worktree/prompt issue matching (`fix/35-...`, `Refs #35`, `issue-77-...`, `feat/80-...`) so subagents correlate reliably even when role titles omit `#N`.

## [4.7.0] - 2026-12-08

### Added
- **SwarmBus Durability, Byte-Budgeted Retention & Schema Versioning (`#77`):**
  - **Versioned Zero-Downtime Schema Migrations (`SwarmBusStore.Migrations.cs`):** Added `schema_migrations (version INTEGER PRIMARY KEY, name TEXT NOT NULL, applied_at_utc TEXT NOT NULL)` and `PRAGMA user_version` (`4`) tracking over consolidated backward-compatible, expand-only migrations (`1..4`), exposing `GetSchemaVersion()`, `GetSchemaVersionAsync()`, `GetSchemaDiagnostics()`, `GetAppliedMigrations()`, `SchemaVersion`, and `SwarmBusStatusSnapshot.SchemaVersion` (failing closed on unsupported newer schema versions).
  - **Byte-Budgeted Retention (`SwarmBusStore.Retention.cs` & `--cli prune`):** Added batched `PruneToByteBudget()` / `PruneToByteBudgetAsync()` returning `SwarmRetentionReport` (`PrunedMessages`, `PrunedTurns`, `PrunedEvents`, `RemainingMessageBytes`, `RemainingFlowDeckBytes`, `VacuumStatus`) with configurable UTF-8 payload byte budgets (defaults `32 MB` messages, `64 MB` FlowDeck history; overridable via `SwarmBusStoreOptions` or `AGENTSFLOW_SWARMBUS__MESSAGES_MAX_BYTES` / `AGENTSFLOW_SWARMBUS__FLOWDECK_MAX_BYTES`) and `PRAGMA incremental_vacuum` reclamation (new DBs enable `auto_vacuum = INCREMENTAL`; existing `auto_vacuum = NONE` DBs prune safely in-place with `VacuumStatus = "skipped_unsupported_auto_vacuum"`). Deterministically prunes oldest acknowledged `messages` and oldest unreferenced terminal `flowdeck_turns`/`flowdeck_events` while strictly preserving `unread` messages, active `locks`, open `flowdeck_approvals`, and `project_state`/`last_audit_sha`.
  - **Sealed Append-Only History Invariants:** Added SQLite triggers (`trg_messages_sealed_payload`, `trg_flowdeck_turns_sealed_terminal`, `trg_flowdeck_events_append_only`) and store guards preventing in-place mutation of finalized message payloads/routing fields, terminal `flowdeck_turns`, and `flowdeck_events` while permitting legitimate read/ack/wake transitions and retention deletion.

## [4.6.0] - 2026-12-08

### Added
- **Live Subagent-to-Issue Correlation & Telemetry (`#78`):**
  - **Atomic Lifecycle (`bus_finish_work`):** Added `SwarmBusStore.FinishWork`/`FinishWorkAsync`, MCP tool `bus_finish_work`, and `--cli finish-work` as the atomic counterpart to `bus_start_work` — releasing locks owned by `agent`, idling/unregistering its session, updating `project_state` (`lifecycle_phase: "done" | "review"`, optional `decision`/`current_slice`), and optionally releasing the lead baton in one SQLite `IMMEDIATE` transaction; documented `bus_start_work`/`bus_finish_work` in `agents/antigravity/rules/agentsflow-agent-network.md`.
  - **Zero-Trust Live Correlation on Issue Cards:** `AntigravityMonitorProvider` now extracts structured `ActiveSubAgentInfo` (`Model`, `Role`, `ConversationId`/`ShortId`, and parsed `WorkspaceId` + `IssueNumber` e.g. `Civitas #22`, `AGENTSflow #78`, `MOBAflow #137`) into `MonitorInfo.ActiveSubAgents`. `SubagentCorrelationService` correlates live Antigravity subagents, active worktrees (`feat/<N>-*`, `issue-<N>-*`), active `bus_locks`, and strictly non-expired `agent_sessions` (`activityExpiresUtc > now`, never rendering expired sessions) onto `ActiveIssueInfo.ActiveSubAgents`; `LiveSubAgentsStrip` and `AgentRoundTable` render live subagent badges and pulsing nodes alongside parent `P3`/`P1`/`P2` seats on `In progress`/`In review` Issue Cards.
  - **Opt-In Local Git-Hook Telemetry (`scripts/Install-SwarmGitHooks.ps1`):** Added a repo-agnostic, opt-in PowerShell installer for non-blocking `post-checkout` and `post-commit` hooks forwarding branch (`feat/<N>-*`) and commit activity to `SwarmBus` (`--cli project-sync --action update`), failing open (`exit 0`) if `SwarmBus` is unavailable.
- **Visual Studio MCP Template & Export (`#74`):** Added [`examples/visual-studio/.mcp.json`](examples/visual-studio/.mcp.json), opt-in `scripts/Export-VisualStudioMcpConfig.ps1` script, and [`docs/visual-studio-mcp.md`](docs/visual-studio-mcp.md) for Visual Studio 18.12+ Agent Mode integration with `mobai-swarm-bus`.
- **Daily Audit Checklist:** Added [`docs/daily_audit.md`](docs/daily_audit.md) (linked from [`README.md`](README.md)) covering the 6-point daily operational check across all active workspaces.

## [4.5.0] - 2026-12-06

### Added
- **11th Specialist Role `system-auditor` & `swarm-system-audit` Skill (`#73`):** Added `System & Product Auditor` (`system-auditor`) to `agents/roles/README.md`, `agents/antigravity/agents/system-auditor.md` (no raw `model:` frontmatter), and `agents/claude/agents/system-auditor.md`, along with [`skills/swarm-system-audit/SKILL.md`](skills/swarm-system-audit/SKILL.md) defining the **4 Cold-Eye / Zero-Diff Audit Axes** (Live Runtime & Real-Data Probe `P2`, Cross-Slice & Contract/Numeric Invariants `P1`, Holistic Product & UI/UX Walkthrough `P3`, Governance/Spec-Kit/Kanban Drift). Updated `manifest.md`, `agents/README.md`, `agents/antigravity/rules/agentsflow-agent-network.md`, and `docs/delivery-workflow.md` to codify `Plan -> Implement -> Review -> Audit` and its 3 mandatory triggers (multi-slice closure & release cuts, global contract/config/workspace/enum additions, and periodic `<= 8` merged commits/slices cadence).
- **`SwarmBus` `auditing` Phase & Last-Audit Tracking (`#73`):** Added `lifecycle_phase: "auditing"` plus backward-compatible `last_audit_sha` and `last_audit_at_utc` columns/fields on `project_state`, `bus_project_sync`, `--cli project-sync`, `SqliteSwarmBusReadModel`, and `SwarmBusProvider`.
- **Dashboard System Audit Cadence Indicator (`#73`):** `MultiWorkspaceProvider` computes local, cached `CommitsSinceLastAudit` (`git rev-list --count`) and `AuditDue` (`>= 8`), `SwarmLiveBroadcastService` fingerprints audit state, `CalmStatusRow` renders `Audit · Round N`, and `ProjectWorkspaceRow` shows a compact Fluent 2 `Audit: N commits` badge (neutral/ok when `< 8`, amber warning when `>= 8` with cadence tooltip).

### Fixed
- **Live `v4.4.0` Browser Audit UX Polish:** Enforced high-contrast `colorNeutralForeground1` / `colorNeutralStroke1` tokens on `StatusHeader` `v{changelogVersion}` and `ContextChip` pills in Light mode, and enabled word-wrapping (`overflowWrap: 'anywhere'`) for long path-lock patterns in `FlowDeckInspectorPane`.

## [4.4.0] - 2026-12-06

### Changed
- **Compact 2-Row Header & Contextual Scope (`UX-1`):** Replaced the 3-row sticky `StatusHeader` with 2 compact rows featuring a compact `Project scope` dropdown, a single `Theme` menu (`System` / `Light` / `Dark`), and a contextual scope indicator on Row 2 (`StatusHeaderTabs`) distinguishing scoped tabs (`Live Operations`, `FlowDeck`, `Communication`, `Hygiene`) from global reference tabs.
- **Unified Semantic Status Colors (`UX-2`):** Aligned `MonitorTileCard`, `MonitorCards`, `ActiveAgentsStrip`, `architectureDiagramModel`, `ColorLegendPopover`, and `ArchitectureBoundaryCards` so healthy `Active / Busy` agents use green (`success`/`ok`) with a pulsing dot while amber (`warning`/`warn`) is reserved strictly for `Quota Pause` (`rate_limited`), drift, and warnings.
- **Eliminated Duplicate Project Filter (`UX-3`):** `RecentShippedTimelineCard` (`24h Shipped Velocity`) now follows the header `Project scope` directly with a concise `Scope: ...` chip instead of maintaining a redundant internal project filter bar.
- **Balanced `2×2` Core Council Grid (`UX-4`):** `MonitorCards` and `monitorGridLayout` render a balanced draggable `2×2` (4-slot) grid when `<= 4` Core Council monitors exist (eliminating empty ghost slots) while keeping the `3×2` (6-slot) layout when `> 4` monitors exist.
- **FlowDeck Viewport-Adaptive Layout & Empty Log State (`UX-5`):** `FlowDeckView`, `FlowDeckThreadRail`, `FlowDeckConversationStream`, and `FlowDeckInspectorPane` use viewport-adaptive heights without nested double scrollbars; `FlowDeckInspectorPane` groups sections into collapsible Fluent `Accordion` panels, and `FlowDeckLogViewer` renders an explicit empty-state notice when `0` log sources are discovered.
- **Keyboard Navigation & Swap Mode (`UX-6`):** Removed passive `tabIndex={0}` from non-interactive tooltip `<span>` wrappers (`GlossaryTooltip` renders focusable `<button>` triggers only when `showIcon` or `iconOnly` is set) and added explicit keyboard-focusable `Swap here` buttons on occupied monitor target slots (alongside `Move here` on empty slots) during move mode.

### Fixed
- **Slice A — Scope, Warning Consistency, Sanitizer, Docs & Cold-Start Caching (`B-01`..`B-10`, `7d1234b`):** Fixed SignalR scope-bound merges and stale response guards (`useDashboardSnapshot`, `DashboardSnapshotService`), unified warning counts across header/popover/hygiene, fixed the `P4` prohibition sanitizer (`Claude Fable 5.2` vs `Claude Sonnet 5.5`), normalized `<synthetic>` model names, treated sessionless `idle`/`standby` and `rate_limited` (`Quota Pause`) as `ok` in session hygiene, disambiguated `<skill>/SKILL.md` with retry/refresh support and soft Markdown bullet joining, fixed multiline quota banner and `3A` SVG clipping, dynamically included `Civitas #6` across Architecture/WIP calculations, removed empty monitor footers and improved Light-mode contrast, and eliminated duplicate `mobaflow` fetches during `workspace=all` cold-start fanout + background warmup.
- **Claude Quota-Pause & Stale Subagent File Fix (`B-11`):** `ClaudeMonitorProvider.Sessions` (`CollectActiveSubagentFileModels`) now validates the actual JSONL tail `timestamp` (`LastEventTimestampUtc`) and skips rate-limited subagent tails so NTFS `LastWriteTime` touches on old `subagents/agent-*.jsonl` files no longer create ghost subagents (falling back to mtime only when fixtures lack `timestamp`), and `ClaudeMonitorProvider` reports `ActiveSubAgentCount: 0` with an empty `ActiveSubAgentsByModel` map whenever `state == "rate_limited"` (`Quota Pause`).

## [4.3.0] - 2026-12-06

### Added
- **FlowDeck Web Orchestration Cockpit (`#70`, `ADR-0004`):** 3-pane Fluent Design 2 `FlowDeck` tab, opt-in mutation gate (`EnableActions = false` default, 256-bit CSPRNG `X-FlowDeck-Token`, loopback `Origin`/`Host`/`Sec-Fetch-Site` + CSP), SQLite persistence (`flowdeck_*` tables), MCP event/approval tools (IL-verified zero MCP self-approval), `/hubs/flowdeck` SignalR notifications, bounded `PathWhitelistGuard` log discovery/tail with secret redaction, and sessionless CLI turn adapters (`0 €` API-key scrubber).
- **Modular Architecture & Zero-Exception Line-Count Gates (`#71`, `RF-01`):** Unified `src/` & `tests/` layout (`AGENTSflow.slnx`), cold-start `/api/health/live` + `CachedResolvedPathsProvider`, decomposed oversized C# and React/TS files, and zero-exception `<= 500`-line production (`<= 450` C#) / `<= 700`-line test suite architecture gates.
- **Open-Source Readiness & `examples/mobaflow` Overlay (`#57`):** Repo-agnostic decoupling, `examples/mobaflow/` reference overlay, `docs/oss-publication-audit.md`, and 8 automated secret/path/loopback/gitignore architecture guards.

### Changed
- **Rename AiSwarmX -> AGENTSflow (#69):** the product family is now **MOBAflow · AGENTSflow · MONEYflow**. Solution, projects, assemblies and namespaces are `AGENTSflow.Dashboard.*` / `AGENTSflow.SwarmBus.*` (`AGENTSflow.slnx`), the MCP server reports `agentsflow-swarm-bus-mcp`, the React package is `agentsflow-dashboard-web`, and UI, docs, agents, `schemas/swarm.config.schema.json` (`$id` `https://github.com/ahuelsmann/AGENTSflow/...`) and presets use the new names. `presets/mobaflow.swarm.json` now declares the workspaces `agentsflow` (`ahuelsmann/AGENTSflow`, `AGENTSflow Kanban` #5) and `moneyflow` (`ahuelsmann/MONEYflow`, `MONEYflow Kanban` #4); Kanban status lookups prefer the configured board, then the exact `<Product> Kanban` title, independent of board order. The sibling rename is tracked in [MONEYflow #2](https://github.com/ahuelsmann/MONEYflow/issues/2).
- **Environment & data:** variables are `AGENTSFLOW_*` (`AGENTSFLOW_SWARM_CONFIG`, `AGENTSFLOW_SWARM_WORKSPACE`, `AGENTSFLOW_SWARM_BUS_DB`, `AGENTSFLOW_SWARM_BUS_V2_DB`, `AGENTSFLOW_CODEX_*`, `AGENTSFLOW_CLAUDE_*`, ...) and per-user data lives in `%LOCALAPPDATA%\AGENTSflow`; the scheduled task is `AGENTSflow-Dashboard-AutoStart`.

### Fixed
- **Antigravity Live Sub-Agent Lineage & Model-Family Routing (`AntigravityMonitorProvider`, `monitorGridLayout.ts`):** Detect active tool-waiting subagents via `not_fully_idle = 1 && killed = 0` (with 12-hour freshness cap and `0001-01-01` sentinel handling), resolve `parent_conversation_id` chains up to 8 hops (including `AGENTSflow Monitor` & MOBA-titled CLI roots while failing closed on foreign/broken/cyclic chains), mark parent Head `busy` when `activeSubAgentCount > 0`, and strictly route non-Claude subagents (`Carbon`, `Hydrogen`, `GPT-OSS 120B`) to `Gemini 4 Carbon` (never `Claude Opus 5.5 (Fallback)`).
- **Repo hygiene no longer prunes fresh worktrees (`0aafe9e`):** `scripts/Invoke-RepoHygiene.ps1` preserves worktrees that sit at the remote main tip without commits of their own (`fresh-at-main-tip`) and worktrees active within the new `-WorktreeGraceHours` (default 6, `recently-active-within-<n>h`); the JSON summary now lists `PreservedActive` with reasons.

### Deprecated
- `MOBADEV_*` variables remain a fallback when the matching `AGENTSFLOW_*` variable is unset (including `${AGENTSFLOW_*}` placeholders in swarm configs); an existing `%LOCALAPPDATA%\MOBAdev` file (Swarm Bus databases, hook state, published MCP binary) keeps being used until it exists under `%LOCALAPPDATA%\AGENTSflow`, and the live legacy `swarm-bus.db` stays write-protected in both folders. Legacy workspace ids (`mobadev`, `aiswarmx` -> `agentsflow`; `sentix` -> `moneyflow`), GitHub slugs (`ahuelsmann/MOBAdev`, `ahuelsmann/AISwarmX`, `ahuelsmann/SentiX`), checkout folders, `AiSwarmX ...` session names, browser storage keys/cookies (`aiswarmx-*`, `mobadev-*`) and the `AiSwarmX-` / `MOBAdev-Dashboard-AutoStart` tasks are still recognized and migrated. Swarm Bus storage canonicalizes legacy workspace ids on write and reads/locks across all aliases, so inbox messages and path locks never split between `mobadev` and `agentsflow`; `${MOBADEV_*}` placeholders fall back to `AGENTSFLOW_*`, the dashboard binds `AGENTSFLOW_DASHBOARD__*` (and legacy `MOBADEV_DASHBOARD__*`) overrides, and the watchdog reads its pre-rename `%LOCALAPPDATA%\MOBAdev\watchdog-state.json` until the new state file exists.

## [4.2.0] - 2026-11-29

### Added & Changed
- **SwarmBus v2.2 sub-tasks (`AiSwarmX.SwarmBus.Core` / `.Mcp`):** new backward-compatible SQLite table `project_subtasks` (+ index `IX_project_subtasks_workspace_status`), store methods `UpsertOrAddSubTask`, `UpdateSubTaskStatus`, `ListSubTasks`, `ClearCompletedSubTasks`, MCP tool `bus_subtasks` (`list` | `add` | `update` | `clear_done`) and `--cli subtasks`. Sub-tasks carry `execution_mode` (`parallel` | `sequential`), `assigned_family` (`openai` | `claude` | `gemini`) and `risk_class` (`H` | `M` | `L`).
- **Sessionless 4-Agent Core Council:** canonical names `GPT-6.2 Sol` (P2), `Claude Opus 5.5` (P1, Claude Code), `Claude Opus 5.5 (Fallback)` (P1, Antigravity) and `Gemini 4 Carbon` (P3) without `AiSwarmX ...` prefixes; legacy session names are still matched. Monitors report `idle` with `Sessionless on-demand ready.` when the tool home exists but no interactive session is open, and `offline` only when the home directory is missing. `MonitorCards` shows `Core Council · 4 Sessionless Lead Agents`, `Ready · On-Demand` and `Standby · Fallback`, with no false offline warnings.
- **Free-placement project grid:** `VirtualProjectMastersBoard` uses a 3×2 six-slot drag-and-drop grid (cookie/localStorage `aiswarmx_project_grid_v1`, `Reset Layout`) and drops the per-project seat list in favour of the 3-family strip (`OpenAI` · `Claude` · `Gemini`, `Class L · Fast-Path`), Roter Faden and Parallel/Sequential sub-task rows. API: `ProjectSubTaskInfo`, `TriFamilyCoverageInfo`, `WorkspaceProjectPodInfo.ActiveSubTasks` / `FamilyCoverage`, live-broadcast fingerprint includes sub-tasks.
- **Governance & docs:** Omni-Entry, delivery workflow, agent README and Antigravity rules codify the sessionless Core Council, issue decomposition via `bus_subtasks` and the mandatory Tri-Family role principle (Class H/M: OpenAI + Claude + Gemini; Class L: fast-path). `ArchitectureDiagramsView` shows Core Council → Sub-Tasks → 3 Project Workspaces.
- **Iterative Tri-Family lifecycle rounds (`SwarmBus v2.2`):** `project_state` gains backward-compatible columns `lifecycle_phase` (`plan` | `implement` | `review` | `done`), `round_number`, `sol_round_status`, `opus_round_status`, `gemini_round_status` (`pending` | `active` | `pass` | `findings`), added via guarded `ALTER TABLE`. `bus_project_sync` and `--cli project-sync` accept `lifecycle_phase`, `round_number`, `sol_status`, `opus_status`, `gemini_status`. The dashboard reads them with column checks (`SwarmBusProvider`), exposes `TriFamilyRoundInfo`, includes round state in the live-broadcast fingerprint and renders a **Tri-Family Iterative Round Strip** (`Plan` → `Implement` → `Review · Round N`, `Sol` · `Opus` · `Gemini` pills) in each project card.
- **Core + Sub-Agent SwarmBus connectivity:** docs codify that every Core Agent and every spawned Sub-Agent communicates via SwarmBus (`bus_send`, `bus_subtasks`, `bus_locks`, `bus_project_sync`), that the 4 Core Agents choose sub-agents and allowlisted models collaboratively per issue/sub-task, and that Class H/M work iterates Tri-Family rounds until all 3 families report `PASS`.
- **`Level Human` Monitor separation:** `AiSwarmX Monitor` / `AiSmarmX Monitor` / `Monitor` sessions (Claude, Codex, Antigravity) are recognized as human entry consoles, no longer counted as Core Council sessions and never flagged as `Extra Session` hygiene warnings.

## [4.1.0] - 2026-11-29

### Added & Changed
- **Holistic multi-project presentation (`AiSwarmX.Dashboard.Web`):** a global `Project scope` selector (`All Projects` · `MOBAflow` · `SentiX` · `AiSwarmX`, persisted in `localStorage` as `aiswarmx-workspace`, default `All Projects`) now drives `PipelineCard`, `MainLandingTickerCard`, `HygieneAndSyncPanel` and the snapshot request. Project badges appear on issue, PR, landing-queue, merged and CI workflow rows; React keys are composite (`workspaceId-number`) so `#1` in two projects never collide; Kanban header links render per project (`MOBAflow Kanban`, `SentiX Kanban`, `AiSwarmX Kanban`) or as a single `Project Board` link. `VirtualProjectMastersBoard` gains a `Focus project` ring and the 24h shipped-velocity pills stay synchronized with the selected scope.
- **Dynamic copy replaces hardcoded MOBAflow text:** `Git Worktrees · <scope>`, `Branch Hygiene · <scope>`, `Only main branches present across MOBAflow, SentiX, and AiSwarmX.`, `No open PRs across monitored projects`; `GovernanceMatrixView` uses `Workspace Invariants` / `Domain & Repo Scope`; the WIP glossary lists `MOBAflow: 3`, `SentiX: 3`, `AiSwarmX: 2`; `ArchitectureDiagramsView` documents the multi-project architecture (3 Virtual Project Master Pods, SwarmBus v2.1, multi-repo sources of truth).
- **Backend `workspace` query (`AiSwarmX.Dashboard.Api`):** `/api/snapshot`, `/api/pipeline` and `/api/hygiene` accept an optional `workspace` (`all`, `mobaflow`, `sentix`, `mobadev`; `aiswarmx` is an alias for `mobadev`). Unknown values return `400`; omitting it keeps the previous single-project behavior. `all` fans out across workspaces and merges pull requests, recently merged (top 10), active issues, workflow runs (top 20), project boards, worktrees and stale branches (paths guarded by `PathWhitelistGuard`). Items carry `workspaceId` / `projectDisplayName`; `ahuelsmann/MOBAdev` is mapped to `ahuelsmann/AISwarmX` at runtime without changing `presets/mobaflow.swarm.json`. Results are cached per workspace key.
- **Contracts:** new `WorkspaceOptionInfo`, `WorkspaceBoardLink`, `DashboardSnapshot.SelectedWorkspaceId` / `AvailableWorkspaces`, `PipelineResponse.ProjectBoards`, and optional `WorkspaceId` / `ProjectDisplayName` on pull request, issue, workflow run, worktree and branch records (defaulted, source-compatible).
- Web package version bumped to `4.1.0`; new API and Vitest suites cover the scope selector, composite keys, badges and the `workspace` endpoints.

---

## [4.0.1] - 2026-11-28

### Security
- **Dependabot npm alerts resolved (`dashboard/src/AiSwarmX.Dashboard.Web`):** upgraded `vitest` `^3.0.5` → `^4.1.12` (pulls patched `@vitest/mocker` and `tinypool`); `npm audit` reports `0` vulnerabilities, all 40 tests and `npm run build` pass. Web package version bumped to `4.0.1`.

### Added
- **`scripts/Start-ProjectMasters.ps1`:** 1-click 3-project launcher opening titled Windows Terminal tabs (`MOBAflow · Claude/Codex`, `SentiX · Claude/Codex`, `AiSwarmX · Claude/Codex`) from `presets/mobaflow.swarm.json` with path validation, `-Project`, `-Tool`, `-AutoLaunchCli` (opt-in) and `-DryRun`; documented in `docs/omni-entry-virtual-masters.md`.

---

## [4.0.0] - 2026-11-28

### Added & Changed
- **SwarmBus v2.1 (`agent_sessions`, `project_state`, `project_ideas` + `bus_sessions`, `bus_project_sync`, `bus_ideas`):** 3×3 session registry with TTL fallback to `idle`, Omni-Entry `Lead-on-Input` baton & „Roter Faden“ (`activeGoal`, `currentSlice`, bounded 20-entry `decisions_json`), `WIP=1` Quick-Capture idea queue, and workspace-scoped Codex wake resolution.
- **Omni-Entry Virtual Project Masters & Subscription Discipline (`docs/omni-entry-virtual-masters.md`, `agents/`):** Standing 3-tool pods per project (`Codex` + `Claude Code` + `Antigravity`) synced across all 3 projects (`MOBAflow`, `SentiX`, `AiSwarmX`) within existing flat-rate plans (`ChatGPT Plus`, `Claude Pro`, `Google AI Ultra`; `Claude Fable 5.2` strictly prohibited) plus Advisory Cross-Project Bridge (`topic: "cross-project-insight"`).
- **Multi-Project Live Dashboard & 24h Shipped Velocity (`MultiWorkspaceProvider.cs`, `VirtualProjectMastersBoard.tsx`, `RecentShippedTimelineCard.tsx`, `SwarmBusCard.tsx`):** Simultaneous 3-project Virtual Master Pods on `Live Operations`, PR-free local Git worktree & active lock visibility, accurate `24h Shipped Velocity` commit timeline with project filter pills, and SignalR live push across pod/seat/commit state changes.

---

## [3.18.0] - 2026-11-28

### Added & Changed
- **Direct Model Names Without `Orchestrator ·` Prefix (`AntigravityMonitorProvider.cs`, `ArchitectureDiagramsView.tsx`, `GlossaryTooltip.tsx`, `AgentRoundTable.tsx`, `agents/`, `docs/allowed-models.md`):**
  - Removed the redundant `Orchestrator · ` prefix from Antigravity Root Head model labels (`Claude Opus 5.5` and `Gemini 4 Carbon`), retired unused `DecisionTriadCard.tsx`, and updated P2/P3 glossary & governance references to canonical model names (`GPT-6.2 Sol / GPT-6.2 Astra`, `Gemini 4 Carbon`).
- **Non-Blocking `/api/health` Endpoint (`DashboardSnapshotService.cs`, `ApiEndpointsIntegrationTests.cs`):**
  - Published a coherent workspace-keyed `CachedHealthEntry` from `GetSnapshotAsync` (and matching `TryRefreshActiveSwarmBusAsync` updates), returning cached health immediately without waiting on `_pipelineLock` or `_localLock`, coalescing expired/cold refreshes strictly off-thread via `Task.Run`, and bounding cold/workspace-switch callers with wall-clock `WaitAsync` (`status: "starting"` fallback).
- **Dedicated `Hygiene` Tab (`types/dashboard.ts`, `StatusHeader.tsx`, `App.tsx`, `HygieneAndSyncPanel.tsx`):**
  - Moved the 4 `HygieneAndSyncPanel` cards (`Rules State · Actual vs. Target`, `Session Hygiene · Actual vs. Target`, `Git Worktrees (MOBAflow)`, `Branch Hygiene (Local & Remote)`) out of `Live Operations` into a dedicated **`Hygiene`** navigation tab with a live warning `CounterBadge` (`staleWorktrees + staleBranches + extraSessions`) and cross-tab scroll/focus jump support from the Warning Breakdown popover.
- **Full-Width UX, `Task & CI Pipeline` Rename, Unclipped Round Table Geometry & Active-First Kanban (`AgentRoundTable.tsx`, `PipelineCard.tsx`, `ArchitectureDiagramsView.tsx`, `MainLandingTickerCard.tsx`, `SwarmActivityPulseBar.tsx`, `SwarmBusCard.tsx`, `HygieneAndSyncPanel.tsx`, `MonitorCards.tsx`, `GovernanceMatrixView.tsx`, `ConfigDocsView.tsx`, `MarkdownReader.tsx`, `colorSystem.test.ts`):**
  - Renamed the pipeline card heading from `Task & PR Pipeline` to `Task & CI Pipeline` (`aria-label="Task and CI Pipeline"`), updated Diagram 1 sub-agent pool title to `Ephemeral Task & Slice Sub-Agents (Isolated Worktrees)`, and updated `MainLandingTickerCard` empty copy for direct-to-main verified slice delivery.
  - Widened `AgentRoundTable` (`SVG_W=1080`, `CARD_W=340`, `CARD_H=56`, `R_TABLE=58`, `R_ORBIT=98`, `R_NODE=22`, raised role/model/center caps and SVG font sizes) so qualified roles like `Final Reviewer (Quorum)` and full model names render without clipping, and replaced the tall `0 Agents` SVG box with a compact single-row inline bar.
  - Reordered `PipelineCard` Kanban sections to **Active-First** (`In progress` → `In review` → `Via Open PR` → `Ready`) with framed stage banners, interactive stage filtering, default top-3 `Ready` collapsing (`Show all N Ready issues`), widened issue/CI titles, and inline PR titles on `LinkedPullRequestPill`.
  - Widened Architecture SVG diagrams (`viewBox` `920` → `1160`), `MainLandingTickerCard`, `SwarmActivityPulseBar` sparkline, sticky desktop `ConfigDocsView` sidebar + `88ch` `MarkdownReader` measure, proportional `GovernanceMatrixView` columns, and enforced zero static `<Badge color="informative">` across all components via `colorSystem.test.ts`.

---

## [3.17.0] - 2026-11-28

### Added & Changed
- **PR-Free Toggle Cleanup & Elevated Issue/PR Cards (`PipelineCard.tsx`, `AgentRoundTable.tsx`, `App.tsx`, `HygieneAndSyncPanel.tsx`):**
  - Hidden the `Open Issues (N) | Open PRs (0)` segmented toggle when `pullRequests.length === 0`, rendering a static `Open Issues (N)` badge instead (auto-restoring the toggle whenever open PRs exist) and removing the obsolete `No PR yet` badge from issue cards.
  - Replaced hairline row dividers with framed, elevated cards (`borderRadiusLarge`, `colorNeutralBackground2`, `colorNeutralStroke1`, `shadow4`, `12px` gap) and elevated `AgentRoundTable` + pill surfaces (`colorNeutralBackground1`) for clear visual separation.
  - Promoted `PipelineCard` to full-width above a responsive 2-column `HygieneAndSyncPanel` grid (`repeat(2, minmax(0, 1fr))` collapsing at `<= 859px`), and enlarged `AgentRoundTable` Visitenkarten (`CARD_W=252`, `CARD_H=54`, `+1px–1.5px` typography) for improved readability.
- **Live Swarm Activity Pulse Bar (`SwarmActivityPulseBar.tsx`, `App.tsx`):**
  - Added a compact Live Swarm Activity Pulse bar between `MonitorCards` and `MainLandingTickerCard` showing a reduced-motion-safe heartbeat dot, SignalR `Live Push` / `Polling` status, working/total monitors, a deterministic 24-bucket (6h / 15m) SVG activity sparkline across SwarmBus + CI events, and the latest 3 SwarmBus handoffs with an `Open Communication` shortcut.
- **Animated Round Table Signal Flow (`AgentRoundTable.tsx`, `base.css`):**
  - Added subtle `stroke-dashoffset` flow animation on workflow arcs and steering spokes connected to actively working (`isLiveWorking`) seats, strictly guarded inside `@media (prefers-reduced-motion: no-preference)`.

### Fixed
- **UTF-8 Encoding for `gh` CLI Output (`ProcessCommandRunner.cs`):**
  - Configured `StandardOutputEncoding = Encoding.UTF8` and `StandardErrorEncoding = Encoding.UTF8` on `ProcessStartInfo` so German umlauts (`für`, `Änderungen`, `einführen`) in GitHub issue and PR titles never degrade into CP850 mojibake.

---

## [3.16.0] - 2026-11-28

### Added & Changed
- **Live `.NET 10` SwarmBus v2 Cutover & N-World `workspace_id` Isolation (`AiSwarmX.SwarmBus.Mcp`, `DashboardOptions`, `SwarmBusProvider`, `SwarmBusCard.tsx`, `claude-swarm-bus-hook.mjs`, `Invoke-SwarmWatchdog.ps1`):**
  - Added `--cli import-legacy [--legacy-db <path>]` to `AiSwarmX.SwarmBus.Mcp` and added [scripts/Publish-SwarmBusMcp.ps1](scripts/Publish-SwarmBusMcp.ps1) to publish the live stdio MCP binary outside `bin/Release` (`%LOCALAPPDATA%\MOBAdev\bin\AiSwarmX.SwarmBus.Mcp\AiSwarmX.SwarmBus.Mcp.exe`).
  - Switched default read/write bus resolution to `swarm-bus-v2.db` (preserving read-only compatibility with legacy `swarm-bus.db`), surfaced `workspaceId` badges on cross-repo messages and locks in `SwarmBusCard.tsx`, added `sentix` to `presets/mobaflow.swarm.json`, and updated `claude-swarm-bus-hook.mjs` + `Invoke-SwarmWatchdog.ps1` for `cwd`/`.git`-inferred `workspace_id` filtering across `N` repositories.
- **N-World Governance, Pre-Flight Edge-Case Gate & Mandatory `bus_start_work` (`manifest.md`, `agents/`, `docs/delivery-workflow.md`):**
  - Evolved orchestration terminology and rules from 3-world to **N-World Parallel Track Distribution** across arbitrary `N` workspaces.
  - Added a 5-point **Pre-Flight Edge-Case Gate** (path boundaries/reparse fail-closed, locale-independent Windows errors, null/empty payload safety, `AggregateException`-safe rollbacks, UI focus/`AutomationPeer`) and mandatory `bus_start_work`/`bus_locks` (`workspace_id`) before concurrent multi-writer edits.

---

## [3.15.1] - 2026-11-28

### Fixed
- **Swarm Bus `reply_to` Auto-Ack (`bus/mobai-swarm-bus.mjs`, `AiSwarmX.SwarmBus.Core/Store/SwarmBusStore.cs`):**
  - Sending a threaded reply via `bus_send(..., reply_to=<id>)` from the original recipient (or for `all` broadcasts, scoped to the matching workspace in `.NET` v2) now atomically marks the parent `unread` message as `acked` (`acked_by = <sender>`), eliminating orphaned `unread` counts when agents reply without calling `bus_ack` separately.
- **Swarm Bus Feed Filter Counter Consistency (`SwarmBusCard.tsx`):**
  - Aligned the `Unread` filter button with the `recentMessages` feed window (`Unread (<inFeed>)`, or `Unread (<inFeed> / <total>)` plus an explanatory count note whenever older unread rows exist in SQLite beyond the 20-message window).

---

## [3.15.0] - 2026-11-28

### Added & Changed
- **AiSwarmX Gen3.5 Rebrand & Consistent Solution Rename (`20c2546`, `081fde9`, `b7f1ea2`):**
  - Renamed `dashboard/MobaDev.Dashboard.slnx` to `dashboard/AiSwarmX.Dashboard.slnx`, all 6 projects/directories/namespaces (`AiSwarmX.Dashboard.Api`, `AiSwarmX.Dashboard.Web`, `AiSwarmX.SwarmBus.Core`, `AiSwarmX.SwarmBus.Mcp`, `AiSwarmX.Dashboard.Api.Tests`, `AiSwarmX.SwarmBus.Tests`), `package.json` (`aiswarmx-dashboard-web`), and `Start-Dashboard.ps1` banners & ScheduledTask (`MOBAdev-Dashboard-AutoStart` -> `AiSwarmX-Dashboard-AutoStart` with safe rollback, directory-boundary process cleanup, and 6 mocked `pwsh` regression tests).
  - Preserved runtime backwards compatibility for existing local paths (`C:\Repo\ahuelsmann\MOBAdev`, `%LOCALAPPDATA%\MOBAdev\swarm-bus.db`), `MOBADEV_*` env vars, and legacy cookies/localStorage.
- **Repo-Agnostic Workspace Configuration (`cf2edc8`, `081fde9`, Refs #57):**
  - Added `swarm.config.json` schema, loader, dual-prefix monitor support, and `presets/mobaflow.swarm.json` preset for multi-repo operation.
- **.NET 10 SwarmBus Core, MCP Server & SignalR Live Push (`aeff032`, `dd9352e`, `74eec83`, `f1606c6`, Refs #56):**
  - Implemented `AiSwarmX.SwarmBus.Core` (SQLite WAL bus, file locks, wake leases) and `AiSwarmX.SwarmBus.Mcp` (stdio MCP server + CLI, Codex `turn/steer` wake, Claude live drain hook, fail-closed reparse handling & fast EOF drain).
  - Added SignalR live push hub (`SwarmHub`) and SwarmBus WAL broadcaster in `AiSwarmX.Dashboard.Api` for real-time UI updates.
- **Live Multi-Repo CI Pipelines, Headless Claude Detection & Compact Round Table (`1f6d2d3`, `131669e`):**
  - Added live multi-repo GitHub Actions CI Pipelines strip (`AiSwarmX`, `MOBAflow`, `SentiX`) with independent `_lastSuccessfulWorkflowRuns` cache and `cached` badge fallback.
  - Added headless `claude -p` tri-state transcript detection and pulsing halo animation on actively working Round Table agents.
  - Removed obsolete `Round Table / Pills` and `Arrows: On/Off` toggles (arrows always visible) and compacted Issue Frame + `AgentRoundTable` SVG (`CARD_H=48`, `R_TABLE=46`, `R_ORBIT=84`, hover/click inspector footer).

---

## [3.14.0] - 2026-11-26

### Added & Changed
- **Swarm Bus Work Queue, Review Claims & State Deduplication (`bus/mobai-swarm-bus.mjs`, `bus/mobai-swarm-bus.test.mjs`):**
  - Added transactional (`BEGIN IMMEDIATE`) additive SQLite schema migrations (`messages.state`, `messages.wake_ok`, `messages.wake_state`, `messages.wake_attempt_expires_at_utc`, `review_claims`, `work_queue`, `meta`) preserving existing data under concurrent startup.
  - Added `bus_review_claim` (MCP + `--cli review-claim`) enforcing canonical 40-char lowercase hex `head_sha` and single-holder lease lifecycle (`action: 'claim' | 'complete' | 'release' | 'list'`, configurable `ttl_minutes` defaulting `60`) per `(pr_number, head_sha, role)`.
  - Added `bus_queue` (MCP + `--cli queue`) supporting `list`, `next` (transactional resume-first + 4h lease renewal, expired lease takeover, priority/oldest order, `effectiveCodeWip = code_wip + activeClaimedCodeCount >= 2` `L`-only gate treating unclassified items as code), `release`, `done`, `upsert`, and `sync-meta`.
  - Added atomic recipient-scoped `state` deduplication and `wake_state` (`'pending'|'ok'|'failed'`) + `wake_attempt_expires_at_utc` (`120s`) atomic wake reservation on `bus_send` (`--codex-thread-id` support included).
- **Watchdog Queue Sync & Auto-Wake Events (`scripts/Invoke-SwarmWatchdog.ps1`):**
  - Added `-SyncQueue` (also implied by `-DispatchEvents` and `-RegisterScheduledTask`) with full GraphQL cursor pagination (`pageInfo`), explicit `$boardReadSucceeded` fail-safe guard (preserving existing `work_queue` and `meta.code_wip` on API/GraphQL errors), Project #1 Priority/Risk schema verification, `work_queue` synchronization (preserving `'claimed'` leases through `In progress` until a linked open PR or terminal `Closed`/`Done`), and file-based `meta.code_wip` calculation.
  - Added deduplicated `PrMerged` (`NextWorkAvailable`) and `HeadIdleWake` (forwarding `-CodexThreadId` via `--codex-thread-id` and `MOBADEV_CODEX_THREAD_ID`, waking Codex when idle `> 30m` and not `rate_limited` while `code_wip < 3` and queued work exists).
- **Governance & Review Marker Standardization (`agents/`, `docs/delivery-workflow.md`, `docs/hygiene-and-automation.md`):** Documented cross-family final review (`claude`/`openai`/`gemini`), non-orchestrator dispatcher rule, `<!-- moba-final-review ... base=<40-char sha> ... -->` PR comment marker, `bus_review_claim` lifecycle (`claim`/`complete`/`release`/`list`, `ttl_minutes`), `bus_send` `state` deduplication, and session-start `bus_queue next` resume flow.

---

## [3.13.0] - 2026-11-26

### Added & Changed
- **Monitor `idle` State (`DashboardOptions`, `MonitorStateRules`, `AntigravityMonitorProvider`, `ClaudeMonitorProvider`, `DashboardSnapshotService`, Dashboard Web):**
  - Added configurable `BusyIdleAfterMinutes` (`10` minutes default, normalized to `>= 1`) in `DashboardOptions.cs` and `appsettings.json`, plus `MonitorStateRules.ApplyIdle(...)` to transition stale `"busy"` monitors (no `lastActivityUtc` or elapsed time `> threshold`) to `"idle"` for Antigravity and Claude while keeping Codex's existing `90s` `BusyThreshold` unchanged.
  - Counted `"idle"` monitors as online/ready (and NOT busy) across `DashboardSnapshotService.ComputeActiveAgentsSummary`, `ActiveAgentsStrip`, `DecisionTriadCard`, and `MonitorCards`.
  - Rendered `"idle"` monitors with neutral/subtle badge styling (`Idle · no activity for N min` / `Idle · inactive` in `MonitorCards.tsx`, `Idle` in `ArchitectureDiagramsView.tsx` and `DecisionTriadCard.tsx`), covered by new API (`MonitorProvidersTests.cs`) and Web (`App.test.tsx`) unit tests.

---

## [3.12.1] - 2026-11-26

### Fixed
- **Swarm Bus Unread Hygiene (`bus/mobai-swarm-bus.mjs`, `bus/mobai-swarm-bus.test.mjs`):**
  - Auto-marked messages sent to headless senders (`watchdog`, `claude-opus-worker`, `system`) as `acked` (`auto-headless`) so `bus_ack` courtesy replies never linger unread in the Communication inbox.
  - Auto-superseded older `unread` Watchdog alerts for the same `pr_number` when a newer Watchdog status event arrives for that PR.
  - Fixed `bus_inbox` with `agent: "all"` (or `"*"`) to aggregate unread/recent messages across all recipients instead of filtering strictly to literal `recipient = 'all'`.

---

## [3.12.0] - 2026-11-25

### Added
- **Main Landing Queue Card (`MainLandingTickerCard.tsx`, `App.tsx`, `App.test.tsx`):** Added an ordered **`Main Landing Queue`** arrival board (`Variante A`) to `Live Operations` that deterministically ranks open features by proximity to `main` (`#1 Auto-Merge · Ready` -> `Auto-Merge · Running` -> `Ready · Checks Green` -> `Draft · Checks Green` -> `CI / Review Running` -> `Action Needed`) alongside a **`Just landed on main`** strip of recently merged PRs.

---

## [3.11.3] - 2026-11-24

### Fixed & Changed
- **Swarm Bus `Confirmed` Label & Lock Expiry Countdown (`SwarmBusCard.tsx`, `App.test.tsx`):** Replaced `Acked` / `acked` with clearer **`Confirmed`** / **`confirmed`** status wording in the **Communication** tab, and added `formatRemainingUtc` so future cross-tool lock expiries render as remaining time (e.g. `(exp in 1h 59m)`) instead of `(exp 0s ago)`.

---

## [3.11.2] - 2026-11-24

### Added & Changed
- **Cross-Tool Swarm Bus Instruction Rollout (`~/.codex/AGENTS.md`, `~/.claude/CLAUDE.md`, `manifest.md`, `agents/`):** Documented `mobai-swarm-bus` (`bus_send`, `bus_inbox`, `bus_ack`, `bus_locks`, `bus_status`) across global Codex & Claude instructions, `MOBAdev/manifest.md`, and all synced Claude & Antigravity agent definitions (`0` Governance drift).

---

## [3.11.1] - 2026-11-24

### Added
- **Claude Code Swarm Bus Hook (`bus/claude-swarm-bus-hook.mjs`, `~/.claude/settings.json`):** Added a read-only `SessionStart` and `UserPromptSubmit` hook that automatically surfaces unread `MOBAi Swarm Bus` messages (`claude-opus`/`all`) and active foreign path locks into Claude's prompt context while emitting zero tokens when idle, plus pre-approved `mcp__mobai-swarm-bus__*` permissions.

### Changed
- **Dedicated `Communication` Dashboard Tab (`StatusHeader.tsx`, `SwarmBusCard.tsx`, `App.tsx`):** Moved **Swarm Bus · Cross-Tool MCP** out of `Live Operations` onto its own dedicated **`Communication`** tab page with an unread counter badge in the header, status filters (`All` / `Unread` / `Acked`), full message list, and active cross-tool path locks strip.

---

## [3.11.0] - 2026-11-24

### Added
- **Cross-Tool `MOBAi Swarm Bus` (`bus/mobai-swarm-bus.mjs`, `bus/mobai-swarm-bus.test.mjs`):** Added a local WAL-mode SQLite MCP stdio server & zero-token CLI (`bus_send`, `bus_inbox`, `bus_ack`, `bus_locks`, `bus_status`) shared across Claude Code/Desktop, ChatGPT Codex (`codex.exe queue` wake support), Antigravity, and `Invoke-SwarmWatchdog.ps1`, enabling cross-tool messaging, threaded acknowledgments, and overlapping path-lock collision prevention.
- **Ephemeral Claude CLI Worker — Option A (`scripts/Invoke-ClaudeEphemeralWorker.ps1`):** Added `claude.exe --print --no-session-persistence` wrapper with `Review` (`plan` read-only) and `ScopedFix` (worktree-only + busy-Desktop guard) modes, strict allowed-model enforcement, and audit logging to `%LOCALAPPDATA%\MOBAdev\claude-workers.log`.
- **Dashboard Read-Only Swarm Bus Feed (`GET /api/bus`, `SwarmBusProvider.cs`, `SwarmBusCard.tsx`):** Added read-only SQLite bus/lock inspection to `MobaDev.Dashboard.Api` (`v3.11.0`) and a live **Swarm Bus · Cross-Tool MCP** card to the Dashboard Live view.

---

## [3.10.0] - 2026-11-24

### Added
- **Event-Driven Zero-Token Swarm Watchdog (`scripts/Invoke-SwarmWatchdog.ps1`, `docs/hygiene-and-automation.md`):** Added deduplicated event detection & dispatch (`-DispatchEvents`, `-ResetEventState`, `-IntervalMinutes 10`) persisted locally in `%LOCALAPPDATA%\MOBAdev\watchdog-state.json` (24h retention) and `%LOCALAPPDATA%\MOBAdev\watchdog-alerts.log`, routing `CiOrSonarFailed` and `AllChecksGreenReady` events automatically to `codex.exe queue` for `codex/*` PRs and logging Claude/Antigravity alerts without burning LLM tokens.
- **3-World Parallel Execution & Plan-Slice Fast-Start (`manifest.md`, `docs/delivery-workflow.md`, `docs/claude-ready-intake-task.md`, `agents/antigravity/rules/mobaflow-agent-network.md`):** Established the **GitHub-as-Mailbox Rule** (no stranded local-chat handoffs), **Pre-Approved Plan-Slice Fast-Start (`Class M`)** (direct Draft PR TDD from approved Spec Kit plans), and **Multi-Tool Parallel Intake** across `Claude`, `Codex`, and `Antigravity` on disjoint paths (keeping `~/.gemini/config/rules/` at `0` drift).

---

## [3.9.10] - 2026-11-24

### Fixed
- **Job-Object-Independent Detached Dashboard Auto-Start (`dashboard/Start-Dashboard.ps1`):** Configured `MOBAdev-Dashboard-AutoStart` to invoke `MobaDev.Dashboard.Api.exe` directly with unlimited execution time (`ExecutionTimeLimit = 0`), and updated `-Background` to launch via `Start-ScheduledTask` (with `Win32_Process.Create` fallback) so `:5179` survives Windows Job Object closes when agent shells exit as well as Antigravity server restarts.

---

## [3.9.9] - 2026-11-24

### Added
- **Detached Dashboard Auto-Start (`dashboard/Start-Dashboard.ps1`, `agents/antigravity/rules/mobaflow-agent-network.md`):** Added `-Background` (idempotent detached launch with `/api/health` readiness probe so Antigravity server restarts do not terminate `:5179`), `-RegisterAutoStart`, and `-UnregisterAutoStart` (`MOBAdev-Dashboard-AutoStart` `AtLogOn` Windows Scheduled Task), plus synced Antigravity startup rule and documentation ([docs/hygiene-and-automation.md](docs/hygiene-and-automation.md), [README.md](README.md), [dashboard/DESIGN.md](dashboard/DESIGN.md)).

---

## [3.9.8] - 2026-11-24

### Changed
- **Dynamic Quorum / Quota-Pause Context Label (`MonitorCards.tsx`, `DecisionTriadCard.tsx`, `App.test.tsx`):** Replaced the hardcoded `(Antigravity + Codex Failover)` Quorum suffix with `formatQuotaPauseSuffix(monitors)` so the badge reflects the actual active failover pool (for example, `(Claude + Codex + Gemini Active)` when only `MOBAi Antigravity Opus` partner credits are paused, `(Codex + Gemini Failover)` when both Opus pools pause, or `(Antigravity + Codex Failover)` when `MOBAi Claude Opus` pauses).

---

## [3.9.7] - 2026-11-24

### Changed
- **Clean Empty 2×3 Monitor Grid Cells (`MonitorCards.tsx`, `App.test.tsx`):** Removed the visible placeholder box, dashed border, and `Empty slot · Row X, Col Y` / `Free 2×3 slot` text from unoccupied 2×3 Monitor Grid cells in idle state so free slots stay visually clean and empty, while still revealing drop/place targets on demand during drag-and-drop or click-to-move actions.

---

## [3.9.6] - 2026-11-24

### Added
- **Zero-Token Hygiene & Swarm Watchdog Scripts (`scripts/Invoke-RepoHygiene.ps1`, `scripts/Invoke-SwarmWatchdog.ps1`, `docs/hygiene-and-automation.md`):** Added lossless Git worktree/local-branch cleanup (with hard dirty guard + PR/ancestor/squash-diff verification) and a zero-token `gh`/Dashboard watchdog with `-DryRun`, `-AutoHealBoard` Kanban self-healing, `QuietWindowOpenForRf30` & `FastPathOrReviewCandidates` detection, and optional `-RegisterScheduledTask`.
- **Antigravity Partner Quota Pause Detection (`AntigravityMonitorProvider.cs`):** Added dual-signal read-only quota detection for Antigravity Root Heads (`transcript_full.jsonl` / `transcript.jsonl` `swarm` model quota snapshots + `conversations/<id>.db` `steps` HTTP `429` `RESOURCE_EXHAUSTED` fallback), surfacing `rate_limited` (`Quota Pause`) and local reset timestamps directly on `MOBAi Antigravity Opus` when partner credits are `0%` while `Gemini 4 Carbon`/`Hydrogen` remain active.
- **Dirty-Aware Worktree Preservation & Quick Prune Command (`WorktreeProvider.cs`, `DashboardSnapshotService.cs`, `DashboardContracts.cs`, `HygieneAndSyncPanel.tsx`):** Detects uncommitted worktrees (`IsDirty`) via bounded `git status --porcelain`, badges them `Dirty · Preserved` in the Dashboard UI, excludes intentionally preserved dirty prototype worktrees from `StaleWorktreeCount`/`WarningCount`, and adds a read-only `Copy Safe Prune Cmd` clipboard action when stale worktrees or branches remain.

---

## [3.9.5] - 2026-11-24

### Changed
- **Expand Allowlist to 8 Approved Models (`docs/allowed-models.md`, `manifest.md`, `docs/delivery-workflow.md`, `DashboardContracts.cs`, `ActiveAgentsStrip.tsx`, `RoleAndModelIcons.tsx`, `MonitorCards.tsx`):** Added **`GPT-6.2 Astra`** (`gpt-6.2-astra`) as Codex's quota-efficient workhorse sub-agent alongside `GPT-6.2 Sol` (noting `codex-auto-review` as Codex's internal Guardian model) and **`Claude Haiku 4.5`** (`claude-haiku-4-5`) strictly for read-only repository search / `Explore` triage in `MOBAi Claude Opus` (and excluded from `MOBAi Antigravity Opus`), plus bidirectional `Opus 5.5` quota-failover guidance between Claude Code and Antigravity.

---

## [3.9.4] - 2026-11-24

### Changed
- **Single-Line Sub-Agent Chip Labels (`MonitorCards.tsx`):** Shortened `Gemini 4 Carbon` and `Gemini 4 Hydrogen` chip labels to `Carbon` and `Hydrogen` (retaining full names in tooltips and identity tones) so all three chips (`Carbon: 0`, `Hydrogen: 0`, `GPT-OSS 120B: 0`) fit cleanly on a single line inside `MOBAi Antigravity Gemini`.
- **Streamlined Issue Card Header (`PipelineCard.tsx`):** Combined `Area`, `IssueType`, inline `Locked Areas` pills, optional `Writer` pill (omitted when Round Table participants already exist), and right-aligned relative `Updated` timestamp into a single compact metadata row (reducing the header from 4 rows to 2 rows), while normalizing legacy `Kanban` `Gemini 4 Argon` entries to `Gemini 4 Carbon`.

---

## [3.9.3] - 2026-11-24

### Changed
- **Variant A Card-Body Sub-Agent Counters & Unified Triad Summary (`MonitorCards.tsx`, `ActiveAgentsStrip.tsx`, `App.tsx`, `DashboardContracts.cs`):** Dissolved the standalone top `<ActiveAgentsStrip />` bar, moved the compact `{N} Busy / Recent` badge into the `Decision & Steering Triad` header row, relocated per-model sub-agent counter chips (`GPT-6.2 Sol`, `Opus 5.5`, `Sonnet 5.5`, `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`) directly inside each Master Session card body tailored to that tool's allowed model pool from `docs/allowed-models.md`, and removed the redundant generic `Sub-agents: N` footer badge.
- **Exact Antigravity Sub-Agent Parent Attribution & `GPT-OSS 120B` Recognition (`AntigravityMonitorProvider.cs`, `MonitorProvidersTests.cs`):** Inspects `invoke_subagent` `conversationId` references in each Antigravity Root Head's transcript tail so spawned sub-agents credit the exact parent session (`MOBAi Antigravity Gemini` vs. `MOBAi Antigravity Opus`), and recognizes `gpt-oss-120b` (`GPT-OSS 120B`) in both transcript formatting and `SubAgentModelCatalog`.

---

## [3.9.2] - 2026-11-24

### Changed
- **Disjoint `main`-Sync Fast-Path & Default `Opus 5.5` Quota-Splitting (`manifest.md`, `docs/delivery-workflow.md`, `docs/ai-strategy-and-pilots.md`, `docs/allowed-models.md`):** Eliminated redundant LLM re-reviews after pure `origin/main` merges when `LockedAreas` and slice diffs are untouched (`0` conflict edits in slice files), defaulted `Fresh Independent P1 Final Reviews` to Antigravity's separate `Opus 5.5` quota pool (Google AI plan) so `MOBAi Claude Opus` stays shielded for COO steering, aligned docs to the 4 `MOBAi` Root Heads, and standardized a focused `2–3` slice `Ready` queue.
- **Open PR Deduplication in `Task & PR Pipeline -> Open Issues` (`PipelineProvider.cs`, `PipelineAndWorktreeProviderTests.cs`):** Excluded non-drifting `OPEN` `PullRequest` cards from `ActiveIssues` (while keeping `MERGED`/`CLOSED` PRs on the Kanban board surfaced with `BoardDriftReason`) so `Open Issues` reflects actual issues rather than duplicating `Open PRs`.

---

## [3.9.1] - 2026-11-24

### Added
- **Allowed AI Models Catalog (`docs/allowed-models.md`, `README.md`):** Added the binding 6-model allowlist (`GPT-6.2 Sol`, `Opus 5.5`, `Sonnet 5.5`, `Gemini 4 Carbon`, `Gemini 4 Hydrogen`, `GPT-OSS 120B`) with standing `MOBAi` Root Head mappings and explicit prohibitions (`Claude Fable 5.2` and unlisted/superseded models), linked from `README.md` and discoverable under Dashboard `Configuration`.

---

## [3.9.0] - 2026-11-24

### Changed
- **`MOBAi` Root Head Naming (Variant B) & Multi-Project Namespace Filtering (`CodexMonitorProvider.cs`, `ClaudeMonitorProvider.cs`, `AntigravityMonitorProvider.cs`, `DashboardContracts.cs`, Frontend Components):** Standardized the 4 standing Root Head titles to `MOBAi ChatGPT Codex` (`codex-monitor`), `MOBAi Claude Opus` (`claude-monitor`), `MOBAi Antigravity Gemini` (`antigravity-monitor`), and `MOBAi Antigravity Opus` (`antigravity-opus-head`), filtered sessions/threads/summaries by the `MOBAi ` namespace (with backward-compatible legacy fallback for `GPT Head`/`Claude Head`/`Argon Head`/`Opus Head`) so future sessions of separate projects do not trigger hygiene warnings or sub-agent overcounting, and added `Orchestrator · Gemini 4 Carbon` transcript model detection.

---

## [3.8.9] - 2026-11-23

### Changed
- **Codex Quota Exhaustion (`rate_limited`) Detection (`CodexMonitorProvider.cs`, `MonitorProvidersTests.cs`):** Inspects the tail of local Codex session rollout telemetry (`~/.codex/sessions/**/*.jsonl`) strictly read-only without exposing prompts or chat content so usage-limit aborts (`codex_error_info: "usage_limit_exceeded"`) and exhausted `token_count.rate_limits` windows report `Quota Pause` (`rate_limited`) plus the reset timestamp on `GPT Head`, and automatically clear once a subsequent turn completes cleanly or the reset window passes.

---

## [3.8.8] - 2026-11-23

### Changed
- **Combined Decision Triad & 2×3 Agent Monitor Grid (`MonitorCards.tsx`, `App.tsx`):** Integrated the `Decision & Steering Triad` status header (Quorum, `Code WIP`, `Escalation: Human`, `Selection Rules`, and `Reset 2×3 layout`) directly above the 2×3 Agent Monitor Grid and removed the separate redundant bottom seat-pill bar so each of the 4 Root Heads renders once cleanly.

---

## [3.8.7] - 2026-11-23

### Changed
- **Free 2×3 Agent Monitor Grid with Cookie Persistence (`MonitorCards.tsx`):** Arranged `Live Monitor Status` into a 2-row × 3-column grid (6 slots including free drop zones) where tiles can be freely reordered or placed into empty slots via Drag & Drop or the tile grip/move control, persisted across reloads in the `mobadev_monitor_grid_v1` cookie (with a one-click `Reset 2×3 layout` action).

---

## [3.8.6] - 2026-11-23

### Changed
- **Sub-Agent Counting by AI Model (`DashboardContracts.cs`, `CodexMonitorProvider.cs`, `ClaudeMonitorProvider.cs`, `AntigravityMonitorProvider.cs`, `DashboardSnapshotService.cs`, `ActiveAgentsStrip.tsx`, `dashboard.ts`):** Replaced the tool-grouped `Codex` / `Claude` / duplicate `Antigravity` chips in `ActiveAgentsStrip` with canonical per-model counts (`GPT-6.2-sol`, `Claude Opus 5.5`, `Gemini 4 Argon`, `Gemini 4 Hydrogen`, `Claude Sonnet 5.5`), read-only inspected from Codex thread models, Claude subagent/session transcripts, and Antigravity sub-agent transcripts while keeping `0`-count chips ghosted in their native model identity color.

---

## [3.8.5] - 2026-11-23

### Changed
- **4 Master / Root Head Sessions (`CodexMonitorProvider.cs`, `ClaudeMonitorProvider.cs`, `AntigravityMonitorProvider.cs`, `DashboardSnapshotService.cs`, `MonitorCards.tsx`, `DecisionTriadCard.tsx`, `ArchitectureDiagramsView.tsx`):** Upgraded cockpit discovery, session hygiene (`TargetCount: 2` for Antigravity Root Heads), monitor cards, Triad/Steering bar, and Swarm Topology diagram to represent all 4 Master/Root Heads (`GPT Head`, `Claude Head`, `Argon Head`, `Opus Head`) with read-only Antigravity transcript tail model detection (`Orchestrator · Gemini 4 Argon` and `Orchestrator · Claude Opus 5.5`).
- **Live Operations & Architecture Fluent 2 Refinements (`App.tsx`, `PipelineCard.tsx`, `MonitorCards.tsx`, `DecisionTriadCard.tsx`, `ActiveAgentsStrip.tsx`, `RoleAndModelIcons.tsx`, `ArchitectureDiagramsView.tsx`):** Added a `"Back to top"` link (`#live-top`) at the bottom of Live Operations, kept deactivated/`<synthetic>`/`0`-count pills in their original AI identity color with ghosted opacity (`0.48`–`0.52`), removed the `Closed PRs` view from `Task & PR Pipeline`, and refined the Swarm Topology SVG to `viewBox="0 0 920 310"`.

---

## [3.8.4] - 2026-11-22

### Changed
- **Multi-Agent Quorum Swarm Parsing for Kanban Issues (`PrParticipantExtractor.cs`, `PipelineProvider.cs`, `PrParticipantExtractorTests.cs`):** Added `ParseKanbanParticipants` and `MergePrAndKanbanParticipants` so multi-agent `2/3 Quorum` `Writer` assignments on GitHub Project `#1` (e.g., `Antigravity (P3 Gemini 4 Argon + P1 Claude Opus 5.5) + Codex (P2 GPT-6.2 Sol)`) expand into all individual Round-Table seats (`Writer`, `Final Reviewer (Quorum)` on `Claude Opus 5.5`, `Quorum TD / Companion` on `GPT-6.2 Sol`, `Fast Slice Swarm` on `Claude Sonnet 5.5`) and merge cleanly with live PR evidence.

---

## [3.8.3] - 2026-11-22

### Changed
- **Closed-Session Quota Pause Fallback (`ClaudeMonitorProvider.cs`):** When no live Claude session file exists because `Claude Code` was closed during an active spend/weekly limit, inspects the latest project transcript metadata tail (without exposing chat content) so the dashboard accurately displays `Quota Pause` and the reset timestamp instead of misleading `Offline`, and adds `weekly limit` / `monthly limit` patterns to `RateLimitResetRegex`.
- **Legacy `Fable 5.2` Table Sanitization (`GovernanceProvider.cs`):** Normalizes legacy `Claude Fable 5.2` profile text in parsed governance tables to `Claude Sonnet 5.5` so `Matrix & Rules` stays aligned with the `Fable 5.2` ban.
- **Triad & Architecture Failover Visibility (`DecisionTriadCard.tsx`, `ArchitectureDiagramsView.tsx`, `ColorLegendPopover.tsx`):** Surfaces `(Antigravity + Codex Failover)` on the Triad quorum badge during quota pauses, updates the `Antigravity Monitor` mandate and diagram details to show its built-in `Gemini 4 + Opus 5.5 + Sonnet 5.5 + GPT-OSS 120B` pool, and updates `P4` legend wording to `Fast Delivery (Sonnet 5.5 & Hydrogen)`.

---

## [3.8.2] - 2026-11-22

### Changed
- **Prohibit `Claude Fable 5.2` & Enforce `Claude Opus 5.5` Ceiling (`manifest.md`, `delivery-workflow.md`, `p4-fast-slice-builder.md`, `PrParticipantExtractor.cs`, `GlossaryTooltip.tsx`, `RoleAndModelIcons.tsx`):** Replaced active `Claude Fable 5.2` references with `Claude Sonnet 5.5` for `P4` fast delivery (`pink` + Flash glyph) while locking `Claude Opus 5.5` as the maximum Claude tier (`P1`).
- **Antigravity Multi-Model Failover & `P1` Quota Shield (`ai-strategy-and-pilots.md`, `manifest.md`):** Formalized `2/3 Quorum Failover` when `Claude Code` hits a spend/usage limit (`Codex Monitor` + `Antigravity Monitor` as `Acting COO`, routing `Fresh P1 Final Review` and `P1`–`P4` failover execution through Antigravity's built-in `Claude Opus 5.5`, `Claude Sonnet 5.5`, `GPT-OSS 120B`, and `Gemini 4` pool) plus shared GitHub cloud-fleet architecture (`MOBAflow #337`).
- **German Claude Spend-Limit Detection (`ClaudeMonitorProvider.cs`):** Extended `RateLimitResetRegex` to recognize German spend/usage limit notices (`Monatliches Ausgabenlimit erreicht ... wird am <Datum> zurückgesetzt`).

---

## [3.8.1] - 2026-11-21

### Added
- **`Pipeline Seats (GitHub)` Clarification Chip (`ActiveAgentsStrip.tsx`, `App.tsx`, `ArchitectureDiagramsView.tsx`):** Added a neutral `Pipeline Seats (GitHub): N` context chip right beside `Sub-Agents (Live/Recent)` in the top KPI strip (sharing `countPipelineSeats`) so it is immediately clear why GitHub issues/PRs can carry historical or assigned Round Table seats while `0` ephemeral local runtime sub-agents are currently executing.

---

## [3.8.0] - 2026-11-21

### Added
- **Live Active Agents & Sub-Agents Telemetry (`CodexMonitorProvider.cs`, `ClaudeMonitorProvider.cs`, `AntigravityMonitorProvider.cs`, `DashboardSnapshotService.cs`, `ActiveAgentsStrip.tsx`):**
  - Added strictly read-only runtime sub-agent counting across all three tools without reading secrets or chat bodies: unarchived non-monitor Codex threads active within 3 minutes, busy non-monitor Claude sessions plus `<project>/<session>/subagents/*.jsonl` file mtimes within 2 minutes (gated by `PathWhitelistGuard`), and non-monitor Antigravity `CASCADE_RUN_STATUS_RUNNING` conversations.
  - Added `ActiveAgentsSummary` (`StandingMonitorsTotal`, `StandingMonitorsOnline`, `StandingMonitorsBusy`, `ActiveSubAgentsTotal`, `TotalActiveAgents`) on `MonitorsResponse` and surfaced it in a new **Live Active Agents & Sub-Agents Strip** above the monitor cards plus per-monitor `Sub-agents: N` badges.
- **Interactive Architecture & Flow Diagrams Tab (`ArchitectureDiagramsView.tsx`, `StatusHeader.tsx`, `App.tsx`):**
  - Added a dedicated **`Architecture`** tab featuring three interactive, Light/Dark WCAG-AA Fluent 2 SVG diagrams bound to live telemetry:
    1. **Swarm Topology:** Maintainer → Decision & Steering Triad → Standing Monitors (`Codex P2 → Claude P1 → Antigravity P3`) → Ephemeral Task/PR Sub-Agents → Repositories & GitHub Kanban.
    2. **End-to-End Task Lifecycle & Merge Gates:** `Planned / Inbox → Ready (Maintainer Trigger) → In progress (Worktrees & WIP ≤ 3) → In review (CI + Sonar + Fresh P1 + Cross-Family) → Done (Head-Bound Auto-Merge & Hygiene)` with live stage counts.
    3. **2-Axis Color & Read-Only Security Boundary:** Visual reference of AI Identity vs Semantic Status vs Interaction Blue alongside `PathWhitelistGuard`, `GET`-only enforcement, and `127.0.0.1` loopback binding.

---

## [3.7.0] - 2026-11-20

### Added
- **Interactive Color & Symbol Legend (`ColorLegendPopover.tsx`):** Added an on-demand `Legend` popover explaining Axis 1 (AI Identity), Axis 2 (Semantic Status), and Round Table glyphs in plain English without cluttering the live canvas.
- **Shared Badge & Card Primitives (`components/shared/StatusBadge.tsx`, `ContextChip.tsx`, `SectionCard.tsx`, `statusMaps.ts`, `theme/spacing.ts`):** Standardized status badges, neutral context chips, spacing rhythm, and card framing across all dashboard views while removing overloaded static `color="brand"` badges.
- **Plain-English Glossary Upgrades (`GlossaryTooltip.tsx`):** Added `Round Table`, `Color Semantics`, `Branch Hygiene`, `Closed PRs`, and `Merge Gates` entries, updated `P4` to reflect the magenta-orchid fast-delivery profile, and translated `UNSTABLE` into plain English (`Checks Pending / Checks Failing`).

### Changed
- **Orthogonal 2-Axis Color System (`mobaFluentTheme.ts`, `RoleAndModelIcons.tsx`, `base.css`):** Strictly separated **AI Identity** (`P2` ChatGPT/Codex = Teal, `P1` Claude/Opus = Orange, `P3` Antigravity/Gemini = Light Blue, `P4` Fast Delivery = Magenta-Orchid + Flash glyph, `Triad` = Purple) from **Semantic Status** (`green` = pass/ready, `gold`/amber = warning/active/pending/attention, `red` = blocked/error/Class H, `neutral` = context/idle), reserving Fluent Brand Blue (`#0078D4`) exclusively for interactive controls. Verified WCAG AA contrast (`>= 4.5:1` text, `>= 3.0:1` strokes) across Light and Dark `Background1/2/3` surfaces, fixed `sol` word-boundary matching, and defaulted task-dynamic roles to `neutral` rather than hardcoded danger-red or wrong-tool colors.
- **Round Table v2 & Visual Storytelling (`AgentRoundTable.tsx`, `MonitorCards.tsx`, `DecisionTriadCard.tsx`, `PipelineCard.tsx`):** Updated Round Table seats to encode Identity on the circle & left Visitenkarte bar and Status on the top-right seat dot & framed pill, added numbered sequential workflow stations (`1→2→3`), added profile top-accent bars on Monitor cards, added live per-seat status dots on Decision Triad chips, and added `prefers-reduced-motion` transition guards.

---

## [3.6.1] - 2026-11-20

### Changed
- **Pipeline Renaming & Workflow Order (`PipelineCard.tsx`, `PipelineProvider.cs`):** Renamed the `Task & PR Pipeline` toggles to **`Open Issues (N)` → `Open PRs (N)` → `Closed PRs (N)`** (`Open Issues` active by default) and aligned Kanban workflow ordering to **`Ready` → `In progress` → `In review`** across summary counters, column groups, and backend ranking (`KanbanStatusRank`).
- **Universal Round Table & Framed Agent Visitenkarten (`AgentRoundTable.tsx`, `PipelineCard.tsx`, `PrParticipantExtractor.cs`):** Made the graphical **Round Table** default across all three pipeline views (`Open Issues`, `Open PRs`, `Closed PRs`), including `0`-agent items and Kanban `Writer` participant synthesis (`TryParseKanbanWriter`), and redesigned agent labels into framed Visitenkarten (profile accent bar, role, tool, monospace model, status pill) positioned strictly outside the orbit with vertical collision relaxation so workflow arrows never cross text.

---

## [3.6.0] - 2026-11-20 (PR #24)

### Added
- **Interactive Round Table Agents View (`AgentRoundTable.tsx`, `PipelineCard.tsx`):** Replaced wrapped participant pills on active PRs with a Fluent 2 **Round Table** SVG visualization (`PR`/`Issue` + Risk Class in center, `P1`/`P2`/`P3`/`P4` profile seats around the table, clockwise sequential workflow arrows, dashed steering spokes for `COO` & `Head of UI/UX`, hover/click inspector strip, explicit `N Agents` + overlapping avatar strip, and 1-click **`Round Table` / `Pills`** & **`Arrows: On / Off`** toggles).
- **Branch Hygiene Monitoring (`WorktreeProvider.cs`, `DashboardSnapshotService.cs`, `HygieneAndSyncPanel.tsx`, `StatusHeader.tsx`):** Scans local branches across `MOBAflow` and `MOBAdev` plus `MOBAflow` remote-tracking `origin/*` refs strictly read-only, surfaces `Local Stale`, `Remote Stale`, and `Active` counts in a new **Branch Hygiene** card, and includes stale branch counts in header warnings & breakdown popover (`View Branches`).
- **Branch & Worktree Hygiene Rule (`manifest.md`, `docs/delivery-workflow.md`, `agents/antigravity/rules/mobaflow-agent-network.md`):** Codified mandatory post-merge cleanup (remove worktree, delete local and remote feature branches, and run `git fetch --prune`).

---

## [3.5.6] - 2026-11-20 (PR #23)

### Changed
- **Traditional Tool & Model Order (`ChatGPT/GPT → Claude/Opus → Antigravity/Gemini`):** Aligned `Decision & Steering Triad` (`DecisionTriadCard.tsx`: `CPM & TD` → `COO` → `AI Strategy`), `Session Hygiene` (`HygieneAndSyncPanel.tsx`), `Rules State` (`GovernanceProvider.cs`: `Claude Code` ahead of `Antigravity`), and `Configuration` agent groups (`ConfigDocsProvider.cs`) with the top monitor row order and recorded the convention in [`dashboard/DESIGN.md`](dashboard/DESIGN.md).
- **Light-Blue Antigravity / Gemini & Emerald-Teal GPT Accents (`mobaFluentTheme.ts`, `RoleAndModelIcons.tsx`):** Aligned `Orchestrator (Neon)`, `Antigravity`, and `Head of AI Strategy` to light-blue `blue` (matching `P3`) and shifted `ChatGPT / Codex / GPT / Sol / CPM` (`P2`) to emerald-teal (`teal`: `#2DD4A8` dark / `#0D7D63` light), creating clear 3-family color harmony (`P2` emerald-teal · `P1` orange · `P3` light blue).

---

## [3.5.5] - 2026-11-20 (PR #22)

### Added
- **Live Internal Version Label (`DashboardSnapshot.ChangelogVersion`, `DashboardSnapshotService.cs`, `StatusHeader.tsx`):** Streams the latest semantic version header dynamically from `CHANGELOG.md` and displays a clickable `v3.5.5` badge in the sticky dashboard header (opening `CHANGELOG.md` in `Configuration` on click) without duplicating version strings.

### Changed
- **`Git & Delivery Strategy` Top Row (`GovernanceMatrixView.tsx`):** Moved the **Git & Delivery Strategy** reference card to the first row at the top of the **Matrix & Rules** tab and tuned the invariants grid to `minmax(180px, 1fr)` so all five invariants align cleanly across one desktop row.
- **Workflow-Ordered Pipeline Toggles (`PipelineCard.tsx`):** Reordered the `Task & PR Pipeline` view toggles left-to-right to follow the delivery workflow: **`Kanban Board (N)`** → **`Open PRs (N)`** → **`Recently Merged (N)`**.

---

## [3.5.4] - 2026-11-20 (PR #21)

### Changed
- **Manual-Ping `Claude Monitor` Intake & Autonomous Swarm Status Ownership (`docs/claude-ready-intake-task.md`, `docs/ai-strategy-and-pilots.md`, `agents/README.md`):** Shifted `Planned` → `Ready` intake from Claude Desktop Scheduled Tasks to a zero-idle-token **maintainer `Ready` move + manual ping** in the standing local `Claude Monitor` (`COO`) session, while `Claude Monitor` and the swarm autonomously advance Kanban status through `In progress` → `In review` → `Done` (documenting why `GitHub-Ereignis` cloud triggers do not fit Project v2 drag-and-drop and keeping the local `Task Scheduler` pre-check as an optional future upgrade).

---

## [3.5.3] - 2026-11-20 (PR #19)

### Added
- **Claude Scheduled Task Template (`docs/claude-ready-intake-task.md`):** Added a ready-to-paste configuration guide and `COO: Kanban Ready Intake` prompt for Claude Desktop *Geplante Aufgaben*, linked from [`docs/ai-strategy-and-pilots.md`](docs/ai-strategy-and-pilots.md) and [`agents/README.md`](agents/README.md).

---

## [3.5.2] - 2026-11-20 (PR #18)

### Added
- **Kanban `Planned` → `Ready` Maintainer Pull-Trigger & Local Automation Strategy (`manifest.md`, `docs/delivery-workflow.md`, `docs/ai-strategy-and-pilots.md`):** Documented `Planned` → `Ready` as the explicit maintainer pull-trigger with `Claude Monitor` (`COO`) as sole intake owner (`In progress` handoff, WIP/lock/`needs-specification` guardrails, read-only dashboard invariant), alongside local GitHub GraphQL polling options (`Zero-Token` Windows pre-check vs. Claude Scheduled Tasks / `/loop` vs. Codex/Antigravity roles).

---

## [3.5.1] - 2026-11-20 (PR #17)

### Changed
- **1:1 GitHub Kanban Sync (`PipelineProvider.cs`, `DashboardContracts.cs`, `PipelineCard.tsx`):** Updated the third Task & PR Pipeline toggle to **`Kanban Board (N)`** mirroring GitHub Project #1 (`Ready`, `In progress`, `In review`) 1:1 with both **PRs and Issues**, live column summary counters, direct `Open GitHub Kanban` link, and zero hidden items (board-drift warnings appear inline without filtering items out).
- **Kanban Cleanup (Option A):** Returned legacy idle issues (`#35`, `#36`, `#136`, `#140`) on MOBAflow Kanban Project #1 back to `Planned`.

---

## [3.5.0] - 2026-11-19 (PR #16)

### Added
- **Active Issues Kanban View (`PipelineProvider.cs`, `DashboardContracts.cs`, `PipelineCard.tsx`):** Queries active GitHub Project Kanban columns (`In progress`, `In review`, `Ready`) via a single filtered GraphQL call (`TryLoadActiveKanbanBoardAsync`), enriches issues with PR links/writers/locks/participants, surfaces issues that do not have an open PR yet (`No PR yet`), and isolates `Closed on GitHub` / `Stale / No Writer` board entries into a collapsible **Board Drift** section.

---

## [3.4.3] - 2026-11-19 (PR #15)

### Added
- **Explicit PR `BLOCKED` / `DIRTY` Reasons (`PipelineProvider.cs`, `PipelineCard.tsx`):** Extracts concrete blocking causes (`Draft PR`, merge conflicts, behind `main`, `REVIEW_REQUIRED` / `CHANGES_REQUESTED`, `BLOCKED` review gates, plus failing/running check names from `statusCheckRollup`) and renders them directly inline under blocked PR rows and in badge tooltips.
- **Inline Kanban Status on Open PRs (`PipelineProvider.cs`):** Reads `projectItems` directly on open PRs so items like PR `#501` display their live Kanban column (e.g., `Kanban: In review`) regardless of overall GitHub Project item count.

---

## [3.4.2] - 2026-11-19 (PR #14)

### Changed
- **`Configuration` Tab Header (`StatusHeader.tsx`):** Renamed the third header tab from `Config` to `Configuration` and removed the leading document icon.
- **Monitor Card Order (`DashboardSnapshotService.cs`, `MonitorCards.tsx`):** Ordered the standing monitor cards with `Codex Monitor` first, followed by `Claude Monitor` and `Antigravity Monitor`.

---

## [3.4.1] - 2026-11-19 (PR #13)

### Changed & Removed
- **AI Strategy & Monitor Model Update (`docs/ai-strategy-and-pilots.md`, `manifest.md`, `docs/delivery-workflow.md`, `agents/antigravity/agents/head-of-ai-strategy.md`, Dashboard providers/UI):** Defined **`Orchestrator (Neon)`** (`gemini-pro-orchestrator-neon`) as the standing model for `Antigravity Monitor` and updated `Codex Monitor` to **`Sol 6.2`** (`gpt-6.2-sol`).
- **Generation-Aligned Versioning (`CHANGELOG.md`, `package.json`, `dashboard/DESIGN.md`):** Aligned `MOBAdev` Semantic Versioning on the Gen#3 `3.x` baseline (`3.0.0+`, with earlier MOBAflow setups predating this repo as Gen#1 and Gen#2).
- **Simplified Header & `MOBAdev`-Only Docs (`StatusHeader.tsx`, `ConfigDocsProvider.cs`, `GovernanceMatrixView.tsx`):** Removed the `MOBAflow Instructions` tab and backend `mobaflow` scope to keep the cockpit focused on `MOBAdev` configuration files; shortened the third header tab title to `Config` and repointed `Git & Delivery Strategy` quick links to `Manifest` (`manifest.md`) and `Delivery Workflow` (`docs/delivery-workflow.md`).

### Fixed
- **Cross-View Badge & Border Clipping (`base.css`, `HygieneAndSyncPanel.tsx`, `PipelineCard.tsx`, `ConfigDocsView.tsx`, `GovernanceMatrixView.tsx`, `RoleAndModelIcons.tsx`):** Added `.fui-Badge { flex-shrink: 0; white-space: nowrap; }`, flex truncation (`flex: 1 1 0; min-width: 0; overflow: hidden`) on Worktree/Session rows so `Stale / Merged` never wraps or clips, plus wrapping container pills (`wrapPill`, `monoPill`, `pathPill`, `riskCellStack`, `ModelBadge` `wrap`) and top-aligned `10px` table cell spacing across `Matrix & Rules`.
- **Markdown Link Cleanup in Governance Tables (`GovernanceProvider.cs`):** Stripped Markdown inline links down to plain readable link text when extracting role responsibilities and matrix descriptions.

---

## [3.4.0] - 2026-11-19 (PR #12)

### Added
- **Dashboard Title & Warning Breakdown Popover:** Rebranded the read-only cockpit to **MOBAdev Agent Swarm Gen#3** and added an interactive Fluent `Popover` on the header warnings badge breaking down rules drift, stale worktrees, extra sessions, and quota pauses with 1-click jump links.
- **PR Merge Gates & Plain-English `UNSTABLE`:** Each PR row now displays a `Gates X/Y` progress strip derived from existing PR evidence (`Writer`, optional `Companion`, `CI & Sonar`, `P1 Final`, `Cross-Family`, `Auto-Merge`) and translates GitHub `UNSTABLE` into `Checks Pending` / `Checks Failing`.
- **Read-Only Rules Diff (`GET /api/governance/diff`):** Added expandable `Show Diff` / `Hide Diff` inspection in `Matrix & Rules` with strict allow-list and path-traversal protection plus `<repo-root>/MOBAflow` normalization.
- **Read-Only Configuration Tabs (`MOBAdev Config`, `MOBAflow Instructions`):** Added allow-listed endpoints (`GET /api/docs`, `GET /api/docs/content`) and a Master-Detail Markdown viewer (`Formatted` / `Raw`, search filter, YAML frontmatter bar).
- **Git & Delivery Strategy Reference Card:** Added the 5 MOBAflow Git invariants (`Small Batches`, `Worktree Isolation`, `Merge Never Rebase`, `One Writer · Locks · Code WIP <= 3`, `Head-Bound Squash Auto-Merge`) to `Matrix & Rules` with direct links to the authoritative instruction files.
- **Repository Changelog:** Added [CHANGELOG.md](CHANGELOG.md) and included it in the allow-listed `MOBAdev Config` tab and [README.md](README.md).

### Changed
- **Compact Monitor Cards & 1-Line Triad Strip:** Aligned all three Monitor cards to a unified footer divider baseline, formatted raw RRULE strings (e.g. `Active · Hourly`), moved `Escalation: Human` into the Triad header row, and refined Triad WIP to `Code WIP: N / 3 (+Docs)` matching MOBAflow's Class `L` exemption rule.
- **Scannable PR & Hygiene Density:** Reduced PR participant cards to compact single-line pills and collapsed stale MOBAflow worktrees beyond 3 entries with an interactive expand toggle.

### Fixed
- **Slice-Header Writer Detection (`PrParticipantExtractor`):** Explicitly parses `- Writer:` slice-header lines before falling back to body heuristics so `P4 slice builder (Claude)` resolves to `P4` / `Claude Fable 5.2` even when templates mention `(P1-P4)`.

---

## [3.3.0] - 2026-11-19 (PR #11)

### Added
- **Fluent UI 2 Adoption:** Migrated the React cockpit to `@fluentui/react-components` and `@fluentui/react-icons` aligned with `MOBAflow`'s WinUI 3 Light/Dark Fluent styling (`#0078D4`).
- **Role & Model Iconography (`RoleAndModelIcons.tsx`):** Added distinct outlined icons and a consistent Light/Dark 8-color system for every role and AI model across monitors, triad, PR tasks, and matrix tables.
- **`Decision & Steering Triad` Bar (`DecisionTriadCard.tsx`):** Added a compact Row-2 selection council strip between the Monitor cards and the Task & PR Pipeline.
- **Linked GitHub Issues & Risk Class Fix (`PipelineProvider.cs`):** Extracted linked GitHub issues from `closingIssuesReferences`, slice headers, explicit keywords, and branch names, resolved titles via `gh issue list`, and fixed `RiskClassRegex` for parenthesized `- Risk class (H/M/L): ...` headers.

### Changed
- Standardized all dashboard UI copy, glossary tooltips, relative timestamps, and API status notices to plain English (`Rules State · Actual vs. Target`, `Hashes (Actual / Target)`).

---

## [3.2.1] - 2026-11-19 (PR #10)

### Added
- **Per-Task Agent, Role & Model Attribution (`PrParticipantExtractor.cs`):** Added extraction of participating agents, profiles (`P1`–`P4`), models, and statuses per PR across both `Open` and `Recently Merged` views.
- **`Start-Dashboard.ps1` Readiness Wait:** Polls `/api/health` before opening the browser so `-OpenBrowser` never hits `ERR_CONNECTION_REFUSED` during startup.

---

## [3.2.0] - 2026-11-19 (PRs #7, #8, #9)

### Added
- **Dashboard Design Concept (`dashboard/DESIGN.md`):** Co-designed strictly read-only, zero-duplication, loopback-only (`127.0.0.1:5179`) architecture with `Head of UI/UX` (PR #7).
- **.NET 10 Read-Only Backend (`MobaDev.Dashboard.Api`):** Implemented whitelisted metadata providers (`ClaudeMonitorProvider`, `CodexMonitorProvider`, `AntigravityMonitorProvider`, `GovernanceProvider`, `PipelineProvider`, `WorktreeProvider`) and xUnit tests (PR #8).
- **React + Vite Cockpit (`MobaDev.Dashboard.Web`) & Launcher (`dashboard/Start-Dashboard.ps1`):** Delivered Light/Dark UI with `Live Operations` and `Matrix & Rules` tabs plus Vitest coverage (PR #9).

---

## [3.1.0] - 2026-11-18 (PRs #3, #4, #5, #6)

### Changed
- **Unified Standing Monitors & Hygiene (PRs #5, #6):** Standardized permanent monitor names (`Claude Monitor`, `Codex Monitor`, `Antigravity Monitor`) and enforced the 1-monitor-per-tool rule across agent definitions and docs.
- **MOBAflow Kanban Board Migration (PR #4):** Moved slice and lock tracking from `MOBAdev` issue #1 to the MOBAflow GitHub Project Kanban and PR headers.
- **Versioned Multi-Model Setup (PR #3):** Versioned `manifest.md`, Antigravity and Claude agent/rule backups, and `Orchestrator (Argon)` pilot notes.

---

## [3.0.0] - 2026-11-16 (PR #2 & Baseline 2026-11-05)

### Added
- Initial `MOBAdev` repository structure, MIT license, rebuild runbook, setup inventory, pilot skills (`skills/`), and MOBAflow small-batch delivery workflow documentation (`docs/delivery-workflow.md`).

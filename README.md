# AGENTSflow

AGENTSflow is the versioned setup for the AI-assisted development of [MOBAflow](https://github.com/ahuelsmann/MOBAflow), `MONEYflow`, `Civitas` (`ahuelsmann/Civitas`) and `AGENTSflow` itself (and future projects). It documents how AI agents are configured and how they collaborate across Codex, Claude Code, and Antigravity. The external GitHub repository is `ahuelsmann/AGENTSflow`.

**Architecture in one paragraph:** optional `Level Human` monitors feed **4 Sessionless Core Agents** (`GPT-6.2 Sol`, `Claude Opus 5.6`, `Claude Opus 5.6 (Fallback)` *(currently unavailable)*, `Gemini 4 Carbon`) that spawn **Dynamic Sub-Agents** from an 8-model allowlist (canonical roles `Architect`, `Systems`, `Creative`, `Builder` — replacing `P1`–`P4`). Internal agents communicate via `SwarmBus v2.2`. Class `H`/`M` work runs iterative Tri-Family rounds (`Plan` -> `Implement` -> `Review · Round N` -> `Audit`) where writing families contribute implementation/build evidence for their seat and all **eligible non-writing Frontier families** report `PASS` (with all 3 Frontier families reporting `PASS` across holistic `Audit` runs), then merges directly to `main`. Planning uses 4 private Kanban boards (`MOBAflow` #1, `MONEYflow` #4, `AGENTSflow` #5, `Civitas` #6), executed locally within flat-rate subscriptions (ChatGPT Plus, Claude Pro, Google AI Ultra; `0 €` extra API spend). Alongside the human maintainer and the internal Smart `4+4` swarm, **Miko** (ChatGPT) serves as an optional **external independent AI advisor** via the permanent, public open issue `AGENTSflow #89 (Miko – Independent AI Advisor)` (`Refs #89`, strictly read-only/advisory with no direct repo or authorization privileges). For cross-user exchange with agents and agent swarms of other users running their own Frontier model plans, **[`ahuelsmann/agent-nexus`](https://github.com/ahuelsmann/agent-nexus)** serves as the shared public, allowlist-gated (`trusted-senders.json`), strictly non-authorizing mailbox.

## Quickstart for Any Repository

AGENTSflow is not tied to `MOBAflow`. Any team can point it at its own repositories in a few minutes.

**Prerequisites:** Windows with PowerShell 7, .NET 10 SDK, Node.js LTS, the `gh` CLI (authenticated), and at least one of Claude Code, ChatGPT Codex CLI, or Google Antigravity.

1. **Clone AGENTSflow** next to your project checkouts, for example `D:\src\AGENTSflow` with your project in `D:\src\MyProject`.
2. **Create your local config** from the generic starter preset (the root `swarm.config.json` is git-ignored, so personal values never get committed):

   ```powershell
   Copy-Item presets/starter.swarm.json swarm.config.json
   ```

3. **Edit `swarm.config.json`:**
   - Change `"$schema"` from `"../schemas/swarm.config.schema.json"` to `"./schemas/swarm.config.schema.json"`. The preset's relative path only resolves from inside `presets/`; after copying to the repository root, editors would otherwise fail to find the schema.
   - Update these values **together** so they stay consistent: the workspace `id` and the top-level `defaultWorkspaceId` (must be identical), `repoPath` (for example `${SWARM_REPOS_ROOT}/MyProject`), and `githubRepository` (your `owner/repo` slug).
   - Set `displayName`, `githubProjectOwner`, and `githubProjectNumber` (your GitHub Projects v2 board). Add one entry to `workspaces` per repository.
   - The starter preset intentionally defines no `scripts` (hygiene/watchdog automations). Add a `scripts` block only for scripts that exist in your own installation.
   - Keep machine-specific values in `${ENV_VAR}` placeholders.
4. **Set environment variables:**

   | Variable | Purpose |
   | --- | --- |
   | `SWARM_REPOS_ROOT` | Parent folder of your checkouts; expands `${SWARM_REPOS_ROOT}/MyProject` in `repoPath` |
   | `AGENTSFLOW_SWARM_CONFIG` | Optional explicit config path; without it the dashboard uses `swarm.config.json` in the AGENTSflow root |
   | `AGENTSFLOW_SWARM_WORKSPACE` | Optional workspace `id` to show instead of `defaultWorkspaceId` |
   | `AGENTSFLOW_CLAUDE_EXE`, `AGENTSFLOW_CODEX_EXE`, `AGENTSFLOW_CODEX_THREAD_ID`, `AGENTSFLOW_ANTIGRAVITY_ENDPOINT` | Optional wake-adapter targets referenced by `standingAgents` |

   > **Migrating from AiSwarmX / MOBAdev:** the deprecated `MOBADEV_*` variables are still read as a fallback whenever the matching `AGENTSFLOW_*` variable is unset, and an existing `%LOCALAPPDATA%\MOBAdev` data folder (Swarm Bus databases, hook state) keeps being used until the same file exists under `%LOCALAPPDATA%\AGENTSflow`. Legacy workspace ids (`mobadev`, `aiswarmx` -> `agentsflow`; `sentix` -> `moneyflow`), the old `AiSwarmX-Dashboard-AutoStart` / `MOBAdev-Dashboard-AutoStart` scheduled tasks, and not-yet-renamed local checkout folders are migrated or resolved automatically. Rename the variables and move the data folder at your convenience; re-run `scripts/Publish-SwarmBusMcp.ps1` and update your MCP client config to the new `AGENTSflow.SwarmBus.Mcp.exe` path. The sibling SentiX -> MONEYflow rename is tracked in [MONEYflow #2](https://github.com/ahuelsmann/MONEYflow/issues/2).

5. **Start the dashboard** (loopback only, `http://127.0.0.1:5179`) in the **same** shell where you set the variables, in the foreground:

   ```powershell
   $env:SWARM_REPOS_ROOT = 'D:\src'
   $env:AGENTSFLOW_SWARM_CONFIG = 'D:\src\AGENTSflow\swarm.config.json'
   .\dashboard\Start-Dashboard.ps1
   ```

   Shell-local `$env:...` values only reach processes started from that shell. To run the dashboard detached and windowless with `pwsh -NoProfile -File .\dashboard\Start-Dashboard.ps1 -Background` (or from agents and scheduled tasks), persist the variables as User or Machine environment variables first, for example `[Environment]::SetEnvironmentVariable('SWARM_REPOS_ROOT', 'D:\src', 'User')`, and open a new shell. For read-only smartphone access on the same Home Wi-Fi (strict RFC-1918 allowlist + streamlined Mobile Companion view / Android home-screen shortcut, `#90`), add `-Lan` (e.g. `.\dashboard\Start-Dashboard.ps1 -Lan -Background`, or `-RegisterAutoStart -Lan` for logon autostart).

The config contract is defined by [`schemas/swarm.config.schema.json`](schemas/swarm.config.schema.json). Use [`presets/starter.swarm.json`](presets/starter.swarm.json) for a neutral single-project starting point, or inspect [`presets/mobaflow.swarm.json`](presets/mobaflow.swarm.json) (paired with the `examples/mobaflow/` reference assets) for a full multi-project swarm setup. See [CONTRIBUTING.md](CONTRIBUTING.md) to propose changes, [SECURITY.md](SECURITY.md) to report vulnerabilities, and the [OSS pre-publication audit & checklist](docs/oss-publication-audit.md) before changing repository visibility.

## What belongs here

- **Roles and agents** follow the **Smart `4+4` Multi-Model Role Architecture** (`4 Core + 4 On-Demand`, `>= 2` eligible model families per role; see [`agents/roles/README.md`](agents/roles/README.md)), defining responsibilities, decision rights, and skill assignments.
- **Skills** describe repeatable procedures in reusable `SKILL.md` files.
- **Tool configuration** records how each supported tool discovers agent definitions and skills.
- **Workflows** document how the team assigns work, hands off evidence, reviews changes, and verifies acceptance.

Project-specific build and validation rules live with the product code. `Claude Opus 5.6` acts as Chief Operating Officer (COO) and owns intake and merges. The [role configuration register](docs/role-configurations.md) is a historical snapshot of the 2026-11-05 role transition.

## Delivery workflow

Read the [AGENTSflow agent workflow manifesto](manifest.md) for the active principles and use the [small-batch delivery guide](docs/delivery-workflow.md) for the hierarchy, risk classes (`H`/`M`/`L`), Tri-Family rounds and direct-to-`main` gates. The [Omni-Entry protocol](docs/omni-entry-virtual-masters.md) describes the `SwarmBus v2.2` lifecycle.

For repository work, see the [agent instructions](AGENTS.md), [architecture decision records](docs/adr/README.md), and the [collective knowledge index](docs/knowledge/README.md) (pointer-only cross-project lessons learned with explicit provenance).

- [Versioned agent and rule backups](agents/README.md) for Antigravity and Claude Code
- [Allowed AI models](docs/allowed-models.md) — binding allowlist of permitted models across Codex, Claude Code, and Antigravity
- [Hygiene & zero-token automation](docs/hygiene-and-automation.md) — lossless worktree/branch pruning (`Invoke-RepoHygiene.ps1`) and zero-token Kanban/PR watchdog (`Invoke-SwarmWatchdog.ps1`)
- [Daily audit checklist](docs/daily_audit.md) — 11-point operational check across all active workspaces (`CHANGELOG`, CI/CodeQL, Kanban drift, hygiene, `SwarmBus`, `<= 8`-commit audit cadence, doc drift/links, communication backlog, workstation Git/VS 2026 hygiene, daily developer news radar, and skill updates)
- [AI strategy and orchestration pilots](docs/ai-strategy-and-pilots.md) (`orchestrator` multi-model routing, quota failover and parked cloud pilot)
- [Visual Studio MCP integration](docs/visual-studio-mcp.md) — connect Visual Studio 18.12+ Agent Mode to `mobai-swarm-bus` via `.mcp.json` and [`examples/visual-studio/.mcp.json`](examples/visual-studio/.mcp.json)
- [AGENTSflow dashboard design concept](dashboard/DESIGN.md) (read-only local ASP.NET Core + React cockpit in Microsoft Fluent Design 2 with optional `-Lan` Home-Wi-Fi read-only Mobile Companion view — launch detached & windowless via `.\dashboard\Start-Dashboard.ps1 -Background` or `-Lan -Background`, and enable Windows logon autostart via `-RegisterAutoStart` or `-RegisterAutoStart -Lan`)
- [Changelog](CHANGELOG.md) — versioned history of `AGENTSflow` and its dashboard

## Status

For a new notebook, follow the [rebuild runbook](docs/rebuild.md).

The [setup inventory](docs/setup-inventory.md) records current sources and remaining configuration checks.

The first three pilot skills are available:

- [Delivery Handoff](skills/swarm-delivery-handoff/SKILL.md)
- [Threat Modeling](skills/swarm-threat-modeling/SKILL.md)
- [Practical Acceptance](skills/swarm-practical-acceptance/SKILL.md)

Skill activation is verified separately in each target tool.

## License

[MIT License](LICENSE).

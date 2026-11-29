# AiSwarmX

AiSwarmX is the versioned setup for the AI-assisted development of [MOBAflow](https://github.com/ahuelsmann/MOBAflow), `SentiX` and `AiSwarmX` itself (and future projects). It documents how AI agents are configured and how they collaborate across Codex, Claude Code, and Antigravity. The external GitHub repository is `ahuelsmann/AISwarmX`.

**Architecture in one paragraph:** optional `Level Human` monitors feed **4 Sessionless Core Agents** (`GPT-6.2 Sol`, `Claude Opus 5.5`, `Claude Opus 5.5 (Fallback)`, `Gemini 4 Carbon`) that spawn **Dynamic Sub-Agents** from an 8-model allowlist. All agents communicate via `SwarmBus v2.2`. Class `H`/`M` work runs iterative Tri-Family rounds (`Plan` -> `Implement` -> `Review · Round N`) until `Sol`, `Opus` and `Gemini` all report `PASS`, then merges directly to `main`. Planning uses 3 private Kanban boards (`MOBAflow` #1, `SentiX` #4, `AiSwarmX` #5), executed locally within flat-rate subscriptions (ChatGPT Plus, Claude Pro, Google AI Ultra; `0 €` extra API spend).

## What belongs here

- **Roles and agents** define responsibilities, decision rights, and skill assignments.
- **Skills** describe repeatable procedures in reusable `SKILL.md` files.
- **Tool configuration** records how each supported tool discovers agent definitions and skills.
- **Workflows** document how the team assigns work, hands off evidence, reviews changes, and verifies acceptance.

Project-specific build and validation rules live with the product code. `Claude Opus 5.5` acts as Chief Operating Officer (COO) and owns intake and merges. The [role configuration register](docs/role-configurations.md) is a historical snapshot of the 2026-11-05 role transition.

## Delivery workflow

Read the [AiSwarmX agent workflow manifesto](manifest.md) for the active principles and use the [small-batch delivery guide](docs/delivery-workflow.md) for the hierarchy, risk classes (`H`/`M`/`L`), Tri-Family rounds and direct-to-`main` gates. The [Omni-Entry protocol](docs/omni-entry-virtual-masters.md) describes the `SwarmBus v2.2` lifecycle.

- [Versioned agent and rule backups](agents/README.md) for Antigravity and Claude Code
- [Allowed AI models](docs/allowed-models.md) — binding allowlist of permitted models across Codex, Claude Code, and Antigravity
- [Hygiene & zero-token automation](docs/hygiene-and-automation.md) — lossless worktree/branch pruning (`Invoke-RepoHygiene.ps1`) and zero-token Kanban/PR watchdog (`Invoke-SwarmWatchdog.ps1`)
- [AI strategy and orchestration pilots](docs/ai-strategy-and-pilots.md) (Head of AI Strategy, `Gemini 4 Carbon`, quota failover and parked cloud pilot)
- [AiSwarmX dashboard design concept](dashboard/DESIGN.md) (read-only local ASP.NET Core + React cockpit in Microsoft Fluent Design 2 — launch detached via `.\dashboard\Start-Dashboard.ps1 -Background` or enable Windows logon autostart via `.\dashboard\Start-Dashboard.ps1 -RegisterAutoStart`)
- [Changelog](CHANGELOG.md) — versioned history of `AiSwarmX` and its dashboard

## Status

For a new notebook, follow the [rebuild runbook](docs/rebuild.md).

The [setup inventory](docs/setup-inventory.md) records current sources and remaining configuration checks.

The first three pilot skills are available:

- [Delivery Handoff](skills/mobaflow-delivery-handoff/SKILL.md)
- [Threat Modeling](skills/mobaflow-threat-modeling/SKILL.md)
- [Practical Acceptance](skills/mobaflow-practical-acceptance/SKILL.md)

Skill activation is verified separately in each target tool.

## License

[MIT License](LICENSE).

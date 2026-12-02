# MOBAflow Reference Overlay (`examples/mobaflow/`)

This folder holds the concrete **MOBAflow** multi-project reference customizations that pair with [`presets/mobaflow.swarm.json`](../../presets/mobaflow.swarm.json):

- `agents/antigravity/rules/mobaflow-agent-network.md` — MOBAflow/MONEYflow/AGENTSflow global Antigravity rule
- `agents/antigravity/agents/` — `head-of-ai-strategy.md`, `head-of-mobanews.md`, `head-of-ui-ux.md`
- `agents/claude/agents/` — `p1-companion-reviewer.md`, `p1-final-reviewer.md`, `p1-safety-architect.md`, `p4-fast-slice-builder.md`
- `skills/` — `mobaflow-delivery-handoff`, `mobaflow-practical-acceptance`, `mobaflow-threat-modeling`

## How it pairs with top-level `agents/` and `skills/`

- Top-level [`agents/`](../../agents/) and [`skills/`](../../skills/) ship repository-agnostic `AGENTSflow` (`P1`–`P4`) templates and `swarm-*` skills suitable for any open-source adopter starting from [`presets/starter.swarm.json`](../../presets/starter.swarm.json).
- When the active swarm configuration includes the `mobaflow` workspace (for example via `presets/mobaflow.swarm.json` or `swarm.config.json`) or the primary workspace checkout folder is `MOBAflow`, `GovernanceProvider` overlays `examples/mobaflow/agents/` on top of `agents/` and includes `examples/mobaflow/skills/` so local `~/.gemini/config/` and `~/.claude/agents/` installations remain at `0` drift without polluting generic templates.

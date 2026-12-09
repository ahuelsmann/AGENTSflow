# MOBAflow Reference Overlay (`examples/mobaflow/`)

This folder holds the concrete **MOBAflow** multi-project reference customizations that pair with [`presets/mobaflow.swarm.json`](../../presets/mobaflow.swarm.json):

- `agents/antigravity/rules/mobaflow-agent-network.md` — MOBAflow/MONEYflow/AGENTSflow global Antigravity rule (aligned with the Smart `4+4` Multi-Model Role Architecture: `4 Core + 4 On-Demand`)
- `agents/antigravity/agents/` — `head-of-mobanews.md` (MOBAnews editorial overlay), `head-of-ui-ux.md` (WinUI 3 / MAUI / SharedUI / TrackPlan overlay)
- `skills/` — `mobaflow-delivery-handoff`, `mobaflow-practical-acceptance`, `mobaflow-threat-modeling`

## How it pairs with top-level `agents/` and `skills/`

- Top-level [`agents/`](../../agents/) and [`skills/`](../../skills/) ship repository-agnostic `AGENTSflow` (`4 Core + 4 On-Demand`) templates and `swarm-*` skills suitable for any open-source adopter starting from [`presets/starter.swarm.json`](../../presets/starter.swarm.json).
- When the active swarm configuration includes the `mobaflow` workspace (for example via `presets/mobaflow.swarm.json` or `swarm.config.json`) or the primary workspace checkout folder is `MOBAflow`, `GovernanceProvider` overlays `examples/mobaflow/agents/` on top of `agents/` and includes `examples/mobaflow/skills/` so local `~/.gemini/config/` and `~/.claude/agents/` installations remain at `0` drift without polluting generic templates.

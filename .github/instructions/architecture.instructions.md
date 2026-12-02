---
description: 'Project layering, trust boundaries and filesystem safety.'
applyTo: 'src/**'
---

# Architecture

- Keep `AGENTSflow.SwarmBus.Core` independent of ASP.NET Core and host projects. Put bus contracts, storage
  and coordination rules in Core. `AGENTSflow.Dashboard.Api` and `AGENTSflow.SwarmBus.Mcp` depend on Core.
- Keep presentation in Web and protocol handling at the hosts. The dashboard API serves strictly read-only `/api/*`
  telemetry projections on IPv4 loopback, while `POST /api/flowdeck/commands/*` stays unmapped by default
  (`Dashboard:FlowDeck:EnableActions=false`) and is gated behind `FlowDeckMutationFilter` on explicit opt-in
  ([ADR-0004](../../docs/adr/0004-flowdeck-opt-in-mutation-gate.md)). Route state changes through .NET SwarmBus v2.2.
  [ADR-0003](../../docs/adr/0003-dotnet-swarmbus-v2-single-source-of-truth.md)
- Gate file reads with `PathWhitelistGuard`. Enforce physical containment at path-separator boundaries and
  reject symlinks and reparse points on all segments. Deny reads when path inspection fails.
- Validate missing or empty payloads at the boundary, propagate cancellation, and use locale-independent error
  checks. Keep configuration generic and preserve the original failure if rollback also fails.

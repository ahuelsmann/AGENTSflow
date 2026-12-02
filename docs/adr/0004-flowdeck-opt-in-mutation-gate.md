# ADR-0004: FlowDeck opt-in loopback mutation gate

Status — Accepted

## Context

The AGENTSflow loopback dashboard serves read-only operational telemetry and live SignalR notifications over
`127.0.0.1` ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)). FlowDeck (#70) introduces operator
cockpit workflows that need two distinct capabilities:

1. Read-only session log drill-down across local standing-monitor and worker log roots without exposing raw
   filesystem paths, symlinks/reparse points, or accidental credential substrings.
2. Explicit operator-initiated control actions from the local browser UI without weakening the default read-only
   posture of `/api/*` telemetry or opening localhost endpoints to cross-origin, DNS-rebinding, cross-port, or
   simple-request CSRF attacks.

## Decision

1. **Default-closed opt-in configuration.** Add `Dashboard:FlowDeck:EnableActions` defaulting to `false` in code
   and `appsettings.json` (also honoring `AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS=true|1` when not explicitly overridden).
   When `EnableActions` is `false`, `/api/flowdeck/commands/*` routes are not mapped at all and return `404 Not Found`.
2. **Telemetry and hubs remain strictly read-only.** All `/api/*` telemetry endpoints, `/api/flowdeck/session`,
   `/api/flowdeck/logs*`, and SignalR hubs (`/hubs/swarm`) remain strictly read-only or notification-only. Authoritative
   bus state and persistence stay in `.NET SwarmBus v2.2` Core ([ADR-0003](0003-dotnet-swarmbus-v2-single-source-of-truth.md)).
3. **Ephemeral capability bootstrap (`GET /api/flowdeck/session`).** `FlowDeckTokenService` generates a per-process
   256-bit CSPRNG base64url token in memory only (never persisted to disk). When `EnableActions` is `false`,
   `GET /api/flowdeck/session` returns `{ actionsEnabled: false, token: null }`. When `EnableActions` is `true`, it
   issues the token only when `Host` is IPv4 loopback (`127.0.0.1` or `localhost`), `X-Requested-With: FlowDeck` is
   present, `Sec-Fetch-Site` is absent or `same-origin`, and any `Origin` header matches the exact allowed loopback
   origin set (`http://127.0.0.1:<port>` or `http://localhost:<port>`, plus `:5173` only when
   `IHostEnvironment.IsDevelopment()`).
4. **Fail-closed `FlowDeckMutationFilter` and dedicated CORS policy.** Command endpoints under
   `POST /api/flowdeck/commands/*` use a dedicated `"FlowDeckCommands"` CORS policy (`POST` only; exact allowed
   loopback origins; headers `Content-Type`, `X-FlowDeck-Token`, `X-Requested-With`) and enforce in order:
   - Reject IPv6 loopback (`::1` / `[::1]`) and non-loopback `Host` values (`403 Forbidden`; only `127.0.0.1` or
     `localhost` allowed).
   - Require HTTP `POST` (`405 Method Not Allowed` otherwise).
   - Require `Content-Type: application/json` media type (`415 Unsupported Media Type` otherwise).
   - Require `Origin` header matching the exact allowed loopback origin list (`403 Forbidden` when missing or
     unmatched, including `:5173` outside `Development`).
   - Require `Sec-Fetch-Site` (when present) to equal `same-origin` (`403 Forbidden` otherwise).
   - Require `X-FlowDeck-Token` validated via `CryptographicOperations.FixedTimeEquals` (`403 Forbidden` otherwise).
5. **Security headers and bounded read-only log drill-down.** Emit `X-Content-Type-Options: nosniff`,
   `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, and a strict `Content-Security-Policy` on HTML and API
   responses. Serve `GET /api/flowdeck/logs` (up to 30 catalog entries) and `GET /api/flowdeck/logs/tail` (last
   64 KiB / `1..300` lines) exclusively by allowlisted `sourceId`, guarded with `PathWhitelistGuard` containment,
   reparse-point rejection, opened-handle verification, and token/key redaction.

## Consequences

- Default deployments keep zero mapped mutation endpoints (`404 Not Found` on `/api/flowdeck/commands/*`) and
  preserve existing read-only dashboard guarantees (`405 Method Not Allowed` on `POST /api/snapshot`).
- Opted-in local FlowDeck sessions require a multi-layer browser proof (IPv4 loopback host, exact port-bound
  `Origin`, `Sec-Fetch-Site: same-origin`, `application/json` preflight trigger, and constant-time CSPRNG token)
  before any command payload is parsed.
- Ephemeral tokens rotate automatically on every API process restart and never touch disk or configuration files.
  See [AGENTS.md](../../AGENTS.md) for operating rules.

# ChatGptMcpGateway (Local PoC — AGENTSflow #94)

Standalone `.NET 10` / ASP.NET Core Streamable HTTP / JSON-RPC MCP gateway Proof-of-Concept for **AGENTSflow #94 (Lokaler PoC: Privates ChatGPT-MCP-Gateway für SwarmBus)**.

> **Scope Notice:** This is a **LOCAL-ONLY SYNTHETIC PoC**. It never opens external endpoints, tunnels, or ChatGPT Sites, never touches the live SwarmBus SQLite database, and never stores or commits live credentials.

## Architecture & Security Boundaries

- **Strict Advisory-Only Contract (Zero Authority):**
  - Exposes **only** 3 tools on `POST /mcp`:
    1. `nexus_send_advisory` — sends an advisory message with caller-bound `sender`, `recipient`, `subject`, `body`, and `idempotencyKey` (scoped per `(authenticatedSender, idempotencyKey)` with keyed HMAC-SHA256 payload fingerprinting over the original content). Open (un-acked) messages are never evicted when at capacity (`MAILBOX_CAPACITY_EXCEEDED`). Records local simulated bus acceptance (`deliveryState: "accepted"`, `simulatedRelayOnly: true`; no live SwarmBus relay) and returns a stable `messageId` with `advisoryOnly: true`, `triggersAction: false`, `triggersWake: false`.
    2. `nexus_list_messages` — returns only messages addressed to the authenticated caller (`Recipient == CallerActorId`).
    3. `nexus_ack_message` — strictly scoped to the owning recipient (unknown and foreign IDs return an identical `MESSAGE_NOT_FOUND_OR_FORBIDDEN` response); executes **bus-commit-before-ACK** (`ISimulatedSwarmBus.CommitAckAsync` MUST succeed before the local mailbox marks the message acknowledged; ambiguous post-commit failures return `ACK_OUTCOME_UNKNOWN` / `outcome_unknown` for safe idempotent retry).
- **Identity & Scope Isolation:**
  - Every `POST /mcp` request requires `Authorization: Bearer <token>` validated with constant-time SHA-256 comparison (`401` on missing/invalid token, `403` on missing scope).
  - Sender identity is bound from the authenticated token (`CallerContext.ActorId`); passing a mismatched `sender` in `nexus_send_advisory` is rejected.
  - Cross-recipient listing or ACK attempts are explicitly denied.
- **Safety Controls:**
  - Loopback-only default bind (`http://127.0.0.1:5194`), enforced at startup (`GatewayOptions.ValidateLoopbackBindUrl`).
  - `SecretRedactor` applies **best-effort defense-in-depth** redaction to secret-like patterns (tokens, API keys, JWTs, Basic auth, PEM blocks, `Bearer ...`, `client_secret=`, `DB_PASSWORD=`, `AccountKey=`, `password=...`) before persistence and response; callers must still never transmit live credentials.
  - Request byte cap (`MaxRequestBodyBytes`), field length caps, lone-surrogate rejection, and per-caller fixed-window send rate limiting.
  - Persistent simulated storage (`mailbox-state.json` (schema 2) and `simulated-swarmbus-commits.json` (schema 1), plus `idempotency-hmac.key` under `Gateway:StorageDirectory`, defaulting to OS temp dir) using atomic temp-file writes and `StorageFileLock`. Legacy mailbox schema 1 is rejected. Use a fresh storage directory for synthetic testing.

## Running & Testing Locally (VS Code & CLI)

Open `poc/ChatGptMcpGateway/` in VS Code (using the provided `.vscode/tasks.json` and `.vscode/launch.json`) or run from a shell inside `poc/ChatGptMcpGateway/`:

```powershell
# Build and run all automated tests (Release strict analyzers)
dotnet build ChatGptMcpGateway.sln -c Release
dotnet test ChatGptMcpGateway.sln -c Release --no-build
```

### Run Locally with Synthetic Tokens

In VS Code, press **F5** (`ChatGptMcpGateway (Local Synthetic PoC)`) or run the `run-local-synthetic` task. From PowerShell:

```powershell
$env:GATEWAY_TOKENS_JSON = '[{"token":"poc-synthetic-miko-token","actorId":"miko","scopes":["mcp:advisory"]},{"token":"poc-synthetic-atlas-token","actorId":"atlas","scopes":["mcp:advisory"]}]'
dotnet run --project src/ChatGptMcpGateway/ChatGptMcpGateway.csproj
```

### Synthetic HTTP / MCP Smoke Test

With the gateway listening on `http://127.0.0.1:5194`:

```powershell
$mikoHeaders = @{ Authorization = "Bearer poc-synthetic-miko-token"; "Content-Type" = "application/json" }
$atlasHeaders = @{ Authorization = "Bearer poc-synthetic-atlas-token"; "Content-Type" = "application/json" }

# 1. Initialize miko MCP session
$mikoInit = Invoke-WebRequest -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $mikoHeaders -Body '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"smoke-miko","version":"1.0"}}}'
$mikoSession = $mikoInit.Headers["Mcp-Session-Id"] | Select-Object -First 1
$mikoSessionHeaders = $mikoHeaders + @{ "Mcp-Session-Id" = $mikoSession }
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $mikoSessionHeaders -Body '{"jsonrpc":"2.0","method":"notifications/initialized"}'

# 2. List strictly advisory tools
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $mikoSessionHeaders -Body '{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}'

# 3. Send advisory (miko -> atlas) and capture stable messageId
$sent = Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $mikoSessionHeaders -Body '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"nexus_send_advisory","arguments":{"recipient":"atlas","subject":"Sync check","body":"Advisory note only","idempotencyKey":"smoke-1"}}}'
$sentId = $sent.result.structuredContent.messageId

# 4. Initialize atlas MCP session
$atlasInit = Invoke-WebRequest -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $atlasHeaders -Body '{"jsonrpc":"2.0","id":4,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"smoke-atlas","version":"1.0"}}}'
$atlasSession = $atlasInit.Headers["Mcp-Session-Id"] | Select-Object -First 1
$atlasSessionHeaders = $atlasHeaders + @{ "Mcp-Session-Id" = $atlasSession }
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $atlasSessionHeaders -Body '{"jsonrpc":"2.0","method":"notifications/initialized"}'

# 5. List messages as atlas and verify the sent messageId
$listed = Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $atlasSessionHeaders -Body '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"nexus_list_messages","arguments":{}}}'
$matched = $listed.result.structuredContent.messages | Where-Object { $_.messageId -eq $sentId } | Select-Object -First 1

# 6. ACK the sent messageId as atlas (commits to simulated SwarmBus first)
Invoke-RestMethod -Method Post -Uri http://127.0.0.1:5194/mcp -Headers $atlasSessionHeaders -Body "{`"jsonrpc`":`"2.0`",`"id`":6,`"method`":`"tools/call`",`"params`":{`"name`":`"nexus_ack_message`",`"arguments`":{`"messageId`":`"$($matched.messageId)`"}}}"
```

## Optional Local-Only Docker

The included `Dockerfile` (non-root UID `10001`) and `compose.yaml` bind strictly to `127.0.0.1:5194` with a read-only root filesystem and synthetic tokens:

```powershell
docker compose up --build
```

## Separation from Later Manual Pro-Webchat Acceptance Test

This local PoC is **strictly decoupled** from any external ChatGPT Site or Pro-Webchat integration:

- **Now (this PoC):** Validates protocol semantics, recipient/sender bindings, best-effort secret redaction, restart persistence, and bus-commit-before-ACK locally against synthetic storage.
- **Later (separately authorized manual Pro-Webchat acceptance test):** Only after explicit maintainer authorization would a private ChatGPT MCP connector be verified end-to-end (`send -> stable ID -> list -> ACK -> verify persistence in fresh chat & site storage`). **Agent Nexus GitHub remains the fallback channel.**

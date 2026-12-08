# Visual Studio MCP Integration (`.mcp.json`)

Connect Visual Studio 18.12+ Agent Mode to `mobai-swarm-bus` (`AGENTSflow.SwarmBus.Mcp`, `SwarmBus v2.2`) over `stdio` JSON-RPC 2.0. Visual Studio reads standard `.mcp.json` files validated by `https://json.schemastore.org/mcp.json` and exposes the 15 SwarmBus tools (`bus_project_sync`, `bus_locks`, `bus_status`, `bus_inbox`, `bus_send`, `bus_ack`, and siblings) directly inside Copilot Agent Mode.

## Configuration scopes

Visual Studio discovers `.mcp.json` files at both solution scope and user-profile scope:

| Scope | File location | Best used for | Version control |
| --- | --- | --- | --- |
| Solution-scoped (shared) | `<solution-root>\.mcp.json` | Repo-agnostic `${workspaceFolder}` config shared across contributors | Safe to commit when free of personal paths and secrets |
| Solution-scoped (local) | `<solution-root>\.vs\mcp.json` | Machine-local absolute paths (for example a published `.exe` binary) | Git-ignored by `.vs/` in root `.gitignore` |
| User-profile | `%USERPROFILE%\.mcp.json` | Sharing one local `AGENTSflow.SwarmBus.Mcp.exe` across multiple repositories | Outside repository (never committed) |

> [!NOTE]
> Always keep committed `.mcp.json` templates free of personal home-directory paths, usernames, and credentials. Use `${workspaceFolder}` in shared `.mcp.json` files, or write machine-local binary paths to `.vs\mcp.json` or `%USERPROFILE%\.mcp.json`.

## Option 1: Repo-agnostic `dotnet run` template (development)

A ready-to-copy, repository-agnostic template is checked in at [`examples/visual-studio/.mcp.json`](../examples/visual-studio/.mcp.json):

```json
{
  "$schema": "https://json.schemastore.org/mcp.json",
  "servers": {
    "mobai-swarm-bus": {
      "type": "stdio",
      "command": "dotnet",
      "args": [
        "run",
        "--project",
        "${workspaceFolder}/src/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.csproj",
        "-c",
        "Release",
        "--no-build"
      ]
    }
  }
}
```

Before opening Visual Studio Agent Mode with `--no-build`, compile the MCP host once in `Release` configuration so startup is fast and MSBuild does not write build output during MCP initialization:

```powershell
dotnet build src/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.csproj -c Release
```

Copy [`examples/visual-studio/.mcp.json`](../examples/visual-studio/.mcp.json) to `.mcp.json` (or `.vs\mcp.json`) at the solution root.

## Option 2: Published `AGENTSflow.SwarmBus.Mcp.exe` (fast startup & multi-repo)

For sub-second startup and cross-repository use (when Visual Studio is open on a target solution other than `AGENTSflow`), publish the MCP host once with [`scripts/Publish-SwarmBusMcp.ps1`](../scripts/Publish-SwarmBusMcp.ps1):

```powershell
pwsh -NoProfile -File scripts/Publish-SwarmBusMcp.ps1
```

This publishes the binary to `%LOCALAPPDATA%\AGENTSflow\bin\AGENTSflow.SwarmBus.Mcp\AGENTSflow.SwarmBus.Mcp.exe`.

You can generate a ready-to-use configuration file automatically with [`scripts/Export-VisualStudioMcpConfig.ps1`](../scripts/Export-VisualStudioMcpConfig.ps1):

```powershell
# Solution-local (git-ignored under .vs/)
pwsh -NoProfile -File scripts/Export-VisualStudioMcpConfig.ps1 -TargetPath .vs\mcp.json -WorkspaceId my-project

# Or user-profile scope across all solutions (explicit -Force to overwrite an existing file)
pwsh -NoProfile -File scripts/Export-VisualStudioMcpConfig.ps1 -TargetPath "$env:USERPROFILE\.mcp.json" -WorkspaceId my-project -Force
```

The script refuses to overwrite an existing file unless `-Force` is passed, resolves the published or built `AGENTSflow.SwarmBus.Mcp.exe` (or `.dll` via `dotnet`) on the local machine, and emits no secrets or hardcoded user names.

Equivalent manual configuration pointing to the published executable (replace `%LOCALAPPDATA%` with the expanded local application data folder in JSON, because Visual Studio `.mcp.json` expects an executable path):

```json
{
  "$schema": "https://json.schemastore.org/mcp.json",
  "servers": {
    "mobai-swarm-bus": {
      "type": "stdio",
      "command": "<LOCALAPPDATA>/AGENTSflow/bin/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.exe",
      "args": [],
      "env": {
        "AGENTSFLOW_SWARM_WORKSPACE": "my-project"
      }
    }
  }
}
```

## Local-first security boundary

- **Loopback / local SQLite storage only:** `AGENTSflow.SwarmBus.Mcp` opens the local SQLite database at `%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db` (or the path in `AGENTSFLOW_SWARM_BUS_V2_DB`) and communicates exclusively over local `stdio`. No network listener is opened; the optional dashboard remains bound to `127.0.0.1:5179`.
- **Clean `stdout` JSON-RPC framing:** `stdout` is strictly reserved for single-line JSON-RPC 2.0 messages, while the startup banner and diagnostics go to `stderr`.
- **No secrets in `.mcp.json`:** Neither the server nor the committed template requires API keys, tokens, or credentials. Automated repository checks (`OpenSourceReadinessArchitectureTests`) enforce zero credentials and zero personal home-directory paths across tracked files; see the [OSS pre-publication audit](oss-publication-audit.md).
- **Workspace-scoped `workspace_id` isolation:** Multiple repositories share the single local `swarm-bus-v2.db` safely by passing an explicit `workspace_id` on SwarmBus tool calls (`bus_project_sync`, `bus_locks`, `bus_status`, `bus_inbox`, and siblings) and optionally setting `AGENTSFLOW_SWARM_WORKSPACE` in the `.mcp.json` `env` block. See the [Omni-Entry protocol](omni-entry-virtual-masters.md) for the full multi-workspace lifecycle.

## Quick verification

Verify the local MCP binary and database health directly from PowerShell before connecting Visual Studio:

```powershell
dotnet run --project src/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.csproj -c Release --no-build -- --cli status --workspace-id default
```

<#
.SYNOPSIS
    Installs opt-in, non-blocking git telemetry hooks (post-checkout, post-commit) for SwarmBus.
.DESCRIPTION
    Repo-agnostic installer that writes lightweight POSIX sh post-checkout and post-commit hooks
    forwarding branch checkout (including feat/<N>-* issue inference) and commit activity to
    AGENTSflow.SwarmBus.Mcp (--cli project-sync --action update). Hooks exit 0 immediately if
    SwarmBus is unavailable so git operations are never blocked or failed.
.PARAMETER RepoPath
    Target git repository or worktree path. Defaults to the current working directory.
.PARAMETER WorkspaceId
    Optional SwarmBus workspace_id (defaults to $env:AGENTSFLOW_SWARM_WORKSPACE or repository folder name).
.PARAMETER Agent
    Agent identifier recorded as updated_by on project_state updates (default: 'git-hook').
.PARAMETER SwarmBusBin
    Optional explicit path to AGENTSflow.SwarmBus.Mcp.exe or .dll embedded as fallback in the hook.
.PARAMETER Uninstall
    Removes AGENTSflow-managed hook blocks from post-checkout and post-commit.
.PARAMETER Force
    Allows replacing an existing non-AGENTSflow hook file.
.EXAMPLE
    pwsh -NoProfile -File scripts/Install-SwarmGitHooks.ps1 -RepoPath . -WorkspaceId agentsflow
.EXAMPLE
    pwsh -NoProfile -File scripts/Install-SwarmGitHooks.ps1 -RepoPath . -Uninstall
#>
[CmdletBinding()]
param(
    [string]$RepoPath = '',
    [string]$WorkspaceId = '',
    [string]$Agent = 'git-hook',
    [string]$SwarmBusBin = '',
    [switch]$Uninstall,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$HookMarker = '# AGENTSFLOW_SWARM_GIT_HOOK_V1'

function Resolve-TargetPath {
    param([string]$InputPath)
    if ([string]::IsNullOrWhiteSpace($InputPath)) {
        return $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
    }
    $trimmed = $InputPath.Trim()
    if ([System.IO.Path]::IsPathRooted($trimmed)) {
        return [System.IO.Path]::GetFullPath($trimmed)
    }
    $baseDir = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
    return [System.IO.Path]::GetFullPath((Join-Path $baseDir $trimmed))
}

function Test-ReparsePoint {
    param([Parameter(Mandatory)][System.IO.FileSystemInfo]$Item)
    $Item.Refresh()
    if ($null -ne $Item.LinkTarget) { return $true }
    $attrs = [int]$Item.Attributes
    if ($attrs -ne -1 -and (($Item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)) {
        return $true
    }
    $existingItem = Get-Item -LiteralPath $Item.FullName -Force -ErrorAction SilentlyContinue
    if ($null -ne $existingItem) {
        if ($null -ne $existingItem.LinkTarget) { return $true }
        return (($existingItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
    }
    return $false
}

function Assert-NoReparseAncestor {
    param([Parameter(Mandatory)][string]$TargetPath)
    $current = [System.IO.DirectoryInfo]::new($TargetPath)
    while ($null -ne $current) {
        if (Test-ReparsePoint -Item $current) {
            throw "Refusing to access hooks through symlink/reparse point '$($current.FullName)'."
        }
        $current = $current.Parent
    }
}

function Escape-ShSingleQuoted {
    param([AllowEmptyString()][string]$Value = '')
    return $Value.Replace("'", "'""'""'")
}

$resolvedRepo = Resolve-TargetPath -InputPath $RepoPath
if (-not (Test-Path -LiteralPath $resolvedRepo -PathType Container)) {
    throw "Target repository directory not found: '$resolvedRepo'."
}
Assert-NoReparseAncestor -TargetPath $resolvedRepo

$hooksRaw = & git --no-optional-locks -C $resolvedRepo rev-parse --git-path hooks 2>$null
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($hooksRaw)) {
    throw "Target path is not inside a git repository: '$resolvedRepo'."
}

$hooksDir = if ([System.IO.Path]::IsPathRooted($hooksRaw.Trim())) {
    [System.IO.Path]::GetFullPath($hooksRaw.Trim())
}
else {
    [System.IO.Path]::GetFullPath((Join-Path $resolvedRepo $hooksRaw.Trim()))
}

Assert-NoReparseAncestor -TargetPath $hooksDir

$effectiveWs = if (-not [string]::IsNullOrWhiteSpace($WorkspaceId)) {
    $WorkspaceId.Trim().ToLowerInvariant()
}
elseif (-not [string]::IsNullOrWhiteSpace($env:AGENTSFLOW_SWARM_WORKSPACE)) {
    $env:AGENTSFLOW_SWARM_WORKSPACE.Trim().ToLowerInvariant()
}
else {
    $topRaw = (& git --no-optional-locks -C $resolvedRepo rev-parse --show-toplevel 2>$null)
    $leaf = if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($topRaw)) {
        Split-Path -Leaf $topRaw.Trim()
    }
    else {
        Split-Path -Leaf $resolvedRepo
    }
    ($leaf.ToLowerInvariant() -replace '[^a-z0-9\-_]', '-')
}

$effectiveAgent = if ([string]::IsNullOrWhiteSpace($Agent)) { 'git-hook' } else { $Agent.Trim() }
$embeddedBin = if ([string]::IsNullOrWhiteSpace($SwarmBusBin)) { '' } else { (Resolve-TargetPath -InputPath $SwarmBusBin).Replace('\', '/') }

$escapedWs = Escape-ShSingleQuoted -Value $effectiveWs
$escapedAgent = Escape-ShSingleQuoted -Value $effectiveAgent
$escapedBin = Escape-ShSingleQuoted -Value $embeddedBin

$sharedResolverBlock = @"
WS_ID='$escapedWs'
AGENT_ID='$escapedAgent'
CONFIGURED_BIN='$escapedBin'

resolve_swarmbus_cmd() {
  if [ -n "`${AGENTSFLOW_SWARMBUS_BIN:-}" ] && [ -f "`$AGENTSFLOW_SWARMBUS_BIN" ]; then
    printf '%s' "`$AGENTSFLOW_SWARMBUS_BIN"
    return 0
  fi
  if [ -n "`$CONFIGURED_BIN" ] && [ -f "`$CONFIGURED_BIN" ]; then
    printf '%s' "`$CONFIGURED_BIN"
    return 0
  fi
  if [ -n "`${LOCALAPPDATA:-}" ]; then
    LA_UNIX=`$(printf '%s' "`$LOCALAPPDATA" | tr '\\' '/')
    if command -v cygpath >/dev/null 2>&1; then
      LA_UNIX=`$(cygpath -u "`$LOCALAPPDATA" 2>/dev/null || printf '%s' "`$LA_UNIX")
    fi
    for cand in "`$LA_UNIX/AGENTSflow/bin/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.exe" "`$LA_UNIX/AGENTSflow/bin/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.dll"; do
      if [ -f "`$cand" ]; then
        printf '%s' "`$cand"
        return 0
      fi
    done
  fi
  if command -v AGENTSflow.SwarmBus.Mcp >/dev/null 2>&1; then
    command -v AGENTSflow.SwarmBus.Mcp
    return 0
  fi
  return 1
}

run_project_sync_bg() {
  BUS_BIN=`$(resolve_swarmbus_cmd) || return 0
  case "`$BUS_BIN" in
    *.dll)
      command -v dotnet >/dev/null 2>&1 || return 0
      dotnet "`$BUS_BIN" --cli project-sync "`$@" >/dev/null 2>&1 &
      ;;
    *)
      "`$BUS_BIN" --cli project-sync "`$@" >/dev/null 2>&1 &
      ;;
  esac
  return 0
}

extract_issue_from_branch() {
  printf '%s' "`$1" | sed -nE 's#^(feat|fix|chore|docs|refactor|test|ci|build|issue|codex|claude|antigravity)/(issue[-_])?([0-9]+)(-|/|`$).*#\3#ip' | head -n 1
}
"@

$postCheckoutScript = @"
#!/bin/sh
$HookMarker
# Non-blocking SwarmBus telemetry on branch checkout. Never fails git.
IS_BRANCH_CHECKOUT="`${3:-0}"
if [ "`$IS_BRANCH_CHECKOUT" != "1" ]; then
  exit 0
fi

BRANCH=`$(git --no-optional-locks symbolic-ref --short HEAD 2>/dev/null || true)
if [ -z "`$BRANCH" ]; then
  exit 0
fi

$sharedResolverBlock

ISSUE_NUM=`$(extract_issue_from_branch "`$BRANCH")
if [ -n "`$ISSUE_NUM" ]; then
  SLICE="Issue #`$ISSUE_NUM (`$BRANCH)"
else
  SLICE="`$BRANCH"
fi

run_project_sync_bg --action update --workspace-id "`$WS_ID" --agent "`$AGENT_ID" --current-slice "`$SLICE" || true
exit 0
"@

$postCommitScript = @"
#!/bin/sh
$HookMarker
# Non-blocking SwarmBus telemetry on commit. Never fails git.
BRANCH=`$(git --no-optional-locks symbolic-ref --short HEAD 2>/dev/null || true)
SHORT_SHA=`$(git --no-optional-locks rev-parse --short HEAD 2>/dev/null || true)
SUBJECT=`$(git --no-optional-locks log -1 --format=%s 2>/dev/null | cut -c1-120 || true)
if [ -z "`$SHORT_SHA" ]; then
  exit 0
fi

$sharedResolverBlock

ISSUE_NUM=`$(extract_issue_from_branch "`$BRANCH")
if [ -n "`$ISSUE_NUM" ]; then
  SLICE="Issue #`$ISSUE_NUM (`$BRANCH)"
elif [ -n "`$BRANCH" ]; then
  SLICE="`$BRANCH"
else
  SLICE="commit:`$SHORT_SHA"
fi

DECISION="Commit `$SHORT_SHA (`${BRANCH:-detached}): `$SUBJECT"
run_project_sync_bg --action update --workspace-id "`$WS_ID" --agent "`$AGENT_ID" --current-slice "`$SLICE" --decision "`$DECISION" || true
exit 0
"@

$hooks = @{
    'post-checkout' = $postCheckoutScript
    'post-commit'   = $postCommitScript
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$sortedHookNames = @($hooks.Keys | Sort-Object)
$changed = [System.Collections.Generic.List[string]]::new()

# Preflight every destination before modifying any hook file so conflicts never leave a partial install.
foreach ($hookName in $sortedHookNames) {
    $hookPath = Join-Path $hooksDir $hookName
    $hookFile = [System.IO.FileInfo]::new($hookPath)

    if (Test-ReparsePoint -Item $hookFile) {
        throw "Refusing to modify symlink/reparse hook '$hookPath'."
    }

    if (-not $Uninstall -and $hookFile.Exists) {
        $existing = [System.IO.File]::ReadAllText($hookPath)
        if (-not $existing.Contains($HookMarker, [System.StringComparison]::Ordinal) -and -not $Force) {
            throw "Existing custom hook '$hookPath' is not managed by AGENTSflow. Re-run with -Force to overwrite."
        }
    }
}

if (-not $Uninstall) {
    New-Item -ItemType Directory -Path $hooksDir -Force | Out-Null
}

$isUnixPlatform = -not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
    [System.Runtime.InteropServices.OSPlatform]::Windows)

foreach ($hookName in $sortedHookNames) {
    $hookPath = Join-Path $hooksDir $hookName
    $hookFile = [System.IO.FileInfo]::new($hookPath)

    if ($Uninstall) {
        if ($hookFile.Exists) {
            $existing = [System.IO.File]::ReadAllText($hookPath)
            if ($existing.Contains($HookMarker, [System.StringComparison]::Ordinal)) {
                Remove-Item -LiteralPath $hookPath -Force
                $changed.Add("removed:$hookName")
            }
        }
        continue
    }

    $lfContent = ($hooks[$hookName] -replace "`r`n", "`n").TrimEnd("`n") + "`n"
    [System.IO.File]::WriteAllText($hookPath, $lfContent, $utf8NoBom)
    if ($isUnixPlatform) {
        $execMode = [System.IO.UnixFileMode]::UserRead -bor
                    [System.IO.UnixFileMode]::UserWrite -bor
                    [System.IO.UnixFileMode]::UserExecute -bor
                    [System.IO.UnixFileMode]::GroupRead -bor
                    [System.IO.UnixFileMode]::GroupExecute -bor
                    [System.IO.UnixFileMode]::OtherRead -bor
                    [System.IO.UnixFileMode]::OtherExecute
        [System.IO.File]::SetUnixFileMode($hookPath, $execMode)
    }
    $changed.Add("installed:$hookName")
}

[pscustomobject]@{
    ok          = $true
    action      = if ($Uninstall) { 'uninstall' } else { 'install' }
    repoPath    = $resolvedRepo
    hooksDir    = $hooksDir
    workspaceId = $effectiveWs
    agent       = $effectiveAgent
    hooks       = @($changed)
} | ConvertTo-Json -Depth 3

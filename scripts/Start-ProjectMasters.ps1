<#
.SYNOPSIS
    1-Click N-Project session launcher: opens Windows Terminal tabs for configured Project Masters.
.DESCRIPTION
    Resolves workspace checkouts dynamically from swarm.config.json (if present) or presets/mobaflow.swarm.json,
    validates them, and opens one titled Windows Terminal tab per project/tool (for example "<DisplayName> · Claude",
    "<DisplayName> · Codex"). Each tab starts `pwsh -NoExit` in the repo root. By default the CLI is NOT started
    (safe: you type `claude` / `codex` yourself). With -AutoLaunchCli the tab runs `claude` or `codex`.
    The repos root comes from $env:SWARM_REPOS_ROOT, else the parent directory of the AGENTSflow checkout.
    No secrets are read, stored, or passed.
.PARAMETER Project
    All (default), or any workspace id / displayName defined in the active swarm configuration (case-insensitive).
.PARAMETER Tool
    Both (default), Claude or Codex.
.PARAMETER ConfigPath
    Optional explicit path to a swarm configuration JSON file (overrides $env:AGENTSFLOW_SWARM_CONFIG and auto-discovery).
.PARAMETER AutoLaunchCli
    Start the `claude` / `codex` CLI automatically in each tab (default: only open the shell).
.PARAMETER DryRun
    Print what would be launched; do not start Windows Terminal. Exits 0 even if wt.exe or a repo is missing.
.EXAMPLE
    pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -DryRun
.EXAMPLE
    pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -Project my-project -Tool Claude -AutoLaunchCli
#>
[CmdletBinding()]
param(
    [string]$Project = 'All',
    [ValidateSet('Both', 'Claude', 'Codex')][string]$Tool = 'Both',
    [string]$ConfigPath = '',
    [switch]$AutoLaunchCli,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$AgentsFlowPath = Split-Path -Parent $PSScriptRoot

function Resolve-SwarmConfigFilePath([string]$ExplicitPath, [string]$BaseRepoPath) {
    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        return $ExplicitPath.Trim()
    }
    if (-not [string]::IsNullOrWhiteSpace($env:AGENTSFLOW_SWARM_CONFIG)) {
        return $env:AGENTSFLOW_SWARM_CONFIG.Trim()
    }
    $localConfig = Join-Path $BaseRepoPath 'swarm.config.json'
    if (Test-Path -LiteralPath $localConfig -PathType Leaf) {
        return $localConfig
    }
    return (Join-Path $BaseRepoPath 'presets/mobaflow.swarm.json')
}

$EffectiveConfigPath = Resolve-SwarmConfigFilePath -ExplicitPath $ConfigPath -BaseRepoPath $AgentsFlowPath
if (-not (Test-Path -LiteralPath $EffectiveConfigPath -PathType Leaf)) {
    throw "Swarm configuration not found: $EffectiveConfigPath"
}
$swarmConfig = Get-Content -LiteralPath $EffectiveConfigPath -Raw -Encoding utf8 | ConvertFrom-Json
$configuredWorkspaces = @($swarmConfig.workspaces | Where-Object { $null -ne $_ -and $_.PSObject.Properties['id'] -and -not [string]::IsNullOrWhiteSpace($_.id) })
if ($configuredWorkspaces.Count -eq 0) {
    throw "No workspaces defined in swarm configuration: $EffectiveConfigPath"
}

$aliasMap = @{ 'mobadev' = 'agentsflow'; 'aiswarmx' = 'agentsflow'; 'sentix' = 'moneyflow' }
$selectedWorkspaces = if ($Project -ieq 'All') {
    $configuredWorkspaces
}
else {
    $trimmedProj = $Project.Trim()
    $lowerProj = $trimmedProj.ToLowerInvariant()
    $canonicalProj = if ($aliasMap.ContainsKey($lowerProj)) { $aliasMap[$lowerProj] } else { $lowerProj }
    $matched = @($configuredWorkspaces | Where-Object {
            "$($_.id)" -ieq $trimmedProj -or
            "$($_.id)" -ieq $canonicalProj -or
            ($_.PSObject.Properties['displayName'] -and "$($_.displayName)" -ieq $trimmedProj)
        })
    if ($matched.Count -eq 0) {
        $validNames = (@('All') + @($configuredWorkspaces | ForEach-Object { "$($_.id)" })) -join ', '
        throw "Unknown project '$Project'. Valid values for '$EffectiveConfigPath': $validNames"
    }
    $matched
}

function Resolve-ReposRoot {
    if ($env:SWARM_REPOS_ROOT -and (Test-Path -LiteralPath $env:SWARM_REPOS_ROOT -PathType Container)) {
        return (Resolve-Path -LiteralPath $env:SWARM_REPOS_ROOT).ProviderPath
    }
    $normalizedBase = ($AgentsFlowPath -replace '/', '\').TrimEnd('\')
    if ($normalizedBase -imatch '^(?<primary>.+)\\artifacts\\worktrees\\[^\\]+$') {
        $parentCandidate = Split-Path -Parent $Matches['primary']
        if ($parentCandidate -and (Test-Path -LiteralPath $parentCandidate -PathType Container)) {
            return (Resolve-Path -LiteralPath $parentCandidate).ProviderPath
        }
    }
    $directParent = Split-Path -Parent $normalizedBase
    if ($directParent -and (Test-Path -LiteralPath $directParent -PathType Container)) {
        return (Resolve-Path -LiteralPath $directParent).ProviderPath
    }
    return $null
}

function Resolve-SafeRepoPath([string]$RepoPath, [string]$ReposRoot) {
    if (-not $ReposRoot -or [string]::IsNullOrWhiteSpace($RepoPath)) { return $null }
    $p = $RepoPath -ireplace '\$\{SWARM_REPOS_ROOT\}', $ReposRoot
    if ($p -match '\$\{|%|[";&|`<>]' -or $p -match '(^|[\\/])\.\.([\\/]|$)') { return $null }
    if (-not [System.IO.Path]::IsPathRooted($p)) { return $null }
    if (-not (Test-Path -LiteralPath $p -PathType Container)) {
        # Fall back to a not-yet-renamed pre-#69 checkout folder (AGENTSflow -> MOBAdev/AiSwarmX, MONEYflow -> SentiX).
        $legacyFolders = @{ 'AGENTSflow' = @('MOBAdev', 'AiSwarmX'); 'MONEYflow' = @('SentiX') }
        $leaf = Split-Path -Leaf $p
        # @(...) keeps $legacy an array for 0/1 matches (StrictMode-safe .Count, no string indexing).
        $legacy = @(if ($legacyFolders.ContainsKey($leaf)) {
                $legacyFolders[$leaf] | ForEach-Object { Join-Path (Split-Path -Parent $p) $_ } | Where-Object { Test-Path -LiteralPath $_ -PathType Container }
            })
        if ($legacy.Count -eq 0) { return $null }
        $p = [string]$legacy[0]
    }
    $full = Get-TrimmedPath (Resolve-Path -LiteralPath $p).ProviderPath
    $rootFull = Get-TrimmedPath (Resolve-Path -LiteralPath $ReposRoot).ProviderPath
    if (-not (Test-PathUnderRoot -Path $full -Root $rootFull)) { return $null }
    # Fail closed on junctions/symlinks: the physical target must also stay below the physical repos root.
    $fullReal = Resolve-PhysicalPath -Path $full
    $rootReal = Resolve-PhysicalPath -Path $rootFull
    if (-not $fullReal -or -not $rootReal) { return $null }
    if (-not (Test-PathUnderRoot -Path $fullReal -Root $rootReal)) { return $null }
    return $full
}

function Get-TrimmedPath([string]$Path) {
    # Trims trailing separators but keeps a volume root intact ('C:\', '\', '/'): 'C:\' must never
    # collapse to 'C:', which Windows resolves to the current directory on drive C.
    if ([string]::IsNullOrEmpty($Path)) { return $Path }
    $pathRoot = [System.IO.Path]::GetPathRoot($Path)
    $trimmed = $Path.TrimEnd('\', '/')
    if ($pathRoot -and $trimmed.Length -lt $pathRoot.Length) { return $pathRoot }
    return $trimmed
}

function Test-PathUnderRoot([string]$Path, [string]$Root) {
    $rootNormalized = Get-TrimmedPath $Root
    $rootWithSeparator = if ($rootNormalized.EndsWith('\') -or $rootNormalized.EndsWith('/')) {
        $rootNormalized
    }
    else {
        $rootNormalized + [System.IO.Path]::DirectorySeparatorChar
    }
    $pathNormalized = Get-TrimmedPath $Path
    if ($pathNormalized.Length -le $rootWithSeparator.Length) { return $false }
    return $pathNormalized.StartsWith($rootWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)
}

function Resolve-PhysicalPath([string]$Path) {
    # Resolves every reparse point (junction / symbolic link) along $Path to its final target.
    # Returns $null (fail closed) when a link target cannot be resolved.
    try {
        $full = Get-TrimmedPath ([System.IO.Path]::GetFullPath($Path))
        $root = [System.IO.Path]::GetPathRoot($full)
        $current = $root.TrimEnd('\', '/')
        $segments = @($full.Substring($root.Length).Split([char[]]@('\', '/'), [System.StringSplitOptions]::RemoveEmptyEntries))
        foreach ($segment in $segments) {
            $candidate = $current + [System.IO.Path]::DirectorySeparatorChar + $segment
            $info = [System.IO.DirectoryInfo]::new($candidate)
            if ($info.Exists -and ($info.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
                $target = $info.ResolveLinkTarget($true)
                if (-not $target) { return $null }
                $candidate = $target.FullName.TrimEnd('\', '/')
            }
            $current = $candidate
        }
        # A bare volume root keeps its separator ('C:\', not 'C:').
        if ($segments.Count -eq 0) { return $root }
        return Get-TrimmedPath $current
    }
    catch {
        return $null
    }
}

$reposRoot = Resolve-ReposRoot
if (-not $reposRoot) { Write-Warning 'Could not determine repos root (set SWARM_REPOS_ROOT).' }

$tools = if ($Tool -eq 'Both') { @('Claude', 'Codex') } else { @($Tool) }

$tabs = New-Object System.Collections.Generic.List[string]
$skipped = 0
foreach ($ws in $selectedWorkspaces) {
    $label = if ($ws.PSObject.Properties['displayName'] -and -not [string]::IsNullOrWhiteSpace($ws.displayName)) {
        "$($ws.displayName)".Trim()
    }
    else {
        "$($ws.id)".Trim()
    }
    $rawRepoPath = if ($ws.PSObject.Properties['repoPath']) { [string]$ws.repoPath } else { '' }
    $dir = Resolve-SafeRepoPath -RepoPath $rawRepoPath -ReposRoot $reposRoot
    if (-not $dir) {
        Write-Warning "Skipping ${label}: repo path missing, unsafe, or outside repos root."
        $skipped++
        continue
    }
    foreach ($t in $tools) {
        $title = "$label · $t"
        $cmd = if ($AutoLaunchCli) { " -Command $($t.ToLowerInvariant())" } else { '' }
        $tabs.Add("new-tab --title `"$title`" --suppressApplicationTitle -d `"$dir`" pwsh -NoExit$cmd")
    }
}

$wtArgs = $tabs -join ' ; '
Write-Host "Config     : $EffectiveConfigPath"
Write-Host "Repos root : $reposRoot"
Write-Host "Auto CLI   : $([bool]$AutoLaunchCli)"
foreach ($t in $tabs) { Write-Host "  wt $t" }

$wt = Get-Command wt.exe -ErrorAction SilentlyContinue
if ($DryRun) {
    if (-not $wt) { Write-Warning 'wt.exe (Windows Terminal) not found; a real run would fail.' }
    Write-Host "[DryRun] $($tabs.Count) tab(s) planned, nothing launched."
    exit 0
}
if (-not $wt) { Write-Error 'wt.exe (Windows Terminal) not found. Install it from the Microsoft Store.'; exit 1 }
if ($tabs.Count -eq 0) { Write-Error 'No valid project tabs to launch.'; exit 1 }

Start-Process -FilePath $wt.Source -ArgumentList $wtArgs
Write-Host "Launched $($tabs.Count) tab(s)."
exit 0

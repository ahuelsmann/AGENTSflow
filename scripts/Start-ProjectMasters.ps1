<#
.SYNOPSIS
    1-Click 3-Project session launcher: opens Windows Terminal tabs for the Project Masters.
.DESCRIPTION
    Resolves repo roots from presets/mobaflow.swarm.json (workspace ids mobaflow, sentix, mobadev),
    validates them, and opens one titled Windows Terminal tab per project/tool, e.g.
    "MOBAflow · Claude", "MOBAflow · Codex", "SentiX · Claude", ... "AiSwarmX · Codex".
    Each tab starts `pwsh -NoExit` in the repo root. By default the CLI is NOT started
    (safe: you type `claude` / `codex` yourself). With -AutoLaunchCli the tab runs `claude` or `codex`.
    The repos root comes from $env:SWARM_REPOS_ROOT, else the nearest ancestor of this repo that
    contains a MOBAdev directory. No secrets are read, stored, or passed.
.PARAMETER Project
    All (default), MOBAflow, SentiX or AiSwarmX (AiSwarmX = preset workspace "mobadev").
.PARAMETER Tool
    Both (default), Claude or Codex.
.PARAMETER AutoLaunchCli
    Start the `claude` / `codex` CLI automatically in each tab (default: only open the shell).
.PARAMETER DryRun
    Print what would be launched; do not start Windows Terminal. Exits 0 even if wt.exe or a repo is missing.
.EXAMPLE
    pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -DryRun
.EXAMPLE
    pwsh -NoProfile -File scripts/Start-ProjectMasters.ps1 -Project SentiX -Tool Claude -AutoLaunchCli
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'MOBAflow', 'SentiX', 'AiSwarmX')][string]$Project = 'All',
    [ValidateSet('Both', 'Claude', 'Codex')][string]$Tool = 'Both',
    [switch]$AutoLaunchCli,
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$ThisRepoRoot = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$PresetPath = Join-Path $ThisRepoRoot 'presets/mobaflow.swarm.json'
if (-not (Test-Path -LiteralPath $PresetPath -PathType Leaf)) { throw "Preset not found: $PresetPath" }
$preset = Get-Content -LiteralPath $PresetPath -Raw | ConvertFrom-Json

# Display name -> preset workspace id
$projectMap = [ordered]@{ MOBAflow = 'mobaflow'; SentiX = 'sentix'; AiSwarmX = 'mobadev' }

function Resolve-ReposRoot {
    if ($env:SWARM_REPOS_ROOT -and (Test-Path -LiteralPath $env:SWARM_REPOS_ROOT -PathType Container)) {
        return (Resolve-Path -LiteralPath $env:SWARM_REPOS_ROOT).ProviderPath
    }
    $dir = Get-Item -LiteralPath $ThisRepoRoot
    while ($dir) {
        if (Test-Path -LiteralPath (Join-Path $dir.FullName 'MOBAdev') -PathType Container) { return $dir.FullName }
        $dir = $dir.Parent
    }
    return $null
}

function Resolve-SafeRepoPath([string]$RepoPath, [string]$ReposRoot) {
    if (-not $ReposRoot) { return $null }
    $p = $RepoPath.Replace('${SWARM_REPOS_ROOT}', $ReposRoot)
    if ($p -match '\$\{|%|[";&|`<>]' -or $p -match '(^|[\/])\.\.([\/]|$)') { return $null }
    if (-not [System.IO.Path]::IsPathRooted($p)) { return $null }
    if (-not (Test-Path -LiteralPath $p -PathType Container)) { return $null }
    $full = (Resolve-Path -LiteralPath $p).ProviderPath.TrimEnd('\', '/')
    $rootFull = $ReposRoot.TrimEnd('\', '/')
    if (-not $full.StartsWith($rootFull + [System.IO.Path]::DirectorySeparatorChar, [System.StringComparison]::OrdinalIgnoreCase)) { return $null }
    return $full
}

$reposRoot = Resolve-ReposRoot
if (-not $reposRoot) { Write-Warning 'Could not determine repos root (set SWARM_REPOS_ROOT).' }

$projects = if ($Project -eq 'All') { $projectMap.Keys } else { @($Project) }
$tools = if ($Tool -eq 'Both') { @('Claude', 'Codex') } else { @($Tool) }

$tabs = New-Object System.Collections.Generic.List[string]
$skipped = 0
foreach ($name in $projects) {
    $ws = @($preset.workspaces) | Where-Object { $_.id -eq $projectMap[$name] } | Select-Object -First 1
    $dir = if ($ws) { Resolve-SafeRepoPath -RepoPath ([string]$ws.repoPath) -ReposRoot $reposRoot } else { $null }
    if (-not $dir) {
        Write-Warning "Skipping ${name}: repo path missing, unsafe, or outside repos root."
        $skipped++
        continue
    }
    foreach ($t in $tools) {
        $title = "$name · $t"
        $cmd = if ($AutoLaunchCli) { " -Command $($t.ToLowerInvariant())" } else { '' }
        $tabs.Add("new-tab --title `"$title`" --suppressApplicationTitle -d `"$dir`" pwsh -NoExit$cmd")
    }
}

$wtArgs = $tabs -join ' ; '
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

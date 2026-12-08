<#
.SYNOPSIS
    Exports a Visual Studio .mcp.json configuration wired to the local AGENTSflow.SwarmBus.Mcp server.
.DESCRIPTION
    Generates a Visual Studio 18.12+ Agent Mode compatible MCP configuration file pointing to the
    built or published AGENTSflow.SwarmBus.Mcp executable (.exe) or assembly (.dll).
    Never overwrites an existing target file unless -Force is specified, refuses symlinks/reparse
    points, resolves relative paths against PowerShell's current filesystem location, and embeds no
    secrets or hardcoded user names.
.PARAMETER TargetPath
    Destination file path for the generated MCP configuration (for example, '.vs\mcp.json',
    '.mcp.json', or "$env:USERPROFILE\.mcp.json"). Defaults to '.vs\mcp.json' in the repository root.
.PARAMETER WorkspaceId
    Optional SwarmBus workspace_id value written to env.AGENTSFLOW_SWARM_WORKSPACE in the server entry.
.PARAMETER BinaryPath
    Optional explicit path to a built or published AGENTSflow.SwarmBus.Mcp.exe or .dll.
    When omitted, searches the published %LOCALAPPDATA%\AGENTSflow\bin\AGENTSflow.SwarmBus.Mcp folder
    first, then Release and Debug build outputs under src\AGENTSflow.SwarmBus.Mcp\bin.
.PARAMETER Force
    Overwrite TargetPath if it already exists (never overwrites directories or symlinks/reparse points).
.EXAMPLE
    pwsh -NoProfile -File scripts/Export-VisualStudioMcpConfig.ps1 -TargetPath .vs\mcp.json
.EXAMPLE
    pwsh -NoProfile -File scripts/Export-VisualStudioMcpConfig.ps1 -TargetPath "$env:USERPROFILE\.mcp.json" -WorkspaceId my-project -Force
#>
[CmdletBinding()]
param(
    [string]$TargetPath = '',
    [string]$WorkspaceId = '',
    [string]$BinaryPath = '',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-CallerFullPath {
    param([Parameter(Mandatory)][string]$Path)

    $trimmed = $Path.Trim()
    if ([System.IO.Path]::IsPathRooted($trimmed)) {
        return [System.IO.Path]::GetFullPath($trimmed)
    }

    $baseDir = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
    return [System.IO.Path]::GetFullPath((Join-Path $baseDir $trimmed))
}

function Resolve-SwarmBusMcpBinary {
    param(
        [string]$ExplicitPath,
        [string]$RepoRoot
    )

    if (-not [string]::IsNullOrWhiteSpace($ExplicitPath)) {
        $candidate = Resolve-CallerFullPath -Path $ExplicitPath
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            throw "Specified -BinaryPath does not exist: '$candidate'."
        }
        return $candidate
    }

    $isWindowsPlatform = [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
        [System.Runtime.InteropServices.OSPlatform]::Windows)
    $fileNames = if ($isWindowsPlatform) {
        @('AGENTSflow.SwarmBus.Mcp.exe', 'AGENTSflow.SwarmBus.Mcp.dll')
    }
    else {
        @('AGENTSflow.SwarmBus.Mcp.dll')
    }

    $probeDirs = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $probeDirs.Add((Join-Path $env:LOCALAPPDATA 'AGENTSflow\bin\AGENTSflow.SwarmBus.Mcp'))
    }
    $probeDirs.Add((Join-Path $RepoRoot 'src\AGENTSflow.SwarmBus.Mcp\bin\Release\net10.0'))
    $probeDirs.Add((Join-Path $RepoRoot 'src\AGENTSflow.SwarmBus.Mcp\bin\Debug\net10.0'))

    foreach ($dir in $probeDirs) {
        foreach ($fileName in $fileNames) {
            $candidate = Join-Path $dir $fileName
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return [System.IO.Path]::GetFullPath($candidate)
            }
        }
    }

    throw "Built AGENTSflow.SwarmBus.Mcp binary not found. Run 'scripts/Publish-SwarmBusMcp.ps1' or 'dotnet build src/AGENTSflow.SwarmBus.Mcp/AGENTSflow.SwarmBus.Mcp.csproj -c Release' first."
}

function Test-IsReparsePointOrLink {
    param([Parameter(Mandatory)][System.IO.FileSystemInfo]$Info)

    $Info.Refresh()
    if ($null -ne $Info.LinkTarget) {
        return $true
    }

    $rawAttrs = [int]$Info.Attributes
    if ($rawAttrs -eq -1) {
        return $false
    }

    return (($Info.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)
}

function Assert-TargetPathSafe {
    param(
        [Parameter(Mandatory)][string]$ResolvedTarget,
        [Parameter(Mandatory)][bool]$AllowOverwrite
    )

    $info = [System.IO.FileInfo]::new($ResolvedTarget)

    for ($ancestor = $info.Directory; $null -ne $ancestor -and $null -ne $ancestor.Parent; $ancestor = $ancestor.Parent) {
        if (Test-IsReparsePointOrLink -Info $ancestor) {
            throw "Refusing to write through symlink or reparse point '$($ancestor.FullName)'."
        }

        $ancestorAttrs = [int]$ancestor.Attributes
        if ($ancestorAttrs -ne -1 -and (($ancestor.Attributes -band [System.IO.FileAttributes]::Directory) -eq 0)) {
            throw "Parent path component '$($ancestor.FullName)' is not a directory."
        }
    }

    if (Test-IsReparsePointOrLink -Info $info) {
        throw "Refusing to write to symlink or reparse point '$ResolvedTarget'."
    }

    $hasAttributes = ([int]$info.Attributes) -ne -1
    if ($hasAttributes -and (($info.Attributes -band [System.IO.FileAttributes]::Directory) -ne 0)) {
        throw "Target path '$ResolvedTarget' is a directory; expected a JSON file path."
    }

    if ($hasAttributes -and (-not $AllowOverwrite)) {
        throw "Target file '$ResolvedTarget' already exists. Re-run with -Force to overwrite."
    }
}

function Write-Utf8NoBomExclusive {
    param(
        [Parameter(Mandatory)][string]$ResolvedTarget,
        [Parameter(Mandatory)][string]$Content,
        [Parameter(Mandatory)][bool]$AllowOverwrite
    )

    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $bytes = $utf8NoBom.GetBytes($Content)

    if (-not $AllowOverwrite) {
        try {
            $stream = [System.IO.FileStream]::new(
                $ResolvedTarget,
                [System.IO.FileMode]::CreateNew,
                [System.IO.FileAccess]::Write,
                [System.IO.FileShare]::None)
        }
        catch [System.IO.IOException] {
            throw "Target file '$ResolvedTarget' already exists. Re-run with -Force to overwrite. ($($_.Exception.Message))"
        }

        try {
            $stream.Write($bytes, 0, $bytes.Length)
        }
        finally {
            $stream.Dispose()
        }
        return
    }

    $parentDir = Split-Path -Parent $ResolvedTarget
    $tempFile = Join-Path $parentDir ('.mcp.tmp.' + [System.Guid]::NewGuid().ToString('N'))
    try {
        $stream = [System.IO.FileStream]::new(
            $tempFile,
            [System.IO.FileMode]::CreateNew,
            [System.IO.FileAccess]::Write,
            [System.IO.FileShare]::None)
        try {
            $stream.Write($bytes, 0, $bytes.Length)
        }
        finally {
            $stream.Dispose()
        }

        Assert-TargetPathSafe -ResolvedTarget $ResolvedTarget -AllowOverwrite $true
        [System.IO.File]::Move($tempFile, $ResolvedTarget, $true)
    }
    finally {
        if (Test-Path -LiteralPath $tempFile -PathType Leaf) {
            Remove-Item -LiteralPath $tempFile -Force -ErrorAction SilentlyContinue
        }
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$resolvedTarget = if ([string]::IsNullOrWhiteSpace($TargetPath)) {
    [System.IO.Path]::GetFullPath((Join-Path $repoRoot '.vs\mcp.json'))
}
else {
    Resolve-CallerFullPath -Path $TargetPath
}

Assert-TargetPathSafe -ResolvedTarget $resolvedTarget -AllowOverwrite ([bool]$Force)

$resolvedBinary = Resolve-SwarmBusMcpBinary -ExplicitPath $BinaryPath -RepoRoot $repoRoot

$serverEntry = [ordered]@{
    type = 'stdio'
}

if ($resolvedBinary.EndsWith('.dll', [System.StringComparison]::OrdinalIgnoreCase)) {
    $serverEntry['command'] = 'dotnet'
    $serverEntry['args'] = @($resolvedBinary)
}
else {
    $serverEntry['command'] = $resolvedBinary
    $serverEntry['args'] = [string[]]@()
}

if (-not [string]::IsNullOrWhiteSpace($WorkspaceId)) {
    $trimmedWorkspace = $WorkspaceId.Trim()
    if ($trimmedWorkspace -match '\s') {
        throw "WorkspaceId '$trimmedWorkspace' must not contain whitespace."
    }
    $serverEntry['env'] = [ordered]@{
        AGENTSFLOW_SWARM_WORKSPACE = $trimmedWorkspace
    }
}

$configObject = [ordered]@{
    '$schema' = 'https://json.schemastore.org/mcp.json'
    servers   = [ordered]@{
        'mobai-swarm-bus' = $serverEntry
    }
}

$parentDir = Split-Path -Parent $resolvedTarget
if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
    New-Item -ItemType Directory -Path $parentDir -Force | Out-Null
}

$json = ($configObject | ConvertTo-Json -Depth 6) + "`r`n"
Write-Utf8NoBomExclusive -ResolvedTarget $resolvedTarget -Content $json -AllowOverwrite ([bool]$Force)

Write-Host "Exported Visual Studio MCP config -> $resolvedTarget"
Write-Host "Server binary -> $resolvedBinary"

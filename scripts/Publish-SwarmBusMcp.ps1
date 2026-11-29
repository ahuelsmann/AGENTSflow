[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$OutputDir = (Join-Path $env:LOCALAPPDATA "AGENTSflow\bin\AGENTSflow.SwarmBus.Mcp")
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "dashboard\src\AGENTSflow.SwarmBus.Mcp\AGENTSflow.SwarmBus.Mcp.csproj"
if (-not (Test-Path -LiteralPath $projectPath)) {
    throw "AGENTSflow.SwarmBus.Mcp project not found at '$projectPath'."
}

$resolvedOut = [System.IO.Path]::GetFullPath($OutputDir)
New-Item -ItemType Directory -Path $resolvedOut -Force | Out-Null

Write-Host "Publishing AGENTSflow.SwarmBus.Mcp ($Configuration) -> $resolvedOut"
& dotnet publish $projectPath -c $Configuration -o $resolvedOut --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$exePath = Join-Path $resolvedOut "AGENTSflow.SwarmBus.Mcp.exe"
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Expected published executable missing at '$exePath'."
}

Write-Host "Published ready: $exePath"

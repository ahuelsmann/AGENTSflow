<#
.SYNOPSIS
    Startet das lokale, strikt lesende AGENTSflow Agent Network Dashboard (127.0.0.1).
.DESCRIPTION
    Startet die ASP.NET Core Minimal API (.NET 10) und liefert das React-Frontend lokal unter
    http://127.0.0.1:<Port> aus. Im -DevMode wird zusätzlich der Vite Dev-Server auf Port 5173 gestartet.
#>
[CmdletBinding()]
param(
    [switch]$DevMode,
    [switch]$RebuildFrontend,
    [switch]$OpenBrowser,
    [switch]$Background,
    [switch]$RegisterAutoStart,
    [switch]$UnregisterAutoStart,
    [int]$Port = 5179
)

$ErrorActionPreference = 'Stop'

$DashboardRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $DashboardRoot
$ScriptPath = $MyInvocation.MyCommand.Path
$AutoStartTaskName = 'AGENTSflow-Dashboard-AutoStart'
# Legacy task names from earlier product names (AiSwarmX, MOBAdev), migrated to $AutoStartTaskName.
$LegacyAutoStartTaskNames = @('AiSwarmX-Dashboard-AutoStart', 'MOBAdev-Dashboard-AutoStart')
# Legacy API process/folder names from earlier product names, stopped only when verified on the target port.
$LegacyApiNames = @('AiSwarmX.Dashboard.Api', 'MobaDev.Dashboard.Api')
$ApiDir = Join-Path $RepoRoot 'src\AGENTSflow.Dashboard.Api'
if (-not (Test-Path (Join-Path $ApiDir 'AGENTSflow.Dashboard.Api.csproj'))) {
    $fallbackApiDir = Join-Path $DashboardRoot 'src\AGENTSflow.Dashboard.Api'
    if (Test-Path (Join-Path $fallbackApiDir 'AGENTSflow.Dashboard.Api.csproj')) {
        $ApiDir = $fallbackApiDir
    }
}
$ApiProject = Join-Path $ApiDir 'AGENTSflow.Dashboard.Api.csproj'
$ApiExe = Join-Path $ApiDir 'bin\Release\net10.0\AGENTSflow.Dashboard.Api.exe'
$WebRoot = Join-Path $RepoRoot 'src\AGENTSflow.Dashboard.Web'
if (-not (Test-Path (Join-Path $WebRoot 'package.json'))) {
    $fallbackWebRoot = Join-Path $DashboardRoot 'src\AGENTSflow.Dashboard.Web'
    if (Test-Path (Join-Path $fallbackWebRoot 'package.json')) {
        $WebRoot = $fallbackWebRoot
    }
}
$WebDistIndex = Join-Path $WebRoot 'dist\index.html'
$BindUrl = "http://127.0.0.1:$Port"
$LiveHealthUrl = "$BindUrl/api/health/live"
$HealthUrl = "$BindUrl/api/health"

if ($Port -lt 1024 -or $Port -gt 65535) {
    throw "Ungültiger Port $Port. Bitte einen Port zwischen 1024 und 65535 wählen."
}

function Get-HttpProbeStatusCode {
    param([string]$ProbeUrl)
    try {
        $res = Invoke-WebRequest -Uri $ProbeUrl -UseBasicParsing -TimeoutSec 4 -ErrorAction Stop
        return [int]$res.StatusCode
    }
    catch {
        $ex = $_.Exception
        if ($null -ne $ex -and $ex.PSObject.Properties['Response']) {
            $resp = $ex.Response
            if ($null -ne $resp -and $resp.PSObject.Properties['StatusCode']) {
                return [int]$resp.StatusCode
            }
        }
        return 0
    }
}

function Test-DashboardHealth {
    param(
        [string]$ProbeUrl,
        [string]$FallbackProbeUrl = ''
    )
    $status = Get-HttpProbeStatusCode -ProbeUrl $ProbeUrl
    if ($status -ge 200 -and $status -lt 400) {
        return $true
    }
    if ($status -eq 404 -and -not [string]::IsNullOrWhiteSpace($FallbackProbeUrl)) {
        $fallbackStatus = Get-HttpProbeStatusCode -ProbeUrl $FallbackProbeUrl
        return ($fallbackStatus -ge 200 -and $fallbackStatus -lt 400)
    }
    return $false
}

function Ensure-DashboardBuilt {
    if ($RebuildFrontend -or -not (Test-Path $WebDistIndex)) {
        Write-Host 'Baue React-Frontend für Produktion...' -ForegroundColor Cyan
        if (-not (Test-Path (Join-Path $WebRoot 'node_modules'))) {
            npm --prefix $WebRoot install
            if ($LASTEXITCODE -ne 0) { throw 'npm install fehlgeschlagen.' }
        }

        npm --prefix $WebRoot run build
        if ($LASTEXITCODE -ne 0) { throw 'Frontend-Build fehlgeschlagen.' }
    }

    if (-not (Test-Path $ApiExe)) {
        Write-Host 'Baue AGENTSflow Dashboard API (Release)...' -ForegroundColor Cyan
        dotnet build $ApiProject --configuration Release --nologo
        if ($LASTEXITCODE -ne 0) { throw 'dotnet build fehlgeschlagen.' }
    }
}

function Find-ScheduledTask {
    param([string]$TaskName)
    try {
        return (Get-ScheduledTask -TaskName $TaskName -ErrorAction Stop)
    }
    catch {
        $isNotFound = ($_.CategoryInfo.Category -eq [System.Management.Automation.ErrorCategory]::ObjectNotFound) -or
            ($_.FullyQualifiedErrorId -like 'CmdletizationQuery_NotFound*') -or
            ($_.Exception -is [System.IO.FileNotFoundException])
        if ($isNotFound) {
            return $null
        }
        throw
    }
}

function Remove-VerifiedScheduledTask {
    param([string]$TaskName)
    if ($null -eq (Find-ScheduledTask -TaskName $TaskName)) {
        return $false
    }

    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false -ErrorAction Stop
    if ($null -ne (Find-ScheduledTask -TaskName $TaskName)) {
        throw "Scheduled Task '$TaskName' still exists after Unregister-ScheduledTask."
    }

    return $true
}

function Register-DashboardAutoStartTask {
    $hadNewTask = $null -ne (Find-ScheduledTask -TaskName $AutoStartTaskName)
    $action = New-ScheduledTaskAction -Execute $ApiExe -Argument "--urls=$BindUrl" -WorkingDirectory $ApiDir
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
    $settings = New-ScheduledTaskSettingsSet `
        -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries `
        -StartWhenAvailable `
        -ExecutionTimeLimit ([TimeSpan]::Zero) `
        -RestartCount 3 `
        -RestartInterval (New-TimeSpan -Minutes 1)
    Register-ScheduledTask `
        -TaskName $AutoStartTaskName `
        -Action $action `
        -Trigger $trigger `
        -Settings $settings `
        -Description 'Starts the read-only local AGENTSflow Agent Network Dashboard (127.0.0.1:5179) detached at logon.' `
        -Force `
        -ErrorAction Stop | Out-Null

    $legacyTaskName = $null
    try {
        foreach ($legacyTaskName in $LegacyAutoStartTaskNames) {
            if (Remove-VerifiedScheduledTask -TaskName $legacyTaskName) {
                Write-Host "Migrated legacy task '$legacyTaskName' to '$AutoStartTaskName'." -ForegroundColor Yellow
            }
        }
    }
    catch {
        $removeEx = $_.Exception
        if (-not $hadNewTask) {
            try {
                [void](Remove-VerifiedScheduledTask -TaskName $AutoStartTaskName)
            }
            catch {
                throw [System.AggregateException]::new(
                    "Failed to remove legacy task '$legacyTaskName' ($($removeEx.Message)) AND failed to roll back '$AutoStartTaskName' ($($_.Exception.Message)).",
                    @($removeEx, $_.Exception))
            }
        }
        throw
    }
}

function Migrate-LegacyAutoStartIfPresent {
    if ($Port -ne 5179) {
        return
    }

    $presentLegacyTaskNames = @($LegacyAutoStartTaskNames | Where-Object { $null -ne (Find-ScheduledTask -TaskName $_) })
    if ($presentLegacyTaskNames.Count -eq 0) {
        return
    }

    $newTask = Find-ScheduledTask -TaskName $AutoStartTaskName
    if ($null -eq $newTask) {
        Ensure-DashboardBuilt
        Register-DashboardAutoStartTask
        return
    }

    foreach ($legacyTaskName in $presentLegacyTaskNames) {
        if (Remove-VerifiedScheduledTask -TaskName $legacyTaskName) {
            Write-Host "Removed duplicate legacy task '$legacyTaskName'." -ForegroundColor Yellow
        }
    }
}

if ($RegisterAutoStart) {
    Ensure-DashboardBuilt
    Register-DashboardAutoStartTask
    Write-Host "Registered Windows Scheduled Task '$AutoStartTaskName' (AtLogOn -> $BindUrl)." -ForegroundColor Green
    exit 0
}

if ($UnregisterAutoStart) {
    foreach ($taskName in @(@($AutoStartTaskName) + $LegacyAutoStartTaskNames)) {
        if (Remove-VerifiedScheduledTask -TaskName $taskName) {
            Write-Host "Unregistered Windows Scheduled Task '$taskName'." -ForegroundColor Yellow
        }
    }
    exit 0
}

if (-not (Test-Path $ApiProject)) {
    throw "Backend-Projekt nicht gefunden: $ApiProject"
}

function Start-BrowserWhenReady {
    param(
        [string]$ProbeUrl,
        [string]$FallbackProbeUrl = '',
        [string]$TargetUrl
    )

    return Start-Job -ScriptBlock {
        param($Probe, $FallbackProbe, $Target)
        function Get-ProbeStatus {
            param([string]$Url)
            try {
                $res = Invoke-WebRequest -Uri $Url -UseBasicParsing -TimeoutSec 4 -ErrorAction Stop
                return [int]$res.StatusCode
            }
            catch {
                $ex = $_.Exception
                if ($null -ne $ex -and $ex.PSObject.Properties['Response']) {
                    $resp = $ex.Response
                    if ($null -ne $resp -and $resp.PSObject.Properties['StatusCode']) {
                        return [int]$resp.StatusCode
                    }
                }
                return 0
            }
        }

        for ($i = 0; $i -lt 90; $i++) {
            $status = Get-ProbeStatus -Url $Probe
            if ($status -eq 404 -and -not [string]::IsNullOrWhiteSpace($FallbackProbe)) {
                $status = Get-ProbeStatus -Url $FallbackProbe
            }
            if ($status -ge 200 -and $status -lt 400) {
                Start-Process $Target
                return
            }
            Start-Sleep -Milliseconds 500
        }
    } -ArgumentList $ProbeUrl, $FallbackProbeUrl, $TargetUrl
}

$env:Dashboard__BindUrl = $BindUrl

function Stop-LegacyDashboardForTarget {
    foreach ($legacyApiName in $LegacyApiNames) {
        Stop-LegacyDashboardProcess -LegacyApiName $legacyApiName
    }
}

function Stop-LegacyDashboardProcess {
    param([string]$LegacyApiName)

    $candidateRoots = @(
        [System.IO.Path]::GetFullPath((Join-Path $RepoRoot "src\$LegacyApiName")),
        [System.IO.Path]::GetFullPath((Join-Path $DashboardRoot "src\$LegacyApiName"))
    ) | Select-Object -Unique
    $legacyApiDirPrefixes = @($candidateRoots | ForEach-Object { $_.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar })
    $legacyProcs = @(Get-Process -Name $LegacyApiName -ErrorAction SilentlyContinue)
    if ($legacyProcs.Count -eq 0) {
        return
    }

    $listenerPids = @(
        Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique
    )
    foreach ($proc in $legacyProcs) {
        if ($listenerPids -notcontains $proc.Id) {
            continue
        }

        $procPath = $null
        try {
            $procPath = $proc.Path
        }
        catch {
            $procPath = $null
        }

        if ([string]::IsNullOrWhiteSpace($procPath)) {
            continue
        }

        $fullProcPath = [System.IO.Path]::GetFullPath($procPath)
        $matchesCheckout = $false
        foreach ($prefix in $legacyApiDirPrefixes) {
            if ($fullProcPath.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                $matchesCheckout = $true
                break
            }
        }
        if (-not $matchesCheckout) {
            continue
        }

        Stop-Process -Id $proc.Id -Force -ErrorAction Stop
        Write-Host "Stopped verified legacy $LegacyApiName (PID=$($proc.Id)) on port $Port." -ForegroundColor Yellow
    }
}

if ($Background) {
    Migrate-LegacyAutoStartIfPresent
    Stop-LegacyDashboardForTarget

    if (Test-DashboardHealth -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl) {
        Write-Host "AGENTSflow Dashboard already running at $BindUrl" -ForegroundColor Green
        if ($OpenBrowser) {
            Start-Process $BindUrl
        }
        exit 0
    }

    Ensure-DashboardBuilt

    $launchedVia = 'Start-Process'
    $task = if ($Port -eq 5179) {
        Find-ScheduledTask -TaskName $AutoStartTaskName
    } else {
        $null
    }

    if ($null -ne $task) {
        Start-ScheduledTask -TaskName $AutoStartTaskName
        $launchedVia = "ScheduledTask:$AutoStartTaskName"
    }
    else {
        try {
            $cimResult = Invoke-CimMethod `
                -ClassName Win32_Process `
                -MethodName Create `
                -Arguments @{ CommandLine = "`"$ApiExe`" --urls=$BindUrl"; CurrentDirectory = $ApiDir } `
                -ErrorAction Stop
            if ($cimResult.ReturnValue -eq 0) {
                $launchedVia = "Win32_Process(PID=$($cimResult.ProcessId))"
            }
            else {
                Start-Process -FilePath $ApiExe -ArgumentList "--urls=$BindUrl" -WorkingDirectory $ApiDir -WindowStyle Hidden | Out-Null
            }
        }
        catch {
            Start-Process -FilePath $ApiExe -ArgumentList "--urls=$BindUrl" -WorkingDirectory $ApiDir -WindowStyle Hidden | Out-Null
        }
    }

    $healthy = $false
    for ($i = 0; $i -lt 60; $i++) {
        if (Test-DashboardHealth -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl) {
            $healthy = $true
            break
        }
        Start-Sleep -Milliseconds 500
    }

    if (-not $healthy) {
        throw "AGENTSflow Dashboard did not become healthy at $LiveHealthUrl within 30s (via $launchedVia)."
    }

    Write-Host "AGENTSflow Dashboard started detached ($launchedVia) at $BindUrl" -ForegroundColor Green
    if ($OpenBrowser) {
        Start-Process $BindUrl
    }
    exit 0
}

if ($DevMode) {
    Write-Host ''
    Write-Host '=== AGENTSflow Agent Network Dashboard (Dev-Modus · Nur Lesen) ===' -ForegroundColor Cyan
    Write-Host "API:      $BindUrl"
    Write-Host 'Frontend: http://127.0.0.1:5173 (Proxy -> API)'
    Write-Host ''

    if (-not (Test-Path (Join-Path $WebRoot 'node_modules'))) {
        Write-Host 'Installiere Frontend-Abhängigkeiten (npm install)...' -ForegroundColor Yellow
        npm --prefix $WebRoot install
        if ($LASTEXITCODE -ne 0) { throw 'npm install fehlgeschlagen.' }
    }

    $viteJob = Start-Job -ScriptBlock {
        param($Path)
        npm --prefix $Path run dev
    } -ArgumentList $WebRoot

    $browserJob = $null
    try {
        if ($OpenBrowser) {
            $browserJob = Start-BrowserWhenReady -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl -TargetUrl 'http://127.0.0.1:5173'
        }
        dotnet run --project $ApiProject --configuration Release --no-launch-profile
    }
    finally {
        if ($browserJob) {
            Stop-Job $browserJob -ErrorAction SilentlyContinue
            Remove-Job $browserJob -Force -ErrorAction SilentlyContinue
        }
        Stop-Job $viteJob -ErrorAction SilentlyContinue
        Remove-Job $viteJob -Force -ErrorAction SilentlyContinue
    }
    exit 0
}

if ($RebuildFrontend -or -not (Test-Path $WebDistIndex)) {
    Write-Host 'Baue React-Frontend für Produktion...' -ForegroundColor Cyan
    if (-not (Test-Path (Join-Path $WebRoot 'node_modules'))) {
        npm --prefix $WebRoot install
        if ($LASTEXITCODE -ne 0) { throw 'npm install fehlgeschlagen.' }
    }

    npm --prefix $WebRoot run build
    if ($LASTEXITCODE -ne 0) { throw 'Frontend-Build fehlgeschlagen.' }
}

Write-Host ''
Write-Host '=== AGENTSflow Agent Network Dashboard (Nur Lesen · Loopback) ===' -ForegroundColor Green
Write-Host "URL: $BindUrl"
Write-Host 'Warte auf Kestrel-Start; Browser öffnet automatisch sobald bereit.' -ForegroundColor DarkGray
Write-Host 'Zum Beenden Strg+C drücken.'
Write-Host ''

$browserJob = $null
try {
    if ($OpenBrowser) {
        $browserJob = Start-BrowserWhenReady -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl -TargetUrl $BindUrl
    }
    dotnet run --project $ApiProject --configuration Release --no-launch-profile
}
finally {
    if ($browserJob) {
        Stop-Job $browserJob -ErrorAction SilentlyContinue
        Remove-Job $browserJob -Force -ErrorAction SilentlyContinue
    }
}

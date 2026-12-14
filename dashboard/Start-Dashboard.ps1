<#
.SYNOPSIS
    Startet das lokale, strikt lesende AGENTSflow Agent Network Dashboard (Standard: 127.0.0.1; optional -Lan Read-Only).
.DESCRIPTION
    Startet die ASP.NET Core Minimal API (.NET 10) und liefert das React-Frontend lokal unter
    http://127.0.0.1:<Port> aus. Mit -Lan wird AGENTSFLOW_DASHBOARD_ALLOW_LAN=1 gesetzt und
    strikt lesend auf 0.0.0.0:<Port> für RFC-1918 Heim-WLAN-Clients gebunden.
#>
[CmdletBinding()]
param(
    [switch]$DevMode,
    [switch]$RebuildFrontend,
    [switch]$OpenBrowser,
    [switch]$Background,
    [switch]$Lan,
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
$ProbeBaseUrl = "http://127.0.0.1:$Port"
$BindUrl = if ($Lan) { "http://0.0.0.0:$Port" } else { $ProbeBaseUrl }
$LiveHealthUrl = "$ProbeBaseUrl/api/health/live"
$HealthUrl = "$ProbeBaseUrl/api/health"

if ($Port -lt 1024 -or $Port -gt 65535) {
    throw "Ungültiger Port $Port. Bitte einen Port zwischen 1024 und 65535 wählen."
}

$AllowLanFlag = if ($Lan) { 'true' } else { 'false' }
$ApiCliArguments = "--urls=$BindUrl --Dashboard:BindUrl=$BindUrl --Dashboard:AllowLan=$AllowLanFlag"

$script:LastHealthProbeContent = $null

function Get-HttpProbeStatusCode {
    param([string]$ProbeUrl)
    try {
        $res = Invoke-WebRequest -Uri $ProbeUrl -UseBasicParsing -TimeoutSec 4 -ErrorAction Stop
        $script:LastHealthProbeContent = if ($null -ne $res -and $res.PSObject.Properties['Content']) {
            [string]$res.Content
        } else {
            $null
        }
        return [int]$res.StatusCode
    }
    catch {
        $script:LastHealthProbeContent = $null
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

function ConvertFrom-LastLiveHealthContent {
    if ([string]::IsNullOrWhiteSpace($script:LastHealthProbeContent)) {
        return $null
    }
    try {
        return ($script:LastHealthProbeContent | ConvertFrom-Json -ErrorAction Stop)
    }
    catch {
        return $null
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

    $needsApiBuild = -not (Test-Path $ApiExe)
    if (-not $needsApiBuild -and (Test-Path $ApiDir)) {
        $exeTime = (Get-Item $ApiExe).LastWriteTimeUtc
        $newerSource = Get-ChildItem -Path $ApiDir -Filter '*.cs' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTimeUtc -gt $exeTime } |
            Select-Object -First 1
        if ($null -ne $newerSource) {
            $needsApiBuild = $true
        }
    }

    if ($needsApiBuild) {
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
    $taskArgs = if ($Lan) { $ApiCliArguments } else { "--urls=$ProbeBaseUrl" }
    $taskDescription = if ($Lan) {
        "Starts the read-only AGENTSflow Agent Network Dashboard (RFC-1918 Home-LAN on $BindUrl) detached at logon."
    } else {
        "Starts the read-only local AGENTSflow Agent Network Dashboard (127.0.0.1:$Port) detached at logon."
    }
    $action = New-ScheduledTaskAction -Execute $ApiExe -Argument $taskArgs -WorkingDirectory $ApiDir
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
        -Description $taskDescription `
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

function Test-PrivateRfc1918Ipv4 {
    param([string]$IpAddress)
    if ([string]::IsNullOrWhiteSpace($IpAddress)) {
        return $false
    }
    return ($IpAddress -match '^10\.\d{1,3}\.\d{1,3}\.\d{1,3}$') -or
           ($IpAddress -match '^172\.(1[6-9]|2[0-9]|3[0-1])\.\d{1,3}\.\d{1,3}$') -or
           ($IpAddress -match '^192\.168\.\d{1,3}\.\d{1,3}$')
}

function Get-PrimaryPrivateLanIp {
    $virtualAliasPattern = 'vEthernet|WSL|Hyper-V|Loopback|VirtualBox|VMware|Docker|Tailscale|ZeroTier|NordLynx|\btun\b|\btap\b'
    $preferredAliasPattern = 'Wi-Fi|WLAN|Ethernet'

    try {
        $configs = @(Get-NetIPConfiguration -ErrorAction Stop | Where-Object {
            $null -ne $_.IPv4DefaultGateway -and
            $_.InterfaceAlias -notmatch $virtualAliasPattern
        })
        $orderedConfigs = @(
            $configs | Sort-Object `
                @{ Expression = { if ($_.InterfaceAlias -match $preferredAliasPattern) { 0 } else { 1 } } }, `
                @{ Expression = { if ($null -ne $_.IPv4DefaultGateway.RouteMetric) { [int]$_.IPv4DefaultGateway.RouteMetric } else { 9999 } } }
        )
        foreach ($cfg in $orderedConfigs) {
            foreach ($addr in @($cfg.IPv4Address)) {
                if ($null -ne $addr -and (Test-PrivateRfc1918Ipv4 -IpAddress $addr.IPAddress)) {
                    return $addr.IPAddress
                }
            }
        }
    }
    catch {
        # Fallback below if Get-NetIPConfiguration is unavailable.
    }

    try {
        $ips = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction Stop | Where-Object {
            $_.AddressState -eq 'Preferred' -and
            $_.InterfaceAlias -notmatch $virtualAliasPattern -and
            (Test-PrivateRfc1918Ipv4 -IpAddress $_.IPAddress)
        })
        $preferred = $ips | Where-Object { $_.InterfaceAlias -match $preferredAliasPattern } | Select-Object -First 1
        if ($null -ne $preferred) {
            return $preferred.IPAddress
        }
        $first = $ips | Select-Object -First 1
        if ($null -ne $first) {
            return $first.IPAddress
        }
    }
    catch {
        return $null
    }

    return $null
}

function Test-PrivateLanFirewallRule {
    param([int]$TargetPort)
    try {
        $portFilters = @(Get-NetFirewallPortFilter -Protocol TCP -ErrorAction Stop | Where-Object {
            "$($_.LocalPort)" -eq "$TargetPort"
        })
        if ($portFilters.Count -eq 0) {
            return $false
        }

        $rules = @($portFilters | Get-NetFirewallRule -ErrorAction Stop)
        foreach ($rule in $rules) {
            if ("$($rule.Enabled)" -ne 'True' -or
                "$($rule.Direction)" -ne 'Inbound' -or
                "$($rule.Action)" -ne 'Allow' -or
                "$($rule.Profile)" -notmatch 'Private|Any') {
                continue
            }

            if (Get-Command Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue) {
                $appFilter = $rule | Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Select-Object -First 1
                if ($null -ne $appFilter -and
                    -not [string]::IsNullOrWhiteSpace($appFilter.Program) -and
                    $appFilter.Program -ne 'Any' -and
                    -not [string]::Equals($appFilter.Program, $ApiExe, [System.StringComparison]::OrdinalIgnoreCase)) {
                    continue
                }
            }

            return $true
        }
    }
    catch {
        return $false
    }

    return $false
}

function Test-HasNonLoopbackListeningAddress {
    param($LiveStatus)
    if ($null -eq $LiveStatus -or -not $LiveStatus.PSObject.Properties['listeningAddresses']) {
        return $false
    }
    foreach ($addr in @($LiveStatus.listeningAddresses)) {
        $text = [string]$addr
        if ([string]::IsNullOrWhiteSpace($text)) { continue }
        $uri = $null
        if (-not [System.Uri]::TryCreate($text.Trim(), [System.UriKind]::Absolute, [ref]$uri)) { continue }
        if ($uri.Scheme -notin @('http', 'https')) { continue }
        $hostName = $uri.DnsSafeHost
        if ([string]::Equals($hostName, 'localhost', [System.StringComparison]::OrdinalIgnoreCase)) { continue }
        $ip = $null
        if (-not [System.Net.IPAddress]::TryParse($hostName, [ref]$ip)) { continue }
        if ($ip.IsIPv4MappedToIPv6) { $ip = $ip.MapToIPv4() }
        if ([System.Net.IPAddress]::IsLoopback($ip)) { continue }
        if ($ip.Equals([System.Net.IPAddress]::Any) -or (Test-PrivateRfc1918Ipv4 -IpAddress $ip.ToString())) {
            return $true
        }
    }
    return $false
}

function Test-StrictLanLiveStatus {
    param($LiveStatus)
    if ($null -eq $LiveStatus) {
        return $false
    }
    $hasBoolAllowLan = $LiveStatus.PSObject.Properties['allowLan'] -and
        ($LiveStatus.allowLan -is [bool]) -and
        ($LiveStatus.allowLan -eq $true)
    return $hasBoolAllowLan -and (Test-HasNonLoopbackListeningAddress -LiveStatus $LiveStatus)
}

function Test-LiveStatusIsLan {
    param($LiveStatus)
    if ($null -eq $LiveStatus) {
        return $false
    }

    if (Test-HasNonLoopbackListeningAddress -LiveStatus $LiveStatus) {
        return $true
    }
    if ($LiveStatus.PSObject.Properties['allowLan'] -and ($LiveStatus.allowLan -is [bool]) -and ($LiveStatus.allowLan -eq $true)) {
        return $true
    }
    if ($LiveStatus.PSObject.Properties['bindAddress'] -and
        -not [string]::IsNullOrWhiteSpace([string]$LiveStatus.bindAddress) -and
        ([string]$LiveStatus.bindAddress) -notmatch '127\.\d{1,3}\.\d{1,3}\.\d{1,3}|localhost|\[::1\]|::1') {
        return $true
    }
    return $false
}

function Write-LanConnectionHint {
    param([int]$TargetPort)
    $lanIp = Get-PrimaryPrivateLanIp
    if (-not [string]::IsNullOrWhiteSpace($lanIp)) {
        Write-Host "Phone URL (same Wi-Fi, read-only): http://${lanIp}:${TargetPort}" -ForegroundColor Cyan
        Write-Host "Android Chrome tip: open URL -> menu -> 'Add to Home screen' (HTTP LAN creates a home-screen shortcut)." -ForegroundColor DarkGray
    }
    else {
        Write-Host "LAN read-only mode enabled on 0.0.0.0:${TargetPort} (no primary private RFC-1918 Wi-Fi/Ethernet IPv4 detected)." -ForegroundColor Yellow
    }

    if (-not (Test-PrivateLanFirewallRule -TargetPort $TargetPort)) {
        Write-Host "Firewall hint (run once in elevated Admin PowerShell if phone cannot connect):" -ForegroundColor Yellow
        Write-Host "  New-NetFirewallRule -DisplayName `"AGENTSflow Dashboard LAN ($TargetPort)`" -Direction Inbound -Protocol TCP -LocalPort $TargetPort -Profile Private -Action Allow" -ForegroundColor DarkYellow
    }
}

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

function Start-ApiDetachedWindowless {
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $ApiExe
    $psi.Arguments = $ApiCliArguments
    $psi.WorkingDirectory = $ApiDir
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    return [System.Diagnostics.Process]::Start($psi)
}

if ($Background) {
    if (-not $Lan) {
        Migrate-LegacyAutoStartIfPresent
    }
    Ensure-DashboardBuilt
    Stop-LegacyDashboardForTarget

    if (Test-DashboardHealth -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl) {
        $liveStatus = ConvertFrom-LastLiveHealthContent
        $modeMismatch = if ($Lan) {
            -not (Test-StrictLanLiveStatus -LiveStatus $liveStatus)
        }
        else {
            Test-LiveStatusIsLan -LiveStatus $liveStatus
        }
        if ($modeMismatch) {
            $targetModeLabel = if ($Lan) { '-Lan' } else { 'loopback-only' }
            $stoppedCurrent = $false
            $listenerPids = @(
                Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty OwningProcess -Unique
            )
            $expectedApiPrefix = ([System.IO.Path]::GetFullPath($ApiDir)).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
            foreach ($proc in @(Get-Process -Name 'AGENTSflow.Dashboard.Api' -ErrorAction SilentlyContinue)) {
                if ($listenerPids -notcontains $proc.Id) { continue }
                $procPath = try { $proc.Path } catch { $null }
                if (-not [string]::IsNullOrWhiteSpace($procPath) -and
                    ([System.IO.Path]::GetFullPath($procPath)).StartsWith($expectedApiPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                    Stop-Process -Id $proc.Id -Force -ErrorAction Stop
                    Write-Host "Stopped AGENTSflow.Dashboard.Api (PID=$($proc.Id)) to restart in $targetModeLabel mode." -ForegroundColor Yellow
                    $stoppedCurrent = $true
                }
            }
            if (-not $stoppedCurrent) {
                throw "Another dashboard instance is already running at $ProbeBaseUrl in a different mode. Stop it first before starting in $targetModeLabel mode."
            }
            Start-Sleep -Milliseconds 300
        }
        else {
            Write-Host "AGENTSflow Dashboard already running at $ProbeBaseUrl" -ForegroundColor Green
            if ($Lan) {
                Write-LanConnectionHint -TargetPort $Port
            }
            if ($OpenBrowser) {
                Start-Process $ProbeBaseUrl
            }
            exit 0
        }
    }

    $launchedVia = 'Start-Process'
    $task = if ($Port -eq 5179 -and -not $Lan) {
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
            $startupInfo = New-CimInstance `
                -ClassName Win32_ProcessStartup `
                -Property @{ ShowWindow = [uint16]0; CreateFlags = [uint32]0x08000000 } `
                -ClientOnly `
                -ErrorAction SilentlyContinue
            $cimArgs = @{
                CommandLine      = "`"$ApiExe`" $ApiCliArguments"
                CurrentDirectory = $ApiDir
            }
            if ($null -ne $startupInfo) {
                $cimArgs['ProcessStartupInformation'] = $startupInfo
            }
            $cimResult = Invoke-CimMethod `
                -ClassName Win32_Process `
                -MethodName Create `
                -Arguments $cimArgs `
                -ErrorAction Stop
            if ($cimResult.ReturnValue -eq 0) {
                $launchedVia = "Win32_Process(PID=$($cimResult.ProcessId))"
            }
            else {
                $proc = Start-ApiDetachedWindowless
                $launchedVia = if ($null -ne $proc) { "ProcessStartInfo(PID=$($proc.Id))" } else { 'ProcessStartInfo' }
            }
        }
        catch {
            $proc = Start-ApiDetachedWindowless
            $launchedVia = if ($null -ne $proc) { "ProcessStartInfo(PID=$($proc.Id))" } else { 'ProcessStartInfo' }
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

    $postLive = ConvertFrom-LastLiveHealthContent
    if ($Lan) {
        if (-not (Test-StrictLanLiveStatus -LiveStatus $postLive)) {
            throw "AGENTSflow Dashboard started at $ProbeBaseUrl, but /api/health/live did not confirm both allowLan=true and an active non-loopback listening address."
        }
    }
    elseif ($null -ne $postLive -and (Test-LiveStatusIsLan -LiveStatus $postLive)) {
        throw "AGENTSflow Dashboard started at $ProbeBaseUrl, but /api/health/live unexpectedly reported active LAN mode."
    }

    Write-Host "AGENTSflow Dashboard started detached ($launchedVia) at $BindUrl" -ForegroundColor Green
    if ($Lan) {
        Write-LanConnectionHint -TargetPort $Port
    }
    if ($OpenBrowser) {
        Start-Process $ProbeBaseUrl
    }
    exit 0
}

if ($DevMode) {
    Write-Host ''
    Write-Host '=== AGENTSflow Agent Network Dashboard (Dev-Modus · Nur Lesen) ===' -ForegroundColor Cyan
    Write-Host "API:      $BindUrl"
    Write-Host 'Frontend: http://127.0.0.1:5173 (Proxy -> API)'
    if ($Lan) {
        Write-LanConnectionHint -TargetPort $Port
    }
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
        dotnet run --project $ApiProject --configuration Release --no-launch-profile -- --urls=$BindUrl "--Dashboard:BindUrl=$BindUrl" "--Dashboard:AllowLan=$AllowLanFlag"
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
if ($Lan) {
    Write-Host '=== AGENTSflow Agent Network Dashboard (Nur Lesen · Home-LAN) ===' -ForegroundColor Green
    Write-Host "Bind: $BindUrl"
    Write-Host "PC:   $ProbeBaseUrl"
    Write-LanConnectionHint -TargetPort $Port
}
else {
    Write-Host '=== AGENTSflow Agent Network Dashboard (Nur Lesen · Loopback) ===' -ForegroundColor Green
    Write-Host "URL: $BindUrl"
}
Write-Host 'Warte auf Kestrel-Start; Browser öffnet automatisch sobald bereit.' -ForegroundColor DarkGray
Write-Host 'Zum Beenden Strg+C drücken.'
Write-Host ''

$browserJob = $null
try {
    if ($OpenBrowser) {
        $browserJob = Start-BrowserWhenReady -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl -TargetUrl $ProbeBaseUrl
    }
    dotnet run --project $ApiProject --configuration Release --no-launch-profile -- --urls=$BindUrl "--Dashboard:BindUrl=$BindUrl" "--Dashboard:AllowLan=$AllowLanFlag"
}
finally {
    if ($browserJob) {
        Stop-Job $browserJob -ErrorAction SilentlyContinue
        Remove-Job $browserJob -Force -ErrorAction SilentlyContinue
    }
}

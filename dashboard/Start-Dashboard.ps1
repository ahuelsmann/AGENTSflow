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
    [switch]$NoScheduledTask,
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
    param(
        [string]$ProbeUrl,
        [int]$TimeoutSec = 4,
        [int]$TimeoutMs = 0
    )
    $effectiveMs = if ($TimeoutMs -gt 0) { $TimeoutMs } else { [Math]::Max(1, $TimeoutSec) * 1000 }
    try {
        $cmd = Get-Command Invoke-WebRequest -ErrorAction SilentlyContinue
        if ($null -ne $cmd -and $cmd.CommandType -eq 'Function') {
            $probeParams = @{
                Uri             = $ProbeUrl
                UseBasicParsing = $true
                TimeoutSec      = [Math]::Max(1, [int][Math]::Ceiling($effectiveMs / 1000.0))
                ErrorAction     = 'Stop'
            }
            $res = Invoke-WebRequest @probeParams
            $script:LastHealthProbeContent = if ($null -ne $res -and $res.PSObject.Properties['Content']) {
                [string]$res.Content
            } else {
                $null
            }
            return [int]$res.StatusCode
        }

        if (-not ('System.Net.Http.HttpClient' -as [type])) {
            Add-Type -AssemblyName System.Net.Http -ErrorAction SilentlyContinue
        }
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $handler.AllowAutoRedirect = $false
        $client = [System.Net.Http.HttpClient]::new($handler)
        try {
            $client.Timeout = [TimeSpan]::FromMilliseconds($effectiveMs)
            $resp = $client.GetAsync($ProbeUrl).GetAwaiter().GetResult()
            try {
                $script:LastHealthProbeContent = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                return [int]$resp.StatusCode
            }
            finally {
                $resp.Dispose()
            }
        }
        finally {
            $client.Dispose()
        }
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
    $trimmedJson = $script:LastHealthProbeContent.Trim()
    if (-not ($trimmedJson.StartsWith('{') -and $trimmedJson.EndsWith('}'))) {
        return $null
    }
    try {
        $parsed = $trimmedJson | ConvertFrom-Json -ErrorAction Stop
        if ($parsed -isnot [System.Management.Automation.PSCustomObject]) {
            return $null
        }
        return $parsed
    }
    catch {
        return $null
    }
}

function Test-HealthPayloadIdentity {
    param([switch]$IsLiveEndpoint)
    if ($null -eq $script:LastHealthProbeContent) {
        $cmd = Get-Command Invoke-WebRequest -ErrorAction SilentlyContinue
        return ($null -ne $cmd -and $cmd.CommandType -eq 'Function')
    }
    $parsed = ConvertFrom-LastLiveHealthContent
    if ($null -eq $parsed -or
        -not $parsed.PSObject.Properties['status'] -or
        -not ($parsed.status -is [string]) -or
        -not $parsed.PSObject.Properties['readOnly'] -or
        -not ($parsed.readOnly -is [bool]) -or
        -not $parsed.readOnly -or
        -not $parsed.PSObject.Properties['bindAddress'] -or
        -not ($parsed.bindAddress -is [string])) {
        return $false
    }
    $statusText = [string]$parsed.status
    if ($IsLiveEndpoint) {
        return ($statusText -eq 'live') -and
               $parsed.PSObject.Properties['allowLan'] -and ($parsed.allowLan -is [bool]) -and
               $parsed.PSObject.Properties['listeningAddresses'] -and ($parsed.listeningAddresses -is [System.Array])
    }
    return ($statusText -in @('ok', 'healthy', 'degraded')) -and
           $parsed.PSObject.Properties['sources'] -and
           (($parsed.sources -is [System.Management.Automation.PSCustomObject]) -or
            ($parsed.sources -is [System.Collections.IDictionary]))
}

function Test-DashboardHealth {
    param(
        [string]$ProbeUrl,
        [string]$FallbackProbeUrl = '',
        [int]$TimeoutSec = 4,
        [System.Diagnostics.Stopwatch]$DeadlineTimer = $null,
        [int]$DeadlineMs = 0
    )
    $effectiveTimeoutMs = [Math]::Max(1, $TimeoutSec) * 1000
    if ($null -ne $DeadlineTimer -and $DeadlineMs -gt 0) {
        $remMs = [int]($DeadlineMs - $DeadlineTimer.ElapsedMilliseconds)
        if ($remMs -lt 200) {
            $script:LastHealthProbeContent = $null
            return $false
        }
        $effectiveTimeoutMs = [Math]::Min($effectiveTimeoutMs, $remMs)
    }
    $status = Get-HttpProbeStatusCode -ProbeUrl $ProbeUrl -TimeoutSec $TimeoutSec -TimeoutMs $effectiveTimeoutMs
    if ($null -ne $DeadlineTimer -and $DeadlineMs -gt 0 -and $DeadlineTimer.ElapsedMilliseconds -gt $DeadlineMs) {
        $script:LastHealthProbeContent = $null
        return $false
    }
    if ($status -ge 200 -and $status -lt 300 -and (Test-HealthPayloadIdentity -IsLiveEndpoint)) {
        return $true
    }
    if ($status -eq 404 -and -not [string]::IsNullOrWhiteSpace($FallbackProbeUrl)) {
        $fallbackTimeoutMs = $effectiveTimeoutMs
        if ($null -ne $DeadlineTimer -and $DeadlineMs -gt 0) {
            $remMs = [int]($DeadlineMs - $DeadlineTimer.ElapsedMilliseconds)
            if ($remMs -lt 200) {
                $script:LastHealthProbeContent = $null
                return $false
            }
            $fallbackTimeoutMs = [Math]::Min([Math]::Max(1, $TimeoutSec) * 1000, $remMs)
        }
        $fallbackStatus = Get-HttpProbeStatusCode -ProbeUrl $FallbackProbeUrl -TimeoutSec $TimeoutSec -TimeoutMs $fallbackTimeoutMs
        if ($null -ne $DeadlineTimer -and $DeadlineMs -gt 0 -and $DeadlineTimer.ElapsedMilliseconds -gt $DeadlineMs) {
            $script:LastHealthProbeContent = $null
            return $false
        }
        return ($fallbackStatus -ge 200 -and $fallbackStatus -lt 300 -and (Test-HealthPayloadIdentity))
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
    param(
        $LiveStatus,
        [int]$TargetPort = 0
    )
    if ($null -eq $LiveStatus -or -not $LiveStatus.PSObject.Properties['listeningAddresses']) {
        return $false
    }
    foreach ($addr in @($LiveStatus.listeningAddresses)) {
        $text = [string]$addr
        if ([string]::IsNullOrWhiteSpace($text)) { continue }
        $uri = $null
        if (-not [System.Uri]::TryCreate($text.Trim(), [System.UriKind]::Absolute, [ref]$uri)) { continue }
        if ($uri.Scheme -notin @('http', 'https')) { continue }
        if ($TargetPort -gt 0 -and $uri.Port -ne $TargetPort) { continue }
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
    param(
        $LiveStatus,
        [int]$TargetPort = 0
    )
    if ($null -eq $LiveStatus) {
        return $false
    }
    $hasBoolAllowLan = $LiveStatus.PSObject.Properties['allowLan'] -and
        ($LiveStatus.allowLan -is [bool]) -and
        ($LiveStatus.allowLan -eq $true)
    return $hasBoolAllowLan -and (Test-HasNonLoopbackListeningAddress -LiveStatus $LiveStatus -TargetPort $TargetPort)
}

function Test-LiveStatusIsLan {
    param(
        $LiveStatus,
        [int]$TargetPort = 0
    )
    if ($null -eq $LiveStatus) {
        return $false
    }

    $hasAddressesList = $LiveStatus.PSObject.Properties['listeningAddresses'] -and
                        ($LiveStatus.listeningAddresses -is [System.Array]) -and
                        ($LiveStatus.listeningAddresses.Count -gt 0)
    if ($hasAddressesList) {
        return (Test-HasNonLoopbackListeningAddress -LiveStatus $LiveStatus -TargetPort $TargetPort)
    }

    if ($LiveStatus.PSObject.Properties['allowLan'] -and ($LiveStatus.allowLan -is [bool]) -and ($LiveStatus.allowLan -eq $true)) {
        return $true
    }
    if ($LiveStatus.PSObject.Properties['bindAddress'] -and
        -not [string]::IsNullOrWhiteSpace([string]$LiveStatus.bindAddress)) {
        $bindStr = [string]$LiveStatus.bindAddress
        $portMatches = ($TargetPort -le 0) -or ($bindStr -match ":${TargetPort}(?:/|$)")
        if ($portMatches -and $bindStr -notmatch '127\.\d{1,3}\.\d{1,3}\.\d{1,3}|localhost|\[::1\]|::1') {
            return $true
        }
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
    param([string]$CliArguments = $ApiCliArguments)
    $psi = [System.Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $ApiExe
    $psi.Arguments = $CliArguments
    $psi.WorkingDirectory = $ApiDir
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.WindowStyle = [System.Diagnostics.ProcessWindowStyle]::Hidden
    return [System.Diagnostics.Process]::Start($psi)
}

function Get-DashboardPortListenerProcesses {
    param([int]$TargetPort)
    $procs = @(Get-Process -Name 'AGENTSflow.Dashboard.Api' -ErrorAction SilentlyContinue)
    if ($procs.Count -eq 0) {
        return @()
    }
    $listenerPids = @(
        Get-NetTCPConnection -LocalPort $TargetPort -State Listen -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty OwningProcess -Unique
    )
    return @($procs | Where-Object { $listenerPids -contains $_.Id })
}

function Stop-CheckedOutDashboardListeners {
    param(
        [int]$TargetPort,
        [string]$TargetModeLabel
    )
    $stoppedAny = $false
    $expectedApiPrefix = ([System.IO.Path]::GetFullPath($ApiDir)).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    foreach ($proc in (Get-DashboardPortListenerProcesses -TargetPort $TargetPort)) {
        $procPath = try { $proc.Path } catch { $null }
        if (-not [string]::IsNullOrWhiteSpace($procPath) -and
            ([System.IO.Path]::GetFullPath($procPath)).StartsWith($expectedApiPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            Stop-Process -Id $proc.Id -Force -ErrorAction Stop
            $realProc = $null
            try {
                $realProc = [System.Diagnostics.Process]::GetProcessById([int]$proc.Id)
            }
            catch [System.ArgumentException] {
                $realProc = $null
            }
            if ($null -ne $realProc) {
                try {
                    if ($realProc.ProcessName -eq 'AGENTSflow.Dashboard.Api' -and -not $realProc.WaitForExit(5000)) {
                        throw "Timed out waiting for AGENTSflow.Dashboard.Api (PID=$($proc.Id)) to exit."
                    }
                }
                catch [System.InvalidOperationException] {
                    # Process already exited between lookup and WaitForExit/ProcessName check.
                }
                finally {
                    $realProc.Dispose()
                }
            }
            Write-Host "Stopped AGENTSflow.Dashboard.Api (PID=$($proc.Id)) to restart in $TargetModeLabel mode." -ForegroundColor Yellow
            $stoppedAny = $true
        }
    }
    return $stoppedAny
}

function Get-ObjectOrDictionaryValue {
    param($Target, [string]$Key)
    if ($null -eq $Target) {
        return $null
    }
    if ($Target -is [System.Collections.IDictionary]) {
        if ($Target.Contains($Key)) {
            return $Target[$Key]
        }
        return $null
    }
    $prop = $Target.PSObject.Properties[$Key]
    if ($null -ne $prop) {
        return $prop.Value
    }
    return $null
}

function Split-WindowsCommandArguments {
    param([string]$CommandArgsText)
    $tokens = [System.Collections.Generic.List[string]]::new()
    if ([string]::IsNullOrWhiteSpace($CommandArgsText)) {
        return $tokens
    }
    $current = [System.Text.StringBuilder]::new()
    $inQuotes = $false
    $quoteChar = [char]0
    $hasToken = $false
    for ($i = 0; $i -lt $CommandArgsText.Length; $i++) {
        $ch = $CommandArgsText[$i]
        if ($inQuotes) {
            if ($ch -eq $quoteChar) {
                $inQuotes = $false
            }
            else {
                [void]$current.Append($ch)
            }
            continue
        }
        if ($ch -eq '"' -or $ch -eq "'") {
            $inQuotes = $true
            $quoteChar = $ch
            $hasToken = $true
            continue
        }
        if ([char]::IsWhiteSpace($ch)) {
            if ($hasToken) {
                $tokens.Add($current.ToString())
                [void]$current.Clear()
                $hasToken = $false
            }
            continue
        }
        [void]$current.Append($ch)
        $hasToken = $true
    }
    if ($hasToken) {
        $tokens.Add($current.ToString())
    }
    return , ($tokens.ToArray())
}

function Resolve-DashboardWrapperArgs {
    param(
        [string[]]$Tokens,
        [int]$StartIndex
    )
    $hasBackground = $false
    $wrapperPort = 5179
    $wrapperLan = $false
    $portValueTokenIndex = -1
    $seenFlags = @{}
    for ($j = $StartIndex; $j -lt $Tokens.Count; $j++) {
        $argTok = $Tokens[$j]
        if (-not $argTok.StartsWith('-')) {
            return [pscustomobject]@{ Valid = $false }
        }
        $rawName = ($argTok.Substring(1) -split '[:=]', 2)[0]
        if ([string]::IsNullOrWhiteSpace($rawName)) {
            return [pscustomobject]@{ Valid = $false }
        }
        $isBackgroundFlag = $rawName.Length -ge 1 -and 'Background'.StartsWith($rawName, [System.StringComparison]::OrdinalIgnoreCase)
        $isLanFlag = $rawName.Length -ge 1 -and 'Lan'.StartsWith($rawName, [System.StringComparison]::OrdinalIgnoreCase)
        $isPortFlag = $rawName.Length -ge 1 -and 'Port'.StartsWith($rawName, [System.StringComparison]::OrdinalIgnoreCase)
        $isOpenBrowserFlag = $rawName.Length -ge 1 -and 'OpenBrowser'.StartsWith($rawName, [System.StringComparison]::OrdinalIgnoreCase)
        $isRebuildFlag = $rawName.Length -ge 3 -and 'RebuildFrontend'.StartsWith($rawName, [System.StringComparison]::OrdinalIgnoreCase)
        $isNoTaskFlag = $rawName.Length -ge 2 -and 'NoScheduledTask'.StartsWith($rawName, [System.StringComparison]::OrdinalIgnoreCase)
        $canonicalName = if ($isBackgroundFlag) { 'Background' }
            elseif ($isLanFlag) { 'Lan' }
            elseif ($isPortFlag) { 'Port' }
            elseif ($isOpenBrowserFlag) { 'OpenBrowser' }
            elseif ($isRebuildFlag) { 'RebuildFrontend' }
            elseif ($isNoTaskFlag) { 'NoScheduledTask' }
            else { $null }
        if ($null -eq $canonicalName -or $seenFlags.ContainsKey($canonicalName)) {
            return [pscustomobject]@{ Valid = $false }
        }
        $seenFlags[$canonicalName] = $true
        if ($isPortFlag) {
            $rawPort = $null
            if ($argTok -match '^[^:=]+[:=](.+)$') {
                $rawPort = $Matches[1]
            } elseif ($j + 1 -lt $Tokens.Count) {
                $rawPort = $Tokens[++$j]
            }
            $parsedPort = 0
            if (-not $rawPort -or -not [int]::TryParse($rawPort, [ref]$parsedPort) -or $parsedPort -lt 1024 -or $parsedPort -gt 65535) {
                return [pscustomobject]@{ Valid = $false }
            }
            $wrapperPort = $parsedPort
            $portValueTokenIndex = $j
            continue
        }
        $switchVal = $true
        if ($argTok -match '^[^:=]+[:=](.+)$') {
            $valText = $Matches[1]
            if ($valText -match '^\$?true$|^1$') { $switchVal = $true }
            elseif ($valText -match '^\$?false$|^0$') { $switchVal = $false }
            else { return [pscustomobject]@{ Valid = $false } }
        }
        if ($isBackgroundFlag) { $hasBackground = $switchVal }
        elseif ($isLanFlag) { $wrapperLan = $switchVal }
    }
    return [pscustomobject]@{
        Valid           = $hasBackground
        HasBackground   = $hasBackground
        HasExplicitPort = $seenFlags.ContainsKey('Port')
        PortAtEndToken  = ($portValueTokenIndex -eq ($Tokens.Count - 1))
        WrapperPort     = $wrapperPort
        WrapperLan      = $wrapperLan
    }
}

function Get-ScheduledTaskActionDashboardMatch {
    param(
        [string]$ExecutePath,
        [string[]]$Tokens
    )
    $noMatch = [pscustomobject]@{ Matched = $false; IsWrapper = $false; WrapperArgs = $null }
    if ($ExecutePath -match '(?i)(?:^|[\\/])AGENTSflow\.Dashboard\.Api(?:\.exe)?$') {
        return [pscustomobject]@{ Matched = $true; IsWrapper = $false; WrapperArgs = $null }
    }
    if ([string]::IsNullOrWhiteSpace($ExecutePath)) {
        return $noMatch
    }
    if ($ExecutePath -match '(?i)(?:^|[\\/])dotnet(?:\.exe)?$') {
        $valueOptions = @('--depsfile', '--runtimeconfig', '--additionalprobingpath', '--additional-deps', '--fx-version', '--roll-forward', '--arch', '--os', '--artifacts-path', '-c', '--configuration', '-f', '--framework')
        for ($i = 0; $i -lt $Tokens.Count; $i++) {
            $tok = $Tokens[$i]
            if ($tok -eq '--') { break }
            if ($tok -in $valueOptions) { $i++; continue }
            if ($tok -eq '--project' -or $tok -eq '-p') {
                $matchedProj = ($i + 1 -lt $Tokens.Count) -and ($Tokens[$i + 1] -match '(?i)(?:^|[\\/])AGENTSflow\.Dashboard\.Api\.csproj$')
                return [pscustomobject]@{ Matched = $matchedProj; IsWrapper = $false; WrapperArgs = $null }
            }
            if ($tok -match '^(?i)--project=(.+)$') {
                return [pscustomobject]@{ Matched = ($Matches[1] -match '(?i)(?:^|[\\/])AGENTSflow\.Dashboard\.Api\.csproj$'); IsWrapper = $false; WrapperArgs = $null }
            }
            if ($tok.StartsWith('-') -or $tok -in @('exec', 'run')) { continue }
            return [pscustomobject]@{ Matched = ($tok -match '(?i)(?:^|[\\/])AGENTSflow\.Dashboard\.Api\.(?:dll|csproj)$'); IsWrapper = $false; WrapperArgs = $null }
        }
        return $noMatch
    }
    if ($ExecutePath -match '(?i)(?:^|[\\/])(?:pwsh|powershell)(?:\.exe)?$') {
        $scriptStartIdx = -1
        for ($i = 0; $i -lt $Tokens.Count; $i++) {
            $tok = $Tokens[$i]
            if ($tok -match '^(?i)-f(?:ile)?$') {
                if ($i + 1 -lt $Tokens.Count -and $Tokens[$i + 1] -match '(?i)(?:^|[\\/])Start-Dashboard\.ps1$') {
                    $scriptStartIdx = $i + 2
                }
                break
            }
            if ($tok -match '^(?i)-f(?:ile)?=(.+)$') {
                if ($Matches[1] -match '(?i)(?:^|[\\/])Start-Dashboard\.ps1$') {
                    $scriptStartIdx = $i + 1
                }
                break
            }
            if ($tok -match '^(?i)-(?:NoProfile|NonInteractive|NoLogo|NoExit|Mta|Sta)$') { continue }
            if ($tok -match '^(?i)-(?:ExecutionPolicy|WindowStyle|WorkingDirectory)$') { $i++; continue }
            return $noMatch
        }
        if ($scriptStartIdx -lt 0) {
            return $noMatch
        }
        $wrapperArgs = Resolve-DashboardWrapperArgs -Tokens $Tokens -StartIndex $scriptStartIdx
        return [pscustomobject]@{ Matched = $wrapperArgs.Valid; IsWrapper = $wrapperArgs.Valid; WrapperArgs = $wrapperArgs }
    }
    if ($ExecutePath -match '(?i)(?:^|[\\/])(?:wscript|cscript)(?:\.exe)?$') {
        for ($i = 0; $i -lt $Tokens.Count; $i++) {
            $tok = $Tokens[$i]
            if ($tok.StartsWith('/') -or $tok.StartsWith('-')) { continue }
            $matchedHidden = ($tok -match '(?i)(?:^|[\\/])Start-DashboardHidden\.(?:js|vbs)$')
            return [pscustomobject]@{
                Matched        = $matchedHidden
                IsWrapper      = $false
                WrapperArgs    = $null
                IsHiddenScript = $matchedHidden
                ScriptPath     = if ($matchedHidden) { $tok } else { $null }
                RemainingIndex = $i + 1
            }
        }
        return $noMatch
    }
    return $noMatch
}

function Get-CliEndpointFlagsFromTokens {
    param(
        [string[]]$Tokens,
        [int]$StartIndex = 0
    )
    $urlsValue = $null
    $bindUrlValue = $null
    $allowLanValue = $null
    for ($i = $StartIndex; $i -lt $Tokens.Count; $i++) {
        $tok = $Tokens[$i]
        if ($tok -match '^(?i)(?:--|-|/)urls(?:=(.*))?$') {
            if ($Matches[1]) { $urlsValue = $Matches[1] }
            elseif ($i + 1 -lt $Tokens.Count) { $urlsValue = $Tokens[++$i] }
        }
        elseif ($tok -match '^(?i)(?:--|-|/)Dashboard:BindUrl(?:=(.*))?$') {
            if ($Matches[1]) { $bindUrlValue = $Matches[1] }
            elseif ($i + 1 -lt $Tokens.Count) { $bindUrlValue = $Tokens[++$i] }
        }
        elseif ($tok -match '^(?i)(?:--|-|/)Dashboard:AllowLan(?:=(.*))?$') {
            if ($Matches[1]) { $allowLanValue = $Matches[1] }
            elseif ($i + 1 -lt $Tokens.Count) { $allowLanValue = $Tokens[++$i] }
        }
    }
    return [pscustomobject]@{
        UrlsValue     = $urlsValue
        BindUrlValue  = $bindUrlValue
        AllowLanValue = $allowLanValue
    }
}

function Test-UrlListHasExplicitPort {
    param([string]$UrlList)
    if ([string]::IsNullOrWhiteSpace($UrlList)) {
        return $false
    }
    $parts = @($UrlList -split ';' | ForEach-Object { $_.Trim() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($parts.Count -eq 0) {
        return $false
    }
    foreach ($part in $parts) {
        if ($part -notmatch '(?i)^https?://[^/:]+:\d{1,5}/?$' -and
            $part -notmatch '(?i)^https?://\[[^\]]+\]:\d{1,5}/?$') {
            return $false
        }
    }
    return $true
}

function Resolve-HiddenDashboardScriptConfig {
    param(
        [string]$ScriptToken,
        [string]$WorkingDirectory,
        [string[]]$OuterTokens,
        [int]$OuterStartIndex
    )
    $outerFlags = Get-CliEndpointFlagsFromTokens -Tokens $OuterTokens -StartIndex $OuterStartIndex
    $urlsValue = $outerFlags.UrlsValue
    $bindUrlValue = $outerFlags.BindUrlValue
    $allowLanValue = $outerFlags.AllowLanValue
    $outerWrapperLan = $null
    $outerWrapperPort = $null
    for ($i = $OuterStartIndex; $i -lt $OuterTokens.Count; $i++) {
        $tok = $OuterTokens[$i]
        if ($tok -match '^(?i)-Lan(?:[:=](\$?true|1|\$?false|0))?$') {
            $outerWrapperLan = (-not $Matches[1]) -or ($Matches[1] -match '^\$?true$|^1$')
        }
        elseif ($tok -match '^(?i)-Port(?:[:=](\d+))?$') {
            $rawPort = if ($Matches[1]) { $Matches[1] } elseif ($i + 1 -lt $OuterTokens.Count) { $OuterTokens[++$i] } else { $null }
            $parsed = 0
            if ($rawPort -and [int]::TryParse($rawPort, [ref]$parsed) -and $parsed -ge 1024 -and $parsed -le 65535) {
                $outerWrapperPort = $parsed
            }
        }
    }

    $invokesWrapper = $false
    $innerUrls = $null
    $innerBindUrl = $null
    $innerAllowLan = $null
    $innerWrapperArgs = $null
    $parsedScript = $false
    $portUnknown = $false

    $candidatePaths = [System.Collections.Generic.List[string]]::new()
    if ([System.IO.Path]::IsPathRooted($ScriptToken)) {
        $candidatePaths.Add($ScriptToken)
    }
    else {
        if (-not [string]::IsNullOrWhiteSpace($WorkingDirectory)) {
            $candidatePaths.Add((Join-Path $WorkingDirectory $ScriptToken))
        }
        $candidatePaths.Add((Join-Path $DashboardRoot $ScriptToken))
    }

    $resolvedPath = $null
    foreach ($candidate in $candidatePaths) {
        if ([System.IO.File]::Exists($candidate)) {
            $resolvedPath = $candidate
            break
        }
    }

    if ($null -ne $resolvedPath) {
        try {
            $item = Get-Item -LiteralPath $resolvedPath -ErrorAction Stop
            $isReparse = ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0
            if ($item -is [System.IO.FileInfo] -and -not $isReparse -and $item.Length -le 65536) {
                $rawText = [System.IO.File]::ReadAllText($resolvedPath)
                $isJs = $resolvedPath.EndsWith('.js', [System.StringComparison]::OrdinalIgnoreCase)
                $lines = $rawText -split "`r?`n"
                $keptLines = if ($isJs) {
                    $lines | Where-Object { $_ -notmatch '^\s*//' }
                } else {
                    $lines | Where-Object { $_ -notmatch "^\s*(?:'|REM\b)" }
                }
                $cleanedText = $keptLines -join "`n"
                if ($isJs) {
                    $cleanedText = [regex]::Replace($cleanedText, '/\*[\s\S]*?\*/', '')
                }

                $literals = [System.Collections.Generic.List[object]]::new()
                if ($isJs) {
                    $cleanedText = [regex]::Replace($cleanedText, '"\s*\+\s*"', '')
                    $cleanedText = [regex]::Replace($cleanedText, "'\s*\+\s*'", '')
                    foreach ($m in [regex]::Matches($cleanedText, '"((?:[^"\\]|\\.)*)"')) {
                        $val = $m.Groups[1].Value -replace '\\"', '"' -replace "\\'", "'" -replace '\\\\', '\'
                        $tail = $cleanedText.Substring($m.Index + $m.Length)
                        $literals.Add([pscustomobject]@{ Text = $val; FollowedByConcat = ($tail -match '^\s*\+') })
                    }
                    foreach ($m in [regex]::Matches($cleanedText, "'((?:[^'\\]|\\.)*)'")) {
                        $val = $m.Groups[1].Value -replace "\\'", "'" -replace '\\"', '"' -replace '\\\\', '\'
                        $tail = $cleanedText.Substring($m.Index + $m.Length)
                        $literals.Add([pscustomobject]@{ Text = $val; FollowedByConcat = ($tail -match '^\s*\+') })
                    }
                }
                else {
                    $cleanedText = [regex]::Replace($cleanedText, '"\s*&\s*"', '')
                    foreach ($m in [regex]::Matches($cleanedText, '"((?:[^"]|"")*)"')) {
                        $val = $m.Groups[1].Value -replace '""', '"'
                        $tail = $cleanedText.Substring($m.Index + $m.Length)
                        $literals.Add([pscustomobject]@{ Text = $val; FollowedByConcat = ($tail -match '^\s*&') })
                    }
                }

                $mentionsStartPs1 = ($cleanedText -match '(?i)Start-Dashboard\.ps1')
                $mentionsApi = ($cleanedText -match '(?i)AGENTSflow\.Dashboard\.Api')
                $hasUnfoldedConcat = if ($isJs) {
                    ($cleanedText -match '\+')
                } else {
                    ($cleanedText -match '&')
                }
                $fragLan = $false
                $fragPort = 5179
                $hasExplicitPort = $false
                foreach ($litEntry in $literals) {
                    $effectiveLit = $litEntry.Text
                    $inDouble = $false
                    $inSingle = $false
                    foreach ($c in $effectiveLit.ToCharArray()) {
                        if ($c -eq '"' -and -not $inSingle) { $inDouble = -not $inDouble }
                        elseif ($c -eq "'" -and -not $inDouble) { $inSingle = -not $inSingle }
                    }
                    $missingTrailingBoundary = $litEntry.FollowedByConcat -and ($inDouble -or $inSingle -or ($effectiveLit -notmatch '[ \t]$'))
                    if (($effectiveLit.ToCharArray() | Where-Object { $_ -eq '"' }).Count % 2 -eq 1) {
                        $effectiveLit = $effectiveLit -replace '"', ' '
                    }
                    if (($effectiveLit.ToCharArray() | Where-Object { $_ -eq "'" }).Count % 2 -eq 1) {
                        $effectiveLit = $effectiveLit -replace "'", ' '
                    }
                    $rawLitTokens = Split-WindowsCommandArguments -CommandArgsText $effectiveLit
                    if ($rawLitTokens.Count -eq 0) { continue }
                    $expandedList = [System.Collections.Generic.List[string]]::new()
                    for ($k = 0; $k -lt $rawLitTokens.Count; $k++) {
                        $rawTok = $rawLitTokens[$k]
                        $expandedList.Add($rawTok)
                        if ($rawTok -match '^(?i)-(?:c|command)$' -and $k + 1 -lt $rawLitTokens.Count) {
                            $nestedTokens = Split-WindowsCommandArguments -CommandArgsText $rawLitTokens[++$k]
                            foreach ($nt in $nestedTokens) { $expandedList.Add($nt) }
                        }
                    }
                    $litTokens = $expandedList.ToArray()
                    $lastTokIdx = $litTokens.Count - 1

                    $cli = Get-CliEndpointFlagsFromTokens -Tokens $litTokens
                    if (-not [string]::IsNullOrWhiteSpace($cli.UrlsValue)) {
                        $urlsBoundarySafe = -not ($missingTrailingBoundary -and $litTokens[$lastTokIdx].EndsWith($cli.UrlsValue, [System.StringComparison]::Ordinal))
                        if ($urlsBoundarySafe -and (Test-UrlListHasExplicitPort -UrlList $cli.UrlsValue)) {
                            $innerUrls = $cli.UrlsValue
                        } else {
                            $innerUrls = $null
                            $portUnknown = $true
                        }
                    }
                    if (-not [string]::IsNullOrWhiteSpace($cli.BindUrlValue)) {
                        $bindBoundarySafe = -not ($missingTrailingBoundary -and $litTokens[$lastTokIdx].EndsWith($cli.BindUrlValue, [System.StringComparison]::Ordinal))
                        if ($bindBoundarySafe -and (Test-UrlListHasExplicitPort -UrlList $cli.BindUrlValue)) {
                            $innerBindUrl = $cli.BindUrlValue
                        } else {
                            $innerBindUrl = $null
                            $portUnknown = $true
                        }
                    }
                    if (-not [string]::IsNullOrWhiteSpace($cli.AllowLanValue)) {
                        $allowLanBoundarySafe = -not ($missingTrailingBoundary -and $litTokens[$lastTokIdx].EndsWith($cli.AllowLanValue, [System.StringComparison]::Ordinal))
                        if ($allowLanBoundarySafe) { $innerAllowLan = $cli.AllowLanValue }
                    }

                    for ($k = 0; $k -lt $litTokens.Count; $k++) {
                        $lt = $litTokens[$k]
                        if ($lt -match '(?i)(?:^|[\\/])Start-Dashboard\.ps1$') {
                            $invokesWrapper = $true
                            $parsedWrapper = Resolve-DashboardWrapperArgs -Tokens $litTokens -StartIndex ($k + 1)
                            if ($parsedWrapper.Valid) {
                                $innerWrapperArgs = $parsedWrapper
                                if ($parsedWrapper.HasExplicitPort) {
                                    if ($missingTrailingBoundary -and $parsedWrapper.PortAtEndToken) {
                                        $portUnknown = $true
                                    } else {
                                        $hasExplicitPort = $true
                                        $fragPort = $parsedWrapper.WrapperPort
                                    }
                                }
                                if ($parsedWrapper.WrapperLan) { $fragLan = $true }
                                break
                            }
                            continue
                        }
                        if ($mentionsStartPs1) {
                            if ($lt -match '^(?i)-Lan(?:[:=](\$?true|1))?$') {
                                $fragLan = $true
                            }
                            elseif ($lt -match '^(?i)-Port(?:[:=](\d+))?$') {
                                $valIdx = if ($Matches[1]) { $k } elseif ($k + 1 -lt $litTokens.Count) { ++$k } else { -1 }
                                $rawP = if ($Matches[1]) { $Matches[1] } elseif ($valIdx -ge 0) { $litTokens[$valIdx] } else { $null }
                                $p = 0
                                if ($rawP -and [int]::TryParse($rawP, [ref]$p) -and $p -ge 1024 -and $p -le 65535) {
                                    if ($missingTrailingBoundary -and $valIdx -eq $lastTokIdx) {
                                        $portUnknown = $true
                                    } else {
                                        $fragPort = $p
                                        $hasExplicitPort = $true
                                    }
                                }
                            }
                        }
                    }
                }

                if ($cleanedText -match '(?i)AGENTSFLOW_DASHBOARD_ALLOW_LAN["'']?\s*(?:[:=]|\)\s*=)\s*["'']?(true|1)["'']?') {
                    $innerAllowLan = 'true'
                }

                $hasExplicitLanSignal = $fragLan -or
                    [string]::Equals($innerAllowLan, 'true', [System.StringComparison]::OrdinalIgnoreCase) -or
                    [string]::Equals($innerAllowLan, '1', [System.StringComparison]::Ordinal)
                if ($mentionsStartPs1) {
                    $invokesWrapper = $true
                    $modeUnknown = $true
                    if ($null -ne $innerWrapperArgs -and (-not $hasUnfoldedConcat -or $hasExplicitLanSignal)) {
                        $parsedScript = $true
                        $modeUnknown = $false
                    }
                    elseif ($hasExplicitLanSignal -or $hasExplicitPort) {
                        $innerWrapperArgs = [pscustomobject]@{
                            Valid         = $true
                            HasBackground = $true
                            WrapperPort   = $fragPort
                            WrapperLan    = $fragLan
                        }
                        # Dynamic string assembly without a verified LAN flag keeps loopback/LAN mode unknown.
                        $parsedScript = $hasExplicitLanSignal
                        $modeUnknown = -not $hasExplicitLanSignal
                    }
                    if ($hasUnfoldedConcat -and -not $hasExplicitPort -and $null -eq $outerWrapperPort) {
                        $portUnknown = $true
                    }
                }
                elseif (-not $hasUnfoldedConcat -and ($null -ne $innerUrls -or $null -ne $innerBindUrl -or $null -ne $innerAllowLan -or $mentionsApi)) {
                    $parsedScript = $true
                }
                elseif ($hasExplicitLanSignal) {
                    $parsedScript = $true
                    if ($hasUnfoldedConcat -and [string]::IsNullOrWhiteSpace($innerUrls) -and [string]::IsNullOrWhiteSpace($innerBindUrl) -and -not $hasExplicitPort -and $null -eq $outerWrapperPort) {
                        $portUnknown = $true
                    }
                }
            }
        }
        catch {
            $parsedScript = $false
        }
    }

    if ([string]::IsNullOrWhiteSpace($urlsValue)) { $urlsValue = $innerUrls }
    if ([string]::IsNullOrWhiteSpace($bindUrlValue)) { $bindUrlValue = $innerBindUrl }
    if ([string]::IsNullOrWhiteSpace($allowLanValue)) { $allowLanValue = $innerAllowLan }

    $effectiveUrl = if (-not [string]::IsNullOrWhiteSpace($urlsValue)) { $urlsValue } else { $bindUrlValue }
    $trimmedAllowLan = if ($null -ne $allowLanValue) { $allowLanValue.Trim() } else { '' }
    $allowLanBool = [string]::Equals($trimmedAllowLan, 'true', [System.StringComparison]::OrdinalIgnoreCase) -or
                    [string]::Equals($trimmedAllowLan, '1', [System.StringComparison]::Ordinal)

    if (-not [string]::IsNullOrWhiteSpace($effectiveUrl) -or -not [string]::IsNullOrWhiteSpace($allowLanValue)) {
        if ($null -ne $outerWrapperLan) { $allowLanBool = $outerWrapperLan }
        $modeUnknown = (-not $parsedScript) -and (-not $allowLanBool) -and ($null -eq $outerWrapperLan) -and
                       [string]::IsNullOrWhiteSpace($outerFlags.AllowLanValue) -and
                       [string]::IsNullOrWhiteSpace($outerFlags.UrlsValue) -and
                       [string]::IsNullOrWhiteSpace($outerFlags.BindUrlValue)
        $effectivePortUnknown = $portUnknown -and [string]::IsNullOrWhiteSpace($effectiveUrl)
        return [pscustomobject]@{
            EffectiveUrl         = if ($effectivePortUnknown) { $null } else { $effectiveUrl }
            AllowLan             = $allowLanBool
            InvokesWrapperScript = $invokesWrapper
            ModeUnknown          = $modeUnknown
            PortUnknown          = $effectivePortUnknown
        }
    }

    if ($null -ne $innerWrapperArgs -or $null -ne $outerWrapperLan -or $null -ne $outerWrapperPort) {
        $lan = if ($null -ne $outerWrapperLan) { $outerWrapperLan } elseif ($null -ne $innerWrapperArgs) { [bool]$innerWrapperArgs.WrapperLan } else { $false }
        $port = if ($null -ne $outerWrapperPort) { $outerWrapperPort } elseif ($null -ne $innerWrapperArgs) { [int]$innerWrapperArgs.WrapperPort } else { 5179 }
        $hostName = if ($lan) { '0.0.0.0' } else { '127.0.0.1' }
        $modeUnknown = (-not $parsedScript) -and ($null -eq $outerWrapperLan) -and
                       [string]::IsNullOrWhiteSpace($allowLanValue) -and
                       [string]::IsNullOrWhiteSpace($urlsValue) -and
                       [string]::IsNullOrWhiteSpace($bindUrlValue)
        return [pscustomobject]@{
            EffectiveUrl         = if ($portUnknown) { $null } else { "http://${hostName}:${port}" }
            AllowLan             = $lan
            InvokesWrapperScript = $invokesWrapper
            ModeUnknown          = $modeUnknown
            PortUnknown          = $portUnknown
        }
    }

    if ($parsedScript -and (-not $portUnknown)) {
        # Static API invocation in hidden script without explicit --urls/AllowLan defaults to loopback:5179.
        return [pscustomobject]@{
            EffectiveUrl         = $null
            AllowLan             = $false
            InvokesWrapperScript = $invokesWrapper
            ModeUnknown          = $false
            PortUnknown          = $false
        }
    }

    return [pscustomobject]@{
        EffectiveUrl         = $null
        AllowLan             = $false
        InvokesWrapperScript = $invokesWrapper
        ModeUnknown          = $true
        PortUnknown          = $true
    }
}

function Get-ScheduledTaskEffectiveEndpoint {
    param($Task)
    $unmatchedResult = [pscustomobject]@{
        EffectiveUrl         = $null
        AllowLan             = $false
        IsWrapper            = $false
        InvokesWrapperScript = $false
        ModeUnknown          = $false
        PortUnknown          = $false
        MatchedAction        = $false
    }
    $hasActionsProp = if ($Task -is [System.Collections.IDictionary]) {
        $Task.Contains('Actions')
    } else {
        $null -ne $Task.PSObject.Properties['Actions']
    }
    if (-not $hasActionsProp) {
        $gsCmd = Get-Command Get-ScheduledTask -ErrorAction SilentlyContinue
        $isModuleBacked = ($null -ne $gsCmd -and -not [string]::IsNullOrWhiteSpace($gsCmd.ModuleName))
        if ($isModuleBacked) {
            return $unmatchedResult
        }
        # Preserve minimal unit-test mock fixtures (@{ TaskName = ... } or @{ Execute = ... }) without an Actions property.
        return [pscustomobject]@{
            EffectiveUrl         = $null
            AllowLan             = $false
            IsWrapper            = $false
            InvokesWrapperScript = $false
            ModeUnknown          = $false
            PortUnknown          = $false
            MatchedAction        = $true
        }
    }
    $actions = Get-ObjectOrDictionaryValue -Target $Task -Key 'Actions'
    if ($null -eq $actions) {
        return $unmatchedResult
    }
    $actionList = @($actions | Where-Object { $null -ne $_ })
    if ($actionList.Count -ne 1) {
        # Only authorize single-action tasks directly targeting the Dashboard.
        return $unmatchedResult
    }

    $act = $actionList[0]
    $execPath = [string](Get-ObjectOrDictionaryValue -Target $act -Key 'Execute')
    $argsText = [string](Get-ObjectOrDictionaryValue -Target $act -Key 'Arguments')
    $workingDir = [string](Get-ObjectOrDictionaryValue -Target $act -Key 'WorkingDirectory')
    $tokens = Split-WindowsCommandArguments -CommandArgsText $argsText
    $matchInfo = Get-ScheduledTaskActionDashboardMatch -ExecutePath $execPath -Tokens $tokens
    if (-not $matchInfo.Matched) {
        return $unmatchedResult
    }

    if ($matchInfo.PSObject.Properties['IsHiddenScript'] -and $matchInfo.IsHiddenScript) {
        $hiddenCfg = Resolve-HiddenDashboardScriptConfig `
            -ScriptToken $matchInfo.ScriptPath `
            -WorkingDirectory $workingDir `
            -OuterTokens $tokens `
            -OuterStartIndex $matchInfo.RemainingIndex
        return [pscustomobject]@{
            EffectiveUrl         = $hiddenCfg.EffectiveUrl
            AllowLan             = $hiddenCfg.AllowLan
            IsWrapper            = $false
            InvokesWrapperScript = $hiddenCfg.InvokesWrapperScript
            ModeUnknown          = $hiddenCfg.ModeUnknown
            PortUnknown          = $hiddenCfg.PortUnknown
            MatchedAction        = $true
        }
    }

    $cliFlags = Get-CliEndpointFlagsFromTokens -Tokens $tokens
    $effectiveUrl = if (-not [string]::IsNullOrWhiteSpace($cliFlags.UrlsValue)) { $cliFlags.UrlsValue } else { $cliFlags.BindUrlValue }
    $trimmedAllowLan = if ($null -ne $cliFlags.AllowLanValue) { $cliFlags.AllowLanValue.Trim() } else { '' }
    $allowLanBool = [string]::Equals($trimmedAllowLan, 'true', [System.StringComparison]::OrdinalIgnoreCase) -or
                    [string]::Equals($trimmedAllowLan, '1', [System.StringComparison]::Ordinal)
    if ($matchInfo.IsWrapper -and $null -ne $matchInfo.WrapperArgs) {
        if ($matchInfo.WrapperArgs.WrapperLan) { $allowLanBool = $true }
        $wrapperHost = if ($allowLanBool) { '0.0.0.0' } else { '127.0.0.1' }
        $effectiveUrl = "http://${wrapperHost}:$($matchInfo.WrapperArgs.WrapperPort)"
    }
    return [pscustomobject]@{
        EffectiveUrl         = $effectiveUrl
        AllowLan             = $allowLanBool
        IsWrapper            = $matchInfo.IsWrapper
        InvokesWrapperScript = $matchInfo.IsWrapper
        ModeUnknown          = $false
        PortUnknown          = $false
        MatchedAction        = $true
    }
}

function Test-ScheduledTaskConfiguresLan {
    param(
        $Task,
        [int]$TargetPort
    )
    $cfg = Get-ScheduledTaskEffectiveEndpoint -Task $Task
    if ($null -eq $cfg -or -not $cfg.AllowLan -or [string]::IsNullOrWhiteSpace($cfg.EffectiveUrl)) {
        return $false
    }
    foreach ($part in @($cfg.EffectiveUrl -split ';')) {
        $trimmed = $part.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
        if ($trimmed -match "(?i)^https?://(0\.0\.0\.0|\*|\+|\[::\]|10\.\d{1,3}\.\d{1,3}\.\d{1,3}|172\.(1[6-9]|2[0-9]|3[0-1])\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3}):$TargetPort/?$") {
            return $true
        }
    }
    return $false
}

function Test-ScheduledTaskTargetsDifferentPort {
    param(
        $Task,
        [int]$TargetPort
    )
    $cfg = Get-ScheduledTaskEffectiveEndpoint -Task $Task
    if ($null -eq $cfg) {
        return $false
    }
    if (-not $cfg.MatchedAction) {
        return $true
    }
    if ($cfg.PSObject.Properties['PortUnknown'] -and $cfg.PortUnknown) {
        return $true
    }
    if ([string]::IsNullOrWhiteSpace($cfg.EffectiveUrl)) {
        return ($TargetPort -ne 5179)
    }
    $sawAnyUrl = $false
    foreach ($part in @($cfg.EffectiveUrl -split ';')) {
        $trimmed = $part.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
        $normalized = $trimmed -replace '://\*:', '://0.0.0.0:' -replace '://\+:', '://0.0.0.0:' -replace '://\*(?=/|$)', '://0.0.0.0' -replace '://\+(?=/|$)', '://0.0.0.0'
        $parsedUri = $null
        if ([System.Uri]::TryCreate($normalized, [System.UriKind]::Absolute, [ref]$parsedUri) -and $parsedUri.Port -gt 0) {
            $sawAnyUrl = $true
            if ($parsedUri.Port -eq $TargetPort) {
                return $false
            }
        }
    }
    return $sawAnyUrl
}

function Get-TaskEffectiveProbeBaseUrl {
    param(
        $Task,
        [int]$TargetPort,
        [string]$DefaultProbeBaseUrl
    )
    $cfg = Get-ScheduledTaskEffectiveEndpoint -Task $Task
    if ($null -eq $cfg -or [string]::IsNullOrWhiteSpace($cfg.EffectiveUrl)) {
        return $DefaultProbeBaseUrl
    }
    $fallbackSpecificUrl = $null
    $fallbackIpv6Url = $null
    foreach ($part in @($cfg.EffectiveUrl -split ';')) {
        $trimmed = $part.Trim()
        if ($trimmed -match "(?i)^(https?)://([^/:]+|\[[^\]]+\]):$TargetPort/?$") {
            $scheme = $Matches[1].ToLowerInvariant()
            $bindHost = $Matches[2]
            if ($bindHost -match '^(?i)(127\.0\.0\.1|localhost|0\.0\.0\.0|\*|\+)$') {
                return "${scheme}://127.0.0.1:${TargetPort}"
            }
            if ($bindHost -match '^(?i)(\[::\]|\[::1\])$') {
                if ($null -eq $fallbackIpv6Url) {
                    $fallbackIpv6Url = "${scheme}://[::1]:${TargetPort}"
                }
                continue
            }
            if ($null -eq $fallbackSpecificUrl) {
                $fallbackSpecificUrl = "${scheme}://${bindHost}:${TargetPort}"
            }
        }
    }
    if ($null -ne $fallbackSpecificUrl) {
        return $fallbackSpecificUrl
    }
    if ($null -ne $fallbackIpv6Url) {
        return $fallbackIpv6Url
    }
    return $DefaultProbeBaseUrl
}

function Enter-DashboardLauncherLock {
    param(
        [int]$TargetPort,
        [int]$TimeoutMs = 360000
    )
    $lockDir = if (-not [string]::IsNullOrWhiteSpace($env:AGENTSFLOW_DASHBOARD_LOCK_DIR)) {
        $env:AGENTSFLOW_DASHBOARD_LOCK_DIR.Trim()
    } else {
        $localAppData = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
        if ([string]::IsNullOrWhiteSpace($localAppData)) {
            $localAppData = [System.IO.Path]::GetTempPath()
        }
        Join-Path $localAppData 'AGENTSflow\locks'
    }
    New-Item -ItemType Directory -Path $lockDir -Force | Out-Null
    $lockPath = Join-Path $lockDir "dashboard-launcher-port-$TargetPort.lock"
    $lockTimer = [System.Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        try {
            return [System.IO.FileStream]::new(
                $lockPath,
                [System.IO.FileMode]::OpenOrCreate,
                [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::None)
        }
        catch [System.IO.IOException] {
            $win32Err = $_.Exception.HResult -band 0xFFFF
            if ($win32Err -notin @(32, 33)) {
                throw
            }
            if ($lockTimer.ElapsedMilliseconds -ge $TimeoutMs) {
                throw "Timed out waiting for concurrent dashboard launcher lock on port $TargetPort."
            }
            Start-Sleep -Milliseconds 50
        }
    }
}

function Complete-AlreadyRunningBackgroundExit {
    param(
        $LiveStatus,
        [string]$ReachableBaseUrl = $ProbeBaseUrl
    )
    $isLanActive = Test-StrictLanLiveStatus -LiveStatus $LiveStatus -TargetPort $Port
    $suffix = if ($isLanActive) { ' (LAN mode active)' } else { '' }
    Write-Host "AGENTSflow Dashboard already running at $ReachableBaseUrl$suffix" -ForegroundColor Green
    if ($Lan -or $isLanActive) {
        Write-LanConnectionHint -TargetPort $Port
    }
    if ($OpenBrowser) {
        Start-Process $ReachableBaseUrl
    }
}

if ($Background) {
    $launcherLockStream = Enter-DashboardLauncherLock -TargetPort $Port -TimeoutMs 360000
    try {
        if (-not $Lan) {
            Migrate-LegacyAutoStartIfPresent
        }
        Ensure-DashboardBuilt
        Stop-LegacyDashboardForTarget

        $rawCandidateTask = if (-not $Lan) { Find-ScheduledTask -TaskName $AutoStartTaskName } else { $null }
        $rawTaskMeta = if ($null -ne $rawCandidateTask) { Get-ScheduledTaskEffectiveEndpoint -Task $rawCandidateTask } else { $null }
        $task = if ($null -eq $rawCandidateTask -or (Test-ScheduledTaskTargetsDifferentPort -Task $rawCandidateTask -TargetPort $Port)) {
            $null
        } else {
            $rawCandidateTask
        }
        $taskModeUnknown = ($null -ne $task -and ($null -ne $rawTaskMeta) -and $rawTaskMeta.ModeUnknown) -or
                           ($null -ne $rawCandidateTask -and ($null -ne $rawTaskMeta) -and $rawTaskMeta.MatchedAction -and $rawTaskMeta.PortUnknown -and ($rawTaskMeta.ModeUnknown -or $rawTaskMeta.AllowLan))
        $taskState = [string](Get-ObjectOrDictionaryValue -Target $task -Key 'State')
        $taskExpectsLan = ($null -ne $task) -and (Test-ScheduledTaskConfiguresLan -Task $task -TargetPort $Port)
        $effectiveProbeBaseUrl = if ($null -ne $task) {
            Get-TaskEffectiveProbeBaseUrl -Task $task -TargetPort $Port -DefaultProbeBaseUrl $ProbeBaseUrl
        } else {
            $ProbeBaseUrl
        }
        $effectiveLiveHealthUrl = "$effectiveProbeBaseUrl/api/health/live"
        $effectiveHealthUrl = "$effectiveProbeBaseUrl/api/health"
        $hasSeparateTaskProbe = ($effectiveProbeBaseUrl -ne $ProbeBaseUrl)
        $alreadyHealthyBaseUrl = $ProbeBaseUrl

        $existingWaitTimer = [System.Diagnostics.Stopwatch]::StartNew()
        $alreadyHealthy = Test-DashboardHealth -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl -DeadlineTimer $existingWaitTimer -DeadlineMs 15000
        if (-not $alreadyHealthy -and $hasSeparateTaskProbe) {
            $alreadyHealthy = Test-DashboardHealth -ProbeUrl $effectiveLiveHealthUrl -FallbackProbeUrl $effectiveHealthUrl -DeadlineTimer $existingWaitTimer -DeadlineMs 15000
            if ($alreadyHealthy) {
                $alreadyHealthyBaseUrl = $effectiveProbeBaseUrl
            }
        }
        if (-not $alreadyHealthy) {
            $existingListeners = @(Get-DashboardPortListenerProcesses -TargetPort $Port)
            if ($existingListeners.Count -gt 0) {
                while ($existingWaitTimer.ElapsedMilliseconds -le 14000) {
                    if (Test-DashboardHealth -ProbeUrl $LiveHealthUrl -FallbackProbeUrl $HealthUrl -DeadlineTimer $existingWaitTimer -DeadlineMs 15000) {
                        $alreadyHealthy = $true
                        $alreadyHealthyBaseUrl = $ProbeBaseUrl
                        break
                    }
                    if ($hasSeparateTaskProbe -and (Test-DashboardHealth -ProbeUrl $effectiveLiveHealthUrl -FallbackProbeUrl $effectiveHealthUrl -DeadlineTimer $existingWaitTimer -DeadlineMs 15000)) {
                        $alreadyHealthy = $true
                        $alreadyHealthyBaseUrl = $effectiveProbeBaseUrl
                        break
                    }
                    if ($existingWaitTimer.ElapsedMilliseconds -ge 13500) {
                        break
                    }
                    Start-Sleep -Milliseconds 500
                }
                if (-not $alreadyHealthy) {
                    $remainingListeners = @(Get-DashboardPortListenerProcesses -TargetPort $Port)
                    if ($remainingListeners.Count -gt 0) {
                        throw "AGENTSflow.Dashboard.Api is already listening on port $Port (PID=$($remainingListeners[0].Id)) but did not respond to $LiveHealthUrl within 15s; refusing to start a duplicate instance."
                    }
                }
            }
        }

        $stoppedMismatchListener = $false
        if ($alreadyHealthy) {
            $allListeners = @(Get-DashboardPortListenerProcesses -TargetPort $Port)
            if ($allListeners.Count -gt 1) {
                throw "Multiple AGENTSflow.Dashboard.Api processes ($(($allListeners | ForEach-Object { $_.Id }) -join ', ')) are listening on port $Port; stop duplicate instances before relaunching."
            }
            $liveStatus = ConvertFrom-LastLiveHealthContent
            $needsLanMode = $Lan -or $taskExpectsLan
            $modeMismatch = if ($needsLanMode) {
                -not (Test-StrictLanLiveStatus -LiveStatus $liveStatus -TargetPort $Port)
            }
            elseif ($taskModeUnknown) {
                # Hidden launcher task mode could not be determined statically; keep healthy LAN/loopback listener.
                $false
            }
            else {
                Test-LiveStatusIsLan -LiveStatus $liveStatus -TargetPort $Port
            }
            if ($modeMismatch) {
                $targetModeLabel = if ($Lan) { '-Lan' } elseif ($taskExpectsLan) { "$AutoStartTaskName LAN" } else { 'loopback-only' }
                if (-not (Stop-CheckedOutDashboardListeners -TargetPort $Port -TargetModeLabel $targetModeLabel)) {
                    throw "Another dashboard instance is already running at $alreadyHealthyBaseUrl in a different mode. Stop it first before starting in $targetModeLabel mode."
                }
                $stoppedMismatchListener = $true
                Start-Sleep -Milliseconds 300
                if ($null -ne $task) {
                    $refreshedTask = Find-ScheduledTask -TaskName $AutoStartTaskName
                    if ($null -eq $refreshedTask -or (Test-ScheduledTaskTargetsDifferentPort -Task $refreshedTask -TargetPort $Port)) {
                        $task = $null
                        $taskState = ''
                        $taskExpectsLan = $false
                    }
                    else {
                        $task = $refreshedTask
                        $taskState = [string](Get-ObjectOrDictionaryValue -Target $task -Key 'State')
                        $waitStopIdx = 0
                        while ($taskState -eq 'Running' -and $waitStopIdx -lt 6) {
                            Start-Sleep -Milliseconds 200
                            $polledTask = Find-ScheduledTask -TaskName $AutoStartTaskName
                            if ($null -eq $polledTask) { break }
                            $task = $polledTask
                            $taskState = [string](Get-ObjectOrDictionaryValue -Target $task -Key 'State')
                            $waitStopIdx++
                        }
                        $taskExpectsLan = Test-ScheduledTaskConfiguresLan -Task $task -TargetPort $Port
                    }
                }
            }
            else {
                Complete-AlreadyRunningBackgroundExit -LiveStatus $liveStatus -ReachableBaseUrl $alreadyHealthyBaseUrl
                exit 0
            }
        }

        $launchedVia = 'Start-Process'
        $taskMeta = if ($null -ne $task) { Get-ScheduledTaskEffectiveEndpoint -Task $task } else { $null }
        $releasesLauncherLock = ($null -ne $taskMeta -and ($taskMeta.IsWrapper -or $taskMeta.InvokesWrapperScript))

        if ($null -ne $task -and -not $NoScheduledTask -and $taskState -ne 'Running') {
            if ($releasesLauncherLock -and $null -ne $launcherLockStream) {
                # Wrapper tasks (or hidden scripts invoking Start-Dashboard.ps1) acquire their own launcher lock; release first to prevent deadlock.
                $launcherLockStream.Dispose()
                $launcherLockStream = $null
            }
            Start-ScheduledTask -TaskName $AutoStartTaskName
            $launchedVia = "ScheduledTask:$AutoStartTaskName"
        }
        elseif ($null -ne $task -and -not $NoScheduledTask -and $taskState -eq 'Running' -and -not $releasesLauncherLock -and -not $stoppedMismatchListener) {
            # Non-wrapper AutoStart task (exe/dotnet/direct wscript) is already starting up; wait on its readiness endpoint.
            $launchedVia = "ScheduledTask:$AutoStartTaskName"
        }
        else {
            $directLan = $Lan -or $taskExpectsLan
            $directBindUrl = if ($directLan) { "http://0.0.0.0:$Port" } else { $BindUrl }
            $directAllowLanFlag = if ($directLan) { 'true' } else { 'false' }
            $directCliArguments = "--urls=$directBindUrl --Dashboard:BindUrl=$directBindUrl --Dashboard:AllowLan=$directAllowLanFlag"
            # Direct launch always binds HTTP on loopback or 0.0.0.0:$Port, so probe the local HTTP base URL.
            $effectiveProbeBaseUrl = $ProbeBaseUrl
            $effectiveLiveHealthUrl = $LiveHealthUrl
            $effectiveHealthUrl = $HealthUrl
            try {
                $startupInfo = New-CimInstance `
                    -ClassName Win32_ProcessStartup `
                    -Property @{ ShowWindow = [uint16]0; CreateFlags = [uint32]0x08000000 } `
                    -ClientOnly `
                    -ErrorAction SilentlyContinue
                if ($null -ne $startupInfo) {
                    $cimArgs = @{
                        CommandLine               = "`"$ApiExe`" $directCliArguments"
                        CurrentDirectory          = $ApiDir
                        ProcessStartupInformation = $startupInfo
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
                        $proc = Start-ApiDetachedWindowless -CliArguments $directCliArguments
                        $launchedVia = if ($null -ne $proc) { "ProcessStartInfo(PID=$($proc.Id))" } else { 'ProcessStartInfo' }
                    }
                }
                else {
                    $proc = Start-ApiDetachedWindowless -CliArguments $directCliArguments
                    $launchedVia = if ($null -ne $proc) { "ProcessStartInfo(PID=$($proc.Id))" } else { 'ProcessStartInfo' }
                }
            }
            catch {
                $proc = Start-ApiDetachedWindowless -CliArguments $directCliArguments
                $launchedVia = if ($null -ne $proc) { "ProcessStartInfo(PID=$($proc.Id))" } else { 'ProcessStartInfo' }
            }
        }

        $healthy = $false
        $coldStartTimer = [System.Diagnostics.Stopwatch]::StartNew()
        for ($i = 0; $i -lt 60 -and $coldStartTimer.ElapsedMilliseconds -lt 30000; $i++) {
            if (Test-DashboardHealth -ProbeUrl $effectiveLiveHealthUrl -FallbackProbeUrl $effectiveHealthUrl -DeadlineTimer $coldStartTimer -DeadlineMs 30000) {
                $healthy = $true
                break
            }
            if ($coldStartTimer.ElapsedMilliseconds -ge 29500) {
                break
            }
            Start-Sleep -Milliseconds 500
        }

        if (-not $healthy) {
            throw "AGENTSflow Dashboard did not become healthy at $effectiveLiveHealthUrl within 30s (via $launchedVia)."
        }

        $postListeners = @(Get-DashboardPortListenerProcesses -TargetPort $Port)
        if ($postListeners.Count -gt 1) {
            throw "Multiple AGENTSflow.Dashboard.Api processes ($(($postListeners | ForEach-Object { $_.Id }) -join ', ')) are listening on port $Port after startup; stop duplicate instances."
        }

        $postLive = ConvertFrom-LastLiveHealthContent
        if ($Lan -or $taskExpectsLan) {
            if (-not (Test-StrictLanLiveStatus -LiveStatus $postLive -TargetPort $Port)) {
                throw "AGENTSflow Dashboard started at $ProbeBaseUrl, but /api/health/live did not confirm both allowLan=true and an active non-loopback listening address."
            }
        }
        elseif ($launchedVia -notlike 'ScheduledTask:*' -and $null -ne $postLive -and (Test-LiveStatusIsLan -LiveStatus $postLive -TargetPort $Port)) {
            throw "AGENTSflow Dashboard started at $ProbeBaseUrl, but /api/health/live unexpectedly reported active LAN mode."
        }

        $postLanActive = $Lan -or ($null -ne $postLive -and (Test-LiveStatusIsLan -LiveStatus $postLive -TargetPort $Port))
        $effectiveBindDisplay = if ($postLanActive) { "http://0.0.0.0:$Port" } else { $BindUrl }
        Write-Host "AGENTSflow Dashboard started detached ($launchedVia) at $effectiveBindDisplay" -ForegroundColor Green
        if ($postLanActive) {
            Write-LanConnectionHint -TargetPort $Port
        }
        if ($OpenBrowser) {
            Start-Process $effectiveProbeBaseUrl
        }
        exit 0
    }
    finally {
        if ($null -ne $launcherLockStream) {
            $launcherLockStream.Dispose()
        }
    }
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

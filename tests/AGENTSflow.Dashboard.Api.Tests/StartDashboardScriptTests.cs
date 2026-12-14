using System.Diagnostics;
using Xunit;

namespace AGENTSflow.Dashboard.Api.Tests;

public sealed class StartDashboardScriptTests
{
    [Fact]
    public void StartDashboard_MigratesAndUnregistersLegacyScheduledTaskSafelyAndScopesLegacyProcessStop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fx = new TempDashboardScriptSandbox();
        var pwsh = ResolvePwshPath();
        if (pwsh is null)
        {
            return;
        }

        // Scenario 1: -RegisterAutoStart migrates legacy AiSwarmX-/MOBAdev-Dashboard-AutoStart -> AGENTSflow-Dashboard-AutoStart (treating ObjectNotFound as absent)
        var regResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $tasks = @{
              'AiSwarmX-Dashboard-AutoStart' = @{ TaskName = 'AiSwarmX-Dashboard-AutoStart' }
              'MOBAdev-Dashboard-AutoStart'  = @{ TaskName = 'MOBAdev-Dashboard-AutoStart' }
            }
            $log = New-Object System.Collections.Generic.List[string]
            function Get-ScheduledTask {
              [CmdletBinding()] param([string]$TaskName)
              if ($tasks.ContainsKey($TaskName)) { return $tasks[$TaskName] }
              $err = [System.Management.Automation.ErrorRecord]::new([System.IO.FileNotFoundException]::new('NotFound'), 'CmdletizationQuery_NotFound_TaskName', [System.Management.Automation.ErrorCategory]::ObjectNotFound, $TaskName)
              $PSCmdlet.ThrowTerminatingError($err)
            }
            function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument, [string]$WorkingDirectory) return @{ Execute = $Execute } }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, [string]$User) return @{ AtLogOn = $true } }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $ExecutionTimeLimit, [int]$RestartCount, $RestartInterval) return @{} }
            function Register-ScheduledTask { [CmdletBinding()] param([string]$TaskName, $Action, $Trigger, $Settings, [string]$Description, [switch]$Force) $tasks[$TaskName] = $Action; $log.Add("REG:$TaskName::$($Action.Execute)") }
            function Unregister-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [switch]$Confirm) [void]$tasks.Remove($TaskName); $log.Add("UNREG:$TaskName") }
            & $env:TARGET_SCRIPT -RegisterAutoStart
            Write-Output ($log -join '|')
            Write-Output ('KEYS:' + (($tasks.Keys | Sort-Object) -join ','))
            """);

        Assert.Equal(0, regResult.ExitCode);
        Assert.Contains("REG:AGENTSflow-Dashboard-AutoStart::", regResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("AGENTSflow.Dashboard.Api.exe", regResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("UNREG:AiSwarmX-Dashboard-AutoStart", regResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("UNREG:MOBAdev-Dashboard-AutoStart", regResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("KEYS:AGENTSflow-Dashboard-AutoStart", regResult.StdOut, StringComparison.Ordinal);

        // Scenario 2: -UnregisterAutoStart cleans up BOTH legacy and current tasks
        var unregResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $tasks = @{
              'AGENTSflow-Dashboard-AutoStart' = @{ TaskName = 'AGENTSflow-Dashboard-AutoStart' }
              'AiSwarmX-Dashboard-AutoStart'   = @{ TaskName = 'AiSwarmX-Dashboard-AutoStart' }
              'MOBAdev-Dashboard-AutoStart'    = @{ TaskName = 'MOBAdev-Dashboard-AutoStart' }
            }
            $log = New-Object System.Collections.Generic.List[string]
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($tasks.ContainsKey($TaskName)) { return $tasks[$TaskName] }; return $null }
            function Unregister-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [switch]$Confirm) [void]$tasks.Remove($TaskName); $log.Add("UNREG:$TaskName") }
            & $env:TARGET_SCRIPT -UnregisterAutoStart
            Write-Output ($log -join '|')
            Write-Output ('COUNT:' + $tasks.Count)
            """);

        Assert.Equal(0, unregResult.ExitCode);
        Assert.Contains("UNREG:AGENTSflow-Dashboard-AutoStart", unregResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("UNREG:AiSwarmX-Dashboard-AutoStart", unregResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("UNREG:MOBAdev-Dashboard-AutoStart", unregResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("COUNT:0", unregResult.StdOut, StringComparison.Ordinal);

        // Scenario 3: -Background stops ONLY verified port + exact directory-boundary legacy processes (MobaDev 999 and AiSwarmX 998 stopped; wrong port 101, wrong checkout 102, prefix-sharing MobaDev.Dashboard.Api-backup 103 survive)
        var agentsFlowPredecessorExe = fx.AiSwarmXLegacyExePath;
        var siblingBackupExe = fx.SiblingBackupExePath;
        var bgResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            $$"""
            $tasks = @{ 'MOBAdev-Dashboard-AutoStart' = @{ TaskName = 'MOBAdev-Dashboard-AutoStart' } }
            $log = New-Object System.Collections.Generic.List[string]
            $script:startedNew = $false
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($tasks.ContainsKey($TaskName)) { return $tasks[$TaskName] }; return $null }
            function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument, [string]$WorkingDirectory) return @{ Execute = $Execute } }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, [string]$User) return @{} }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $ExecutionTimeLimit, [int]$RestartCount, $RestartInterval) return @{} }
            function Register-ScheduledTask { [CmdletBinding()] param([string]$TaskName, $Action, $Trigger, $Settings, [string]$Description, [switch]$Force) $tasks[$TaskName] = $Action; $log.Add("REG:$TaskName") }
            function Unregister-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [switch]$Confirm) [void]$tasks.Remove($TaskName); $log.Add("UNREG:$TaskName") }
            function Start-ScheduledTask { param([string]$TaskName) $script:startedNew = $true; $log.Add("START:$TaskName") }
            function Get-Process { param([string]$Name)
              if ($Name -eq 'MobaDev.Dashboard.Api') {
                return @(
                  [pscustomobject]@{ Id = 101; Path = '{{fx.LegacyExePath}}' },
                  [pscustomobject]@{ Id = 102; Path = 'C:\OtherCheckout\src\MobaDev.Dashboard.Api\bin\Release\net10.0\MobaDev.Dashboard.Api.exe' },
                  [pscustomobject]@{ Id = 103; Path = '{{siblingBackupExe}}' },
                  [pscustomobject]@{ Id = 999; Path = '{{fx.LegacyExePath}}' }
                )
              }
              if ($Name -eq 'AiSwarmX.Dashboard.Api') {
                return @([pscustomobject]@{ Id = 998; Path = '{{agentsFlowPredecessorExe}}' })
              }
              return @()
            }
            function Get-NetTCPConnection { param([int]$LocalPort, [string]$State)
              if ($LocalPort -eq 5179) {
                return @([pscustomobject]@{ OwningProcess = 999 }, [pscustomobject]@{ OwningProcess = 998 }, [pscustomobject]@{ OwningProcess = 102 }, [pscustomobject]@{ OwningProcess = 103 })
              }
              return @([pscustomobject]@{ OwningProcess = 101 })
            }
            function Stop-Process { [CmdletBinding()] param([int]$Id, [switch]$Force) $log.Add("STOP:$Id") }
            function Invoke-WebRequest { param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
              if ($script:startedNew) { return [pscustomobject]@{ StatusCode = 200 } }
              throw 'not ready until new task started'
            }
            & $env:TARGET_SCRIPT -Background
            Write-Output ($log -join '|')
            Write-Output ('KEYS:' + (($tasks.Keys | Sort-Object) -join ','))
            """);

        Assert.Equal(0, bgResult.ExitCode);
        Assert.Contains("REG:AGENTSflow-Dashboard-AutoStart", bgResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("UNREG:MOBAdev-Dashboard-AutoStart", bgResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("STOP:999", bgResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("STOP:998", bgResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("STOP:101", bgResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("STOP:102", bgResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("STOP:103", bgResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("START:AGENTSflow-Dashboard-AutoStart", bgResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("KEYS:AGENTSflow-Dashboard-AutoStart", bgResult.StdOut, StringComparison.Ordinal);

        // Scenario 4: Lookup error (access denied on Get-ScheduledTask) propagates loudly without registering colliding tasks
        var lookupDeniedResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $tasks = @{ 'MOBAdev-Dashboard-AutoStart' = @{ TaskName = 'MOBAdev-Dashboard-AutoStart' } }
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) throw [UnauthorizedAccessException]::new('Lookup access denied.') }
            function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument, [string]$WorkingDirectory) return @{ Execute = $Execute } }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, [string]$User) return @{} }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $ExecutionTimeLimit, [int]$RestartCount, $RestartInterval) return @{} }
            function Register-ScheduledTask { [CmdletBinding()] param([string]$TaskName, $Action, $Trigger, $Settings, [string]$Description, [switch]$Force) $tasks[$TaskName] = $Action }
            try {
              & $env:TARGET_SCRIPT -RegisterAutoStart
              Write-Output 'UNEXPECTED_SUCCESS'
            }
            catch {
              Write-Output ('CAUGHT:' + $_.Exception.Message)
            }
            Write-Output ('KEYS:' + (($tasks.Keys | Sort-Object) -join ','))
            """);

        Assert.DoesNotContain("UNEXPECTED_SUCCESS", lookupDeniedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("CAUGHT:Lookup access denied.", lookupDeniedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("KEYS:MOBAdev-Dashboard-AutoStart", lookupDeniedResult.StdOut, StringComparison.Ordinal);

        // Scenario 5: Post-unregister verification failure (task remains present silently) fails loudly and rolls back new task
        var verifyFailResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $tasks = @{ 'MOBAdev-Dashboard-AutoStart' = @{ TaskName = 'MOBAdev-Dashboard-AutoStart' } }
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($tasks.ContainsKey($TaskName)) { return $tasks[$TaskName] }; return $null }
            function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument, [string]$WorkingDirectory) return @{ Execute = $Execute } }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, [string]$User) return @{} }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $ExecutionTimeLimit, [int]$RestartCount, $RestartInterval) return @{} }
            function Register-ScheduledTask { [CmdletBinding()] param([string]$TaskName, $Action, $Trigger, $Settings, [string]$Description, [switch]$Force) $tasks[$TaskName] = $Action }
            function Unregister-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [switch]$Confirm)
              if ($TaskName -eq 'AGENTSflow-Dashboard-AutoStart') { [void]$tasks.Remove($TaskName) }
              # Stubbornly leave MOBAdev-Dashboard-AutoStart present on silent failure
            }
            try {
              & $env:TARGET_SCRIPT -RegisterAutoStart
              Write-Output 'UNEXPECTED_SUCCESS'
            }
            catch {
              Write-Output ('CAUGHT:' + $_.Exception.Message)
            }
            Write-Output ('KEYS:' + (($tasks.Keys | Sort-Object) -join ','))
            """);

        Assert.DoesNotContain("UNEXPECTED_SUCCESS", verifyFailResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("still exists after Unregister-ScheduledTask", verifyFailResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("KEYS:MOBAdev-Dashboard-AutoStart", verifyFailResult.StdOut, StringComparison.Ordinal);

        // Scenario 6: Rollback failure surfaces AggregateException with BOTH legacy removal error and rollback error
        var rollbackFailResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $tasks = @{ 'MOBAdev-Dashboard-AutoStart' = @{ TaskName = 'MOBAdev-Dashboard-AutoStart' } }
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($tasks.ContainsKey($TaskName)) { return $tasks[$TaskName] }; return $null }
            function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument, [string]$WorkingDirectory) return @{ Execute = $Execute } }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, [string]$User) return @{} }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $ExecutionTimeLimit, [int]$RestartCount, $RestartInterval) return @{} }
            function Register-ScheduledTask { [CmdletBinding()] param([string]$TaskName, $Action, $Trigger, $Settings, [string]$Description, [switch]$Force) $tasks[$TaskName] = $Action }
            function Unregister-ScheduledTask { [CmdletBinding()] param([string]$TaskName, [switch]$Confirm) throw [UnauthorizedAccessException]::new("Access denied on $TaskName") }
            try {
              & $env:TARGET_SCRIPT -RegisterAutoStart
              Write-Output 'UNEXPECTED_SUCCESS'
            }
            catch {
              Write-Output ('CAUGHT:' + $_.Exception.Message)
            }
            """);

        Assert.DoesNotContain("UNEXPECTED_SUCCESS", rollbackFailResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("Access denied on MOBAdev-Dashboard-AutoStart", rollbackFailResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("AND failed to roll back 'AGENTSflow-Dashboard-AutoStart'", rollbackFailResult.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void StartDashboard_BackgroundReadinessProbe_ProbesLiveFirstFallsBackOn404AndAllows60Iterations()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fx = new TempDashboardScriptSandbox();
        var pwsh = ResolvePwshPath();
        if (pwsh is null)
        {
            return;
        }

        // Scenario A: Probes /api/health/live first with -TimeoutSec 4 and skips /api/health when live returns 200
        var liveFirstResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $probes = New-Object System.Collections.Generic.List[string]
            $script:started = $false
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($TaskName -eq 'AGENTSflow-Dashboard-AutoStart') { return @{ TaskName = $TaskName } }; return $null }
            function Get-Process { param([string]$Name) return @() }
            function Start-ScheduledTask { param([string]$TaskName) $script:started = $true }
            function Start-Sleep { param([int]$Milliseconds) }
            function Invoke-WebRequest { param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
              $probes.Add("${TimeoutSec}:$Uri")
              if ($script:started -and $Uri.EndsWith('/api/health/live')) {
                return [pscustomobject]@{ StatusCode = 200 }
              }
              throw 'connection refused'
            }
            & $env:TARGET_SCRIPT -Background
            Write-Output ('PROBES:' + ($probes -join '|'))
            """);

        Assert.Equal(0, liveFirstResult.ExitCode);
        Assert.Contains("PROBES:4:http://127.0.0.1:5179/api/health/live|4:http://127.0.0.1:5179/api/health/live", liveFirstResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("http://127.0.0.1:5179/api/health|", liveFirstResult.StdOut + "|", StringComparison.Ordinal);

        // Scenario B: HTTP 404 on /api/health/live (pre-upgrade binary) falls back cleanly to /api/health
        var fallback404Result = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $probes = New-Object System.Collections.Generic.List[string]
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) return $null }
            function Get-Process { param([string]$Name) return @() }
            function Invoke-WebRequest { param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
              $probes.Add("${TimeoutSec}:$Uri")
              if ($Uri.EndsWith('/api/health/live')) {
                $ex = [System.Exception]::new('Response status code does not indicate success: 404 (Not Found).')
                $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = [System.Net.HttpStatusCode]::NotFound })
                throw $ex
              }
              if ($Uri.EndsWith('/api/health')) {
                return [pscustomobject]@{ StatusCode = 200 }
              }
              throw 'unexpected uri'
            }
            & $env:TARGET_SCRIPT -Background
            Write-Output ('PROBES:' + ($probes -join '|'))
            """);

        Assert.Equal(0, fallback404Result.ExitCode);
        Assert.Contains("PROBES:4:http://127.0.0.1:5179/api/health/live|4:http://127.0.0.1:5179/api/health", fallback404Result.StdOut, StringComparison.Ordinal);

        // Scenario C: Slow cold start needing 36 iterations (> old 30 limit, <= new 60 limit) succeeds; 60 failures report 30s timeout
        var slowStartResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $state = @{ Started = $false; Attempts = 0 }
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($TaskName -eq 'AGENTSflow-Dashboard-AutoStart') { return @{ TaskName = $TaskName } }; return $null }
            function Get-Process { param([string]$Name) return @() }
            function Start-ScheduledTask { param([string]$TaskName) $state.Started = $true }
            function Start-Sleep { param([int]$Milliseconds) }
            function Invoke-WebRequest { param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
              if (-not $state.Started) { throw 'not running yet' }
              $state.Attempts = $state.Attempts + 1
              if ($state.Attempts -ge 36) { return [pscustomobject]@{ StatusCode = 200 } }
              throw 'warming up'
            }
            & $env:TARGET_SCRIPT -Background
            Write-Output ('ATTEMPTS:' + $state.Attempts)
            """);

        Assert.Equal(0, slowStartResult.ExitCode);
        Assert.Contains("ATTEMPTS:36", slowStartResult.StdOut, StringComparison.Ordinal);

        var exhaustedResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $state = @{ Started = $false; Attempts = 0 }
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($TaskName -eq 'AGENTSflow-Dashboard-AutoStart') { return @{ TaskName = $TaskName } }; return $null }
            function Get-Process { param([string]$Name) return @() }
            function Start-ScheduledTask { param([string]$TaskName) $state.Started = $true }
            function Start-Sleep { param([int]$Milliseconds) }
            function Invoke-WebRequest { param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
              if ($state.Started) { $state.Attempts = $state.Attempts + 1 }
              throw 'never ready'
            }
            try {
              & $env:TARGET_SCRIPT -Background
              Write-Output 'UNEXPECTED_SUCCESS'
            }
            catch {
              Write-Output ('TIMEOUT_ERR:' + $_.Exception.Message)
            }
            Write-Output ('ATTEMPTS:' + $state.Attempts)
            """);

        Assert.DoesNotContain("UNEXPECTED_SUCCESS", exhaustedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("did not become healthy at http://127.0.0.1:5179/api/health/live within 30s", exhaustedResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("ATTEMPTS:60", exhaustedResult.StdOut, StringComparison.Ordinal);
    }

    private static string? ResolvePwshPath()
    {
        foreach (var candidate in new[] { "pwsh.exe", "pwsh" })
        {
            try
            {
                using var probe = Process.Start(new ProcessStartInfo(candidate, "-NoProfile -Command \"exit 0\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                });
                if (probe is not null && probe.WaitForExit(5000) && probe.ExitCode == 0)
                {
                    return candidate;
                }
            }
            catch
            {
                // Continue probing.
            }
        }

        return null;
    }

    [Fact]
    public void StartDashboard_LanFlag_SetsAllowLanBindsZeroZeroZeroZeroPrintsPhoneUrlAndFirewallHint()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var fx = new TempDashboardScriptSandbox();
        var pwsh = ResolvePwshPath();
        if (pwsh is null)
        {
            return;
        }

        var lanResult = RunMockedScript(
            pwsh,
            fx.ScriptPath,
            """
            $probes = New-Object System.Collections.Generic.List[string]
            $launchArgs = New-Object System.Collections.Generic.List[string]
            function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) if ($TaskName -eq 'AGENTSflow-Dashboard-AutoStart') { return @{ TaskName = $TaskName } }; return $null }
            function Start-ScheduledTask { param([string]$TaskName) throw 'ScheduledTask must not run in -Lan mode' }
            function Get-Process { param([string]$Name) return @() }
            function Start-Sleep { param([int]$Milliseconds) }
            function Get-NetIPConfiguration {
              return @(
                [pscustomobject]@{ InterfaceAlias = 'vEthernet (WSL)'; IPv4DefaultGateway = @{ NextHop = '172.22.80.1' }; IPv4Address = @([pscustomobject]@{ IPAddress = '172.22.80.1' }) },
                [pscustomobject]@{ InterfaceAlias = 'WLAN'; IPv4DefaultGateway = @{ NextHop = '192.168.0.1' }; IPv4Address = @([pscustomobject]@{ IPAddress = '192.168.0.73' }) }
              )
            }
            $registeredTaskArgs = New-Object System.Collections.Generic.List[string]
            function Get-NetFirewallPortFilter { param([string]$Protocol) return @() }
            function New-ScheduledTaskAction { param([string]$Execute, [string]$Argument, [string]$WorkingDirectory) return @{ Execute = $Execute; Argument = $Argument } }
            function New-ScheduledTaskTrigger { param([switch]$AtLogOn, [string]$User) return @{ AtLogOn = $true } }
            function New-ScheduledTaskSettingsSet { param([switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, [switch]$StartWhenAvailable, $ExecutionTimeLimit, [int]$RestartCount, $RestartInterval) return @{} }
            function Register-ScheduledTask { [CmdletBinding()] param([string]$TaskName, $Action, $Trigger, $Settings, [string]$Description, [switch]$Force) $registeredTaskArgs.Add("TASK:$TaskName::$($Action.Argument)") }
            function Invoke-CimMethod {
              param([string]$ClassName, [string]$MethodName, [hashtable]$Arguments)
              $startup = $Arguments['ProcessStartupInformation']
              $flags = if ($null -ne $startup) { "SHOW=$($startup.ShowWindow),FLAGS=$($startup.CreateFlags)" } else { 'NO_STARTUP_INFO' }
              $launchArgs.Add("CMD:$($Arguments.CommandLine)|$flags")
              return [pscustomobject]@{ ReturnValue = 0; ProcessId = 4242 }
            }
            function Invoke-WebRequest {
              param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
              $probes.Add($Uri)
              if ($launchArgs.Count -gt 0 -and $Uri -eq 'http://127.0.0.1:5179/api/health/live') {
                return [pscustomobject]@{ StatusCode = 200; Content = '{"status":"live","allowLan":true,"bindAddress":"http://0.0.0.0:5179","listeningAddresses":["http://0.0.0.0:5179"]}' }
              }
              throw 'not ready'
            }
            & $env:TARGET_SCRIPT -Lan -Background
            & $env:TARGET_SCRIPT -RegisterAutoStart -Lan
            Write-Output ('PROBES:' + ($probes -join ','))
            Write-Output ('LAUNCH:' + ($launchArgs -join ','))
            Write-Output ('AUTOSTART:' + ($registeredTaskArgs -join ','))
            """);

        Assert.Equal(0, lanResult.ExitCode);
        Assert.Contains("PROBES:http://127.0.0.1:5179/api/health/live", lanResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("--urls=http://0.0.0.0:5179 --Dashboard:BindUrl=http://0.0.0.0:5179 --Dashboard:AllowLan=true", lanResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("SHOW=0,FLAGS=134217728", lanResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("Phone URL (same Wi-Fi, read-only): http://192.168.0.73:5179", lanResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("New-NetFirewallRule -DisplayName \"AGENTSflow Dashboard LAN (5179)\" -Direction Inbound -Protocol TCP -LocalPort 5179 -Profile Private -Action Allow", lanResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("AUTOSTART:TASK:AGENTSflow-Dashboard-AutoStart::--urls=http://0.0.0.0:5179 --Dashboard:BindUrl=http://0.0.0.0:5179 --Dashboard:AllowLan=true", lanResult.StdOut, StringComparison.Ordinal);

        // Incomplete /api/health/live payloads in -Lan mode must fail closed
        foreach (var badPayload in new[]
        {
            "{\"status\":\"live\",\"allowLan\":true,\"listeningAddresses\":[]}",
            "{\"status\":\"live\",\"listeningAddresses\":[\"http://0.0.0.0:5179\"]}"
        })
        {
            var badRes = RunMockedScript(
                pwsh,
                fx.ScriptPath,
                $$"""
                $script:launched = $false
                function Get-ScheduledTask { [CmdletBinding()] param([string]$TaskName) return $null }
                function Get-Process { param([string]$Name) return @() }
                function Invoke-CimMethod { param([string]$ClassName, [string]$MethodName, [hashtable]$Arguments) $script:launched = $true; return [pscustomobject]@{ ReturnValue = 0; ProcessId = 4343 } }
                function Invoke-WebRequest {
                  param([string]$Uri, [switch]$UseBasicParsing, [int]$TimeoutSec)
                  if ($script:launched -and $Uri -eq 'http://127.0.0.1:5179/api/health/live') {
                    return [pscustomobject]@{ StatusCode = 200; Content = '{{badPayload}}' }
                  }
                  throw 'not ready'
                }
                try {
                  & $env:TARGET_SCRIPT -Lan -Background
                  Write-Output 'UNEXPECTED_PASS'
                }
                catch {
                  Write-Output ('REJECTED:' + $_.Exception.Message)
                }
                """);

            Assert.DoesNotContain("UNEXPECTED_PASS", badRes.StdOut, StringComparison.Ordinal);
            Assert.Contains("did not confirm both allowLan=true and an active non-loopback listening address", badRes.StdOut, StringComparison.Ordinal);
        }
    }

    private static (int ExitCode, string StdOut) RunMockedScript(string pwsh, string scriptPath, string harnessBody)
    {
        var tempHarness = Path.Combine(Path.GetDirectoryName(scriptPath)!, $"harness-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(tempHarness, harnessBody);
        try
        {
            var psi = new ProcessStartInfo(pwsh)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(tempHarness);
            psi.Environment["TARGET_SCRIPT"] = scriptPath;

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start pwsh.");
            var stdout = proc.StandardOutput.ReadToEnd();
            var stderr = proc.StandardError.ReadToEnd();
            Assert.True(proc.WaitForExit(15_000), $"pwsh timed out: {stderr}");
            return (proc.ExitCode, stdout + "\n" + stderr);
        }
        finally
        {
            File.Delete(tempHarness);
        }
    }

    private sealed class TempDashboardScriptSandbox : IDisposable
    {
        private readonly string _rootPath;
        public string ScriptPath { get; }
        public string LegacyExePath { get; }
        public string SiblingBackupExePath { get; }
        public string AiSwarmXLegacyExePath { get; }

        public TempDashboardScriptSandbox()
        {
            _rootPath = Path.Combine(Path.GetTempPath(), $"agentsflow-script-test-{Guid.NewGuid():N}");
            var repoRoot = FindRepoRoot();
            var dashboardDir = Path.Combine(_rootPath, "dashboard");
            ScriptPath = Path.Combine(dashboardDir, "Start-Dashboard.ps1");
            Directory.CreateDirectory(dashboardDir);
            File.Copy(Path.Combine(repoRoot, "dashboard", "Start-Dashboard.ps1"), ScriptPath, overwrite: true);

            var apiDir = Path.Combine(_rootPath, "src", "AGENTSflow.Dashboard.Api");
            var exeDir = Path.Combine(apiDir, "bin", "Release", "net10.0");
            var webDir = Path.Combine(_rootPath, "src", "AGENTSflow.Dashboard.Web");
            var distDir = Path.Combine(webDir, "dist");
            Directory.CreateDirectory(exeDir);
            Directory.CreateDirectory(distDir);
            File.WriteAllText(Path.Combine(apiDir, "AGENTSflow.Dashboard.Api.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(exeDir, "AGENTSflow.Dashboard.Api.exe"), string.Empty);
            File.WriteAllText(Path.Combine(webDir, "package.json"), "{}");
            File.WriteAllText(Path.Combine(distDir, "index.html"), "<html></html>");
            LegacyExePath = Path.Combine(_rootPath, "src", "MobaDev.Dashboard.Api", "bin", "Release", "net10.0", "MobaDev.Dashboard.Api.exe");
            SiblingBackupExePath = Path.Combine(_rootPath, "src", "MobaDev.Dashboard.Api-backup", "bin", "Release", "net10.0", "MobaDev.Dashboard.Api.exe");
            AiSwarmXLegacyExePath = Path.Combine(dashboardDir, "src", "AiSwarmX.Dashboard.Api", "bin", "Release", "net10.0", "AiSwarmX.Dashboard.Api.exe");
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTSflow.slnx")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate repo root.");
        }

        public void Dispose()
        {
            if (Directory.Exists(_rootPath))
            {
                Directory.Delete(_rootPath, recursive: true);
            }
        }
    }
}

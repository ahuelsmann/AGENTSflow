<#
.SYNOPSIS
    Lossless Git worktree and local branch hygiene for MOBAflow and AGENTSflow (zero LLM tokens).
.DESCRIPTION
    Safely removes only clean worktrees and local branches whose EXACT current commit SHA is proven to be
    integrated into origin/main (or github/main) via Git ancestry or patch-equivalence (git cherry).
    Branch names, PR numbers and merged-PR metadata are never accepted as proof. Dirty worktrees, unmerged
    work, standing 'claude/review-from-start', 'main', and branches backing open PRs are always preserved.
    Never deletes remote GitHub branches.
#>
[CmdletBinding()]
param(
    [string]$MobaFlowPath = "C:\Repo\ahuelsmann\MOBAflow",
    [string]$AgentsFlowPath = (Split-Path -Parent $PSScriptRoot),
    [switch]$DryRun,
    [switch]$Json
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Continue"

function Test-GitHubReachable {
    try {
        $resolved = Resolve-DnsName github.com -ErrorAction SilentlyContinue
        return ($null -ne $resolved)
    }
    catch {
        return $false
    }
}

function Invoke-GitSafe {
    param(
        [string]$RepoPath,
        [string[]]$GitArgs
    )
    $output = & git -C $RepoPath @GitArgs 2>&1
    $exitCode = $LASTEXITCODE
    return [pscustomobject]@{
        ExitCode = $exitCode
        Lines    = @($output | ForEach-Object { "$_".TrimEnd() } | Where-Object { $_ -ne $null })
    }
}

function Parse-WorktreePorcelain {
    param([string[]]$Lines)
    $items = [System.Collections.Generic.List[object]]::new()
    $currentPath = $null
    $currentHead = ""
    $currentBranch = "(detached)"

    foreach ($rawLine in $Lines) {
        $line = "$rawLine".Trim()
        if ([string]::IsNullOrWhiteSpace($line)) {
            if ($null -ne $currentPath) {
                $items.Add([pscustomobject]@{
                    Path   = $currentPath
                    Head   = $currentHead
                    Branch = $currentBranch
                })
                $currentPath = $null
                $currentHead = ""
                $currentBranch = "(detached)"
            }
            continue
        }

        if ($line.StartsWith("worktree ", [System.StringComparison]::Ordinal)) {
            $currentPath = $line.Substring("worktree ".Length).Trim()
        }
        elseif ($line.StartsWith("HEAD ", [System.StringComparison]::Ordinal)) {
            $currentHead = $line.Substring("HEAD ".Length).Trim()
        }
        elseif ($line.StartsWith("branch ", [System.StringComparison]::Ordinal)) {
            $ref = $line.Substring("branch ".Length).Trim()
            $currentBranch = if ($ref.StartsWith("refs/heads/", [System.StringComparison]::Ordinal)) {
                $ref.Substring("refs/heads/".Length)
            }
            else {
                $ref
            }
        }
        elseif ($line -eq "detached") {
            $currentBranch = "(detached)"
        }
    }

    if ($null -ne $currentPath) {
        $items.Add([pscustomobject]@{
            Path   = $currentPath
            Head   = $currentHead
            Branch = $currentBranch
        })
    }

    return $items
}

function Get-RepoOpenPrBranches {
    param([string]$RepoSlug)
    # Open PR head branches are only used to PROTECT refs; merged-PR metadata is never used as deletion proof.
    $openBranches = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)

    try {
        $openRaw = & gh pr list --repo $RepoSlug --state open --limit 50 --json number,headRefName 2>$null
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($openRaw)) {
            $openList = $openRaw | ConvertFrom-Json
            foreach ($pr in @($openList)) {
                if ($pr.headRefName) { [void]$openBranches.Add("$($pr.headRefName)") }
            }
        }
    }
    catch { }

    return , $openBranches
}

function Test-FullCommitSha {
    param([string]$Value)
    return (-not [string]::IsNullOrWhiteSpace($Value)) -and ($Value -cmatch '^(?:[0-9a-f]{40}|[0-9a-f]{64})$')
}

function Resolve-RemoteMainRef {
    param([string]$RepoPath)
    # Pin the integration target once per run so every proof compares against the same immutable commit.
    foreach ($candidate in @("origin/main", "github/main")) {
        $res = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("rev-parse", "--verify", "--quiet", "refs/remotes/$candidate^{commit}")
        $sha = "$($res.Lines | Select-Object -First 1)".Trim()
        if ($res.ExitCode -eq 0 -and (Test-FullCommitSha $sha)) {
            return [pscustomobject]@{ Name = $candidate; Sha = $sha }
        }
    }
    return $null
}

function Test-CommitIntegratedIntoMain {
    <#
        Lossless proof that the EXACT commit SHA is integrated into the pinned remote main commit:
          1. ancestry: git merge-base --is-ancestor <sha> <main>   (exit 0 = ancestor, 1 = not, other = error)
          2. patch-equivalence: git cherry <main> <sha> lists only '-' commits (zero '+' lines)
        Branch names, PR numbers and merged-PR metadata are never accepted as proof. Any git error fails closed.
    #>
    param(
        [string]$RepoPath,
        [string]$CommitSha,
        $RemoteMain
    )

    if ($null -eq $RemoteMain) {
        return [pscustomobject]@{ Integrated = $false; Reason = "no-remote-main-ref" }
    }
    if (-not (Test-FullCommitSha $CommitSha)) {
        return [pscustomobject]@{ Integrated = $false; Reason = "invalid-commit-sha" }
    }

    $ancestry = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("merge-base", "--is-ancestor", $CommitSha, $RemoteMain.Sha)
    if ($ancestry.ExitCode -eq 0) {
        return [pscustomobject]@{ Integrated = $true; Reason = "ancestor-of-$($RemoteMain.Name)" }
    }
    if ($ancestry.ExitCode -ne 1) {
        return [pscustomobject]@{ Integrated = $false; Reason = "ancestry-check-failed" }
    }

    $cherry = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("cherry", $RemoteMain.Sha, $CommitSha)
    if ($cherry.ExitCode -ne 0) {
        return [pscustomobject]@{ Integrated = $false; Reason = "cherry-check-failed" }
    }

    $cherryLines = @($cherry.Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $unexpected = @($cherryLines | Where-Object { $_ -cnotmatch '^[+-] (?:[0-9a-f]{40}|[0-9a-f]{64})$' })
    $unmerged = @($cherryLines | Where-Object { $_.StartsWith("+", [System.StringComparison]::Ordinal) })
    if ($cherryLines.Count -gt 0 -and $unexpected.Count -eq 0 -and $unmerged.Count -eq 0) {
        return [pscustomobject]@{ Integrated = $true; Reason = "patch-equivalent-to-$($RemoteMain.Name)" }
    }

    return [pscustomobject]@{ Integrated = $false; Reason = "unmerged-commits-differ-from-main" }
}

function Get-CurrentRefSha {
    param([string]$RepoPath, [string]$Ref)
    $res = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("rev-parse", "--verify", "--quiet", "$Ref^{commit}")
    $sha = "$($res.Lines | Select-Object -First 1)".Trim()
    if ($res.ExitCode -eq 0 -and (Test-FullCommitSha $sha)) {
        return $sha
    }
    return $null
}

function Get-CheckedOutBranches {
    param([string]$RepoPath)
    $checkedOut = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $wtList = Parse-WorktreePorcelain -Lines (Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("worktree", "list", "--porcelain")).Lines
    foreach ($w in $wtList) {
        if ($w.Branch -and $w.Branch -ne "(detached)") {
            [void]$checkedOut.Add($w.Branch)
        }
    }

    $headBranchRes = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("rev-parse", "--abbrev-ref", "HEAD")
    $headBranch = ($headBranchRes.Lines | Select-Object -First 1)
    if ($headBranch -and $headBranch -ne "HEAD") {
        [void]$checkedOut.Add($headBranch)
    }
    return , $checkedOut
}

$githubOnline = Test-GitHubReachable
$syncNotes = [System.Collections.Generic.List[string]]::new()

if (-not $DryRun) {
    foreach ($repo in @($MobaFlowPath, $AgentsFlowPath)) {
        if (Test-Path $repo) {
            if ($githubOnline) {
                $fetchRes = Invoke-GitSafe -RepoPath $repo -GitArgs @("fetch", "-4", "origin", "--prune")
                if ($fetchRes.ExitCode -eq 0) {
                    $syncNotes.Add("Fetched & pruned origin in $repo")
                }
            }
            $null = Invoke-GitSafe -RepoPath $repo -GitArgs @("worktree", "prune")
        }
    }
}

$flowOpenBranches = if ($githubOnline) {
    Get-RepoOpenPrBranches -RepoSlug "ahuelsmann/MOBAflow"
}
else {
    [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
}

$devOpenBranches = if ($githubOnline) {
    Get-RepoOpenPrBranches -RepoSlug "ahuelsmann/AGENTSflow"
}
else {
    [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
}

# 1. Lossless Worktree Prune (MOBAflow)
$removedWorktrees = [System.Collections.Generic.List[object]]::new()
$preservedDirty = [System.Collections.Generic.List[object]]::new()
$preservedUnmerged = [System.Collections.Generic.List[object]]::new()
$preservedActive = [System.Collections.Generic.List[object]]::new()

if (Test-Path $MobaFlowPath) {
    $normFlowRoot = ($MobaFlowPath -replace '\\', '/').TrimEnd('/')
    $flowRemoteMain = Resolve-RemoteMainRef -RepoPath $MobaFlowPath
    $wtPorcelain = Invoke-GitSafe -RepoPath $MobaFlowPath -GitArgs @("worktree", "list", "--porcelain")
    $worktrees = Parse-WorktreePorcelain -Lines $wtPorcelain.Lines

    foreach ($wt in $worktrees) {
        $normPath = ($wt.Path -replace '\\', '/').TrimEnd('/')
        if ($normPath -ieq $normFlowRoot -or
            $wt.Branch -ieq "main" -or
            $wt.Branch -ieq "claude/review-from-start" -or
            $flowOpenBranches.Contains($wt.Branch)) {
            $preservedActive.Add([pscustomobject]@{ Path = $wt.Path; Branch = $wt.Branch; Reason = "standing-or-open-pr" })
            continue
        }

        if (-not (Test-Path $wt.Path)) {
            $preservedUnmerged.Add([pscustomobject]@{ Path = $wt.Path; Branch = $wt.Branch; Reason = "missing-on-disk" })
            continue
        }

        # Hard Dirty Guard
        $statusRes = Invoke-GitSafe -RepoPath $wt.Path -GitArgs @("status", "--porcelain")
        $nonEmptyStatus = @($statusRes.Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($statusRes.ExitCode -ne 0 -or $nonEmptyStatus.Count -gt 0) {
            $preservedDirty.Add([pscustomobject]@{
                Path       = $wt.Path
                Branch     = $wt.Branch
                DirtyCount = $nonEmptyStatus.Count
            })
            continue
        }

        # Hard SHA-verified integration proof (clean worktrees only): the exact worktree HEAD commit must be
        # an ancestor of, or patch-equivalent to, the pinned remote main commit.
        $verifiedSha = "$($wt.Head)".Trim()
        $proof = Test-CommitIntegratedIntoMain -RepoPath $MobaFlowPath -CommitSha $verifiedSha -RemoteMain $flowRemoteMain
        if (-not $proof.Integrated) {
            $preservedUnmerged.Add([pscustomobject]@{
                Path   = $wt.Path
                Branch = $wt.Branch
                Reason = $proof.Reason
            })
            continue
        }

        $removedOk = $true
        if (-not $DryRun) {
            # Re-verify right before removal: HEAD must still be the verified SHA and the tree still clean.
            $headNow = Get-CurrentRefSha -RepoPath $wt.Path -Ref "HEAD"
            $statusNow = Invoke-GitSafe -RepoPath $wt.Path -GitArgs @("status", "--porcelain")
            $dirtyNow = @($statusNow.Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            if ($headNow -cne $verifiedSha -or $statusNow.ExitCode -ne 0 -or $dirtyNow.Count -gt 0) {
                $removedOk = $false
                $preservedUnmerged.Add([pscustomobject]@{
                    Path   = $wt.Path
                    Branch = $wt.Branch
                    Reason = "changed-since-verification"
                })
            }
            else {
                # No --force: git itself refuses to remove a worktree with modified or untracked files.
                $rmRes = Invoke-GitSafe -RepoPath $MobaFlowPath -GitArgs @("worktree", "remove", $wt.Path)
                if ($rmRes.ExitCode -ne 0) {
                    $removedOk = $false
                    $preservedUnmerged.Add([pscustomobject]@{
                        Path   = $wt.Path
                        Branch = $wt.Branch
                        Reason = "worktree-remove-failed: $($rmRes.Lines -join ' ')"
                    })
                }
            }
        }

        if ($removedOk) {
            $removedWorktrees.Add([pscustomobject]@{
                Path   = $wt.Path
                Branch = $wt.Branch
                Head   = if ($verifiedSha.Length -gt 8) { $verifiedSha.Substring(0, 8) } else { $verifiedSha }
                Reason = $proof.Reason
                DryRun = [bool]$DryRun
            })
        }
    }
}

# 2. Lossless Local Branch Prune (MOBAflow & AGENTSflow)
function Prune-LocalBranches {
    param(
        [string]$RepoPath,
        [string]$RepoLabel,
        $OpenPrBranches
    )

    $deleted = [System.Collections.Generic.List[object]]::new()
    $kept = [System.Collections.Generic.List[object]]::new()

    if (-not (Test-Path $RepoPath)) {
        return [pscustomobject]@{ Deleted = $deleted; Kept = $kept }
    }

    $remoteMain = Resolve-RemoteMainRef -RepoPath $RepoPath
    $checkedOut = Get-CheckedOutBranches -RepoPath $RepoPath

    $refsRes = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("for-each-ref", "--format=%(refname:short)|%(objectname)", "refs/heads")
    if ($refsRes.ExitCode -ne 0) {
        return [pscustomobject]@{ Deleted = $deleted; Kept = $kept }
    }

    foreach ($rawLine in $refsRes.Lines) {
        if ([string]::IsNullOrWhiteSpace($rawLine)) { continue }
        $parts = $rawLine.Split('|', 2)
        $branchName = $parts[0].Trim()
        $verifiedSha = if ($parts.Length -gt 1) { $parts[1].Trim() } else { "" }
        if ([string]::IsNullOrWhiteSpace($branchName)) { continue }

        if ($branchName -ieq "main" -or
            $branchName -ieq "claude/review-from-start" -or
            ($null -ne $OpenPrBranches -and $OpenPrBranches.Contains($branchName)) -or
            $checkedOut.Contains($branchName)) {
            $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "protected-or-checked-out" })
            continue
        }

        $proof = Test-CommitIntegratedIntoMain -RepoPath $RepoPath -CommitSha $verifiedSha -RemoteMain $remoteMain
        if (-not $proof.Integrated) {
            $reasonLabel = if ($proof.Reason -eq "unmerged-commits-differ-from-main") { "unmerged-local-branch" } else { $proof.Reason }
            $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = $reasonLabel })
            continue
        }

        if (-not $DryRun) {
            # Re-verify right before deletion: the branch must still resolve to the exact verified SHA and must not
            # have been checked out by a concurrent worktree in the meantime.
            $currentSha = Get-CurrentRefSha -RepoPath $RepoPath -Ref "refs/heads/$branchName"
            if ($currentSha -cne $verifiedSha) {
                $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "ref-moved-since-verification" })
                continue
            }
            if ((Get-CheckedOutBranches -RepoPath $RepoPath).Contains($branchName)) {
                $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "protected-or-checked-out" })
                continue
            }

            # Atomic compare-and-delete (instead of 'git branch -D', which does not compare the old value): git
            # refuses with a non-zero exit if refs/heads/<branch> no longer equals the verified SHA, so a commit
            # landing between the re-verification above and the delete can never be lost.
            $delRes = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("update-ref", "-d", "refs/heads/$branchName", $verifiedSha)
            if ($delRes.ExitCode -ne 0) {
                $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "delete-failed: $($delRes.Lines -join ' ')" })
                continue
            }

            # Mirror 'git branch -D' housekeeping: drop the stale branch.<name>.* config (an absent section is fine).
            $null = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("config", "--remove-section", "branch.$branchName")
        }
        $deleted.Add([pscustomobject]@{
            Repository = $RepoLabel
            Branch     = $branchName
            Head       = $verifiedSha.Substring(0, 8)
            Reason     = $proof.Reason
            DryRun     = [bool]$DryRun
        })
    }

    return [pscustomobject]@{ Deleted = $deleted; Kept = $kept }
}

$flowBranchResult = Prune-LocalBranches -RepoPath $MobaFlowPath -RepoLabel "MOBAflow" -OpenPrBranches $flowOpenBranches
$devBranchResult = Prune-LocalBranches -RepoPath $AgentsFlowPath -RepoLabel "AGENTSflow" -OpenPrBranches $devOpenBranches

$allDeletedBranches = @($flowBranchResult.Deleted) + @($devBranchResult.Deleted)
$allKeptBranches = @($flowBranchResult.Kept) + @($devBranchResult.Kept)

$summary = [pscustomobject]@{
    GeneratedAtUtc         = [DateTimeOffset]::UtcNow.ToString("O")
    DryRun                 = [bool]$DryRun
    GitHubReachable        = [bool]$githubOnline
    SyncNotes              = @($syncNotes)
    RemovedWorktreesCount  = $removedWorktrees.Count
    RemovedWorktrees       = @($removedWorktrees)
    PreservedDirtyCount    = $preservedDirty.Count
    PreservedDirty         = @($preservedDirty)
    PreservedUnmergedCount = $preservedUnmerged.Count
    PreservedUnmerged      = @($preservedUnmerged)
    PreservedActiveCount   = $preservedActive.Count
    DeletedBranchesCount   = $allDeletedBranches.Count
    DeletedBranches        = @($allDeletedBranches)
    KeptBranchesCount      = $allKeptBranches.Count
    KeptBranches           = @($allKeptBranches)
}

if ($Json) {
    $summary | ConvertTo-Json -Depth 6
}
else {
    $modeLabel = if ($DryRun) { "DRY-RUN" } else { "EXECUTED" }
    Write-Host "=== MOBAi Repo Hygiene ($modeLabel) ==="
    Write-Host "Worktrees removed : $($summary.RemovedWorktreesCount) | Preserved dirty: $($summary.PreservedDirtyCount) | Preserved unmerged: $($summary.PreservedUnmergedCount) | Active/main: $($summary.PreservedActiveCount)"
    Write-Host "Local branches del: $($summary.DeletedBranchesCount) | Preserved branches: $($summary.KeptBranchesCount)"
    if ($summary.PreservedDirtyCount -gt 0) {
        Write-Host "`nPreserved Dirty Worktrees (untouched):"
        $summary.PreservedDirty | ForEach-Object { Write-Host "  [DIRTY=$($_.DirtyCount)] $($_.Path) ($($_.Branch))" }
    }
    if ($summary.RemovedWorktreesCount -gt 0) {
        Write-Host "`nWorktrees ($(if ($DryRun) { 'would remove' } else { 'removed' })):"
        $summary.RemovedWorktrees | ForEach-Object { Write-Host "  [$($_.Reason)] $($_.Path) ($($_.Branch))" }
    }
    if ($summary.DeletedBranchesCount -gt 0) {
        Write-Host "`nLocal branches ($(if ($DryRun) { 'would delete' } else { 'deleted' })):"
        $summary.DeletedBranches | ForEach-Object { Write-Host "  [$($_.Repository)] $($_.Branch) ($($_.Reason))" }
    }
}

<#
.SYNOPSIS
    Lossless Git worktree and local branch hygiene for configured swarm workspaces and AGENTSflow (zero LLM tokens).
.DESCRIPTION
    Safely removes only clean worktrees and local branches whose EXACT current commit SHA is a Git ancestor of
    origin/main (or github/main). Patch-equivalence (git cherry) is never accepted: it ignores merge commits and
    whitespace, so it cannot prove that local conflict resolutions were integrated. Branch names, PR numbers and
    merged-PR metadata are never accepted as proof. Dirty or detached worktrees, unmerged work, standing
    'claude/review-from-start', 'main', and branches backing open PRs are always preserved. Local branches are
    deleted only with 'git branch -d' (never -D). Never deletes remote GitHub branches.
    Fresh worktrees (HEAD equals the remote main tip and the branch has no commits of its own yet) and worktrees
    active within -WorktreeGraceHours (default 6) are always preserved, because a just-created worktree trivially
    passes the integration proof. SwarmBus locks/sessions are not consulted (this script has no bus access).
#>
[CmdletBinding()]
param(
    [string]$MobaFlowPath = "",
    [string]$AgentsFlowPath = (Split-Path -Parent $PSScriptRoot),
    [switch]$DryRun,
    [switch]$Json,
    # Worktrees whose directory, index or gitdir HEAD/logs changed within this many hours are never pruned
    # (agents that just created or touched a worktree). 0 disables the grace period (tests only).
    [ValidateRange(0, 8760)]
    [double]$WorktreeGraceHours = 6
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Continue"

function Resolve-InferredReposRoot {
    param([string]$BaseRepoPath)
    if (-not [string]::IsNullOrWhiteSpace($env:SWARM_REPOS_ROOT)) {
        return $env:SWARM_REPOS_ROOT.TrimEnd('\', '/')
    }
    if ([string]::IsNullOrWhiteSpace($BaseRepoPath)) {
        return ""
    }
    $normalized = ($BaseRepoPath -replace '/', '\').TrimEnd('\')
    if ($normalized -imatch '^(?<primary>.+)\\artifacts\\worktrees\\[^\\]+$') {
        return (Split-Path -Parent $Matches['primary'])
    }
    return (Split-Path -Parent $normalized)
}

function Resolve-SwarmConfigObject {
    param([string]$BaseRepoPath)
    $candidates = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($env:AGENTSFLOW_SWARM_CONFIG)) {
        $candidates.Add($env:AGENTSFLOW_SWARM_CONFIG.Trim())
    }
    if (-not [string]::IsNullOrWhiteSpace($BaseRepoPath)) {
        $candidates.Add((Join-Path $BaseRepoPath "swarm.config.json"))
        $candidates.Add((Join-Path $BaseRepoPath "presets\mobaflow.swarm.json"))
    }
    foreach ($candidate in $candidates) {
        if (-not [string]::IsNullOrWhiteSpace($candidate) -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            try {
                return (Get-Content -LiteralPath $candidate -Raw -Encoding utf8 | ConvertFrom-Json)
            }
            catch {
                return $null
            }
        }
    }
    return $null
}

function Expand-WorkspaceRepoPath {
    param([string]$RawRepoPath, [string]$ReposRoot)
    if ([string]::IsNullOrWhiteSpace($RawRepoPath)) {
        return ""
    }
    $expanded = $RawRepoPath
    if (-not [string]::IsNullOrWhiteSpace($ReposRoot)) {
        $expanded = $expanded -ireplace '\$\{SWARM_REPOS_ROOT\}', $ReposRoot
    }
    if ($expanded -match '\$\{') {
        return ""
    }
    return ($expanded -replace '/', [System.IO.Path]::DirectorySeparatorChar).TrimEnd('\', '/')
}

function Resolve-GitHubSlugFromRemote {
    param([string]$RepoPath)
    if ([string]::IsNullOrWhiteSpace($RepoPath) -or -not (Test-Path -LiteralPath $RepoPath -PathType Container)) {
        return ""
    }
    try {
        $remoteUrl = (& git --no-optional-locks -C $RepoPath remote get-url origin 2>$null | Select-Object -First 1)
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($remoteUrl)) {
            $trimmed = "$remoteUrl".Trim()
            if ($trimmed -match 'github\.com[:/](?<slug>[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+?)(?:\.git)?/?$') {
                return $Matches['slug']
            }
        }
    }
    catch { }
    return ""
}

$swarmConfig = Resolve-SwarmConfigObject -BaseRepoPath $AgentsFlowPath
$inferredReposRoot = Resolve-InferredReposRoot -BaseRepoPath $AgentsFlowPath
$primaryRepoSlug = ""
$agentsFlowRepoSlug = ""
$primaryRepoLabel = ""

if ($null -ne $swarmConfig -and $swarmConfig.PSObject.Properties["workspaces"] -and $null -ne $swarmConfig.workspaces) {
    $workspaces = @($swarmConfig.workspaces)
    $defaultWsId = if ($swarmConfig.PSObject.Properties["defaultWorkspaceId"] -and $swarmConfig.defaultWorkspaceId) { "$($swarmConfig.defaultWorkspaceId)" } else { "" }
    $defaultWs = $workspaces | Where-Object { $_.id -ieq $defaultWsId } | Select-Object -First 1
    if ($null -eq $defaultWs -and $workspaces.Count -gt 0) {
        $defaultWs = $workspaces[0]
    }

    if ([string]::IsNullOrWhiteSpace($MobaFlowPath) -and $null -ne $defaultWs -and $defaultWs.PSObject.Properties["repoPath"]) {
        $MobaFlowPath = Expand-WorkspaceRepoPath -RawRepoPath "$($defaultWs.repoPath)" -ReposRoot $inferredReposRoot
    }

    $matchedPrimaryWs = $null
    if (-not [string]::IsNullOrWhiteSpace($MobaFlowPath)) {
        $normTarget = ($MobaFlowPath -replace '/', '\').TrimEnd('\')
        $targetLeaf = Split-Path -Leaf $normTarget
        foreach ($ws in $workspaces) {
            $wsExpanded = if ($ws.PSObject.Properties["repoPath"]) { Expand-WorkspaceRepoPath -RawRepoPath "$($ws.repoPath)" -ReposRoot $inferredReposRoot } else { "" }
            $wsLeaf = if ($wsExpanded) { Split-Path -Leaf $wsExpanded } else { "" }
            if (($wsExpanded -and $wsExpanded -ieq $normTarget) -or ($wsLeaf -and $wsLeaf -ieq $targetLeaf)) {
                $matchedPrimaryWs = $ws
                break
            }
        }
    }
    elseif ($null -ne $defaultWs) {
        $matchedPrimaryWs = $defaultWs
    }

    if ($null -ne $matchedPrimaryWs) {
        if ($matchedPrimaryWs.PSObject.Properties["githubRepository"] -and $matchedPrimaryWs.githubRepository) {
            $primaryRepoSlug = "$($matchedPrimaryWs.githubRepository)".Trim()
        }
        if ($matchedPrimaryWs.PSObject.Properties["displayName"] -and $matchedPrimaryWs.displayName) {
            $primaryRepoLabel = "$($matchedPrimaryWs.displayName)".Trim()
        }
    }

    $agentsFlowWs = $workspaces | Where-Object { $_.id -in @("agentsflow", "mobadev", "aiswarmx") } | Select-Object -First 1
    if ($null -ne $agentsFlowWs -and $agentsFlowWs.PSObject.Properties["githubRepository"] -and $agentsFlowWs.githubRepository) {
        $agentsFlowRepoSlug = "$($agentsFlowWs.githubRepository)".Trim()
    }
}

if ([string]::IsNullOrWhiteSpace($primaryRepoLabel)) {
    $primaryRepoLabel = if (-not [string]::IsNullOrWhiteSpace($MobaFlowPath)) {
        Split-Path -Leaf ($MobaFlowPath.TrimEnd('\', '/'))
    }
    else {
        "Workspace"
    }
}

if ([string]::IsNullOrWhiteSpace($primaryRepoSlug) -and -not [string]::IsNullOrWhiteSpace($MobaFlowPath)) {
    $primaryRepoSlug = Resolve-GitHubSlugFromRemote -RepoPath $MobaFlowPath
}
if ([string]::IsNullOrWhiteSpace($agentsFlowRepoSlug) -and -not [string]::IsNullOrWhiteSpace($AgentsFlowPath)) {
    $agentsFlowRepoSlug = Resolve-GitHubSlugFromRemote -RepoPath $AgentsFlowPath
}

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

function Invoke-GitReadOnly {
    param(
        [string]$RepoPath,
        [string[]]$GitArgs
    )
    $output = & git --no-optional-locks -C $RepoPath @GitArgs 2>&1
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
        $res = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("rev-parse", "--verify", "--quiet", "refs/remotes/$candidate^{commit}")
        $sha = "$($res.Lines | Select-Object -First 1)".Trim()
        if ($res.ExitCode -eq 0 -and (Test-FullCommitSha $sha)) {
            return [pscustomobject]@{ Name = $candidate; Sha = $sha }
        }
    }
    return $null
}

function Test-CommitIntegratedIntoMain {
    <#
        Lossless proof that the EXACT commit SHA is integrated into the pinned remote main commit, by strict
        ancestry only: git merge-base --is-ancestor <sha> <main> (exit 0 = ancestor, 1 = not, other = error).
        Patch-equivalence (git cherry) is deliberately NOT accepted: it skips merge commits and ignores whitespace,
        so a branch carrying a local merge/conflict resolution could be misreported as integrated.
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

    $ancestry = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("merge-base", "--is-ancestor", $CommitSha, $RemoteMain.Sha)
    if ($ancestry.ExitCode -eq 0) {
        return [pscustomobject]@{ Integrated = $true; Reason = "ancestor-of-$($RemoteMain.Name)" }
    }
    if ($ancestry.ExitCode -eq 1) {
        return [pscustomobject]@{ Integrated = $false; Reason = "unmerged-commits-differ-from-main" }
    }

    return [pscustomobject]@{ Integrated = $false; Reason = "ancestry-check-failed" }
}

function Test-IsAncestor {
    <# Returns $true only when git merge-base --is-ancestor exits 0; any other exit code (incl. errors) is $false. #>
    param([string]$RepoPath, [string]$CommitSha, [string]$TargetSha)
    if (-not (Test-FullCommitSha $CommitSha) -or -not (Test-FullCommitSha $TargetSha)) {
        return $false
    }
    $res = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("merge-base", "--is-ancestor", $CommitSha, $TargetSha)
    return ($res.ExitCode -eq 0)
}

function Get-CurrentRefSha {
    param([string]$RepoPath, [string]$Ref)
    $res = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("rev-parse", "--verify", "--quiet", "$Ref^{commit}")
    $sha = "$($res.Lines | Select-Object -First 1)".Trim()
    if ($res.ExitCode -eq 0 -and (Test-FullCommitSha $sha)) {
        return $sha
    }
    return $null
}

function Get-CheckedOutBranches {
    param([string]$RepoPath)
    $checkedOut = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $wtList = Parse-WorktreePorcelain -Lines (Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("worktree", "list", "--porcelain")).Lines
    foreach ($w in $wtList) {
        if ($w.Branch -and $w.Branch -ne "(detached)") {
            [void]$checkedOut.Add($w.Branch)
        }
    }

    $headBranchRes = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("rev-parse", "--abbrev-ref", "HEAD")
    $headBranch = ($headBranchRes.Lines | Select-Object -First 1)
    if ($headBranch -and $headBranch -ne "HEAD") {
        [void]$checkedOut.Add($headBranch)
    }
    return , $checkedOut
}

function Get-WorktreeLastActivityUtc {
    <# Newest write time of the worktree directory, its gitdir index, HEAD and logs/HEAD (missing items ignored). #>
    param([string]$WorktreePath)
    $candidates = [System.Collections.Generic.List[string]]::new()
    $candidates.Add($WorktreePath)
    $gitDirRes = Invoke-GitReadOnly -RepoPath $WorktreePath -GitArgs @("rev-parse", "--absolute-git-dir")
    $gitDir = "$($gitDirRes.Lines | Select-Object -First 1)".Trim()
    if ($gitDirRes.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($gitDir)) {
        foreach ($rel in @("index", "HEAD", "logs", "logs/HEAD")) {
            $candidates.Add((Join-Path $gitDir $rel))
        }
    }
    $newest = $null
    foreach ($c in $candidates) {
        if (Test-Path -LiteralPath $c) {
            $t = (Get-Item -LiteralPath $c -Force).LastWriteTimeUtc
            if ($null -eq $newest -or $t -gt $newest) { $newest = $t }
        }
    }
    return $newest
}

function Test-BranchHasOwnCommits {
    <# Conservative on reflog evidence: only a reflog consisting solely of 'branch: Created from' entries proves no own commits; a missing or empty reflog counts as 'has own commits', so such a worktree is protected only by the grace period (the dirty guard and SHA proof still apply). #>
    param([string]$RepoPath, [string]$Branch)
    $res = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("reflog", "show", "--format=%gs", "refs/heads/$Branch", "--")
    if ($res.ExitCode -ne 0) { return $true }
    $entries = @($res.Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($entries.Count -eq 0) { return $true }
    foreach ($e in $entries) {
        if ("$e".Trim() -notmatch '^branch: Created from ') { return $true }
    }
    return $false
}

$githubOnline = Test-GitHubReachable
$syncNotes = [System.Collections.Generic.List[string]]::new()

$sameRepoTarget = (-not [string]::IsNullOrWhiteSpace($MobaFlowPath)) -and
    (-not [string]::IsNullOrWhiteSpace($AgentsFlowPath)) -and
    (($MobaFlowPath -replace '/', '\').TrimEnd('\') -ieq ($AgentsFlowPath -replace '/', '\').TrimEnd('\'))

if (-not $DryRun) {
    $reposToFetch = [System.Collections.Generic.List[string]]::new()
    if (-not [string]::IsNullOrWhiteSpace($MobaFlowPath)) {
        $reposToFetch.Add($MobaFlowPath)
    }
    if (-not $sameRepoTarget -and -not [string]::IsNullOrWhiteSpace($AgentsFlowPath)) {
        $reposToFetch.Add($AgentsFlowPath)
    }
    foreach ($repo in $reposToFetch) {
        if (Test-Path -LiteralPath $repo) {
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

$flowOpenBranches = if ($githubOnline -and -not [string]::IsNullOrWhiteSpace($primaryRepoSlug)) {
    Get-RepoOpenPrBranches -RepoSlug $primaryRepoSlug
}
else {
    [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
}

$devOpenBranches = if ($githubOnline -and -not [string]::IsNullOrWhiteSpace($agentsFlowRepoSlug)) {
    Get-RepoOpenPrBranches -RepoSlug $agentsFlowRepoSlug
}
else {
    [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
}

# 1. Lossless Worktree Prune (Primary Workspace)
$removedWorktrees = [System.Collections.Generic.List[object]]::new()
$preservedDirty = [System.Collections.Generic.List[object]]::new()
$preservedUnmerged = [System.Collections.Generic.List[object]]::new()
$preservedActive = [System.Collections.Generic.List[object]]::new()

if (-not [string]::IsNullOrWhiteSpace($MobaFlowPath) -and (Test-Path -LiteralPath $MobaFlowPath)) {
    $normFlowRoot = ($MobaFlowPath -replace '\\', '/').TrimEnd('/')
    $flowRemoteMain = Resolve-RemoteMainRef -RepoPath $MobaFlowPath
    $wtPorcelain = Invoke-GitReadOnly -RepoPath $MobaFlowPath -GitArgs @("worktree", "list", "--porcelain")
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

        # Never prune a detached worktree: a commit reachable only from its detached HEAD would lose its only
        # ref and reflog when the worktree administrative directory is removed.
        if ([string]::IsNullOrWhiteSpace($wt.Branch) -or $wt.Branch -eq "(detached)") {
            $preservedUnmerged.Add([pscustomobject]@{ Path = $wt.Path; Branch = "(detached)"; Reason = "detached-head" })
            continue
        }

        if (-not (Test-Path $wt.Path)) {
            $preservedUnmerged.Add([pscustomobject]@{ Path = $wt.Path; Branch = $wt.Branch; Reason = "missing-on-disk" })
            continue
        }

        # These guards run BEFORE any 'git status' in the worktree: status may refresh (rewrite) the index, which
        # would otherwise make the worktree look recently active because of this script itself.
        # Fresh worktree guard: HEAD equals the pinned remote main tip and the branch has no commits of its own,
        # i.e. an agent just created it and has not delivered anything. It trivially passes the integration proof
        # below, so it must be skipped explicitly.
        if ($null -ne $flowRemoteMain -and "$($wt.Head)".Trim() -ceq $flowRemoteMain.Sha -and
            -not (Test-BranchHasOwnCommits -RepoPath $MobaFlowPath -Branch $wt.Branch)) {
            $preservedActive.Add([pscustomobject]@{ Path = $wt.Path; Branch = $wt.Branch; Reason = "fresh-at-main-tip" })
            continue
        }

        # Recent-activity grace: directory, index or gitdir HEAD/logs touched within the grace period.
        if ($WorktreeGraceHours -gt 0) {
            $lastActivity = Get-WorktreeLastActivityUtc -WorktreePath $wt.Path
            if ($null -eq $lastActivity -or
                ([DateTime]::UtcNow - $lastActivity).TotalHours -lt $WorktreeGraceHours) {
                $preservedActive.Add([pscustomobject]@{
                    Path   = $wt.Path
                    Branch = $wt.Branch
                    Reason = "recently-active-within-$($WorktreeGraceHours)h"
                })
                continue
            }
        }

        # Hard Dirty Guard
        $statusRes = Invoke-GitReadOnly -RepoPath $wt.Path -GitArgs @("status", "--porcelain")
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
        # an ancestor of the pinned remote main commit.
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
            # Re-verify right before removal: the worktree HEAD AND its named branch ref must both still equal the
            # verified SHA and the tree must still be clean. The worktree sits on a named branch, so even a commit
            # racing in after this check stays reachable from refs/heads/<branch>; 'git worktree remove' never
            # deletes that ref (branch deletion below is separately guarded by 'git branch -d').
            $headNow = Get-CurrentRefSha -RepoPath $wt.Path -Ref "HEAD"
            $branchRefNow = Get-CurrentRefSha -RepoPath $MobaFlowPath -Ref "refs/heads/$($wt.Branch)"
            $statusNow = Invoke-GitReadOnly -RepoPath $wt.Path -GitArgs @("status", "--porcelain")
            $dirtyNow = @($statusNow.Lines | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            if ($headNow -cne $verifiedSha -or
                $branchRefNow -cne $verifiedSha -or
                $statusNow.ExitCode -ne 0 -or
                $dirtyNow.Count -gt 0) {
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

# 2. Lossless Local Branch Prune (Primary Workspace & AGENTSflow)
function Prune-LocalBranches {
    param(
        [string]$RepoPath,
        [string]$RepoLabel,
        $OpenPrBranches
    )

    $deleted = [System.Collections.Generic.List[object]]::new()
    $kept = [System.Collections.Generic.List[object]]::new()

    if ([string]::IsNullOrWhiteSpace($RepoPath) -or -not (Test-Path -LiteralPath $RepoPath)) {
        return [pscustomobject]@{ Deleted = $deleted; Kept = $kept }
    }

    $remoteMain = Resolve-RemoteMainRef -RepoPath $RepoPath
    $checkedOut = Get-CheckedOutBranches -RepoPath $RepoPath

    # Full ref names avoid the ambiguity of %(refname:short) (e.g. "heads/<name>" when a same-named tag exists).
    $refsRes = Invoke-GitReadOnly -RepoPath $RepoPath -GitArgs @("for-each-ref", "--format=%(refname)|%(objectname)", "refs/heads")
    if ($refsRes.ExitCode -ne 0) {
        return [pscustomobject]@{ Deleted = $deleted; Kept = $kept }
    }

    foreach ($rawLine in $refsRes.Lines) {
        if ([string]::IsNullOrWhiteSpace($rawLine)) { continue }
        $parts = $rawLine.Split('|', 2)
        $fullRef = $parts[0].Trim()
        if (-not $fullRef.StartsWith("refs/heads/", [System.StringComparison]::Ordinal)) { continue }
        $branchName = $fullRef.Substring("refs/heads/".Length)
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

        # 'git branch -d' judges "merged" against the local repository (upstream or HEAD), so the verified SHA must
        # also be contained in local main and in the primary checkout's HEAD. While local main lags the remote, the
        # branch is conservatively preserved until main is fast-forwarded.
        $localMainSha = Get-CurrentRefSha -RepoPath $RepoPath -Ref "refs/heads/main"
        if ($null -eq $localMainSha -or -not (Test-IsAncestor -RepoPath $RepoPath -CommitSha $verifiedSha -TargetSha $localMainSha)) {
            $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "local-main-behind-remote" })
            continue
        }
        $primaryHeadSha = Get-CurrentRefSha -RepoPath $RepoPath -Ref "HEAD"
        if ($null -eq $primaryHeadSha -or -not (Test-IsAncestor -RepoPath $RepoPath -CommitSha $verifiedSha -TargetSha $primaryHeadSha)) {
            $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "primary-head-missing-commit" })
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

            # Native safe delete (lowercase -d, NEVER -D): git itself refuses branches checked out in any worktree
            # and branches whose current tip is not merged, deletes the ref with an old-value check and removes the
            # branch.<name> config together with the ref. A commit landing after the re-check above is therefore
            # never lost, and no separate config edit can hit a concurrently recreated branch.
            $delRes = Invoke-GitSafe -RepoPath $RepoPath -GitArgs @("branch", "-d", $branchName)
            if ($delRes.ExitCode -ne 0) {
                $kept.Add([pscustomobject]@{ Repository = $RepoLabel; Branch = $branchName; Reason = "delete-failed: $($delRes.Lines -join ' ')" })
                continue
            }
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

$flowBranchResult = Prune-LocalBranches -RepoPath $MobaFlowPath -RepoLabel $primaryRepoLabel -OpenPrBranches $flowOpenBranches
$devBranchResult = if ($sameRepoTarget) {
    [pscustomobject]@{ Deleted = @(); Kept = @() }
}
else {
    Prune-LocalBranches -RepoPath $AgentsFlowPath -RepoLabel "AGENTSflow" -OpenPrBranches $devOpenBranches
}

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
    PreservedActive        = @($preservedActive)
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
    Write-Host "=== AGENTSflow Repo Hygiene ($modeLabel) ==="
    Write-Host "Worktrees removed : $($summary.RemovedWorktreesCount) | Preserved dirty: $($summary.PreservedDirtyCount) | Preserved unmerged: $($summary.PreservedUnmergedCount) | Active/main: $($summary.PreservedActiveCount)"
    Write-Host "Local branches del: $($summary.DeletedBranchesCount) | Preserved branches: $($summary.KeptBranchesCount)"
    if ($summary.PreservedDirtyCount -gt 0) {
        Write-Host "`nPreserved Dirty Worktrees (untouched):"
        $summary.PreservedDirty | ForEach-Object { Write-Host "  [DIRTY=$($_.DirtyCount)] $($_.Path) ($($_.Branch))" }
    }
    if ($summary.PreservedActiveCount -gt 0) {
        Write-Host "`nPreserved Active Worktrees (untouched):"
        $summary.PreservedActive | ForEach-Object { Write-Host "  [$($_.Reason)] $($_.Path) ($($_.Branch))" }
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

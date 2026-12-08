using System.Globalization;
using System.Text.RegularExpressions;
using AGENTSflow.Scheduler.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;

namespace AGENTSflow.Scheduler.Core.Runners;

public sealed partial class DailyAuditRunner
{
    [GeneratedRegex(@"^##\s+\[(?<ver>[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.\-]+)?)\]", RegexOptions.CultureInvariant)]
    private static partial Regex ChangelogVersionRegex();

    [GeneratedRegex(@"<Version>\s*(?<ver>[^<\s]+)\s*</Version>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex PropsVersionRegex();

    private async Task<WorkspaceAuditResult> AuditWorkspaceAsync(
        string workspacePath,
        IReadOnlyList<SwarmBusProjectSnapshot> projects,
        List<string> recommendations,
        CancellationToken cancellationToken)
    {
        var workspaceId = ResolveWorkspaceId(workspacePath);
        var findings = new List<AuditFinding>();

        if (!_fileSystem.DirectoryExists(workspacePath))
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Error,
                "workspace_missing",
                workspaceId,
                $"Workspace directory '{workspacePath}' does not exist."));
            AddUniqueRecommendation(
                recommendations,
                $"Verify or remove missing workspace path '{workspacePath}'.");

            return new WorkspaceAuditResult(
                WorkspaceId: workspaceId,
                WorkspacePath: workspacePath,
                DirectoryExists: false,
                ChangelogExists: false,
                ChangelogVersion: null,
                PropsVersion: null,
                GitAvailable: false,
                IsDirty: false,
                DirtyFileCount: 0,
                ExtraWorktreeCount: 0,
                PrunableWorktreeCount: 0,
                DirtyWorktreeCount: 0,
                CommitsSinceLastAudit: null,
                AuditDue: false,
                Status: "error",
                Findings: findings,
                ReadmeExists: false,
                DocsDirectoryExists: false,
                BrokenDocLinkCount: 0,
                BrokenDocLinks: []);
        }

        var (changelogExists, changelogVersion, propsVersion) = InspectVersionParity(
            workspacePath,
            workspaceId,
            findings,
            recommendations);

        var (gitAvailable, isDirty, dirtyFileCount, extraWorktrees, prunableWorktrees, dirtyWorktrees) =
            await InspectGitHygieneAsync(workspacePath, workspaceId, findings, recommendations, cancellationToken)
                .ConfigureAwait(false);

        var matchedProject = FindMatchingProject(projects, workspaceId);
        var commitsSinceLastAudit = gitAvailable
            ? await ReadCommitsSinceLastAuditAsync(workspacePath, matchedProject, cancellationToken).ConfigureAwait(false)
            : null;
        var auditDue = commitsSinceLastAudit is >= AuditCadenceCommitThreshold;

        if (auditDue)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "audit_cadence_due",
                workspaceId,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Workspace '{workspaceId}' has {commitsSinceLastAudit} commits since last audit (threshold: {AuditCadenceCommitThreshold}).")));
            AddUniqueRecommendation(
                recommendations,
                $"Trigger a cold-eye system-auditor round for '{workspaceId}' (skills/swarm-system-audit/SKILL.md).");
        }

        var docsResult = await InspectDocumentationIntegrityAsync(
            workspacePath,
            workspaceId,
            gitAvailable,
            findings,
            recommendations,
            cancellationToken).ConfigureAwait(false);

        return new WorkspaceAuditResult(
            WorkspaceId: workspaceId,
            WorkspacePath: workspacePath,
            DirectoryExists: true,
            ChangelogExists: changelogExists,
            ChangelogVersion: changelogVersion,
            PropsVersion: propsVersion,
            GitAvailable: gitAvailable,
            IsDirty: isDirty,
            DirtyFileCount: dirtyFileCount,
            ExtraWorktreeCount: extraWorktrees,
            PrunableWorktreeCount: prunableWorktrees,
            DirtyWorktreeCount: dirtyWorktrees,
            CommitsSinceLastAudit: commitsSinceLastAudit,
            AuditDue: auditDue,
            Status: ComputeOverallStatus(findings),
            Findings: findings,
            ReadmeExists: docsResult.ReadmeExists,
            DocsDirectoryExists: docsResult.DocsDirectoryExists,
            BrokenDocLinkCount: docsResult.BrokenLinks.Count,
            BrokenDocLinks: docsResult.BrokenLinks,
            CommitsSinceLastDocUpdate: docsResult.CommitsSinceLastDocUpdate,
            DocsStale: docsResult.DocsStale);
    }

    private (bool ChangelogExists, string? ChangelogVersion, string? PropsVersion) InspectVersionParity(
        string workspacePath,
        string workspaceId,
        List<AuditFinding> findings,
        List<string> recommendations)
    {
        var changelogPath = Path.Combine(workspacePath, "CHANGELOG.md");
        var changelogExists = _fileSystem.FileExists(changelogPath);
        string? changelogVersion = null;

        if (!changelogExists)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "changelog_missing",
                workspaceId,
                $"CHANGELOG.md is missing in '{workspaceId}'."));
            AddUniqueRecommendation(
                recommendations,
                $"Restore or add CHANGELOG.md in '{workspaceId}'.");
        }
        else
        {
            foreach (var line in _fileSystem.ReadLines(changelogPath, ChangelogScanMaxLines))
            {
                var match = ChangelogVersionRegex().Match(line);
                if (match.Success)
                {
                    changelogVersion = match.Groups["ver"].Value;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(changelogVersion))
            {
                findings.Add(new AuditFinding(
                    AuditSeverity.Warning,
                    "changelog_no_version",
                    workspaceId,
                    $"No released version heading found in '{workspaceId}/CHANGELOG.md'."));
                AddUniqueRecommendation(
                    recommendations,
                    $"Add a semantic version heading (e.g. '## [1.0.0]') to '{workspaceId}/CHANGELOG.md'.");
            }
        }

        string? propsVersion = null;
        var propsPath = Path.Combine(workspacePath, "Directory.Build.props");
        if (_fileSystem.FileExists(propsPath))
        {
            foreach (var line in _fileSystem.ReadLines(propsPath, PropsScanMaxLines))
            {
                var match = PropsVersionRegex().Match(line);
                if (match.Success)
                {
                    propsVersion = match.Groups["ver"].Value;
                    break;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(changelogVersion) &&
            !string.IsNullOrWhiteSpace(propsVersion) &&
            !string.Equals(changelogVersion, propsVersion, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "version_mismatch",
                workspaceId,
                $"Version mismatch in '{workspaceId}': CHANGELOG.md={changelogVersion}, Directory.Build.props={propsVersion}."));
            AddUniqueRecommendation(
                recommendations,
                $"Synchronize CHANGELOG.md ({changelogVersion}) and Directory.Build.props ({propsVersion}) in '{workspaceId}'.");
        }

        return (changelogExists, changelogVersion, propsVersion);
    }

    private async Task<(bool GitAvailable, bool IsDirty, int DirtyFileCount, int ExtraWorktrees, int PrunableWorktrees, int DirtyWorktrees)>
        InspectGitHygieneAsync(
            string workspacePath,
            string workspaceId,
            List<AuditFinding> findings,
            List<string> recommendations,
            CancellationToken cancellationToken)
    {
        var statusResult = await RunSafeGitAsync(workspacePath, ["status", "--porcelain"], cancellationToken)
            .ConfigureAwait(false);
        if (!statusResult.Succeeded)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "git_unavailable",
                workspaceId,
                $"Git status failed in '{workspaceId}': {FormatGitError(statusResult)}"));
            return (false, false, 0, 0, 0, 0);
        }

        var dirtyCount = CountNonEmptyLines(statusResult.StdOut);
        var isDirty = dirtyCount > 0;
        if (isDirty)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "git_dirty_state",
                workspaceId,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Working tree in '{workspaceId}' has {dirtyCount} uncommitted change(s).")));
            AddUniqueRecommendation(
                recommendations,
                $"Review, commit, or stash uncommitted changes in '{workspaceId}'.");
        }

        var wtResult = await RunSafeGitAsync(workspacePath, ["worktree", "list", "--porcelain"], cancellationToken)
            .ConfigureAwait(false);
        if (!wtResult.Succeeded)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "git_worktree_list_failed",
                workspaceId,
                $"Git worktree list failed in '{workspaceId}': {FormatGitError(wtResult)}"));
            return (true, isDirty, dirtyCount, 0, 0, 0);
        }

        var entries = ParseWorktreePorcelain(wtResult.StdOut);
        var extraEntries = entries.Skip(1).ToList();
        var prunableCount = 0;
        var dirtyWorktrees = 0;
        var probedCount = 0;

        foreach (var entry in extraEntries)
        {
            if (entry.IsPrunable || !_fileSystem.DirectoryExists(entry.Path))
            {
                prunableCount++;
                continue;
            }

            if (PathsEqual(entry.Path, workspacePath))
            {
                if (isDirty)
                {
                    dirtyWorktrees++;
                }

                continue;
            }

            if (probedCount < MaxLinkedWorktreeStatusProbes)
            {
                probedCount++;
                var wtStatus = await RunSafeGitAsync(entry.Path, ["status", "--porcelain"], cancellationToken)
                    .ConfigureAwait(false);
                if (wtStatus.Succeeded && CountNonEmptyLines(wtStatus.StdOut) > 0)
                {
                    dirtyWorktrees++;
                }
            }
        }

        if (prunableCount > 0)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "git_prunable_worktrees",
                workspaceId,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Workspace '{workspaceId}' has {prunableCount} stale/prunable worktree(s).")));
            AddUniqueRecommendation(
                recommendations,
                $"Prune stale git worktrees in '{workspaceId}' (git worktree prune / scripts/Invoke-RepoHygiene.ps1).");
        }

        if (dirtyWorktrees > 0)
        {
            findings.Add(new AuditFinding(
                AuditSeverity.Warning,
                "git_dirty_worktrees",
                workspaceId,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Workspace '{workspaceId}' has {dirtyWorktrees} linked worktree(s) with uncommitted changes.")));
        }

        return (true, isDirty, dirtyCount, extraEntries.Count, prunableCount, dirtyWorktrees);
    }
}

using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ClaudeMonitorProvider
{
    /// <summary>Sibling product checkouts (next to AGENTSflow/MOBAflow) whose Claude project folders are monitored.</summary>
    private static readonly string[] MonitoredSiblingRepoNames = ["MONEYflow", "Civitas", "Nucleora"];

    internal static bool IsMonitoredProjectFolder(
        string? folderName,
        ResolvedDashboardPaths paths,
        out bool isAgentsFlowFolder)
    {
        isAgentsFlowFolder = false;
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return false;
        }

        var agentsFlowPrefix = TryEncodeRootPrefix(paths.AgentsFlowRepoPath);
        if (MatchesEncodedPrefix(folderName, agentsFlowPrefix))
        {
            isAgentsFlowFolder = true;
            return true;
        }

        var mobaFlowPrefix = TryEncodeRootPrefix(paths.MobaFlowRepoPath);
        if (MatchesEncodedPrefix(folderName, mobaFlowPrefix))
        {
            return true;
        }

        if (paths.Workspaces is { Count: > 0 })
        {
            foreach (var ws in paths.Workspaces)
            {
                if (!string.IsNullOrWhiteSpace(ws.RepoPath) &&
                    MatchesEncodedPrefix(folderName, TryEncodeRootPrefix(ws.RepoPath)))
                {
                    if (WorkspaceIdAliases.IsAgentsFlow(ws.WorkspaceId))
                    {
                        isAgentsFlowFolder = true;
                    }

                    return true;
                }
            }
        }

        // Sibling product and configured workspace repositories live next to the AGENTSflow and/or primary workspace checkouts.
        // Check both parents: they may differ (e.g. AGENTSflow outside ${SWARM_REPOS_ROOT}), so a non-null
        // AGENTSflow-derived sibling must not shadow the primary-workspace-derived one.
        foreach (var siblingName in EnumerateMonitoredSiblingNames(paths))
        {
            foreach (var knownRepoPath in new[] { paths.AgentsFlowRepoPath, paths.MobaFlowRepoPath })
            {
                var sibling = ResolveSiblingRepoPath(knownRepoPath, siblingName);
                if (MatchesEncodedPrefix(folderName, TryEncodeRootPrefix(sibling)))
                {
                    if (WorkspaceIdAliases.IsAgentsFlow(siblingName))
                    {
                        isAgentsFlowFolder = true;
                    }

                    return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<string> EnumerateMonitoredSiblingNames(ResolvedDashboardPaths paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in MonitoredSiblingRepoNames)
        {
            if (seen.Add(name))
            {
                yield return name;
            }
        }

        if (paths.Workspaces is not { Count: > 0 })
        {
            yield break;
        }

        foreach (var ws in paths.Workspaces)
        {
            if (!string.IsNullOrWhiteSpace(ws.RepoPath))
            {
                var leaf = Path.GetFileName(ws.RepoPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (IsSafeSiblingFolderName(leaf) && seen.Add(leaf))
                {
                    yield return leaf;
                }
            }

            var repoSegment = ws.GitHubRepository?.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            if (IsSafeSiblingFolderName(repoSegment) && seen.Add(repoSegment!))
            {
                yield return repoSegment!;
            }
        }
    }

    private static bool IsSafeSiblingFolderName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !name.Contains("${", StringComparison.Ordinal) &&
        !name.Contains("..", StringComparison.Ordinal) &&
        !name.Contains('/', StringComparison.Ordinal) &&
        !name.Contains('\\', StringComparison.Ordinal) &&
        !name.Contains(':', StringComparison.Ordinal);

    private static string? TryEncodeRootPrefix(string? repoPath)
    {
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            return null;
        }

        var trimmed = repoPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.IsNullOrWhiteSpace(trimmed) ? null : EncodeProjectFolder(trimmed);
    }

    private static string? ResolveSiblingRepoPath(string? knownRepoPath, string siblingName)
    {
        if (string.IsNullOrWhiteSpace(knownRepoPath))
        {
            return null;
        }

        try
        {
            var trimmed = knownRepoPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Directory.GetParent(trimmed);
            return parent is null ? null : Path.Combine(parent.FullName, siblingName);
        }
        catch
        {
            return null;
        }
    }

    private static bool MatchesEncodedPrefix(string folderName, string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return false;
        }

        return string.Equals(folderName, prefix, StringComparison.OrdinalIgnoreCase) ||
               folderName.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase);
    }

    internal static string EncodeProjectFolder(string cwd)
    {
        return cwd
            .Replace(":", "-", StringComparison.Ordinal)
            .Replace("\\", "-", StringComparison.Ordinal)
            .Replace("/", "-", StringComparison.Ordinal)
            .Replace(".", "-", StringComparison.Ordinal);
    }

    private static List<ClaudeSessionRecord> FilterMobaSessions(
        IReadOnlyList<ClaudeSessionRecord> rawSessions,
        ResolvedDashboardPaths paths)
    {
        var filtered = new List<ClaudeSessionRecord>(rawSessions.Count);
        foreach (var session in rawSessions)
        {
            var trimmedName = session.Name?.Trim();
            if (!string.IsNullOrEmpty(trimmedName))
            {
                if (HumanMonitorSessions.IsHumanMonitorName(trimmedName))
                {
                    continue;
                }

                if (IsMobaSessionName(trimmedName))
                {
                    filtered.Add(session);
                    continue;
                }
            }

            // Unnamed sessions with empty cwd (legacy/tests) or any non-human session (e.g. "Lotse") whose cwd
            // sits inside a configured repo or its worktrees belong to the swarm.
            if ((string.IsNullOrEmpty(trimmedName) && string.IsNullOrWhiteSpace(session.Cwd)) ||
                IsPathUnderConfiguredWorkspace(session.Cwd, paths))
            {
                filtered.Add(session);
            }
        }

        return filtered;
    }

    internal static bool IsPathUnderConfiguredWorkspace(string? candidateCwd, ResolvedDashboardPaths paths)
    {
        if (string.IsNullOrWhiteSpace(candidateCwd))
        {
            return false;
        }

        if (IsPathUnderOrWorktreeSibling(candidateCwd, paths.MobaFlowRepoPath) ||
            IsPathUnderOrWorktreeSibling(candidateCwd, paths.AgentsFlowRepoPath) ||
            (paths.Workspaces?.Any(ws => IsPathUnderOrWorktreeSibling(candidateCwd, ws.RepoPath)) == true))
        {
            return true;
        }

        foreach (var siblingName in EnumerateMonitoredSiblingNames(paths))
        {
            foreach (var knownRepoPath in new[] { paths.AgentsFlowRepoPath, paths.MobaFlowRepoPath })
            {
                var sibling = ResolveSiblingRepoPath(knownRepoPath, siblingName);
                if (IsPathUnderOrWorktreeSibling(candidateCwd, sibling))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsPathUnderOrWorktreeSibling(string candidatePath, string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        if (IsPathUnder(candidatePath, rootPath))
        {
            return true;
        }

        var trimmedRoot = rootPath.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !string.IsNullOrEmpty(trimmedRoot) && IsPathUnder(candidatePath, trimmedRoot + "-wt");
    }

    private static bool IsMobaSessionName(string trimmedName)
    {
        return string.Equals(trimmedName, DisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmedName, BrandedAGENTSflowDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmedName, LegacyAiSwarmXDisplayName, StringComparison.OrdinalIgnoreCase) ||
               (trimmedName.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmedName.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase)) ||
               trimmedName.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase) ||
               trimmedName.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmedName, LegacyHeadDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmedName, LegacyMonitorDisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private static int GetStandingPriorityRank(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return 0;
        }

        if (string.Equals(trimmed, DisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, LegacyAiSwarmXDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 7;
        }

        if (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("Claude", StringComparison.OrdinalIgnoreCase) ? 6 : 5;
        }

        if (trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("Claude", StringComparison.OrdinalIgnoreCase) ? 4 : 3;
        }

        if (trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (string.Equals(trimmed, LegacyHeadDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, LegacyMonitorDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return 0;
    }

    private static bool IsPathUnder(string candidatePath, string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootPath))
        {
            return false;
        }

        try
        {
            var normalizedCandidate = Path.GetFullPath(candidatePath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var normalizedRoot = Path.GetFullPath(rootPath.Trim()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                   normalizedCandidate.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

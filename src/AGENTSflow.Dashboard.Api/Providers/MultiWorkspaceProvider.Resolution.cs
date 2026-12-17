using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class MultiWorkspaceProvider
{
    internal static IReadOnlyList<ResolvedWorkspace> ResolveWorkspaces(
        DashboardOptions options,
        ResolvedDashboardPaths paths)
    {
        var configPath = TryResolveConfigFilePath(options, paths);
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            try
            {
                var config = SwarmWorkspaceConfigLoader.LoadFromFile(configPath);
                var inferredRoot = InferReposRoot(paths);
                var allowedRoots = BuildAllowedRepoRoots(options, paths, config, inferredRoot);

                var resolved = new List<ResolvedWorkspace>(config.Workspaces.Count);
                foreach (var ws in config.Workspaces)
                {
                    var canonicalId = WorkspaceIdAliases.Normalize(ws.Id);
                    var isAgentsFlow = WorkspaceIdAliases.IsAgentsFlow(canonicalId);

                    var displayName = isAgentsFlow ? "AGENTSflow" : ws.DisplayName;
                    var githubRepo = MapGitHubRepository(ws.GitHubRepository);
                    var (repoPath, pathNotice) = ResolveWorkspaceRepoPath(canonicalId, ws.RepoPath, inferredRoot, paths, allowedRoots);
                    var isDefault = WorkspaceIdAliases.AreEquivalent(ws.Id, config.DefaultWorkspaceId);

                    resolved.Add(new ResolvedWorkspace(
                        canonicalId,
                        displayName,
                        repoPath,
                        githubRepo,
                        isDefault,
                        pathNotice,
                        ws.GitHubProjectOwner,
                        ws.GitHubProjectNumber,
                        ws.CodeWipLimit));
                }

                return resolved
                    .DistinctBy(static w => w.WorkspaceId, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(static w => GetWorkspaceDisplayOrder(w.WorkspaceId))
                    .ToList();
            }
            catch (Exception ex) when (ex is SwarmConfigValidationException or IOException or UnauthorizedAccessException)
            {
                // Fall back cleanly to single synthesized workspace if config file is invalid or unreadable.
            }
        }

        return [SynthesizeSingleWorkspace(options, paths)];
    }

    internal static ResolvedWorkspace SynthesizeSingleWorkspace(
        DashboardOptions options,
        ResolvedDashboardPaths paths)
    {
        var hasGitHubRepo = !string.IsNullOrWhiteSpace(options.GitHubRepository);
        var githubRepo = hasGitHubRepo
            ? MapGitHubRepository(options.GitHubRepository.Trim())
            : string.Empty;

        var repoShortName = hasGitHubRepo
            ? githubRepo.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
            : null;

        var hasPrimaryRepoPath = !string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath);
        var primaryLeaf = ExtractFolderLeaf(paths.MobaFlowRepoPath);
        var agentsFlowLeaf = ExtractFolderLeaf(paths.AgentsFlowRepoPath);

        string workspaceId;
        if (!string.IsNullOrWhiteSpace(options.WorkspaceId))
        {
            workspaceId = WorkspaceIdAliases.Normalize(options.WorkspaceId);
        }
        else if (!string.IsNullOrWhiteSpace(repoShortName))
        {
            workspaceId = InferWorkspaceIdFromRepoName(repoShortName);
        }
        else if (hasPrimaryRepoPath && !string.IsNullOrWhiteSpace(primaryLeaf))
        {
            workspaceId = InferWorkspaceIdFromRepoName(primaryLeaf);
        }
        else
        {
            workspaceId = WorkspaceIdAliases.AgentsFlow;
        }

        var isAgentsFlow = WorkspaceIdAliases.IsAgentsFlow(workspaceId);
        string displayName;
        if (isAgentsFlow)
        {
            displayName = "AGENTSflow";
        }
        else if (!string.IsNullOrWhiteSpace(repoShortName))
        {
            displayName = repoShortName;
        }
        else if (hasPrimaryRepoPath && !string.IsNullOrWhiteSpace(primaryLeaf))
        {
            displayName = primaryLeaf;
        }
        else if (!string.IsNullOrWhiteSpace(options.WorkspaceId))
        {
            displayName = options.WorkspaceId.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(agentsFlowLeaf))
        {
            displayName = agentsFlowLeaf;
        }
        else
        {
            displayName = "AGENTSflow";
        }

        var candidatePath = hasPrimaryRepoPath
            ? paths.MobaFlowRepoPath
            : paths.AgentsFlowRepoPath;

        var unconfiguredNotice = !hasGitHubRepo
            ? (hasPrimaryRepoPath
                ? "GitHub repository not configured; derived workspace from local checkout path."
                : "No workspace repository configured; falling back to local AGENTSflow checkout.")
            : null;

        var allowedRoots = BuildAllowedRepoRoots(options, paths, config: null, inferredRoot: null);
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return new ResolvedWorkspace(
                workspaceId,
                displayName,
                string.Empty,
                githubRepo,
                IsDefault: true,
                PathNotice: "No workspace repository configured. Set Dashboard:SwarmConfigPath or Dashboard:GitHubRepository.");
        }

        if (!PathWhitelistGuard.IsAllowedDirectoryPath(candidatePath, allowedRoots))
        {
            var exists = Directory.Exists(candidatePath);
            return new ResolvedWorkspace(
                workspaceId,
                displayName,
                string.Empty,
                githubRepo,
                IsDefault: true,
                PathNotice: exists
                    ? "Workspace repository path failed PathWhitelistGuard check."
                    : unconfiguredNotice);
        }

        return new ResolvedWorkspace(
            workspaceId,
            displayName,
            Path.GetFullPath(candidatePath),
            githubRepo,
            IsDefault: true,
            PathNotice: unconfiguredNotice);
    }

    private static string? ExtractFolderLeaf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(leaf) ? null : leaf;
    }

    private static List<string> BuildAllowedRepoRoots(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        SwarmConfig? config,
        string? inferredRoot)
    {
        var roots = new List<string>();

        static void AddIfValid(string? candidate, List<string> target)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            try
            {
                var full = Path.GetFullPath(candidate);
                if (Directory.Exists(full))
                {
                    target.Add(full);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Ignore invalid root candidate.
            }
        }

        AddIfValid(Environment.GetEnvironmentVariable("SWARM_REPOS_ROOT"), roots);
        AddIfValid(inferredRoot, roots);
        AddIfValid(paths.MobaFlowRepoPath, roots);
        AddIfValid(paths.AgentsFlowRepoPath, roots);
        AddIfValid(options.MobaFlowRepoPath, roots);
        AddIfValid(options.AgentsFlowRepoPath, roots);
        AddIfValid(config?.BaseDirectory, roots);

        if (!string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath) && Directory.Exists(paths.MobaFlowRepoPath))
        {
            AddIfValid(Directory.GetParent(Path.GetFullPath(paths.MobaFlowRepoPath))?.FullName, roots);
        }

        if (!string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath) && Directory.Exists(paths.AgentsFlowRepoPath))
        {
            AddIfValid(Directory.GetParent(Path.GetFullPath(paths.AgentsFlowRepoPath))?.FullName, roots);
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? TryResolveConfigFilePath(DashboardOptions options, ResolvedDashboardPaths paths)
    {
        var explicitPath = !string.IsNullOrWhiteSpace(options.SwarmConfigPath)
            ? options.SwarmConfigPath.Trim()
            : AgentsFlowEnvironment.GetVariable("AGENTSFLOW_SWARM_CONFIG");

        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            try
            {
                var fullExplicit = Path.GetFullPath(explicitPath);
                return File.Exists(fullExplicit) && PathWhitelistGuard.IsAllowedFilePath(fullExplicit)
                    ? fullExplicit
                    : null;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        if (!string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath))
        {
            var localConfig = Path.Combine(paths.AgentsFlowRepoPath, "swarm.config.json");
            if (File.Exists(localConfig) && PathWhitelistGuard.IsAllowedFilePath(localConfig))
            {
                return localConfig;
            }

            var presetConfig = Path.Combine(paths.AgentsFlowRepoPath, "presets", "mobaflow.swarm.json");
            if (File.Exists(presetConfig) && PathWhitelistGuard.IsAllowedFilePath(presetConfig))
            {
                return presetConfig;
            }
        }

        return null;
    }

    private static string? InferReposRoot(ResolvedDashboardPaths paths)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SWARM_REPOS_ROOT")))
        {
            return null;
        }

        var candidates = new List<string>();
        AddParentCandidate(paths.MobaFlowRepoPath, candidates);
        AddParentCandidate(paths.AgentsFlowRepoPath, candidates);

        if (!string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath))
        {
            var current = new DirectoryInfo(Path.GetFullPath(paths.AgentsFlowRepoPath));
            for (var depth = 0; depth < 4 && current is not null; depth++)
            {
                if (string.Equals(current.Name, "artifacts", StringComparison.OrdinalIgnoreCase) &&
                    current.Parent?.Parent is { } repoRootParent)
                {
                    candidates.Add(repoRootParent.FullName);
                    break;
                }

                current = current.Parent;
            }
        }

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(candidate) &&
                WorkspaceIdAliases.KnownCheckoutFolderNames.Any(name => Directory.Exists(Path.Combine(candidate, name))))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void AddParentCandidate(string path, List<string> candidates)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
        {
            var parent = Directory.GetParent(Path.GetFullPath(path));
            if (parent is not null)
            {
                candidates.Add(parent.FullName);
            }
        }
    }

    private static (string RepoPath, string? PathNotice) ResolveWorkspaceRepoPath(
        string workspaceId,
        string configuredRepoPath,
        string? inferredReposRoot,
        ResolvedDashboardPaths paths,
        IReadOnlyList<string> allowedRoots)
    {
        var candidate = configuredRepoPath;
        if (candidate.Contains("${SWARM_REPOS_ROOT}", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(inferredReposRoot))
        {
            candidate = candidate.Replace("${SWARM_REPOS_ROOT}", inferredReposRoot, StringComparison.OrdinalIgnoreCase);
        }

        var blockedByGuard = false;
        if (!string.IsNullOrWhiteSpace(candidate) &&
            !SwarmWorkspaceConfigLoader.ContainsUnexpandedPlaceholder(candidate))
        {
            foreach (var checkoutCandidate in ExpandLegacyCheckoutCandidates(candidate))
            {
                if (PathWhitelistGuard.IsAllowedDirectoryPath(checkoutCandidate, allowedRoots))
                {
                    return (Path.GetFullPath(checkoutCandidate), null);
                }

                if (Directory.Exists(checkoutCandidate))
                {
                    blockedByGuard = true;
                }
            }
        }

        if (WorkspaceIdAliases.IsAgentsFlow(workspaceId) &&
            PathWhitelistGuard.IsAllowedDirectoryPath(paths.AgentsFlowRepoPath, allowedRoots))
        {
            return (Path.GetFullPath(paths.AgentsFlowRepoPath), null);
        }

        if (workspaceId.Equals("mobaflow", StringComparison.OrdinalIgnoreCase) &&
            PathWhitelistGuard.IsAllowedDirectoryPath(paths.MobaFlowRepoPath, allowedRoots))
        {
            return (Path.GetFullPath(paths.MobaFlowRepoPath), null);
        }

        return (string.Empty, blockedByGuard ? "Repository path blocked by PathWhitelistGuard." : null);
    }

    private static int GetWorkspaceDisplayOrder(string workspaceId)
    {
        if (workspaceId.Equals("mobaflow", StringComparison.OrdinalIgnoreCase)) return 0;
        if (WorkspaceIdAliases.IsMoneyFlow(workspaceId)) return 1;
        if (WorkspaceIdAliases.IsAgentsFlow(workspaceId)) return 2;
        if (WorkspaceIdAliases.IsCivitas(workspaceId)) return 3;
        if (WorkspaceIdAliases.IsNucleora(workspaceId)) return 4;
        return 5;
    }

    private static string MapGitHubRepository(string githubRepository) =>
        WorkspaceIdAliases.MapGitHubRepository(githubRepository);

    private static string InferWorkspaceIdFromRepoName(string repoName) =>
        WorkspaceIdAliases.Normalize(repoName);

    private static IEnumerable<string> ExpandLegacyCheckoutCandidates(string candidate)
    {
        yield return candidate;
        if (Directory.Exists(candidate))
        {
            yield break;
        }

        var trimmed = candidate.TrimEnd('\\', '/');
        var folderName = Path.GetFileName(trimmed);
        var parent = Path.GetDirectoryName(trimmed);
        if (string.IsNullOrEmpty(folderName) || string.IsNullOrEmpty(parent))
        {
            yield break;
        }

        foreach (var legacyName in WorkspaceIdAliases.GetLegacyCheckoutFolderNames(folderName))
        {
            yield return Path.Combine(parent, legacyName);
        }
    }

    private static bool WorkspaceMatches(
        string? recordWorkspaceId,
        string podWorkspaceId,
        bool isDefaultPod,
        int totalPods)
    {
        if (string.IsNullOrWhiteSpace(recordWorkspaceId) ||
            recordWorkspaceId.Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            return totalPods == 1 && isDefaultPod;
        }

        return string.Equals(
            WorkspaceIdAliases.Normalize(recordWorkspaceId),
            WorkspaceIdAliases.Normalize(podWorkspaceId),
            StringComparison.OrdinalIgnoreCase);
    }

    internal sealed record ResolvedWorkspace(
        string WorkspaceId,
        string DisplayName,
        string RepoPath,
        string GitHubRepository,
        bool IsDefault,
        string? PathNotice = null,
        string? GitHubProjectOwner = null,
        int GitHubProjectNumber = 0,
        int CodeWipLimit = 3);
}

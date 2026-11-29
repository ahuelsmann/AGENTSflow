using System.Globalization;
using AISwarmX.Dashboard.Api.Configuration;
using AISwarmX.Dashboard.Api.Contracts;
using AISwarmX.Dashboard.Api.Security;

namespace AISwarmX.Dashboard.Api.Providers;

/// <summary>
/// Aggregates local git activity (worktrees + 24h commits) and SwarmBus v2.1 state across
/// configured workspaces (MOBAflow, SentiX, AISwarmX) strictly read-only.
/// </summary>
public sealed class MultiWorkspaceProvider
{
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RecentMessageActivityWindow = TimeSpan.FromMinutes(10);

    private static readonly SeatTemplate[] CanonicalSeats =
    [
        new SeatTemplate("codex", "ChatGPT Codex", "P2", "ChatGPT Codex", "GPT-6.2 Sol"),
        new SeatTemplate("claude-opus", "Claude Code", "P1", "Claude Code", "Claude Opus 5.5"),
        new SeatTemplate("antigravity-gemini", "Antigravity", "P3", "Antigravity", "Gemini 4 Carbon")
    ];

    private readonly ICommandRunner _commandRunner;

    public MultiWorkspaceProvider(ICommandRunner commandRunner)
    {
        _commandRunner = commandRunner;
    }

    public async Task<MultiWorkspaceSummary> GetMultiWorkspaceAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        SwarmBusResponse? swarmBus,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = DateTimeOffset.UtcNow;

        var resolvedWorkspaces = ResolveWorkspaces(options, paths);
        var gitTasks = resolvedWorkspaces
            .Select(ws => InspectWorkspaceGitAsync(ws, cancellationToken))
            .ToArray();

        var gitResults = await Task.WhenAll(gitTasks).ConfigureAwait(false);

        var totalPods = resolvedWorkspaces.Count;
        var sessions = swarmBus?.Sessions ?? [];
        var projectsState = swarmBus?.Projects ?? [];
        var queuedIdeas = swarmBus?.QueuedIdeas ?? [];
        var activeLocks = swarmBus?.ActiveLocks ?? [];
        var recentMessages = swarmBus?.RecentMessages ?? [];
        var allSubTasks = swarmBus?.SubTasks ?? [];

        var pods = new List<WorkspaceProjectPodInfo>(resolvedWorkspaces.Count);
        var allShipped24h = new List<ShippedCommitInfo>();
        var totalCommits24h = 0;
        var activeWorkspacesWithCommits = 0;
        var podNotices = new List<string>();

        for (var i = 0; i < resolvedWorkspaces.Count; i++)
        {
            var ws = resolvedWorkspaces[i];
            var git = gitResults[i];

            if (git.Commits24hCount > 0)
            {
                activeWorkspacesWithCommits++;
                totalCommits24h += git.Commits24hCount;
            }

            if (git.Shipped24h.Count > 0)
            {
                allShipped24h.AddRange(git.Shipped24h);
            }

            if (!string.IsNullOrWhiteSpace(git.StatusNotice))
            {
                podNotices.Add($"{ws.DisplayName}: {git.StatusNotice}");
            }

            var wsSessions = sessions
                .Where(s => WorkspaceMatches(s.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
                .ToList();
            var wsProjectState = projectsState
                .FirstOrDefault(p => WorkspaceMatches(p.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods));
            var wsIdeas = queuedIdeas
                .Where(idea => WorkspaceMatches(idea.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
                .OrderBy(idea => idea.Priority)
                .ThenBy(idea => idea.Id)
                .ToList();
            var wsLocks = activeLocks
                .Where(l => WorkspaceMatches(l.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
                .ToList();
            var wsMessages = recentMessages
                .Where(m => WorkspaceMatches(m.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
                .ToList();

            var seats = BuildSeats(wsSessions, wsProjectState, wsLocks, wsMessages, now);
            var wsSubTasks = allSubTasks
                .Where(t => WorkspaceMatches(t.WorkspaceId, ws.WorkspaceId, ws.IsDefault, totalPods))
                .OrderBy(t => string.Equals(t.Status, "done", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenByDescending(t => t.UpdatedAtUtc)
                .ThenByDescending(t => t.Id)
                .ToList();
            var familyCoverage = BuildFamilyCoverage(wsSubTasks, wsSessions);

            pods.Add(new WorkspaceProjectPodInfo(
                WorkspaceId: ws.WorkspaceId,
                DisplayName: ws.DisplayName,
                GitHubRepository: ws.GitHubRepository,
                RepoAvailable: git.RepoAvailable,
                HeadShort: git.HeadShort,
                HeadSubject: git.HeadSubject,
                HeadCommittedAtUtc: git.HeadCommittedAtUtc,
                ActiveGoal: wsProjectState?.ActiveGoal,
                CurrentSlice: wsProjectState?.CurrentSlice,
                LeadAgent: wsProjectState?.LeadAgent,
                IsLeadActive: wsProjectState?.IsLeadActive ?? false,
                Decisions: wsProjectState?.Decisions ?? [],
                Seats: seats,
                ActiveWorktrees: git.ActiveWorktrees,
                ActiveLockCount: wsLocks.Count,
                QueuedIdeaCount: wsIdeas.Count,
                QueuedIdeas: wsIdeas,
                Commits24hCount: git.Commits24hCount,
                StatusNotice: git.StatusNotice,
                ActiveSubTasks: wsSubTasks,
                FamilyCoverage: familyCoverage,
                RoundState: wsProjectState?.RoundState));
        }

        var orderedCommits = allShipped24h
            .OrderByDescending(c => c.CommittedAtUtc)
            .ToList();

        var crossProjectMessages = recentMessages
            .Where(m =>
                m.Topic.Contains("cross-project", StringComparison.OrdinalIgnoreCase) ||
                m.Topic.Contains("cross-workspace", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var availableRepoCount = pods.Count(p => p.RepoAvailable);
        SourceHealth source;
        if (podNotices.Count > 0)
        {
            source = new SourceHealth("degraded", now, string.Join(" · ", podNotices));
        }
        else if (availableRepoCount > 0 || swarmBus?.Source.Status == "ok")
        {
            source = new SourceHealth("ok", now);
        }
        else
        {
            source = new SourceHealth("degraded", now, "No local workspace repositories available.");
        }

        return new MultiWorkspaceSummary(
            GeneratedAtUtc: now,
            Projects: pods,
            RecentShipped24h: orderedCommits,
            TotalCommits24h: totalCommits24h,
            ActiveWorkspaces24h: activeWorkspacesWithCommits,
            CrossProjectMessages: crossProjectMessages,
            Source: source);
    }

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
                    var isMobaDev = ws.Id.Equals("mobadev", StringComparison.OrdinalIgnoreCase) ||
                                    ws.Id.Equals("aiswarmx", StringComparison.OrdinalIgnoreCase);

                    var displayName = isMobaDev ? "AISwarmX" : ws.DisplayName;
                    var githubRepo = MapGitHubRepository(ws.GitHubRepository);
                    var (repoPath, pathNotice) = ResolveWorkspaceRepoPath(ws.Id, ws.RepoPath, inferredRoot, paths, allowedRoots);
                    var isDefault = string.Equals(ws.Id, config.DefaultWorkspaceId, StringComparison.OrdinalIgnoreCase);

                    resolved.Add(new ResolvedWorkspace(ws.Id, displayName, repoPath, githubRepo, isDefault, pathNotice, ws.GitHubProjectOwner, ws.GitHubProjectNumber, ws.CodeWipLimit));
                }

                return resolved
                    .OrderBy(w => GetWorkspaceDisplayOrder(w.WorkspaceId))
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
        var githubRepo = MapGitHubRepository(
            string.IsNullOrWhiteSpace(options.GitHubRepository)
                ? "ahuelsmann/MOBAflow"
                : options.GitHubRepository.Trim());

        var repoShortName = githubRepo.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "MOBAflow";
        var workspaceId = !string.IsNullOrWhiteSpace(options.WorkspaceId)
            ? options.WorkspaceId.Trim().ToLowerInvariant()
            : InferWorkspaceIdFromRepoName(repoShortName);

        var isMobaDev = workspaceId.Equals("mobadev", StringComparison.OrdinalIgnoreCase) ||
                        workspaceId.Equals("aiswarmx", StringComparison.OrdinalIgnoreCase);

        var displayName = isMobaDev ? "AISwarmX" : repoShortName;
        var candidatePath = !string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath)
            ? paths.MobaFlowRepoPath
            : paths.MobaDevRepoPath;

        var allowedRoots = BuildAllowedRepoRoots(options, paths, config: null, inferredRoot: null);
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return new ResolvedWorkspace(workspaceId, displayName, string.Empty, githubRepo, IsDefault: true, PathNotice: null);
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
                PathNotice: exists ? "Workspace repository path failed PathWhitelistGuard check." : null);
        }

        return new ResolvedWorkspace(workspaceId, displayName, Path.GetFullPath(candidatePath), githubRepo, IsDefault: true, PathNotice: null);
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
        AddIfValid(paths.MobaDevRepoPath, roots);
        AddIfValid(options.MobaFlowRepoPath, roots);
        AddIfValid(options.MobaDevRepoPath, roots);
        AddIfValid(config?.BaseDirectory, roots);

        if (!string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath) && Directory.Exists(paths.MobaFlowRepoPath))
        {
            AddIfValid(Directory.GetParent(Path.GetFullPath(paths.MobaFlowRepoPath))?.FullName, roots);
        }

        if (!string.IsNullOrWhiteSpace(paths.MobaDevRepoPath) && Directory.Exists(paths.MobaDevRepoPath))
        {
            AddIfValid(Directory.GetParent(Path.GetFullPath(paths.MobaDevRepoPath))?.FullName, roots);
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? TryResolveConfigFilePath(DashboardOptions options, ResolvedDashboardPaths paths)
    {
        var explicitPath = !string.IsNullOrWhiteSpace(options.SwarmConfigPath)
            ? options.SwarmConfigPath.Trim()
            : Environment.GetEnvironmentVariable("MOBADEV_SWARM_CONFIG")?.Trim();

        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var fullExplicit = Path.GetFullPath(explicitPath);
            return File.Exists(fullExplicit) && PathWhitelistGuard.IsAllowedFilePath(fullExplicit)
                ? fullExplicit
                : null;
        }

        if (!string.IsNullOrWhiteSpace(paths.MobaDevRepoPath))
        {
            var localConfig = Path.Combine(paths.MobaDevRepoPath, "swarm.config.json");
            if (File.Exists(localConfig) && PathWhitelistGuard.IsAllowedFilePath(localConfig))
            {
                return localConfig;
            }

            var presetConfig = Path.Combine(paths.MobaDevRepoPath, "presets", "mobaflow.swarm.json");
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
        AddParentCandidate(paths.MobaDevRepoPath, candidates);

        // Handle worktree checkouts like <ReposRoot>/MOBAdev/artifacts/worktrees/<branch>
        if (!string.IsNullOrWhiteSpace(paths.MobaDevRepoPath))
        {
            var current = new DirectoryInfo(Path.GetFullPath(paths.MobaDevRepoPath));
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
            if (!Directory.Exists(candidate))
            {
                continue;
            }

            if (Directory.Exists(Path.Combine(candidate, "MOBAflow")) ||
                Directory.Exists(Path.Combine(candidate, "SentiX")) ||
                Directory.Exists(Path.Combine(candidate, "MOBAdev")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void AddParentCandidate(string path, List<string> candidates)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return;
        }

        var parent = Directory.GetParent(Path.GetFullPath(path));
        if (parent is not null)
        {
            candidates.Add(parent.FullName);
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
            if (PathWhitelistGuard.IsAllowedDirectoryPath(candidate, allowedRoots))
            {
                return (Path.GetFullPath(candidate), null);
            }

            if (Directory.Exists(candidate))
            {
                blockedByGuard = true;
            }
        }

        if ((workspaceId.Equals("mobadev", StringComparison.OrdinalIgnoreCase) ||
             workspaceId.Equals("aiswarmx", StringComparison.OrdinalIgnoreCase)) &&
            PathWhitelistGuard.IsAllowedDirectoryPath(paths.MobaDevRepoPath, allowedRoots))
        {
            return (Path.GetFullPath(paths.MobaDevRepoPath), null);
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
        if (workspaceId.Equals("sentix", StringComparison.OrdinalIgnoreCase)) return 1;
        if (workspaceId.Equals("mobadev", StringComparison.OrdinalIgnoreCase) ||
            workspaceId.Equals("aiswarmx", StringComparison.OrdinalIgnoreCase)) return 2;
        return 3;
    }

    private static string MapGitHubRepository(string githubRepository)
    {
        if (githubRepository.Equals("ahuelsmann/MOBAdev", StringComparison.OrdinalIgnoreCase))
        {
            return "ahuelsmann/AISwarmX";
        }

        return githubRepository;
    }

    private static string InferWorkspaceIdFromRepoName(string repoName)
    {
        var lower = repoName.Trim().ToLowerInvariant();
        if (lower is "mobadev" or "aiswarmx")
        {
            return "mobadev";
        }

        return lower;
    }

    private async Task<WorkspaceGitResult> InspectWorkspaceGitAsync(
        ResolvedWorkspace ws,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ws.RepoPath) || !Directory.Exists(ws.RepoPath))
        {
            return new WorkspaceGitResult(
                RepoAvailable: false,
                HeadShort: null,
                HeadSubject: null,
                HeadCommittedAtUtc: null,
                ActiveWorktrees: [],
                Shipped24h: [],
                Commits24hCount: 0,
                StatusNotice: ws.PathNotice);
        }

        var worktreeTask = ReadActiveWorktreesAsync(ws.RepoPath, cancellationToken);
        var log24hTask = ReadCommitsAsync(ws, since24Hours: true, limit: 12, cancellationToken);
        var revCountTask = ReadCommitCount24hAsync(ws.RepoPath, cancellationToken);

        await Task.WhenAll(worktreeTask, log24hTask, revCountTask).ConfigureAwait(false);

        var (worktrees, worktreeError) = worktreeTask.Result;
        var (commits24h, logError) = log24hTask.Result;
        var (revCount, revCountError) = revCountTask.Result;

        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(worktreeError)) errors.Add(worktreeError);
        if (!string.IsNullOrWhiteSpace(logError)) errors.Add(logError);
        if (!string.IsNullOrWhiteSpace(revCountError)) errors.Add(revCountError);

        string? headShort = null;
        string? headSubject = null;
        DateTimeOffset? headCommittedAtUtc = null;

        if (commits24h.Count > 0)
        {
            headShort = commits24h[0].ShortSha;
            headSubject = commits24h[0].Subject;
            headCommittedAtUtc = commits24h[0].CommittedAtUtc;
        }
        else if (string.IsNullOrWhiteSpace(logError))
        {
            var (latest, latestError) = await ReadCommitsAsync(ws, since24Hours: false, limit: 1, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(latestError))
            {
                errors.Add(latestError);
            }
            else if (latest.Count > 0)
            {
                headShort = latest[0].ShortSha;
                headSubject = latest[0].Subject;
                headCommittedAtUtc = latest[0].CommittedAtUtc;
            }
        }

        var accurateCount = revCount.HasValue
            ? Math.Max(revCount.Value, commits24h.Count)
            : commits24h.Count;

        return new WorkspaceGitResult(
            RepoAvailable: true,
            HeadShort: headShort,
            HeadSubject: headSubject,
            HeadCommittedAtUtc: headCommittedAtUtc,
            ActiveWorktrees: worktrees,
            Shipped24h: commits24h,
            Commits24hCount: accurateCount,
            StatusNotice: errors.Count > 0 ? string.Join("; ", errors) : null);
    }

    private Task<CommandResult> RunSafeGitAsync(
        string repoPath,
        IReadOnlyList<string> gitSubArgs,
        CancellationToken cancellationToken)
    {
        var args = new List<string>(6 + gitSubArgs.Count)
        {
            "-c",
            "core.fsmonitor=false",
            "-c",
            "core.hooksPath=",
            "-C",
            repoPath
        };
        args.AddRange(gitSubArgs);

        return _commandRunner.RunAsync(
            "git",
            args,
            workingDirectory: null,
            timeout: GitTimeout,
            cancellationToken);
    }

    private async Task<(List<WorktreeInfo> Worktrees, string? Error)> ReadActiveWorktreesAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunSafeGitAsync(repoPath, ["worktree", "list", "--porcelain"], cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return ([], FormatGitFailure("git worktree list", result));
        }

        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            return ([], null);
        }

        var normalizedRoot = NormalizeSlashes(repoPath).TrimEnd('/');
        var list = new List<WorktreeInfo>();

        string? currentPath = null;
        var currentHead = string.Empty;
        var currentBranch = "(detached)";

        void Flush()
        {
            if (currentPath is null)
            {
                return;
            }

            var normalizedPath = NormalizeSlashes(currentPath.Trim()).TrimEnd('/');
            var isMain = string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(currentBranch, "main", StringComparison.OrdinalIgnoreCase);

            if (!isMain)
            {
                var folderName = !string.IsNullOrEmpty(normalizedRoot) &&
                                 normalizedPath.StartsWith(normalizedRoot + "/", StringComparison.OrdinalIgnoreCase)
                    ? normalizedPath[(normalizedRoot.Length + 1)..]
                    : Path.GetFileName(normalizedPath);

                list.Add(new WorktreeInfo(
                    FolderName: folderName,
                    Branch: currentBranch,
                    HeadShort: currentHead.Length > 8 ? currentHead[..8] : currentHead,
                    IsMain: false,
                    Status: "active",
                    LinkedPrNumber: null,
                    IsDirty: false));
            }

            currentPath = null;
            currentHead = string.Empty;
            currentBranch = "(detached)";
        }

        var normalizedStdOut = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalizedStdOut.Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                Flush();
                continue;
            }

            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                currentPath = line["worktree ".Length..].Trim();
            }
            else if (line.StartsWith("HEAD ", StringComparison.Ordinal))
            {
                currentHead = line["HEAD ".Length..].Trim();
            }
            else if (line.StartsWith("branch ", StringComparison.Ordinal))
            {
                var fullRef = line["branch ".Length..].Trim();
                currentBranch = fullRef.StartsWith("refs/heads/", StringComparison.Ordinal)
                    ? fullRef["refs/heads/".Length..]
                    : fullRef;
            }
        }

        Flush();
        return (list, null);
    }

    private async Task<(int? Count, string? Error)> ReadCommitCount24hAsync(
        string repoPath,
        CancellationToken cancellationToken)
    {
        var result = await RunSafeGitAsync(
            repoPath,
            ["rev-list", "--count", "--since=24.hours.ago", "HEAD"],
            cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return (null, FormatGitFailure("git rev-list", result));
        }

        if (int.TryParse(result.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
        {
            return (parsed, null);
        }

        return (null, null);
    }

    private async Task<(List<ShippedCommitInfo> Commits, string? Error)> ReadCommitsAsync(
        ResolvedWorkspace ws,
        bool since24Hours,
        int limit,
        CancellationToken cancellationToken)
    {
        var args = new List<string>
        {
            "log",
            "-n",
            limit.ToString(CultureInfo.InvariantCulture)
        };

        if (since24Hours)
        {
            args.Add("--since=24 hours ago");
        }

        args.Add("--format=%H%x09%h%x09%cI%x09%s");

        var result = await RunSafeGitAsync(ws.RepoPath, args, cancellationToken).ConfigureAwait(false);

        if (!result.Succeeded)
        {
            return ([], FormatGitFailure("git log", result));
        }

        if (string.IsNullOrWhiteSpace(result.StdOut))
        {
            return ([], null);
        }

        var commits = new List<ShippedCommitInfo>();
        var normalizedStdOut = result.StdOut.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        foreach (var rawLine in normalizedStdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Split('\t', 4);
            if (parts.Length < 4)
            {
                continue;
            }

            var sha = parts[0].Trim();
            var shortSha = parts[1].Trim();
            var dateRaw = parts[2].Trim();
            var subject = parts[3].Trim();

            if (string.IsNullOrWhiteSpace(sha) || string.IsNullOrWhiteSpace(shortSha))
            {
                continue;
            }

            var committedAt = DateTimeOffset.TryParse(
                dateRaw,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed)
                ? parsed
                : DateTimeOffset.UtcNow;

            var commitUrl = $"https://github.com/{ws.GitHubRepository}/commit/{sha}";
            commits.Add(new ShippedCommitInfo(
                WorkspaceId: ws.WorkspaceId,
                ProjectName: ws.DisplayName,
                GitHubRepository: ws.GitHubRepository,
                CommitSha: sha,
                ShortSha: shortSha,
                Subject: subject,
                CommittedAtUtc: committedAt,
                CommitUrl: commitUrl));
        }

        return (commits, null);
    }

    private static string FormatGitFailure(string operation, CommandResult result)
    {
        if (result.TimedOut)
        {
            return $"{operation} timed out";
        }

        if (result.NotFound)
        {
            return $"{operation}: git executable not found";
        }

        var detail = string.IsNullOrWhiteSpace(result.StdErr) ? $"exit {result.ExitCode}" : result.StdErr.Trim();
        return $"{operation} failed ({detail})";
    }

    internal static TriFamilyCoverageInfo BuildFamilyCoverage(
        IReadOnlyList<ProjectSubTaskInfo> subTasks,
        IReadOnlyList<SwarmBusSessionInfo> sessions)
    {
        var openAi = false;
        var claude = false;
        var gemini = false;

        void Mark(string? family)
        {
            switch (family?.Trim().ToLowerInvariant())
            {
                case "openai": openAi = true; break;
                case "claude": claude = true; break;
                case "gemini": gemini = true; break;
            }
        }

        foreach (var task in subTasks)
        {
            Mark(task.AssignedFamily);
        }

        foreach (var session in sessions)
        {
            if (string.Equals(session.EffectiveState, "idle", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var model = session.Model ?? string.Empty;
            if (model.Contains("gpt", StringComparison.OrdinalIgnoreCase) ||
                model.Contains("codex", StringComparison.OrdinalIgnoreCase))
            {
                openAi = true;
            }
            else if (model.Contains("claude", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("opus", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("sonnet", StringComparison.OrdinalIgnoreCase) ||
                     model.Contains("haiku", StringComparison.OrdinalIgnoreCase))
            {
                claude = true;
            }
            else if (model.Contains("gemini", StringComparison.OrdinalIgnoreCase))
            {
                gemini = true;
            }
        }

        var risk = "M";
        if (subTasks.Count > 0)
        {
            risk = subTasks.Any(t => string.Equals(t.RiskClass, "H", StringComparison.OrdinalIgnoreCase)) ? "H"
                : subTasks.All(t => string.Equals(t.RiskClass, "L", StringComparison.OrdinalIgnoreCase)) ? "L"
                : "M";
        }

        return new TriFamilyCoverageInfo(openAi, claude, gemini, risk);
    }

    private static List<VirtualMasterSeatInfo> BuildSeats(
        List<SwarmBusSessionInfo> wsSessions,
        SwarmBusProjectStateInfo? wsProjectState,
        List<SwarmBusLockInfo> wsLocks,
        List<SwarmBusMessageInfo> wsMessages,
        DateTimeOffset now)
    {
        var leadSeatId = wsProjectState is { IsLeadActive: true }
            ? MapAgentToSeatId(wsProjectState.LeadAgent)
            : null;

        var seats = new List<VirtualMasterSeatInfo>(CanonicalSeats.Length);
        foreach (var template in CanonicalSeats)
        {
            var session = wsSessions
                .Where(s => string.Equals(MapAgentToSeatId(s.Agent), template.SeatId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => !s.EffectiveState.Equals("idle", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(s => s.UpdatedAtUtc)
                .FirstOrDefault();

            var seatLocks = wsLocks
                .Where(l => string.Equals(MapAgentToSeatId(l.Agent), template.SeatId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var activeLockCount = seatLocks.Count;
            var isLead = string.Equals(leadSeatId, template.SeatId, StringComparison.OrdinalIgnoreCase);

            var model = !string.IsNullOrWhiteSpace(session?.Model)
                ? session.Model!
                : template.DefaultModel;

            var effectiveState = session?.EffectiveState ?? "idle";
            var activity = session?.Activity;
            var issueNumber = session?.IssueNumber;
            var branch = session?.Branch;
            var lastUpdatedUtc = session?.UpdatedAtUtc;

            if (activeLockCount > 0 && effectiveState.Equals("idle", StringComparison.OrdinalIgnoreCase))
            {
                effectiveState = "building";
                activity = $"Holding {activeLockCount} path lock(s)";
                lastUpdatedUtc ??= seatLocks.Max(l => l.ClaimedAtUtc);
            }
            else if (effectiveState.Equals("idle", StringComparison.OrdinalIgnoreCase))
            {
                var cutoff = now - RecentMessageActivityWindow;
                var recentMsg = wsMessages
                    .Where(m =>
                        string.Equals(MapAgentToSeatId(m.Sender), template.SeatId, StringComparison.OrdinalIgnoreCase) &&
                        m.CreatedAtUtc >= cutoff)
                    .OrderByDescending(m => m.CreatedAtUtc)
                    .FirstOrDefault();

                if (recentMsg is not null)
                {
                    activity = $"[{recentMsg.Topic}] -> {recentMsg.Recipient}";
                    if (!lastUpdatedUtc.HasValue || recentMsg.CreatedAtUtc > lastUpdatedUtc.Value)
                    {
                        lastUpdatedUtc = recentMsg.CreatedAtUtc;
                    }
                }
            }

            seats.Add(new VirtualMasterSeatInfo(
                SeatId: template.SeatId,
                Tool: template.Tool,
                Profile: template.Profile,
                DisplayName: template.DisplayName,
                Model: model,
                EffectiveState: effectiveState,
                IsLead: isLead,
                Activity: activity,
                IssueNumber: issueNumber,
                Branch: branch,
                ActiveLockCount: activeLockCount,
                LastUpdatedUtc: lastUpdatedUtc));
        }

        return seats;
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
            NormalizeWorkspaceAlias(recordWorkspaceId),
            NormalizeWorkspaceAlias(podWorkspaceId),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeWorkspaceAlias(string workspaceId)
    {
        var trimmed = workspaceId.Trim();
        if (trimmed.Equals("aiswarmx", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("mobadev", StringComparison.OrdinalIgnoreCase))
        {
            return "mobadev";
        }

        return trimmed;
    }

    private static string? MapAgentToSeatId(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
        {
            return null;
        }

        var lower = agent.Trim().ToLowerInvariant();
        if (lower.Contains("antigravity", StringComparison.Ordinal) ||
            lower.Contains("gemini", StringComparison.Ordinal))
        {
            return "antigravity-gemini";
        }

        if (lower.Contains("codex", StringComparison.Ordinal) ||
            lower.Contains("chatgpt", StringComparison.Ordinal) ||
            lower.Contains("gpt", StringComparison.Ordinal))
        {
            return "codex";
        }

        if (lower.Contains("claude", StringComparison.Ordinal) ||
            lower.Contains("opus", StringComparison.Ordinal))
        {
            return "claude-opus";
        }

        return null;
    }

    private static string NormalizeSlashes(string path) => path.Replace('\\', '/');

    private sealed record SeatTemplate(
        string SeatId,
        string Tool,
        string Profile,
        string DisplayName,
        string DefaultModel);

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

    private sealed record WorkspaceGitResult(
        bool RepoAvailable,
        string? HeadShort,
        string? HeadSubject,
        DateTimeOffset? HeadCommittedAtUtc,
        IReadOnlyList<WorktreeInfo> ActiveWorktrees,
        IReadOnlyList<ShippedCommitInfo> Shipped24h,
        int Commits24hCount,
        string? StatusNotice);
}

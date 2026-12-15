using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Configuration;

public sealed partial class DashboardOptions
{
    /// <summary>
    /// Resolves effective repository and local tool paths without hardcoding user-specific paths in code.
    /// </summary>
    public ResolvedDashboardPaths ResolvePaths()
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var agentsFlowPath = ResolveAgentsFlowRepoPath(AgentsFlowRepoPath);

        var mobaFlowPath = !string.IsNullOrWhiteSpace(MobaFlowRepoPath)
            ? Path.GetFullPath(MobaFlowRepoPath)
            : ResolveDefaultWorkspaceRepoPath(agentsFlowPath, GitHubRepository);

        var claudeHome = ResolveOrDefault(ClaudeHomePath, Path.Combine(userProfile, ".claude"));
        var codexHome = ResolveOrDefault(CodexHomePath, Path.Combine(userProfile, ".codex"));
        var antigravityHome = ResolveOrDefault(AntigravityHomePath, Path.Combine(userProfile, ".gemini", "antigravity"));
        var geminiConfig = ResolveOrDefault(GeminiConfigPath, Path.Combine(userProfile, ".gemini", "config"));
        var defaultStaticWebRoot = string.IsNullOrEmpty(agentsFlowPath)
            ? string.Empty
            : Path.Combine(agentsFlowPath, "src", "AGENTSflow.Dashboard.Web", "dist");
        var staticWebRoot = ResolveStaticWebRootPath(StaticWebRootPath, agentsFlowPath, defaultStaticWebRoot);
        var v2BusDb = AgentsFlowEnvironment.ResolveAppDataFilePath(localAppData, "swarm-bus-v2.db");
        var legacyBusDb = AgentsFlowEnvironment.ResolveAppDataFilePath(localAppData, "swarm-bus.db");
        var defaultBusDb = File.Exists(v2BusDb) || !File.Exists(legacyBusDb) ? v2BusDb : legacyBusDb;
        var swarmBusDbPath = ResolveOrDefault(
            SwarmBusDbPath,
            defaultBusDb);

        var basePaths = new ResolvedDashboardPaths(
            agentsFlowPath,
            mobaFlowPath,
            claudeHome,
            codexHome,
            antigravityHome,
            geminiConfig,
            staticWebRoot,
            swarmBusDbPath);

        var resolvedWorkspaces = Providers.MultiWorkspaceProvider.ResolveWorkspaces(this, basePaths)
            .Select(static ws => new ResolvedWorkspaceInfo(
                WorkspaceIdAliases.Normalize(ws.WorkspaceId),
                ws.DisplayName,
                ws.RepoPath,
                ws.GitHubRepository,
                ws.GitHubProjectOwner ?? string.Empty,
                ws.GitHubProjectNumber,
                ws.CodeWipLimit))
            .ToList();

        return basePaths with { Workspaces = resolvedWorkspaces };
    }

    private static string ResolveOrDefault(string configuredPath, string fallbackPath)
    {
        return string.IsNullOrWhiteSpace(configuredPath)
            ? fallbackPath
            : Path.GetFullPath(configuredPath);
    }

    private static string ResolveStaticWebRootPath(string configuredPath, string agentsFlowPath, string defaultStaticWebRoot)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return defaultStaticWebRoot;
        }

        var fullConfigured = Path.GetFullPath(configuredPath);
        if (string.IsNullOrEmpty(agentsFlowPath) || !Directory.Exists(defaultStaticWebRoot))
        {
            return fullConfigured;
        }

        var retiredParent = Path.GetFullPath(Path.Combine(agentsFlowPath, "dashboard", "src"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var rootComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (fullConfigured.StartsWith(retiredParent, rootComparison))
        {
            var relative = fullConfigured[retiredParent.Length..]
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 2 &&
                string.Equals(segments[1], "dist", StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(segments[0], "AGENTSflow.Dashboard.Web", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[0], "AISwarmX.Dashboard.Web", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(segments[0], "MobaDev.Dashboard.Web", StringComparison.OrdinalIgnoreCase)))
            {
                return defaultStaticWebRoot;
            }
        }

        return fullConfigured;
    }

    private static string ResolveAgentsFlowRepoPath(string configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.GetFullPath(configuredPath);
        }

        foreach (var seed in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var found = WalkUpForAgentsFlowRoot(seed);
            if (!string.IsNullOrEmpty(found))
            {
                return found;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private static string WalkUpForAgentsFlowRoot(string startDirectory)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (current is not null)
        {
            var manifestPath = Path.Combine(current.FullName, "manifest.md");
            var agentsPath = Path.Combine(current.FullName, "agents");
            if (File.Exists(manifestPath) && Directory.Exists(agentsPath))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return string.Empty;
    }

    /// <summary>
    /// Derives the default workspace checkout as a sibling of the AGENTSflow root named after the
    /// repository segment of <paramref name="gitHubRepository"/> (<c>owner/MyRepo</c> -> <c>../MyRepo</c>).
    /// Returns <see cref="string.Empty"/> (fail-closed, no invented repository name) when either input is unusable.
    /// </summary>
    private static string ResolveDefaultWorkspaceRepoPath(string agentsFlowPath, string gitHubRepository)
    {
        if (string.IsNullOrWhiteSpace(agentsFlowPath) || string.IsNullOrWhiteSpace(gitHubRepository))
        {
            return string.Empty;
        }

        var segments = gitHubRepository.Trim().Split('/');
        if (segments.Length != 2 || !IsSafeRepositorySegment(segments[0]) || !IsSafeRepositorySegment(segments[1]))
        {
            return string.Empty;
        }

        var parent = Directory.GetParent(agentsFlowPath);
        return parent is null ? string.Empty : Path.Combine(parent.FullName, segments[1]);
    }

    /// <summary>
    /// Fail-closed check for a single <c>owner</c> or <c>repo</c> segment used as a filesystem folder name.
    /// Rejects empty or whitespace-padded segments, dots-only segments (<c>.</c>, <c>..</c>, <c>...</c>),
    /// trailing dots (silently stripped by Win32), any character outside the GitHub-safe ASCII set
    /// <c>[A-Za-z0-9._-]</c> (this also rejects Unicode look-alikes such as <c>COM¹</c> or <c>LPT².log</c>,
    /// which Win32 treats as reserved device names, and non-ASCII spoofing) and Windows reserved device
    /// names (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM1</c>-<c>COM9</c>, <c>LPT1</c>-<c>LPT9</c>),
    /// both bare and followed by an extension such as <c>NUL.txt</c>.
    /// </summary>
    private static bool IsSafeRepositorySegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment) ||
            !string.Equals(segment, segment.Trim(), StringComparison.Ordinal) ||
            segment.EndsWith('.'))
        {
            return false;
        }

        foreach (var ch in segment)
        {
            if (!IsGitHubSafeSegmentChar(ch))
            {
                return false;
            }
        }

        return !IsWindowsReservedDeviceName(segment);
    }

    private static bool IsGitHubSafeSegmentChar(char ch)
    {
        return char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '-';
    }

    private static bool IsWindowsReservedDeviceName(string segment)
    {
        var dotIndex = segment.IndexOf('.', StringComparison.Ordinal);
        var stem = (dotIndex >= 0 ? segment[..dotIndex] : segment).TrimEnd(' ');

        if (stem.Length == 3)
        {
            return stem.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                   stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                   stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                   stem.Equals("NUL", StringComparison.OrdinalIgnoreCase);
        }

        return stem.Length == 4 &&
               (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
                stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) &&
               stem[3] is >= '1' and <= '9';
    }

    /// <summary>
    /// Resolves the repositories monitored for workflow runs: the explicit <see cref="MonitoredRepositories"/>
    /// list (multi-workspace snapshots set it per workspace), otherwise only <see cref="GitHubRepository"/>.
    /// No personal or repository-specific repositories are hardcoded.
    /// </summary>
    public IReadOnlyList<string> ResolveMonitoredRepositories()
    {
        IEnumerable<string> seeds = MonitoredRepositories.Length > 0
            ? MonitoredRepositories
            : [GitHubRepository];

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in seeds)
        {
            var trimmed = raw?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }

        if (result.Count == 0 && !string.IsNullOrWhiteSpace(GitHubRepository))
        {
            result.Add(GitHubRepository.Trim());
        }

        return result;
    }
}

/// <summary>
/// Resolved metadata and filesystem checkout path for an individual configured workspace.
/// </summary>
public sealed record ResolvedWorkspaceInfo(
    string WorkspaceId,
    string DisplayName,
    string RepoPath,
    string GitHubRepository,
    string GitHubProjectOwner = "",
    int GitHubProjectNumber = 0,
    int CodeWipLimit = 3);

/// <summary>
/// Resolved effective filesystem paths for the dashboard providers.
/// </summary>
public sealed record ResolvedDashboardPaths(
    string AgentsFlowRepoPath,
    string MobaFlowRepoPath,
    string ClaudeHomePath,
    string CodexHomePath,
    string AntigravityHomePath,
    string GeminiConfigPath,
    string StaticWebRootPath,
    string SwarmBusDbPath = "",
    IReadOnlyList<ResolvedWorkspaceInfo>? Workspaces = null);

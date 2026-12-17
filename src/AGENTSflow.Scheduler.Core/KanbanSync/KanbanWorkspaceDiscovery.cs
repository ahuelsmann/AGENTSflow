using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// Discovers configured workspaces with GitHub ProjectV2 bindings from <c>swarm.config.json</c>
/// (respecting <c>AGENTSFLOW_SWARM_CONFIG</c> and <c>${ENV_VAR}</c> expansion) for Kanban auto-sync.
/// </summary>
public static partial class KanbanWorkspaceDiscovery
{
    [GeneratedRegex(@"\$\{(?<name>[A-Za-z0-9_]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex EnvPlaceholderRegex();

    public static IReadOnlyList<KanbanWorkspaceConfig> DiscoverWorkspaces(string? workingDirectory = null)
    {
        var configPath = ResolveSwarmConfigPath(workingDirectory);
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return [];
        }

        return LoadFromSwarmConfigFile(configPath);
    }

    public static IReadOnlyList<KanbanWorkspaceConfig> LoadFromSwarmConfigFile(
        string configPath,
        IReadOnlyDictionary<string, string?>? envOverrides = null)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            return [];
        }

        var results = new List<KanbanWorkspaceConfig>();
        var configDir = Path.GetDirectoryName(Path.GetFullPath(configPath));
        try
        {
            using var stream = File.OpenRead(configPath);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("workspaces", out var workspacesEl) ||
                workspacesEl.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (var ws in workspacesEl.EnumerateArray())
            {
                if (ws.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = GetString(ws, "id");
                var displayName = GetString(ws, "displayName") ?? id;
                var repoPathRaw = GetString(ws, "repoPath");
                var ghRepo = GetString(ws, "githubRepository");
                var ghOwnerRaw = GetString(ws, "githubProjectOwner");
                var ghNumber = TryReadPositiveInt(ws, "githubProjectNumber");
                var wipParsed = TryReadPositiveInt(ws, "codeWipLimit");
                var wipLimit = wipParsed > 0 ? wipParsed : KanbanSyncConstants.DefaultWipWarningThreshold;

                if (string.IsNullOrWhiteSpace(id) ||
                    string.IsNullOrWhiteSpace(ghRepo) ||
                    string.IsNullOrWhiteSpace(ghOwnerRaw) ||
                    ghNumber <= 0)
                {
                    continue;
                }

                var owner = ExpandPlaceholders(ghOwnerRaw, envOverrides, out var ownerUnresolved);
                if (ownerUnresolved || string.IsNullOrWhiteSpace(owner))
                {
                    continue;
                }

                var repoPath = ResolveSafeRepoPath(repoPathRaw, configDir, envOverrides);

                results.Add(new KanbanWorkspaceConfig(
                    WorkspaceId: WorkspaceIdAliases.Normalize(id),
                    DisplayName: displayName!,
                    RepoPath: repoPath,
                    GitHubRepository: ghRepo.Trim(),
                    GitHubProjectOwner: owner.Trim(),
                    GitHubProjectNumber: ghNumber,
                    CodeWipLimit: wipLimit));
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return results;
    }

    private static int TryReadPositiveInt(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el))
        {
            return 0;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var num) && num > 0)
        {
            return num;
        }

        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var parsed) && parsed > 0)
        {
            return parsed;
        }

        return 0;
    }

    private static string ResolveSafeRepoPath(
        string? repoPathRaw,
        string? configDir,
        IReadOnlyDictionary<string, string?>? envOverrides)
    {
        if (string.IsNullOrWhiteSpace(repoPathRaw) || ContainsUnsafePathSegment(repoPathRaw))
        {
            return string.Empty;
        }

        var expanded = ExpandPlaceholders(repoPathRaw, envOverrides, out var unresolved);
        if (unresolved || string.IsNullOrWhiteSpace(expanded) || ContainsUnsafePathSegment(expanded))
        {
            return string.Empty;
        }

        if (expanded.Contains(':', StringComparison.Ordinal) && !Path.IsPathFullyQualified(expanded))
        {
            return string.Empty;
        }

        if (Path.IsPathRooted(expanded) && !Path.IsPathFullyQualified(expanded))
        {
            return string.Empty;
        }

        string candidate;
        try
        {
            candidate = Path.IsPathFullyQualified(expanded)
                ? Path.GetFullPath(expanded)
                : string.IsNullOrWhiteSpace(configDir)
                    ? string.Empty
                    : Path.GetFullPath(Path.Combine(configDir, expanded));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(candidate) || HasReparsePointSegment(candidate))
        {
            return string.Empty;
        }

        return candidate;
    }

    private static bool ContainsUnsafePathSegment(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Any(static s => s == ".." || s.EndsWith(":..", StringComparison.Ordinal) || s.EndsWith("..", StringComparison.Ordinal));

    private static bool HasReparsePointSegment(string fullPath)
    {
        try
        {
            var current = new DirectoryInfo(fullPath);
            while (current is not null)
            {
                if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }

                if (File.Exists(current.FullName) &&
                    (File.GetAttributes(current.FullName) & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }

                current = current.Parent;
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static string? ResolveSwarmConfigPath(string? workingDirectory)
    {
        var envConfig = AgentsFlowEnvironment.GetVariable("AGENTSFLOW_SWARM_CONFIG");
        if (!string.IsNullOrWhiteSpace(envConfig))
        {
            return Path.GetFullPath(envConfig);
        }

        var startDir = string.IsNullOrWhiteSpace(workingDirectory) ? Directory.GetCurrentDirectory() : workingDirectory;
        var current = new DirectoryInfo(Path.GetFullPath(startDir));
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "swarm.config.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }

    private static string ExpandPlaceholders(
        string raw,
        IReadOnlyDictionary<string, string?>? envOverrides,
        out bool hasUnresolved)
    {
        var unresolved = false;
        var expanded = EnvPlaceholderRegex().Replace(raw, match =>
        {
            var name = match.Groups["name"].Value;
            string? value = null;
            if (envOverrides is null || !envOverrides.TryGetValue(name, out value))
            {
                value = Environment.GetEnvironmentVariable(name);
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                unresolved = true;
                return match.Value;
            }

            return value;
        });

        hasUnresolved = unresolved;
        return unresolved ? string.Empty : expanded;
    }

    private static string? GetString(JsonElement obj, string propName) =>
        obj.TryGetProperty(propName, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    public static bool LocalGitCheckoutMatchesRepository(string repoPath, string githubRepository)
    {
        if (string.IsNullOrWhiteSpace(repoPath) || string.IsNullOrWhiteSpace(githubRepository) || ContainsUnsafePathSegment(repoPath))
        {
            return false;
        }

        try
        {
            var fullRepo = Path.GetFullPath(repoPath);
            if (!Directory.Exists(fullRepo) || HasReparsePointSegment(fullRepo))
            {
                return false;
            }

            var repoParent = Path.GetDirectoryName(fullRepo) ?? fullRepo;
            var gitEntry = Path.Combine(fullRepo, ".git");
            var gitDir = Directory.Exists(gitEntry) ? gitEntry : null;
            if (gitDir is null && File.Exists(gitEntry) && !HasReparsePointSegment(gitEntry))
            {
                var line = File.ReadLines(gitEntry).FirstOrDefault()?.Trim();
                if (line?.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var raw = line["gitdir:".Length..].Trim();
                    gitDir = Path.IsPathRooted(raw) ? raw : Path.GetFullPath(Path.Combine(fullRepo, raw));
                }
            }

            if (string.IsNullOrWhiteSpace(gitDir) ||
                !Directory.Exists(gitDir) ||
                HasReparsePointSegment(gitDir) ||
                (!IsContainedWithin(gitDir, fullRepo) && !IsContainedWithin(gitDir, repoParent)))
            {
                return false;
            }

            var configPath = Path.Combine(gitDir, "config");
            var commondirFile = Path.Combine(gitDir, "commondir");
            if (!File.Exists(configPath) && File.Exists(commondirFile) && !HasReparsePointSegment(commondirFile))
            {
                var rel = File.ReadAllText(commondirFile).Trim();
                var commonDir = Path.IsPathRooted(rel) ? rel : Path.GetFullPath(Path.Combine(gitDir, rel));
                if (!Directory.Exists(commonDir) ||
                    HasReparsePointSegment(commonDir) ||
                    (!IsContainedWithin(commonDir, fullRepo) && !IsContainedWithin(commonDir, repoParent)))
                {
                    return false;
                }

                configPath = Path.Combine(commonDir, "config");
            }

            if (!File.Exists(configPath) || HasReparsePointSegment(configPath))
            {
                return false;
            }

            var expectedSlug = githubRepository.Trim().TrimEnd('/');
            var inOrigin = false;
            foreach (var rawLine in File.ReadLines(configPath))
            {
                var trimmed = rawLine.Trim();
                if (trimmed.StartsWith('['))
                {
                    inOrigin = string.Equals(trimmed, "[remote \"origin\"]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (inOrigin)
                {
                    var eqIdx = trimmed.IndexOf('=');
                    if (eqIdx <= 0 || !string.Equals(trimmed[..eqIdx].Trim(), "url", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var url = trimmed[(eqIdx + 1)..].Trim().TrimEnd('/');
                    if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
                    {
                        url = url[..^4].TrimEnd('/');
                    }

                    if (url.Equals($"https://github.com/{expectedSlug}", StringComparison.OrdinalIgnoreCase) ||
                        url.Equals($"http://github.com/{expectedSlug}", StringComparison.OrdinalIgnoreCase) ||
                        url.Equals($"ssh://git@github.com/{expectedSlug}", StringComparison.OrdinalIgnoreCase) ||
                        url.Equals($"git@github.com:{expectedSlug}", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsContainedWithin(string candidatePath, string rootPath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullCandidate = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(fullCandidate, fullRoot, comparison) ||
               fullCandidate.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
    }
}

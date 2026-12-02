using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace AGENTSflow.Dashboard.Api.Configuration;

/// <summary>
/// Configuration options for the read-only AGENTSflow Agent Network Dashboard.
/// </summary>
public sealed class DashboardOptions
{
    public const string SectionName = "Dashboard";
    public const int DefaultBusyIdleAfterMinutes = 10;

    public string BindUrl { get; set; } = "http://127.0.0.1:5179";
    public string AgentsFlowRepoPath { get; set; } = string.Empty;
    public string MobaFlowRepoPath { get; set; } = string.Empty;
    public string ClaudeHomePath { get; set; } = string.Empty;
    public string CodexHomePath { get; set; } = string.Empty;
    public string AntigravityHomePath { get; set; } = string.Empty;
    public string GeminiConfigPath { get; set; } = string.Empty;
    public string GitHubRepository { get; set; } = string.Empty;
    public string[] MonitoredRepositories { get; set; } = [];
    public int GitHubProjectNumber { get; set; }
    public string GitHubProjectOwner { get; set; } = string.Empty;
    public int LocalCacheTtlSeconds { get; set; } = 8;
    public int GitHubCacheTtlSeconds { get; set; } = 45;
    public int BusyIdleAfterMinutes { get; set; } = DefaultBusyIdleAfterMinutes;
    public string StaticWebRootPath { get; set; } = string.Empty;
    public string SwarmBusDbPath { get; set; } = string.Empty;
    public string SwarmConfigPath { get; set; } = string.Empty;
    public string WorkspaceId { get; set; } = string.Empty;

    /// <summary>
    /// Resolves effective <see cref="DashboardOptions"/> by optionally loading a <see cref="SwarmConfig"/>
    /// from <see cref="SwarmConfigPath"/> (or <c>AGENTSFLOW_SWARM_CONFIG</c>, deprecated <c>MOBADEV_SWARM_CONFIG</c>), a <c>swarm.config.json</c>
    /// in the AGENTSflow root, or <c>presets/mobaflow.swarm.json</c> when core workspace settings remain at defaults,
    /// while preserving any explicit overrides configured by callers or appsettings.
    /// </summary>
    public DashboardOptions ResolveWithSwarmConfig(
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        IReadOnlySet<string>? explicitOverrideKeys = null)
    {
        var effectiveConfigPath = ResolveOptionOrEnvironment(SwarmConfigPath, "AGENTSFLOW_SWARM_CONFIG", environmentVariables);
        var effectiveWorkspaceId = ResolveOptionOrEnvironment(WorkspaceId, "AGENTSFLOW_SWARM_WORKSPACE", environmentVariables);

        var agentsFlowRoot = ResolveAgentsFlowRepoPath(AgentsFlowRepoPath);
        var resolvedConfigPath = TryResolveSwarmConfigFilePath(effectiveConfigPath, agentsFlowRoot, out var isFallbackPreset);

        if (string.IsNullOrWhiteSpace(resolvedConfigPath))
        {
            return CloneWithResolvedMetadata(effectiveConfigPath, effectiveWorkspaceId);
        }

        if (isFallbackPreset && !ShouldApplyFallbackPreset(explicitOverrideKeys))
        {
            return CloneWithResolvedMetadata(effectiveConfigPath, effectiveWorkspaceId);
        }

        var swarmConfig = SwarmWorkspaceConfigLoader.LoadFromFile(resolvedConfigPath, environmentVariables);
        var fromSwarm = swarmConfig.ToDashboardOptions(
            string.IsNullOrWhiteSpace(effectiveWorkspaceId) ? null : effectiveWorkspaceId);

        return MergeWithSwarmOptions(fromSwarm, effectiveConfigPath, effectiveWorkspaceId, explicitOverrideKeys);
    }

    /// <summary>
    /// Resolves swarm configuration settings and applies the resulting effective values onto this instance.
    /// </summary>
    public void ApplySwarmConfigInPlace(
        IReadOnlyDictionary<string, string?>? environmentVariables = null,
        IReadOnlySet<string>? explicitOverrideKeys = null)
    {
        CopyFrom(ResolveWithSwarmConfig(environmentVariables, explicitOverrideKeys));
    }

    /// <summary>
    /// Captures <c>Dashboard:*</c> keys supplied by any configuration provider other than the shipped
    /// baseline <c>appsettings.json</c>, so explicit caller overrides equal to CLR/appsettings defaults
    /// (for example <c>GitHubProjectNumber = 1</c>) are never overwritten by <see cref="SwarmConfig"/>.
    /// </summary>
    public static IReadOnlySet<string> CaptureExplicitOverrideKeys(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var explicitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (configuration is not IConfigurationRoot root)
        {
            CollectSectionKeys(configuration.GetSection(SectionName), explicitKeys);
            return explicitKeys;
        }

        foreach (var provider in root.Providers)
        {
            if (IsBaselineAppSettingsProvider(provider))
            {
                continue;
            }

            CollectProviderKeys(provider, explicitKeys);
        }

        return explicitKeys;
    }

    /// <summary>
    /// Copies all configurable properties from <paramref name="source"/> onto this instance.
    /// </summary>
    public void CopyFrom(DashboardOptions source)
    {
        ArgumentNullException.ThrowIfNull(source);

        BindUrl = source.BindUrl;
        AgentsFlowRepoPath = source.AgentsFlowRepoPath;
        MobaFlowRepoPath = source.MobaFlowRepoPath;
        ClaudeHomePath = source.ClaudeHomePath;
        CodexHomePath = source.CodexHomePath;
        AntigravityHomePath = source.AntigravityHomePath;
        GeminiConfigPath = source.GeminiConfigPath;
        GitHubRepository = source.GitHubRepository;
        MonitoredRepositories = [.. source.MonitoredRepositories];
        GitHubProjectNumber = source.GitHubProjectNumber;
        GitHubProjectOwner = source.GitHubProjectOwner;
        LocalCacheTtlSeconds = source.LocalCacheTtlSeconds;
        GitHubCacheTtlSeconds = source.GitHubCacheTtlSeconds;
        BusyIdleAfterMinutes = source.BusyIdleAfterMinutes;
        StaticWebRootPath = source.StaticWebRootPath;
        SwarmBusDbPath = source.SwarmBusDbPath;
        SwarmConfigPath = source.SwarmConfigPath;
        WorkspaceId = source.WorkspaceId;
    }

    private DashboardOptions CloneWithResolvedMetadata(string effectiveConfigPath, string effectiveWorkspaceId)
    {
        var copy = new DashboardOptions();
        copy.CopyFrom(this);
        copy.SwarmConfigPath = effectiveConfigPath;
        copy.WorkspaceId = effectiveWorkspaceId;
        return copy;
    }

    /// <remarks>
    /// When <paramref name="explicitOverrideKeys"/> is known (captured via <see cref="CaptureExplicitOverrideKeys"/>),
    /// only explicit higher-precedence overrides of the core workspace keys suppress the fallback preset; values that
    /// stem solely from the baseline <c>appsettings.json</c> never do. Without captured keys (direct callers), any
    /// non-default core workspace value is treated as caller intent and suppresses the fallback preset.
    /// </remarks>
    private bool ShouldApplyFallbackPreset(IReadOnlySet<string>? explicitOverrideKeys)
    {
        if (HasExplicitOverride(explicitOverrideKeys, nameof(MobaFlowRepoPath)) ||
            HasExplicitOverride(explicitOverrideKeys, nameof(GitHubRepository)))
        {
            return false;
        }

        if (explicitOverrideKeys is not null)
        {
            return true;
        }

        var defaults = new DashboardOptions();
        return string.IsNullOrWhiteSpace(MobaFlowRepoPath) &&
               string.Equals(GitHubRepository, defaults.GitHubRepository, StringComparison.Ordinal);
    }

    private DashboardOptions MergeWithSwarmOptions(
        DashboardOptions fromSwarm,
        string effectiveConfigPath,
        string effectiveWorkspaceId,
        IReadOnlySet<string>? explicitOverrideKeys)
    {
        var defaults = new DashboardOptions();
        var overridesKnown = explicitOverrideKeys is not null;

        return new DashboardOptions
        {
            BindUrl = ChooseStringOverride(BindUrl, fromSwarm.BindUrl, defaults.BindUrl, HasExplicitOverride(explicitOverrideKeys, nameof(BindUrl)), overridesKnown),
            AgentsFlowRepoPath = ChoosePathOverride(AgentsFlowRepoPath, fromSwarm.AgentsFlowRepoPath),
            MobaFlowRepoPath = ChooseWorkspacePathOverride(MobaFlowRepoPath, fromSwarm.MobaFlowRepoPath, HasExplicitOverride(explicitOverrideKeys, nameof(MobaFlowRepoPath)), overridesKnown),
            ClaudeHomePath = ClaudeHomePath,
            CodexHomePath = CodexHomePath,
            AntigravityHomePath = AntigravityHomePath,
            GeminiConfigPath = GeminiConfigPath,
            GitHubRepository = ChooseStringOverride(GitHubRepository, fromSwarm.GitHubRepository, defaults.GitHubRepository, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubRepository)), overridesKnown),
            MonitoredRepositories = MonitoredRepositories.Length > 0 ? [.. MonitoredRepositories] : [.. fromSwarm.MonitoredRepositories],
            GitHubProjectNumber = ChooseIntOverride(GitHubProjectNumber, fromSwarm.GitHubProjectNumber, defaults.GitHubProjectNumber, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubProjectNumber)), overridesKnown),
            GitHubProjectOwner = ChooseStringOverride(GitHubProjectOwner, fromSwarm.GitHubProjectOwner, defaults.GitHubProjectOwner, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubProjectOwner)), overridesKnown),
            LocalCacheTtlSeconds = ChooseIntOverride(LocalCacheTtlSeconds, fromSwarm.LocalCacheTtlSeconds, defaults.LocalCacheTtlSeconds, HasExplicitOverride(explicitOverrideKeys, nameof(LocalCacheTtlSeconds)), overridesKnown),
            GitHubCacheTtlSeconds = ChooseIntOverride(GitHubCacheTtlSeconds, fromSwarm.GitHubCacheTtlSeconds, defaults.GitHubCacheTtlSeconds, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubCacheTtlSeconds)), overridesKnown),
            BusyIdleAfterMinutes = BusyIdleAfterMinutes,
            StaticWebRootPath = ChoosePathOverride(StaticWebRootPath, fromSwarm.StaticWebRootPath),
            SwarmBusDbPath = ChoosePathOverride(SwarmBusDbPath, fromSwarm.SwarmBusDbPath),
            SwarmConfigPath = effectiveConfigPath,
            WorkspaceId = effectiveWorkspaceId
        };
    }

    private static bool IsBaselineAppSettingsProvider(IConfigurationProvider provider)
    {
        return provider is FileConfigurationProvider fileProvider &&
               string.Equals(Path.GetFileName(fileProvider.Source.Path), "appsettings.json", StringComparison.OrdinalIgnoreCase);
    }

    private static void CollectProviderKeys(IConfigurationProvider provider, HashSet<string> target)
    {
        foreach (var childKey in provider.GetChildKeys([], SectionName).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (provider.TryGet($"{SectionName}:{childKey}", out var value) && !string.IsNullOrWhiteSpace(value))
            {
                target.Add(childKey);
            }
        }
    }

    private static void CollectSectionKeys(IConfigurationSection section, HashSet<string> target)
    {
        foreach (var child in section.GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value))
            {
                target.Add(child.Key);
            }
        }
    }

    private static bool HasExplicitOverride(IReadOnlySet<string>? explicitOverrideKeys, string propertyName)
    {
        return explicitOverrideKeys is not null && explicitOverrideKeys.Contains(propertyName);
    }

    private static string ResolveOptionOrEnvironment(
        string configuredValue,
        string envVarName,
        IReadOnlyDictionary<string, string?>? environmentVariables)
    {
        if (!string.IsNullOrWhiteSpace(configuredValue))
        {
            return configuredValue.Trim();
        }

        Func<string, string?>? lookup = environmentVariables is null
            ? null
            : name => environmentVariables.FirstOrDefault(kv =>
                string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

        return AgentsFlowEnvironment.GetVariable(envVarName, lookup) ?? string.Empty;
    }

    private static string? TryResolveSwarmConfigFilePath(
        string explicitConfigPath,
        string agentsFlowRoot,
        out bool isFallbackPreset)
    {
        if (!string.IsNullOrWhiteSpace(explicitConfigPath))
        {
            isFallbackPreset = false;
            return Path.GetFullPath(explicitConfigPath);
        }

        if (!string.IsNullOrWhiteSpace(agentsFlowRoot))
        {
            var localConfig = Path.Combine(agentsFlowRoot, "swarm.config.json");
            if (File.Exists(localConfig))
            {
                isFallbackPreset = false;
                return localConfig;
            }

            var presetConfig = Path.Combine(agentsFlowRoot, "presets", "mobaflow.swarm.json");
            if (File.Exists(presetConfig))
            {
                isFallbackPreset = true;
                return presetConfig;
            }
        }

        isFallbackPreset = false;
        return null;
    }

    private static string ChoosePathOverride(string configured, string fromSwarm)
    {
        return !string.IsNullOrWhiteSpace(configured) ? configured : fromSwarm;
    }

    /// <remarks>
    /// The workspace checkout path is paired with <see cref="GitHubRepository"/>. When <paramref name="overridesKnown"/>
    /// is <see langword="true"/>, a non-explicit value (baseline <c>appsettings.json</c> or CLR default) always yields to
    /// the swarm configuration, even when the swarm value is empty, so a stale baseline checkout path is never paired
    /// with the swarm workspace's repository; <see cref="ResolvePaths"/> then derives the checkout from that repository.
    /// </remarks>
    private static string ChooseWorkspacePathOverride(string configured, string fromSwarm, bool isExplicit, bool overridesKnown)
    {
        if (isExplicit && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        return overridesKnown ? fromSwarm : ChoosePathOverride(configured, fromSwarm);
    }

    /// <remarks>
    /// When <paramref name="overridesKnown"/> is <see langword="true"/> (explicit keys were captured via
    /// <see cref="CaptureExplicitOverrideKeys"/>), non-explicit values only stem from the baseline
    /// <c>appsettings.json</c> or CLR defaults and therefore always yield to the swarm configuration.
    /// </remarks>
    private static string ChooseStringOverride(string configured, string fromSwarm, string defaultValue, bool isExplicit, bool overridesKnown)
    {
        if (isExplicit && !string.IsNullOrWhiteSpace(configured))
        {
            return configured;
        }

        if (!overridesKnown &&
            !string.IsNullOrWhiteSpace(configured) &&
            !string.Equals(configured, defaultValue, StringComparison.Ordinal))
        {
            return configured;
        }

        if (!string.IsNullOrWhiteSpace(fromSwarm))
        {
            return fromSwarm;
        }

        return !string.IsNullOrWhiteSpace(configured) ? configured : defaultValue;
    }

    private static int ChooseIntOverride(int configured, int fromSwarm, int defaultValue, bool isExplicit, bool overridesKnown)
    {
        if (isExplicit && configured > 0)
        {
            return configured;
        }

        if (!overridesKnown && configured != defaultValue && configured > 0)
        {
            return configured;
        }

        if (fromSwarm > 0)
        {
            return fromSwarm;
        }

        return configured > 0 ? configured : defaultValue;
    }

    /// <summary>
    /// Resolves the inactivity threshold after which a busy monitor transitions to idle.
    /// Non-positive values fall back to <see cref="DefaultBusyIdleAfterMinutes"/>.
    /// </summary>
    public TimeSpan ResolveBusyIdleThreshold()
    {
        var minutes = BusyIdleAfterMinutes >= 1 ? BusyIdleAfterMinutes : DefaultBusyIdleAfterMinutes;
        return TimeSpan.FromMinutes(minutes);
    }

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
                ws.GitHubRepository))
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
    string GitHubRepository);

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

using AGENTSflow.Dashboard.Api.FlowDeck;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Extensions.Configuration;

namespace AGENTSflow.Dashboard.Api.Configuration;

/// <summary>
/// Configuration options for the read-only AGENTSflow Agent Network Dashboard.
/// </summary>
public sealed partial class DashboardOptions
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
    public string[] PausedWorkspaces { get; set; } = [];
    public int GitHubProjectNumber { get; set; }
    public string GitHubProjectOwner { get; set; } = string.Empty;
    public int LocalCacheTtlSeconds { get; set; } = 8;
    public int GitHubCacheTtlSeconds { get; set; } = 45;
    public int LiveTelemetryIntervalSeconds { get; set; } = 1;
    public int BusyIdleAfterMinutes { get; set; } = DefaultBusyIdleAfterMinutes;
    public string StaticWebRootPath { get; set; } = string.Empty;
    public string SwarmBusDbPath { get; set; } = string.Empty;
    public string SwarmConfigPath { get; set; } = string.Empty;
    public string WorkspaceId { get; set; } = string.Empty;
    public FlowDeckOptions FlowDeck { get; set; } = new();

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
        var effectiveEnableActions = ResolveFlowDeckEnableActions(environmentVariables, explicitOverrideKeys);

        var agentsFlowRoot = ResolveAgentsFlowRepoPath(AgentsFlowRepoPath);
        var resolvedConfigPath = TryResolveSwarmConfigFilePath(effectiveConfigPath, agentsFlowRoot, out var isFallbackPreset);

        if (string.IsNullOrWhiteSpace(resolvedConfigPath))
        {
            return CloneWithResolvedMetadata(effectiveConfigPath, effectiveWorkspaceId, effectiveEnableActions);
        }

        if (isFallbackPreset && !ShouldApplyFallbackPreset(explicitOverrideKeys))
        {
            return CloneWithResolvedMetadata(effectiveConfigPath, effectiveWorkspaceId, effectiveEnableActions);
        }

        var swarmConfig = SwarmWorkspaceConfigLoader.LoadFromFile(resolvedConfigPath, environmentVariables);
        var fromSwarm = swarmConfig.ToDashboardOptions(
            string.IsNullOrWhiteSpace(effectiveWorkspaceId) ? null : effectiveWorkspaceId);

        return MergeWithSwarmOptions(fromSwarm, effectiveConfigPath, effectiveWorkspaceId, effectiveEnableActions, explicitOverrideKeys);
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
        PausedWorkspaces = [.. source.PausedWorkspaces];
        GitHubProjectNumber = source.GitHubProjectNumber;
        GitHubProjectOwner = source.GitHubProjectOwner;
        LocalCacheTtlSeconds = source.LocalCacheTtlSeconds;
        GitHubCacheTtlSeconds = source.GitHubCacheTtlSeconds;
        LiveTelemetryIntervalSeconds = source.LiveTelemetryIntervalSeconds;
        BusyIdleAfterMinutes = source.BusyIdleAfterMinutes;
        StaticWebRootPath = source.StaticWebRootPath;
        SwarmBusDbPath = source.SwarmBusDbPath;
        SwarmConfigPath = source.SwarmConfigPath;
        WorkspaceId = source.WorkspaceId;
        FlowDeck = new FlowDeckOptions { EnableActions = source.FlowDeck?.EnableActions ?? false };
    }

    private DashboardOptions CloneWithResolvedMetadata(
        string effectiveConfigPath,
        string effectiveWorkspaceId,
        bool effectiveEnableActions)
    {
        var copy = new DashboardOptions();
        copy.CopyFrom(this);
        copy.SwarmConfigPath = effectiveConfigPath;
        copy.WorkspaceId = effectiveWorkspaceId;
        copy.FlowDeck = new FlowDeckOptions { EnableActions = effectiveEnableActions };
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
        bool effectiveEnableActions,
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
            PausedWorkspaces = [.. PausedWorkspaces],
            GitHubProjectNumber = ChooseIntOverride(GitHubProjectNumber, fromSwarm.GitHubProjectNumber, defaults.GitHubProjectNumber, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubProjectNumber)), overridesKnown),
            GitHubProjectOwner = ChooseStringOverride(GitHubProjectOwner, fromSwarm.GitHubProjectOwner, defaults.GitHubProjectOwner, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubProjectOwner)), overridesKnown),
            LocalCacheTtlSeconds = ChooseIntOverride(LocalCacheTtlSeconds, fromSwarm.LocalCacheTtlSeconds, defaults.LocalCacheTtlSeconds, HasExplicitOverride(explicitOverrideKeys, nameof(LocalCacheTtlSeconds)), overridesKnown),
            GitHubCacheTtlSeconds = ChooseIntOverride(GitHubCacheTtlSeconds, fromSwarm.GitHubCacheTtlSeconds, defaults.GitHubCacheTtlSeconds, HasExplicitOverride(explicitOverrideKeys, nameof(GitHubCacheTtlSeconds)), overridesKnown),
            LiveTelemetryIntervalSeconds = ChooseIntOverride(LiveTelemetryIntervalSeconds, fromSwarm.LiveTelemetryIntervalSeconds, defaults.LiveTelemetryIntervalSeconds, HasExplicitOverride(explicitOverrideKeys, nameof(LiveTelemetryIntervalSeconds)), overridesKnown),
            BusyIdleAfterMinutes = BusyIdleAfterMinutes,
            StaticWebRootPath = ChoosePathOverride(StaticWebRootPath, fromSwarm.StaticWebRootPath),
            SwarmBusDbPath = ChoosePathOverride(SwarmBusDbPath, fromSwarm.SwarmBusDbPath),
            SwarmConfigPath = effectiveConfigPath,
            WorkspaceId = effectiveWorkspaceId,
            FlowDeck = new FlowDeckOptions { EnableActions = effectiveEnableActions }
        };
    }

    private bool ResolveFlowDeckEnableActions(
        IReadOnlyDictionary<string, string?>? environmentVariables,
        IReadOnlySet<string>? explicitOverrideKeys)
    {
        var configuredValue = FlowDeck?.EnableActions ?? false;
        if (HasExplicitOverride(explicitOverrideKeys, FlowDeckOptions.EnableActionsConfigKey))
        {
            return configuredValue;
        }

        if (explicitOverrideKeys is null && configuredValue)
        {
            return true;
        }

        var envRaw = ResolveOptionOrEnvironment(
            string.Empty,
            FlowDeckOptions.EnableActionsEnvironmentVariable,
            environmentVariables);
        return !string.IsNullOrWhiteSpace(envRaw)
            ? FlowDeckOptions.ParseEnableActionsEnvironmentValue(envRaw)
            : configuredValue;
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
            var qualifiedChild = $"{SectionName}:{childKey}";
            if (provider.TryGet(qualifiedChild, out var value) && !string.IsNullOrWhiteSpace(value))
            {
                target.Add(childKey);
            }

            foreach (var subKey in provider.GetChildKeys([], qualifiedChild).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (provider.TryGet($"{qualifiedChild}:{subKey}", out var subValue) && !string.IsNullOrWhiteSpace(subValue))
                {
                    target.Add($"{childKey}:{subKey}");
                }
            }
        }
    }

    private static void CollectSectionKeys(IConfigurationSection section, HashSet<string> target, string prefix = "")
    {
        foreach (var child in section.GetChildren())
        {
            var key = string.IsNullOrEmpty(prefix) ? child.Key : $"{prefix}:{child.Key}";
            if (!string.IsNullOrWhiteSpace(child.Value))
            {
                target.Add(key);
            }

            CollectSectionKeys(child, target, key);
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
}

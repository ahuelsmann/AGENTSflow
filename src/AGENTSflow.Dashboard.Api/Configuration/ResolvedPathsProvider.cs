using System.Diagnostics.CodeAnalysis;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Extensions.Options;

namespace AGENTSflow.Dashboard.Api.Configuration;

/// <summary>
/// Provides resolved filesystem and workspace paths for dashboard providers.
/// Caches path resolution only; never caches <see cref="Security.PathWhitelistGuard"/> authorization decisions.
/// </summary>
public interface IResolvedPathsProvider
{
    ResolvedDashboardPaths GetResolvedPaths();

    void Invalidate();
}

/// <summary>
/// Pass-through <see cref="IResolvedPathsProvider"/> wrapper over <see cref="IOptionsMonitor{TOptions}"/>
/// used as a fallback when services are constructed directly in unit tests without DI.
/// </summary>
internal sealed class OptionsMonitorResolvedPathsProvider(
    IOptionsMonitor<DashboardOptions> optionsMonitor) : IResolvedPathsProvider
{
    public ResolvedDashboardPaths GetResolvedPaths() => optionsMonitor.CurrentValue.ResolvePaths();

    public void Invalidate()
    {
    }
}

/// <summary>
/// Immutable in-memory stamp of <see cref="DashboardOptions"/> properties and key environment variables
/// that influence <see cref="DashboardOptions.ResolvePaths"/>.
/// </summary>
internal sealed record ResolvedPathsOptionsStamp(
    string BindUrl,
    string AgentsFlowRepoPath,
    string MobaFlowRepoPath,
    string ClaudeHomePath,
    string CodexHomePath,
    string AntigravityHomePath,
    string GeminiConfigPath,
    string GitHubRepository,
    string MonitoredRepositoriesKey,
    int GitHubProjectNumber,
    string GitHubProjectOwner,
    int LocalCacheTtlSeconds,
    int GitHubCacheTtlSeconds,
    int BusyIdleAfterMinutes,
    string StaticWebRootPath,
    string SwarmBusDbPath,
    string SwarmConfigPath,
    string WorkspaceId,
    bool FlowDeckEnableActions,
    string CurrentDirectory,
    string EnvSwarmConfig,
    string EnvSwarmWorkspace,
    string EnvSwarmReposRoot,
    string EnvFlowDeckEnableActions)
{
    public static ResolvedPathsOptionsStamp Capture(DashboardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var monitored = options.MonitoredRepositories is { Length: > 0 } repos
            ? string.Join('\u001F', repos)
            : string.Empty;

        return new ResolvedPathsOptionsStamp(
            BindUrl: options.BindUrl ?? string.Empty,
            AgentsFlowRepoPath: options.AgentsFlowRepoPath ?? string.Empty,
            MobaFlowRepoPath: options.MobaFlowRepoPath ?? string.Empty,
            ClaudeHomePath: options.ClaudeHomePath ?? string.Empty,
            CodexHomePath: options.CodexHomePath ?? string.Empty,
            AntigravityHomePath: options.AntigravityHomePath ?? string.Empty,
            GeminiConfigPath: options.GeminiConfigPath ?? string.Empty,
            GitHubRepository: options.GitHubRepository ?? string.Empty,
            MonitoredRepositoriesKey: monitored,
            GitHubProjectNumber: options.GitHubProjectNumber,
            GitHubProjectOwner: options.GitHubProjectOwner ?? string.Empty,
            LocalCacheTtlSeconds: options.LocalCacheTtlSeconds,
            GitHubCacheTtlSeconds: options.GitHubCacheTtlSeconds,
            BusyIdleAfterMinutes: options.BusyIdleAfterMinutes,
            StaticWebRootPath: options.StaticWebRootPath ?? string.Empty,
            SwarmBusDbPath: options.SwarmBusDbPath ?? string.Empty,
            SwarmConfigPath: options.SwarmConfigPath ?? string.Empty,
            WorkspaceId: options.WorkspaceId ?? string.Empty,
            FlowDeckEnableActions: options.FlowDeck?.EnableActions ?? false,
            CurrentDirectory: Directory.GetCurrentDirectory(),
            EnvSwarmConfig: AgentsFlowEnvironment.GetVariable("AGENTSFLOW_SWARM_CONFIG") ?? string.Empty,
            EnvSwarmWorkspace: AgentsFlowEnvironment.GetVariable("AGENTSFLOW_SWARM_WORKSPACE") ?? string.Empty,
            EnvSwarmReposRoot: Environment.GetEnvironmentVariable("SWARM_REPOS_ROOT") ?? string.Empty,
            EnvFlowDeckEnableActions: AgentsFlowEnvironment.GetVariable("AGENTSFLOW_FLOWDECK_ENABLE_ACTIONS") ?? string.Empty);
    }
}

/// <summary>
/// Thread-safe singleton <see cref="IResolvedPathsProvider"/> that caches <see cref="DashboardOptions.ResolvePaths"/>
/// for a short TTL (5 seconds by default) keyed on <see cref="DashboardOptions"/> values, active swarm config
/// file metadata (<c>Path</c>, <c>Exists</c>, <c>Length</c>, <c>LastWriteTimeUtc</c>), and key environment variables.
/// </summary>
public sealed class CachedResolvedPathsProvider : IResolvedPathsProvider, IDisposable
{
    public static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(5);

    private readonly record struct SwarmConfigFileMetadata(
        string Path,
        bool Exists,
        long Length,
        DateTime LastWriteTimeUtc);

    private sealed record CacheEntry(
        long Generation,
        ResolvedPathsOptionsStamp OptionsStamp,
        SwarmConfigFileMetadata ConfigMetadata,
        ResolvedDashboardPaths Paths,
        DateTimeOffset ExpiresAtUtc);

    private sealed class InflightResolution(long generation, ResolvedPathsOptionsStamp optionsStamp)
    {
        public long Generation { get; } = generation;

        public ResolvedPathsOptionsStamp OptionsStamp { get; } = optionsStamp;

        public TaskCompletionSource<ResolvedDashboardPaths> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly IOptionsMonitor<DashboardOptions> _optionsMonitor;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _cacheTtl;
    private readonly IDisposable? _changeSubscription;
    private readonly Lock _gate = new();

    private CacheEntry? _cachedEntry;
    private InflightResolution? _inflight;
    private long _generation;

    public CachedResolvedPathsProvider(
        IOptionsMonitor<DashboardOptions> optionsMonitor,
        TimeProvider? timeProvider = null)
        : this(optionsMonitor, timeProvider, DefaultCacheTtl)
    {
    }

    internal CachedResolvedPathsProvider(
        IOptionsMonitor<DashboardOptions> optionsMonitor,
        TimeProvider? timeProvider,
        TimeSpan cacheTtl)
    {
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(cacheTtl, TimeSpan.Zero);

        _optionsMonitor = optionsMonitor;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cacheTtl = cacheTtl;
        _changeSubscription = _optionsMonitor.OnChange((_, _) => Invalidate());
    }

    public ResolvedDashboardPaths GetResolvedPaths() =>
        GetResolvedPaths(_optionsMonitor.CurrentValue);

    internal ResolvedDashboardPaths GetResolvedPaths(DashboardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var stamp = ResolvedPathsOptionsStamp.Capture(options);
        var observedGeneration = Volatile.Read(ref _generation);
        var now = _timeProvider.GetUtcNow();

        var cached = Volatile.Read(ref _cachedEntry);
        if (cached is not null &&
            cached.Generation == observedGeneration &&
            now < cached.ExpiresAtUtc &&
            cached.OptionsStamp == stamp)
        {
            var currentMeta = CaptureSwarmConfigMetadata(stamp, cached.Paths.AgentsFlowRepoPath);
            if (cached.ConfigMetadata == currentMeta)
            {
                return cached.Paths;
            }
        }

        InflightResolution inflight;
        var isOwner = false;
        lock (_gate)
        {
            var latestGeneration = Volatile.Read(ref _generation);
            var recheck = Volatile.Read(ref _cachedEntry);
            var checkNow = _timeProvider.GetUtcNow();
            if (recheck is not null &&
                recheck.Generation == latestGeneration &&
                checkNow < recheck.ExpiresAtUtc &&
                recheck.OptionsStamp == stamp &&
                recheck.ConfigMetadata == CaptureSwarmConfigMetadata(stamp, recheck.Paths.AgentsFlowRepoPath))
            {
                return recheck.Paths;
            }

            if (_inflight is { } existing &&
                existing.Generation == latestGeneration &&
                existing.OptionsStamp == stamp)
            {
                inflight = existing;
            }
            else
            {
                inflight = new InflightResolution(latestGeneration, stamp);
                _inflight = inflight;
                isOwner = true;
            }
        }

        if (!isOwner)
        {
            return inflight.Completion.Task.GetAwaiter().GetResult();
        }

        try
        {
            var resolved = options.ResolvePaths();
            var configMeta = CaptureSwarmConfigMetadata(stamp, resolved.AgentsFlowRepoPath);
            var completedAt = _timeProvider.GetUtcNow();
            var newEntry = new CacheEntry(
                inflight.Generation,
                stamp,
                configMeta,
                resolved,
                completedAt.Add(_cacheTtl));

            lock (_gate)
            {
                if (Volatile.Read(ref _generation) == inflight.Generation)
                {
                    Volatile.Write(ref _cachedEntry, newEntry);
                }

                if (ReferenceEquals(_inflight, inflight))
                {
                    _inflight = null;
                }
            }

            inflight.Completion.TrySetResult(resolved);
            return resolved;
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inflight, inflight))
                {
                    _inflight = null;
                }
            }

            inflight.Completion.TrySetException(ex);
            throw;
        }
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _generation);
            Volatile.Write(ref _cachedEntry, null);
            _inflight = null;
        }
    }

    internal bool TryGetFreshPathsWithoutIo(
        ResolvedPathsOptionsStamp stamp,
        [NotNullWhen(true)] out ResolvedDashboardPaths? paths)
    {
        var cached = Volatile.Read(ref _cachedEntry);
        if (cached is not null &&
            cached.Generation == Volatile.Read(ref _generation) &&
            _timeProvider.GetUtcNow() < cached.ExpiresAtUtc &&
            cached.OptionsStamp == stamp)
        {
            paths = cached.Paths;
            return true;
        }

        paths = null;
        return false;
    }

    public void Dispose()
    {
        _changeSubscription?.Dispose();
    }

    private static SwarmConfigFileMetadata CaptureSwarmConfigMetadata(
        ResolvedPathsOptionsStamp stamp,
        string resolvedAgentsFlowRepoPath)
    {
        var explicitPath = !string.IsNullOrWhiteSpace(stamp.SwarmConfigPath)
            ? stamp.SwarmConfigPath.Trim()
            : stamp.EnvSwarmConfig;

        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var normalizedExplicit = TryNormalizePath(explicitPath);
            return normalizedExplicit is not null
                ? StatFile(normalizedExplicit)
                : new SwarmConfigFileMetadata(explicitPath, Exists: false, Length: 0, DateTime.MinValue);
        }

        var agentsFlowRoot = !string.IsNullOrWhiteSpace(stamp.AgentsFlowRepoPath)
            ? TryNormalizePath(stamp.AgentsFlowRepoPath)
            : resolvedAgentsFlowRepoPath;

        if (!string.IsNullOrWhiteSpace(agentsFlowRoot))
        {
            var localConfig = Path.Combine(agentsFlowRoot, "swarm.config.json");
            var localMeta = StatFile(localConfig);
            if (localMeta.Exists)
            {
                return localMeta;
            }

            var presetConfig = Path.Combine(agentsFlowRoot, "presets", "mobaflow.swarm.json");
            var presetMeta = StatFile(presetConfig);
            if (presetMeta.Exists)
            {
                return presetMeta;
            }
        }

        return new SwarmConfigFileMetadata(string.Empty, Exists: false, Length: 0, DateTime.MinValue);
    }

    private static string? TryNormalizePath(string rawPath)
    {
        try
        {
            return Path.GetFullPath(rawPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static SwarmConfigFileMetadata StatFile(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                return new SwarmConfigFileMetadata(fullPath, Exists: false, Length: 0, DateTime.MinValue);
            }

            return new SwarmConfigFileMetadata(fullPath, Exists: true, info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new SwarmConfigFileMetadata(fullPath, Exists: false, Length: 0, DateTime.MinValue);
        }
    }
}

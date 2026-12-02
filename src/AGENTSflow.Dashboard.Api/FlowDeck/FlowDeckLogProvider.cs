using System.Security.Cryptography;
using System.Text;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Read-only log discovery and bounded tail reader across allowlisted standing-monitor and worker log roots.
/// Confines every directory walk, file check, and opened file handle via <see cref="PathWhitelistGuard"/>,
/// and redacts accidental secret-like substrings before returning log lines.
/// </summary>
public sealed partial class FlowDeckLogProvider
{
    public const int MaxCatalogEntries = 30;
    public const int DefaultMaxLines = 120;
    public const int MinMaxLines = 1;
    public const int MaxAllowedLines = 300;
    public const int MaxTailBytes = 64 * 1024;

    private const long MaxLogFileBytes = 512L * 1024 * 1024;
    private const int MaxDirectoryDepth = 4;
    private const int MaxVisitedDirectoriesPerRoot = 60;
    private const int MaxSubdirectoriesPerLevel = 25;

    private static readonly HashSet<string> SkippedSubdirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steps",
        "tasks",
        ".user_uploaded",
        "browser_sandbox",
        "node_modules",
        "artifacts",
        "scratch",
    };

    private sealed record CachedLookupSnapshot(
        string PathsKey,
        IReadOnlyDictionary<string, DiscoveredLogEntry> BySourceId);

    private readonly TimeProvider _timeProvider;
    private readonly string? _localAppDataOverride;
    private CachedLookupSnapshot? _lastLookup;

    public FlowDeckLogProvider(TimeProvider? timeProvider = null)
        : this(timeProvider, localAppDataOverride: null)
    {
    }

    internal FlowDeckLogProvider(TimeProvider? timeProvider, string? localAppDataOverride)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localAppDataOverride = localAppDataOverride;
    }

    public Task<FlowDeckLogCatalogResponse> GetLogsAsync(
        ResolvedDashboardPaths paths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var discovered = RefreshCatalogAndIndex(paths, cancellationToken)
            .Take(MaxCatalogEntries)
            .Select(static entry => entry.Metadata)
            .ToList();

        return Task.FromResult(new FlowDeckLogCatalogResponse(
            GeneratedAtUtc: now,
            Sources: discovered,
            Source: new SourceHealth("ok", now)));
    }

    private DiscoveredLogEntry? ResolveCatalogEntry(
        ResolvedDashboardPaths paths,
        string normalizedSourceId,
        CancellationToken cancellationToken)
    {
        var key = BuildPathsKey(paths);
        var snapshot = Volatile.Read(ref _lastLookup);
        if (snapshot is not null &&
            string.Equals(snapshot.PathsKey, key, StringComparison.Ordinal) &&
            snapshot.BySourceId.TryGetValue(normalizedSourceId, out var cachedMatch))
        {
            return cachedMatch;
        }

        _ = RefreshCatalogAndIndex(paths, cancellationToken);
        var refreshed = Volatile.Read(ref _lastLookup);
        return refreshed is not null &&
               string.Equals(refreshed.PathsKey, key, StringComparison.Ordinal) &&
               refreshed.BySourceId.TryGetValue(normalizedSourceId, out var freshMatch)
            ? freshMatch
            : null;
    }

    private List<DiscoveredLogEntry> RefreshCatalogAndIndex(
        ResolvedDashboardPaths paths,
        CancellationToken cancellationToken)
    {
        var fresh = DiscoverCatalog(paths, cancellationToken);
        var byId = new Dictionary<string, DiscoveredLogEntry>(fresh.Count, StringComparer.Ordinal);
        foreach (var entry in fresh)
        {
            byId.TryAdd(entry.Metadata.SourceId, entry);
        }

        Volatile.Write(ref _lastLookup, new CachedLookupSnapshot(BuildPathsKey(paths), byId));
        return fresh;
    }

    private string BuildPathsKey(ResolvedDashboardPaths paths) =>
        $"{paths.ClaudeHomePath}|{paths.CodexHomePath}|{paths.AntigravityHomePath}|{_localAppDataOverride}";

    private List<DiscoveredLogEntry> DiscoverCatalog(
        ResolvedDashboardPaths paths,
        CancellationToken cancellationToken)
    {
        var entries = new List<DiscoveredLogEntry>();

        if (!string.IsNullOrWhiteSpace(paths.ClaudeHomePath))
        {
            DiscoverDirectoryLogs(
                entries,
                toolSlug: "claude",
                toolDisplayName: "Claude Code",
                rootPath: Path.Combine(paths.ClaudeHomePath, "projects"),
                cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(paths.CodexHomePath))
        {
            DiscoverDirectoryLogs(
                entries,
                toolSlug: "codex",
                toolDisplayName: "ChatGPT Codex",
                rootPath: Path.Combine(paths.CodexHomePath, "sessions"),
                cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(paths.AntigravityHomePath))
        {
            DiscoverDirectoryLogs(
                entries,
                toolSlug: "antigravity",
                toolDisplayName: "Antigravity",
                rootPath: Path.Combine(paths.AntigravityHomePath, "brain"),
                cancellationToken);
        }

        TryDiscoverClaudeWorkersLog(entries);

        entries.Sort(static (left, right) =>
        {
            var timeCompare = right.Metadata.LastModifiedUtc.CompareTo(left.Metadata.LastModifiedUtc);
            return timeCompare != 0
                ? timeCompare
                : string.CompareOrdinal(left.Metadata.SourceId, right.Metadata.SourceId);
        });

        return entries;
    }

    private static void DiscoverDirectoryLogs(
        List<DiscoveredLogEntry> entries,
        string toolSlug,
        string toolDisplayName,
        string rootPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(rootPath) ||
            !Directory.Exists(rootPath) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(rootPath, rootPath))
        {
            return;
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((fullRoot, 0));
        var visitedDirs = 0;

        while (pending.Count > 0 && visitedDirs < MaxVisitedDirectoriesPerRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (currentDir, depth) = pending.Pop();
            visitedDirs++;

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var filePath in files)
            {
                if (IsAllowedLogExtension(filePath))
                {
                    TryAddEntry(entries, toolSlug, toolDisplayName, fullRoot, filePath);
                }
            }

            if (depth >= MaxDirectoryDepth)
            {
                continue;
            }

            List<DirectoryInfo> subDirs;
            try
            {
                subDirs = new DirectoryInfo(currentDir)
                    .EnumerateDirectories()
                    .Where(static d => !SkippedSubdirectoryNames.Contains(d.Name))
                    .OrderByDescending(static d => d.LastWriteTimeUtc)
                    .Take(MaxSubdirectoriesPerLevel)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            // Push oldest-first so LIFO stack pops newest directories first within the visit cap.
            for (var i = subDirs.Count - 1; i >= 0; i--)
            {
                var subDir = subDirs[i].FullName;
                if (PathWhitelistGuard.IsAllowedContainedDirectoryPath(subDir, fullRoot))
                {
                    pending.Push((subDir, depth + 1));
                }
            }
        }
    }

    private void TryDiscoverClaudeWorkersLog(List<DiscoveredLogEntry> entries)
    {
        var localAppData = !string.IsNullOrWhiteSpace(_localAppDataOverride)
            ? _localAppDataOverride
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            return;
        }

        string workerLogPath;
        try
        {
            workerLogPath = AgentsFlowEnvironment.ResolveAppDataFilePath(localAppData, "claude-workers.log");
        }
        catch (ArgumentException)
        {
            return;
        }

        var workerRoot = Path.GetDirectoryName(workerLogPath);
        if (string.IsNullOrWhiteSpace(workerRoot) ||
            !Directory.Exists(workerRoot) ||
            !PathWhitelistGuard.IsAllowedContainedDirectoryPath(workerRoot, workerRoot))
        {
            return;
        }

        TryAddEntry(
            entries,
            toolSlug: "workers",
            toolDisplayName: "Claude Workers",
            fullRoot: Path.TrimEndingDirectorySeparator(Path.GetFullPath(workerRoot)),
            filePath: workerLogPath);
    }

    private static void TryAddEntry(
        List<DiscoveredLogEntry> entries,
        string toolSlug,
        string toolDisplayName,
        string fullRoot,
        string filePath)
    {
        if (!PathWhitelistGuard.IsAllowedFilePath(filePath) ||
            !PathWhitelistGuard.IsAllowedContainedFilePath(filePath, fullRoot, MaxLogFileBytes))
        {
            return;
        }

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return;
            }

            var relativePosix = Path.GetRelativePath(fullRoot, info.FullName).Replace('\\', '/');
            var sourceId = ComputeSourceId(toolSlug, relativePosix);
            var displayName = BuildSafeDisplayName(toolSlug, relativePosix, info.Name);
            var modifiedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);

            entries.Add(new DiscoveredLogEntry(
                Metadata: new FlowDeckLogSourceItem(sourceId, toolDisplayName, displayName, modifiedUtc, info.Length),
                FullPath: info.FullName,
                AllowedRootPath: fullRoot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Ignore transiently deleted or inaccessible files during enumeration.
        }
    }

    private static bool IsAllowedLogExtension(string filePath)
    {
        var ext = Path.GetExtension(filePath);
        return string.Equals(ext, ".jsonl", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".log", StringComparison.OrdinalIgnoreCase);
    }

    private static string ComputeSourceId(string toolSlug, string relativePosix)
    {
        var canonicalKey = OperatingSystem.IsWindows()
            ? $"{toolSlug}:{relativePosix.ToLowerInvariant()}"
            : $"{toolSlug}:{relativePosix}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalKey));
        return $"{toolSlug}_{Convert.ToHexStringLower(hash.AsSpan(0, 16))}";
    }

    private static string BuildSafeDisplayName(string toolSlug, string relativePosix, string fileName)
    {
        var segments = relativePosix.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (string.Equals(toolSlug, "antigravity", StringComparison.Ordinal) && segments.Length >= 2)
        {
            var convSegment = segments[0];
            var shortConv = convSegment.Length > 8 ? convSegment[..8] : convSegment;
            return $"{shortConv}/{fileName}";
        }

        if (string.Equals(toolSlug, "claude", StringComparison.Ordinal) &&
            segments.Length >= 2 &&
            string.Equals(segments[^2], "subagents", StringComparison.OrdinalIgnoreCase))
        {
            return $"subagents/{fileName}";
        }

        return fileName;
    }

    private sealed record DiscoveredLogEntry(
        FlowDeckLogSourceItem Metadata,
        string FullPath,
        string AllowedRootPath);
}

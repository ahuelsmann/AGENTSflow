using System.Collections.Concurrent;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.FlowDeck;
using AGENTSflow.SwarmBus.Core.Store;
using Microsoft.AspNetCore.SignalR;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

/// <summary>
/// Pushes real-time <see cref="FlowDeckLiveNotification"/> updates over <see cref="FlowDeckHub"/>.
/// </summary>
public interface IFlowDeckLiveNotifier
{
    ValueTask NotifyAsync(
        string reason,
        string? workspaceId = null,
        string? threadId = null,
        string? turnId = null,
        CancellationToken cancellationToken = default);
}

internal sealed class SignalRFlowDeckLiveNotifier(
    IHubContext<FlowDeckHub, IFlowDeckClient> hubContext,
    TimeProvider timeProvider) : IFlowDeckLiveNotifier
{
    public async ValueTask NotifyAsync(
        string reason,
        string? workspaceId = null,
        string? threadId = null,
        string? turnId = null,
        CancellationToken cancellationToken = default)
    {
        var notification = new FlowDeckLiveNotification(
            Reason: reason,
            TimestampUtc: timeProvider.GetUtcNow(),
            WorkspaceId: string.IsNullOrWhiteSpace(workspaceId) ? null : WorkspaceIdAliases.Normalize(workspaceId),
            ThreadId: threadId,
            TurnId: turnId);

        if (string.Equals(reason, "turn-events", StringComparison.Ordinal) &&
            FlowDeckHub.IsValidThreadId(threadId))
        {
            await hubContext.Clients
                .Group(FlowDeckHub.GetThreadGroupName(threadId))
                .FlowDeckUpdated(notification);
            return;
        }

        await hubContext.Clients.All.FlowDeckUpdated(notification);
    }
}

/// <summary>
/// Resolves writable <see cref="SwarmBusStore"/> instances and workspace working directories for FlowDeck commands,
/// ensuring legacy <c>swarm-bus.db</c> paths are never opened writably.
/// </summary>
public sealed class FlowDeckStoreAccessor(
    IResolvedPathsProvider pathsProvider,
    TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<string, SwarmBusStore> _stores =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public string GetActiveDatabasePath()
    {
        var resolved = pathsProvider.GetResolvedPaths().SwarmBusDbPath;
        if (string.IsNullOrWhiteSpace(resolved))
        {
            return SwarmBusStore.ResolveDefaultDbPath();
        }

        var fullResolved = Path.GetFullPath(resolved);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(fullResolved, SwarmBusStore.ResolveLegacyDefaultDbPath(), comparison))
        {
            return SwarmBusStore.ResolveDefaultDbPath();
        }

        return fullResolved;
    }

    public SwarmBusStore GetActiveStore()
    {
        var dbPath = GetActiveDatabasePath();
        return _stores.GetOrAdd(
            dbPath,
            path => new SwarmBusStore(path, new SwarmBusStoreOptions { TimeProvider = timeProvider }));
    }

    public (string WorkingDirectory, string? RepositoryRootPath) ResolveTurnWorkingDirectory(
        string? workspaceId,
        string? worktreeSlug)
    {
        var paths = pathsProvider.GetResolvedPaths();
        var repoRoot = ResolveWorkspaceRepoRoot(paths, workspaceId);

        if (!string.IsNullOrWhiteSpace(worktreeSlug))
        {
            var wtPath = string.IsNullOrWhiteSpace(repoRoot)
                ? string.Empty
                : Path.Combine(repoRoot, "artifacts", "worktrees", worktreeSlug.Trim());
            return (wtPath, string.IsNullOrWhiteSpace(repoRoot) ? null : repoRoot);
        }

        return (repoRoot, string.IsNullOrWhiteSpace(repoRoot) ? null : repoRoot);
    }

    private static string ResolveWorkspaceRepoRoot(ResolvedDashboardPaths paths, string? workspaceId)
    {
        if (!string.IsNullOrWhiteSpace(workspaceId) && paths.Workspaces is { Count: > 0 })
        {
            var matched = paths.Workspaces.FirstOrDefault(ws =>
                WorkspaceIdAliases.AreEquivalent(ws.WorkspaceId, workspaceId) &&
                !string.IsNullOrWhiteSpace(ws.RepoPath) &&
                Directory.Exists(ws.RepoPath));
            if (matched is not null)
            {
                return matched.RepoPath;
            }
        }

        if (paths.Workspaces is { Count: > 0 })
        {
            var firstValid = paths.Workspaces.FirstOrDefault(static ws =>
                !string.IsNullOrWhiteSpace(ws.RepoPath) && Directory.Exists(ws.RepoPath));
            if (firstValid is not null)
            {
                return firstValid.RepoPath;
            }
        }

        if (!string.IsNullOrWhiteSpace(paths.AgentsFlowRepoPath) && Directory.Exists(paths.AgentsFlowRepoPath))
        {
            return paths.AgentsFlowRepoPath;
        }

        if (!string.IsNullOrWhiteSpace(paths.MobaFlowRepoPath) && Directory.Exists(paths.MobaFlowRepoPath))
        {
            return paths.MobaFlowRepoPath;
        }

        return string.Empty;
    }

    internal static IAgentTurnAdapter? ResolveAdapterForAgent(
        string targetAgentId,
        IReadOnlyList<IAgentTurnAdapter> registeredAdapters)
    {
        if (string.IsNullOrWhiteSpace(targetAgentId))
        {
            return null;
        }

        var normalized = targetAgentId.Trim().ToLowerInvariant();

        // Check exact AdapterId match first (last registration wins so test overrides take precedence).
        for (var i = registeredAdapters.Count - 1; i >= 0; i--)
        {
            if (string.Equals(registeredAdapters[i].AdapterId, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return registeredAdapters[i];
            }
        }

        string? desiredFamily = null;
        if (normalized.Contains("antigravity", StringComparison.Ordinal) ||
            normalized.Contains("gemini", StringComparison.Ordinal))
        {
            desiredFamily = "gemini";
        }
        else if (normalized.Contains("claude", StringComparison.Ordinal) ||
                 normalized.Contains("opus", StringComparison.Ordinal) ||
                 normalized.Contains("sonnet", StringComparison.Ordinal))
        {
            desiredFamily = "claude";
        }
        else if (normalized.Contains("codex", StringComparison.Ordinal) ||
                 normalized.Contains("openai", StringComparison.Ordinal) ||
                 normalized.Contains("gpt", StringComparison.Ordinal))
        {
            desiredFamily = "openai";
        }

        if (desiredFamily is null)
        {
            return null;
        }

        for (var i = registeredAdapters.Count - 1; i >= 0; i--)
        {
            if (string.Equals(registeredAdapters[i].Family, desiredFamily, StringComparison.OrdinalIgnoreCase))
            {
                return registeredAdapters[i];
            }
        }

        return null;
    }
}

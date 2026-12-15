using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private sealed record LockUpsertEntry(
        string WorkspaceId,
        string Agent,
        string PathPattern,
        int? PrNumber,
        string ClaimedAtIso,
        string ExpiresAtIso);

    public LockClaimResult ClaimLocks(LockClaimRequest request)
    {
        var (agent, workspaceId, cleanPaths, ttlMinutes) = ValidateLockClaimRequest(request);
        return ExecuteInImmediateTransaction(connection => ClaimLocksInTx(connection, agent, workspaceId, cleanPaths, request.PrNumber, ttlMinutes));
    }

    public Task<LockClaimResult> ClaimLocksAsync(LockClaimRequest request, CancellationToken cancellationToken = default)
    {
        var (agent, workspaceId, cleanPaths, ttlMinutes) = ValidateLockClaimRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ClaimLocksInTx(connection, agent, workspaceId, cleanPaths, request.PrNumber, ttlMinutes),
            cancellationToken);
    }

    public LockReleaseResult ReleaseLocks(LockReleaseRequest request)
    {
        var (agent, cleanPaths, workspaceId) = ValidateLockReleaseRequest(request);
        return ExecuteInImmediateTransaction(connection => ReleaseLocksInTx(connection, agent, cleanPaths, request.PrNumber, workspaceId));
    }

    public Task<LockReleaseResult> ReleaseLocksAsync(LockReleaseRequest request, CancellationToken cancellationToken = default)
    {
        var (agent, cleanPaths, workspaceId) = ValidateLockReleaseRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ReleaseLocksInTx(connection, agent, cleanPaths, request.PrNumber, workspaceId),
            cancellationToken);
    }

    public IReadOnlyList<PathLockLease> ListLocks(string? workspaceId = null)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        return ExecuteInImmediateTransaction(connection => ListLocksInTx(connection, allWorkspaces, normalizedWorkspace));
    }

    public Task<IReadOnlyList<PathLockLease>> ListLocksAsync(string? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => ListLocksInTx(connection, allWorkspaces, normalizedWorkspace),
            cancellationToken);
    }

    /// <summary>
    /// Single-roundtrip startup: optionally claims <see cref="SwarmStartWorkRequest.Paths"/>,
    /// retrieves unread inbox messages for <see cref="SwarmStartWorkRequest.Agent"/>,
    /// and returns active foreign locks in the same workspace.
    /// </summary>
    public SwarmStartWorkResult StartWork(SwarmStartWorkRequest request)
    {
        var (agent, workspaceId, cleanPaths, ttlMinutes, messageLimit) = ValidateStartWorkRequest(request);
        return ExecuteInImmediateTransaction(
            connection => ExecuteStartWorkInTx(connection, agent, workspaceId, cleanPaths, request.PrNumber, ttlMinutes, messageLimit));
    }

    /// <summary>
    /// Asynchronously executes single-roundtrip <see cref="StartWork"/>.
    /// </summary>
    public Task<SwarmStartWorkResult> StartWorkAsync(SwarmStartWorkRequest request, CancellationToken cancellationToken = default)
    {
        var (agent, workspaceId, cleanPaths, ttlMinutes, messageLimit) = ValidateStartWorkRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ExecuteStartWorkInTx(connection, agent, workspaceId, cleanPaths, request.PrNumber, ttlMinutes, messageLimit),
            cancellationToken);
    }

    private static (string Agent, string WorkspaceId, List<string> CleanPaths, int TtlMinutes) ValidateLockClaimRequest(LockClaimRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var agent = RequireNonEmpty(request.Agent, "bus_locks claim requires non-empty \"agent\".", nameof(request));
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var cleanPaths = (request.Paths ?? [])
            .Select(PathPatternMatcher.CanonicalizeForStorage)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (cleanPaths.Count == 0)
        {
            throw new ArgumentException("bus_locks claim requires non-empty \"paths\".", nameof(request));
        }

        var ttlMinutes = Math.Clamp(request.TtlMinutes, SwarmBusConstants.MinLockTtlMinutes, SwarmBusConstants.MaxLockTtlMinutes);
        return (agent, workspaceId, cleanPaths, ttlMinutes);
    }

    private static (string Agent, string WorkspaceId, List<string> CleanPaths, int TtlMinutes, int MessageLimit) ValidateStartWorkRequest(
        SwarmStartWorkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var agent = RequireNonEmpty(request.Agent, "bus_start_work requires non-empty \"agent\".", nameof(request));
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var cleanPaths = (request.Paths ?? [])
            .Select(PathPatternMatcher.CanonicalizeForStorage)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var ttlMinutes = Math.Clamp(request.TtlMinutes, SwarmBusConstants.MinLockTtlMinutes, SwarmBusConstants.MaxLockTtlMinutes);
        var messageLimit = Math.Clamp(request.MessageLimit, 1, 100);
        return (agent, workspaceId, cleanPaths, ttlMinutes, messageLimit);
    }

    private SwarmStartWorkResult ExecuteStartWorkInTx(
        SqliteConnection connection,
        string agent,
        string workspaceId,
        List<string> cleanPaths,
        int? prNumber,
        int ttlMinutes,
        int messageLimit)
    {
        bool ok;
        IReadOnlyList<string> claimedPaths;
        IReadOnlyList<LockConflict> conflicts;
        IReadOnlyList<PathLockLease> locks;

        if (cleanPaths.Count > 0)
        {
            var claimResult = ClaimLocksInTx(connection, agent, workspaceId, cleanPaths, prNumber, ttlMinutes);
            ok = claimResult.Ok;
            claimedPaths = claimResult.ClaimedPaths;
            conflicts = claimResult.Conflicts;
            locks = claimResult.Locks;
        }
        else
        {
            PruneExpiredLocksInTx(connection, _timeProvider.GetUtcNow());
            ok = true;
            claimedPaths = [];
            conflicts = [];
            locks = ReadLocksInWorkspace(connection, workspaceId);
        }

        var includeAllRecipients = agent.Equals(AllRecipient, StringComparison.OrdinalIgnoreCase) || agent == AllWildcard;
        var unreadMessages = ReadInboxMessages(
            connection,
            allWorkspaces: false,
            workspaceId,
            includeAllRecipients,
            agent,
            unreadOnly: true,
            messageLimit);

        var foreignLocks = locks
            .Where(l => !string.Equals(l.Agent, agent, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return new SwarmStartWorkResult(
            Ok: ok,
            WorkspaceId: workspaceId,
            ClaimedPaths: claimedPaths,
            Conflicts: conflicts,
            Locks: locks,
            UnreadMessages: unreadMessages,
            ForeignLocks: foreignLocks);
    }

    private LockClaimResult ClaimLocksInTx(
        SqliteConnection connection,
        string agent,
        string workspaceId,
        List<string> cleanPaths,
        int? prNumber,
        int ttlMinutes)
    {
        var now = _timeProvider.GetUtcNow();
        var nowIso = FormatUtc(now);
        var expiresIso = FormatUtc(now.AddMinutes(ttlMinutes));

        PruneExpiredLocksInTx(connection, now);

        var existingLocks = ReadLocksInWorkspace(connection, workspaceId);
        var conflicts = FindLockConflicts(cleanPaths, existingLocks, agent, workspaceId);
        if (conflicts.Count > 0)
        {
            return new LockClaimResult(
                Ok: false,
                WorkspaceId: workspaceId,
                ClaimedPaths: [],
                Conflicts: conflicts,
                Locks: existingLocks);
        }

        foreach (var reqPath in cleanPaths)
        {
            UpsertLockPathInTx(connection, existingLocks, new LockUpsertEntry(
                WorkspaceId: workspaceId,
                Agent: agent,
                PathPattern: reqPath,
                PrNumber: prNumber,
                ClaimedAtIso: nowIso,
                ExpiresAtIso: expiresIso));
        }

        return new LockClaimResult(
            Ok: true,
            WorkspaceId: workspaceId,
            ClaimedPaths: cleanPaths,
            Conflicts: [],
            Locks: ReadLocksInWorkspace(connection, workspaceId));
    }

    private static (string? Agent, HashSet<string> CleanPaths, string WorkspaceId) ValidateLockReleaseRequest(LockReleaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var agent = string.IsNullOrWhiteSpace(request.Agent) ? null : request.Agent.Trim();
        var cleanPaths = (request.Paths ?? [])
            .Select(PathPatternMatcher.NormalizePath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToHashSet(StringComparer.Ordinal);
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);

        if (agent is null && cleanPaths.Count == 0 && !request.PrNumber.HasValue)
        {
            throw new ArgumentException("bus_locks release requires \"agent\", \"paths\", or \"prNumber\".", nameof(request));
        }

        return (agent, cleanPaths, workspaceId);
    }

    private LockReleaseResult ReleaseLocksInTx(
        SqliteConnection connection,
        string? agent,
        HashSet<string> cleanPaths,
        int? prNumber,
        string workspaceId)
    {
        var now = _timeProvider.GetUtcNow();
        PruneExpiredLocksInTx(connection, now);

        var candidates = ReadLocksInWorkspace(connection, workspaceId);
        var toDelete = candidates
            .Where(c => MatchesReleaseFilter(c, agent, prNumber, cleanPaths))
            .ToList();
        var idsToDelete = toDelete.Select(c => c.Id).ToList();

        DeleteLocksByIdInTx(connection, idsToDelete);
        RecordReleasedLocksMetaInTx(connection, toDelete, now);

        return new LockReleaseResult(
            Ok: true,
            WorkspaceId: workspaceId,
            RemovedCount: idsToDelete.Count,
            RemainingLocks: ReadLocksInWorkspace(connection, workspaceId));
    }

    private IReadOnlyList<PathLockLease> ListLocksInTx(SqliteConnection connection, bool allWorkspaces, string normalizedWorkspace)
    {
        PruneExpiredLocksInTx(connection, _timeProvider.GetUtcNow());
        return allWorkspaces
            ? ReadAllLocks(connection)
            : ReadLocksInWorkspace(connection, normalizedWorkspace);
    }

    private static List<LockConflict> FindLockConflicts(
        IReadOnlyList<string> cleanPaths,
        IReadOnlyList<PathLockLease> existingLocks,
        string agent,
        string workspaceId)
    {
        return cleanPaths
            .SelectMany(reqPath => existingLocks
                .Where(ex => !ex.Agent.Equals(agent, StringComparison.OrdinalIgnoreCase) &&
                             PathPatternMatcher.LocksOverlap(workspaceId, reqPath, ex.WorkspaceId, ex.PathPattern))
                .Select(ex => new LockConflict(
                    RequestedPath: reqPath,
                    ConflictingAgent: ex.Agent,
                    ConflictingPath: ex.PathPattern,
                    ConflictingPr: ex.PrNumber,
                    ExpiresAtUtc: ex.ExpiresAtUtc,
                    WorkspaceId: workspaceId)))
            .ToList();
    }
}

using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Wake;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    /// <summary>
    /// Zero-token blocking wait for unread Swarm Bus messages newer than <see cref="SwarmWaitRequest.SinceId"/>.
    /// Uses <see cref="FileSystemWatcher"/> on the SQLite database/WAL directory with a 250ms fallback poll.
    /// </summary>
    public async Task<SwarmWaitResult> WaitForMessagesAsync(SwarmWaitRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var (normalizedAgent, sinceId, timeoutMs, clampedLimit, allWorkspaces, normalizedWorkspace, includeAllRecipients) =
            ValidateWaitRequest(request);

        var (immediate, hasMore) = await ExecuteReadAsync(
            connection => ReadWaitMessagesBatch(
                connection,
                allWorkspaces,
                normalizedWorkspace,
                includeAllRecipients,
                normalizedAgent,
                clampedLimit,
                sinceId),
            cancellationToken).ConfigureAwait(false);

        if (immediate.Count > 0)
        {
            return new SwarmWaitResult(
                Ok: true,
                WorkspaceId: normalizedWorkspace,
                TimedOut: false,
                LatestId: Math.Max(sinceId, immediate[^1].Id),
                Messages: immediate,
                HasMore: hasMore);
        }

        return await WaitForNewMessagesLoopAsync(
            normalizedAgent,
            sinceId,
            timeoutMs,
            clampedLimit,
            allWorkspaces,
            normalizedWorkspace,
            includeAllRecipients,
            cancellationToken).ConfigureAwait(false);
    }

    public SwarmBusStatusSnapshot GetStatus(int limit = 15, string? workspaceId = null)
    {
        var clampedLimit = Math.Clamp(limit, 1, 50);
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        return ExecuteInImmediateTransaction(connection => BuildStatusSnapshotInTx(connection, allWorkspaces, normalizedWorkspace, clampedLimit));
    }

    public Task<SwarmBusStatusSnapshot> GetStatusAsync(int limit = 15, string? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var clampedLimit = Math.Clamp(limit, 1, 50);
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => BuildStatusSnapshotInTx(connection, allWorkspaces, normalizedWorkspace, clampedLimit),
            cancellationToken);
    }

    private async Task<SwarmWaitResult> WaitForNewMessagesLoopAsync(
        string normalizedAgent,
        long sinceId,
        int timeoutMs,
        int clampedLimit,
        bool allWorkspaces,
        string normalizedWorkspace,
        bool includeAllRecipients,
        CancellationToken cancellationToken)
    {
        // Keep one connection open for the whole wait. Opening and closing one per read makes SQLite create and delete the
        // -wal file each time when nobody else has the database open. The watcher then wakes this loop at once, so it spins
        // and starves the writer it is waiting for.
        using var connection = await ExecuteWithBusyRetryAsync(
            _ => Task.FromResult(OpenConnectionCore()),
            cancellationToken).ConfigureAwait(false);

        Task<(List<SwarmMessageEnvelope> Messages, bool HasMore)> ReadBatchAsync() =>
            ExecuteWithBusyRetryAsync(
                _ => Task.FromResult(ReadWaitMessagesBatch(
                    connection,
                    allWorkspaces,
                    normalizedWorkspace,
                    includeAllRecipients,
                    normalizedAgent,
                    clampedLimit,
                    sinceId)),
                cancellationToken);

        var dbDir = Path.GetDirectoryName(_dbPath);
        var dbFileName = Path.GetFileName(_dbPath);
        using var signal = new SemaphoreSlim(0, 1);
        FileSystemWatcher? watcher = null;

        try
        {
            if (!string.IsNullOrEmpty(dbDir) && Directory.Exists(dbDir) && !string.IsNullOrEmpty(dbFileName))
            {
                try
                {
                    watcher = new FileSystemWatcher(dbDir, $"{dbFileName}*")
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        IncludeSubdirectories = false
                    };
                    static bool IsShmFile(string? name) =>
                        !string.IsNullOrEmpty(name) && name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase);

                    void OnFsEvent(object _, FileSystemEventArgs e)
                    {
                        if (!IsShmFile(e.Name))
                        {
                            TryReleaseWaitSignal(signal);
                        }
                    }

                    void OnFsRename(object _, RenamedEventArgs e)
                    {
                        if (!IsShmFile(e.Name))
                        {
                            TryReleaseWaitSignal(signal);
                        }
                    }

                    watcher.Changed += OnFsEvent;
                    watcher.Created += OnFsEvent;
                    watcher.Renamed += OnFsRename;
                    watcher.EnableRaisingEvents = true;
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
                {
                    watcher?.Dispose();
                    watcher = null;
                }
            }

            // Re-check immediately after arming FileSystemWatcher to close the race window.
            var (recheck, recheckHasMore) = await ReadBatchAsync().ConfigureAwait(false);
            if (recheck.Count > 0)
            {
                return new SwarmWaitResult(
                    Ok: true,
                    WorkspaceId: normalizedWorkspace,
                    TimedOut: false,
                    LatestId: Math.Max(sinceId, recheck[^1].Id),
                    Messages: recheck,
                    HasMore: recheckHasMore);
            }

            var deadlineTick = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remainingMs = (int)Math.Max(0, deadlineTick - Environment.TickCount64);
                if (remainingMs <= 0)
                {
                    break;
                }

                var sliceMs = Math.Min(remainingMs, SwarmBusConstants.WaitFallbackPollMs);
                await signal.WaitAsync(sliceMs, cancellationToken).ConfigureAwait(false);

                var (messages, hasMore) = await ReadBatchAsync().ConfigureAwait(false);
                if (messages.Count > 0)
                {
                    return new SwarmWaitResult(
                        Ok: true,
                        WorkspaceId: normalizedWorkspace,
                        TimedOut: false,
                        LatestId: Math.Max(sinceId, messages[^1].Id),
                        Messages: messages,
                        HasMore: hasMore);
                }
            }

            return new SwarmWaitResult(
                Ok: true,
                WorkspaceId: normalizedWorkspace,
                TimedOut: true,
                LatestId: sinceId,
                Messages: [],
                HasMore: false);
        }
        finally
        {
            if (watcher is not null)
            {
                try
                {
                    watcher.EnableRaisingEvents = false;
                }
                catch
                {
                    // Ignore watcher shutdown error.
                }

                watcher.Dispose();
            }
        }
    }

    private static void TryReleaseWaitSignal(SemaphoreSlim signal)
    {
        try
        {
            if (signal.CurrentCount == 0)
            {
                signal.Release();
            }
        }
        catch (ObjectDisposedException)
        {
            // Wait loop already exited.
        }
        catch (SemaphoreFullException)
        {
            // Signal already queued.
        }
    }

    private SwarmBusStatusSnapshot BuildStatusSnapshotInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string normalizedWorkspace,
        int clampedLimit)
    {
        var now = _timeProvider.GetUtcNow();
        PruneExpiredLocksInTx(connection, now);

        var sessions = ReadAgentSessionsInTx(connection, allWorkspaces, normalizedWorkspace, now);
        var projects = ReadProjectStatesInTx(connection, allWorkspaces, normalizedWorkspace, now);
        var codexWakeHealth = EvaluateCodexWakeHealthInTx(
            connection,
            allWorkspaces,
            normalizedWorkspace,
            sessions,
            projects,
            now);

        return new SwarmBusStatusSnapshot(
            GeneratedAtUtc: now,
            WorkspaceId: normalizedWorkspace,
            TotalUnread: ReadTotalUnreadCount(connection, allWorkspaces, normalizedWorkspace),
            UnreadByRecipient: ReadUnreadByRecipient(connection, allWorkspaces, normalizedWorkspace),
            ActiveLocks: allWorkspaces ? ReadAllLocks(connection) : ReadLocksInWorkspace(connection, normalizedWorkspace),
            RecentMessages: ReadRecentMessages(connection, allWorkspaces, normalizedWorkspace, clampedLimit),
            Sessions: sessions,
            Projects: projects,
            QueuedIdeaCount: CountQueuedIdeasInTx(connection, allWorkspaces, normalizedWorkspace),
            SchemaVersion: ReadSchemaVersionInTx(connection),
            CodexWakeHealth: codexWakeHealth);
    }

    private static CodexWakeHealthSummary EvaluateCodexWakeHealthInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string normalizedWorkspace,
        IReadOnlyList<AgentSessionRecord> sessions,
        IReadOnlyList<ProjectStateRecord> projects,
        DateTimeOffset now)
    {
        var sessionCandidates = sessions
            .Select(static s => new CodexWakeSessionCandidate(
                s.WorkspaceId,
                s.Agent,
                s.SessionId,
                s.Tool,
                s.UpdatedAtUtc))
            .ToList();

        var lastWakeAttempts = CodexWakeSqliteReader.ReadLastWakeAttemptsByWorkspace(
            connection,
            allWorkspaces,
            allWorkspaces ? null : normalizedWorkspace,
            now);

        IEnumerable<string> workspaceIds = allWorkspaces
            ? sessionCandidates.Select(static s => s.WorkspaceId)
                .Concat(projects.Select(static p => p.WorkspaceId))
                .Concat(lastWakeAttempts.Keys)
            : [normalizedWorkspace];

        return CodexWakeRouteResolver.EvaluateSummary(
            workspaceIds,
            sessionCandidates,
            lastWakeAttempts,
            now);
    }

    private static List<RecipientUnreadCount> ReadUnreadByRecipient(SqliteConnection connection, bool allWorkspaces, string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT recipient, COUNT(*) AS unread_count
            FROM messages
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND status = 'unread'
            GROUP BY recipient
            ORDER BY unread_count DESC, recipient ASC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);

        var result = new List<RecipientUnreadCount>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new RecipientUnreadCount(
                Recipient: reader.GetString(0),
                UnreadCount: reader.GetInt32(1)));
        }

        return result;
    }

    private static int ReadTotalUnreadCount(SqliteConnection connection, bool allWorkspaces, string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM messages
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND status = 'unread'
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);

        var scalar = cmd.ExecuteScalar();
        return scalar is not null && scalar != DBNull.Value
            ? Convert.ToInt32(scalar, CultureInfo.InvariantCulture)
            : 0;
    }

    private static List<SwarmMessageEnvelope> ReadRecentMessages(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        int limit)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, created_at_utc, sender, recipient, topic, body,
                   pr_number, issue_number, priority, reply_to_id, status,
                   acked_by, acked_at_utc, state, wake_ok, wake_state, wake_attempt_expires_at_utc
            FROM messages
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
            ORDER BY id DESC
            LIMIT @limit
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamLimit, limit);
        return ReadMessages(cmd);
    }
}

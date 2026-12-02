using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private sealed record LegacyMessageRow(
        long Id,
        string WorkspaceId,
        string CreatedAtUtc,
        string Sender,
        string Recipient,
        string Topic,
        string Body,
        int? PrNumber,
        int? IssueNumber,
        string Priority,
        long? ReplyToId,
        string Status,
        string? AckedBy,
        string? AckedAtUtc,
        string? State,
        int? WakeOk,
        string? WakeState,
        string? WakeAttemptExpiresAtUtc);

    private sealed record LegacyLockRow(
        string WorkspaceId,
        string Agent,
        string PathPattern,
        int? PrNumber,
        string ClaimedAtUtc,
        string ExpiresAtUtc);

    private sealed record LegacyReviewClaimRow(
        string WorkspaceId,
        int PrNumber,
        string HeadSha,
        string Role,
        string Agent,
        string ClaimedAtUtc,
        string Status,
        string? ExpiresAtUtc,
        string? CompletedAtUtc);

    private sealed record LegacyWorkQueueRow(
        string WorkspaceId,
        int IssueNumber,
        string Title,
        int Priority,
        string? RiskClass,
        string Status,
        string? ClaimedBy,
        string? ClaimedAtUtc,
        string? LeaseExpiresUtc,
        string UpdatedAtUtc);

    private sealed record LegacyMetaRow(
        string WorkspaceId,
        string Key,
        string Value,
        string UpdatedAtUtc);

    private sealed record LegacyDbSnapshot(
        IReadOnlyList<LegacyMessageRow> Messages,
        IReadOnlyList<LegacyLockRow> Locks,
        IReadOnlyList<LegacyReviewClaimRow> ReviewClaims,
        IReadOnlyList<LegacyWorkQueueRow> WorkQueueItems,
        IReadOnlyList<LegacyMetaRow> MetaEntries);

    /// <summary>
    /// Reads an existing legacy single-repo <c>swarm-bus.db</c> strictly in <c>Mode=ReadOnly</c> (never mutating the source file)
    /// and imports its messages, locks, review claims, work queue items, and metadata into this v2 store idempotently.
    /// </summary>
    public LegacyImportResult ImportFromLegacyDb(string legacyDbPath)
    {
        var fullLegacyPath = ValidateLegacySourcePath(legacyDbPath, _dbPath);
        var snapshot = ReadLegacySnapshotWithRetry(fullLegacyPath);
        return ExecuteInImmediateTransaction(connection => WriteLegacyImportInTx(connection, fullLegacyPath, snapshot));
    }

    /// <summary>
    /// Asynchronously reads an existing legacy single-repo <c>swarm-bus.db</c> strictly in <c>Mode=ReadOnly</c>
    /// and imports its data into this v2 store idempotently.
    /// </summary>
    public async Task<LegacyImportResult> ImportFromLegacyDbAsync(string legacyDbPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var fullLegacyPath = ValidateLegacySourcePath(legacyDbPath, _dbPath);
        var snapshot = await ExecuteWithBusyRetryAsync(
            _ => Task.FromResult(ReadLegacySnapshot(fullLegacyPath)),
            cancellationToken).ConfigureAwait(false);

        return await ExecuteInImmediateTransactionAsync(
            connection => WriteLegacyImportInTx(connection, fullLegacyPath, snapshot),
            cancellationToken).ConfigureAwait(false);
    }

    private static string ValidateLegacySourcePath(string legacyDbPath, string targetDbPath)
    {
        var path = RequireNonEmpty(legacyDbPath, "Legacy database path must not be empty.", nameof(legacyDbPath));
        var fullPath = NormalizePathForComparison(path);
        if (PathsEqual(fullPath, targetDbPath))
        {
            throw new ArgumentException(
                $"Legacy source database path '{fullPath}' cannot be the same as the target v2 database path.",
                nameof(legacyDbPath));
        }

        ThrowIfProtectedLegacyPath(targetDbPath);

        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Legacy Swarm Bus database not found: {fullPath}", fullPath);
        }

        return fullPath;
    }

    private LegacyDbSnapshot ReadLegacySnapshotWithRetry(string fullLegacyPath) =>
        ExecuteWithBusyRetry(() => ReadLegacySnapshot(fullLegacyPath));

    private static LegacyDbSnapshot ReadLegacySnapshot(string fullLegacyPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = fullLegacyPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Default,
            Pooling = false,
            DefaultTimeout = 1
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        ExecuteNonQuery(conn, "PRAGMA busy_timeout = 1000;");

        return RunInReadTransactionCore(conn, () => new LegacyDbSnapshot(
            Messages: ReadLegacyMessages(conn),
            Locks: ReadLegacyLocks(conn),
            ReviewClaims: ReadLegacyReviewClaims(conn),
            WorkQueueItems: ReadLegacyWorkQueue(conn),
            MetaEntries: ReadLegacyMeta(conn)));
    }

    private static List<LegacyMessageRow> ReadLegacyMessages(SqliteConnection conn)
    {
        if (!TableExists(conn, TableMessages))
        {
            return [];
        }

        var cols = GetTableColumns(conn, TableMessages);
        var hasWorkspace = cols.Contains(ColWorkspaceId);
        var hasState = cols.Contains("state");
        var hasWakeOk = cols.Contains("wake_ok");
        var hasWakeState = cols.Contains("wake_state");
        var hasWakeExpires = cols.Contains("wake_attempt_expires_at_utc");

        var rows = new List<LegacyMessageRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, created_at_utc, sender, recipient, topic, body,
                   pr_number, issue_number, priority, reply_to_id, status, acked_by, acked_at_utc
            FROM messages
            ORDER BY id ASC
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            var createdAt = GetStringOrDefault(reader, 1, FormatUtc(DateTimeOffset.UtcNow));
            var sender = GetStringOrDefault(reader, 2, "unknown");
            var recipient = GetStringOrDefault(reader, 3, AllRecipient);
            var topic = GetStringOrDefault(reader, 4, "legacy");
            var body = GetStringOrDefault(reader, 5, string.Empty);
            var pr = GetNullableInt32(reader, 6);
            var issue = GetNullableInt32(reader, 7);
            var priority = NormalizePriority(GetNullableString(reader, 8));
            var replyTo = GetNullableInt64(reader, 9);
            var status = NormalizeMessageStatus(GetNullableString(reader, 10));
            var ackedBy = GetNullableString(reader, 11);
            var ackedAt = GetNullableString(reader, 12);

            rows.Add(new LegacyMessageRow(
                Id: id,
                WorkspaceId: SwarmBusConstants.DefaultWorkspaceId,
                CreatedAtUtc: createdAt,
                Sender: sender,
                Recipient: recipient,
                Topic: topic,
                Body: body,
                PrNumber: pr,
                IssueNumber: issue,
                Priority: priority,
                ReplyToId: replyTo,
                Status: status,
                AckedBy: ackedBy,
                AckedAtUtc: ackedAt,
                State: null,
                WakeOk: null,
                WakeState: null,
                WakeAttemptExpiresAtUtc: null));
        }

        if (!hasWorkspace && !hasState && !hasWakeOk && !hasWakeState && !hasWakeExpires)
        {
            return rows;
        }

        return EnrichLegacyMessageExtras(conn, rows, hasWorkspace, hasState, hasWakeOk, hasWakeState, hasWakeExpires);
    }

    private static List<LegacyMessageRow> EnrichLegacyMessageExtras(
        SqliteConnection conn,
        List<LegacyMessageRow> baseRows,
        bool hasWorkspace,
        bool hasState,
        bool hasWakeOk,
        bool hasWakeState,
        bool hasWakeExpires)
    {
        var extrasById = new Dictionary<long, (string WorkspaceId, string? State, int? WakeOk, string? WakeState, string? WakeExpires)>();
        var workspaceById = hasWorkspace ? ReadColumnById(conn, "SELECT id, workspace_id FROM messages") : [];
        var stateById = hasState ? ReadColumnById(conn, "SELECT id, state FROM messages") : [];
        var wakeOkById = hasWakeOk ? ReadNullableIntColumnById(conn, "SELECT id, wake_ok FROM messages") : [];
        var wakeStateById = hasWakeState ? ReadColumnById(conn, "SELECT id, wake_state FROM messages") : [];
        var wakeExpiresById = hasWakeExpires ? ReadColumnById(conn, "SELECT id, wake_attempt_expires_at_utc FROM messages") : [];

        foreach (var row in baseRows)
        {
            var ws = workspaceById.TryGetValue(row.Id, out var rawWs)
                ? PathPatternMatcher.NormalizeWorkspaceId(rawWs)
                : SwarmBusConstants.DefaultWorkspaceId;
            stateById.TryGetValue(row.Id, out var st);
            int? wakeOk = wakeOkById.TryGetValue(row.Id, out var wOk) ? wOk : null;
            wakeStateById.TryGetValue(row.Id, out var rawWakeState);
            wakeExpiresById.TryGetValue(row.Id, out var rawWakeExp);
            extrasById[row.Id] = (ws, st, wakeOk, NormalizeLegacyWakeState(rawWakeState, wakeOk), rawWakeExp);
        }

        return baseRows
            .Select(r =>
            {
                var ex = extrasById[r.Id];
                return r with
                {
                    WorkspaceId = ex.WorkspaceId,
                    State = ex.State,
                    WakeOk = ex.WakeOk,
                    WakeState = ex.WakeState,
                    WakeAttemptExpiresAtUtc = ex.WakeExpires
                };
            })
            .ToList();
    }

    private static Dictionary<long, string?> ReadColumnById(SqliteConnection conn, string sql)
    {
        var map = new Dictionary<long, string?>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetInt64(0)] = GetNullableString(reader, 1);
        }

        return map;
    }

    private static Dictionary<long, int?> ReadNullableIntColumnById(SqliteConnection conn, string sql)
    {
        var map = new Dictionary<long, int?>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetInt64(0)] = GetNullableInt32(reader, 1);
        }

        return map;
    }
}

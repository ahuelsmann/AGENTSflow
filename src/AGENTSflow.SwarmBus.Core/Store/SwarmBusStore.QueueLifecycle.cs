using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private sealed record ParsedQueueDone(
        string WorkspaceId,
        int IssueNumber,
        string? ExpectedStatus,
        string? ExpectedOwner,
        string? ClaimedBeforeIso,
        bool HasGuards);

    private static ParsedQueueDone ValidateQueueDoneRequest(WorkQueueDoneRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.IssueNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_queue done requires positive integer \"issue_number\".");
        }

        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var expectedStatus = string.IsNullOrWhiteSpace(request.ExpectedStatus)
            ? null
            : request.ExpectedStatus.Trim().ToLowerInvariant();
        if (expectedStatus is not null && !SwarmBusConstants.ValidQueueStatuses.Contains(expectedStatus))
        {
            throw new ArgumentException(
                $"Invalid expected_status '{expectedStatus}'. Expected: queued, claimed, done, removed.",
                nameof(request));
        }

        var expectedOwner = string.IsNullOrWhiteSpace(request.ExpectedOwner) ? null : request.ExpectedOwner.Trim();
        var claimedBeforeIso = request.ClaimedBeforeUtc.HasValue ? FormatUtc(request.ClaimedBeforeUtc.Value) : null;
        var hasGuards = expectedStatus is not null || expectedOwner is not null || claimedBeforeIso is not null;

        return new ParsedQueueDone(workspaceId, request.IssueNumber, expectedStatus, expectedOwner, claimedBeforeIso, hasGuards);
    }

    private WorkQueueMutationResult ExecuteQueueDoneInTx(SqliteConnection connection, ParsedQueueDone parsed)
    {
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE work_queue
            SET status = 'done', lease_expires_utc = NULL, updated_at_utc = @updatedAt
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND issue_number = @issueNumber
              AND (@expectedStatus IS NULL OR status = @expectedStatus)
              AND (@expectedOwner IS NULL OR lower(claimed_by) = lower(@expectedOwner))
              AND (@claimedBeforeUtc IS NULL OR (claimed_at_utc IS NOT NULL AND claimed_at_utc < @claimedBeforeUtc))
            """;
        cmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        AddWorkspaceIdParameters(cmd, parsed.WorkspaceId);
        cmd.Parameters.AddWithValue(ParamIssueNumber, parsed.IssueNumber);
        cmd.Parameters.AddWithValue("@expectedStatus", (object?)parsed.ExpectedStatus ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@expectedOwner", (object?)parsed.ExpectedOwner ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@claimedBeforeUtc", (object?)parsed.ClaimedBeforeIso ?? DBNull.Value);

        var changed = cmd.ExecuteNonQuery() > 0;
        var item = ReadWorkQueueItem(connection, parsed.WorkspaceId, parsed.IssueNumber);

        if (!changed && parsed.HasGuards && item is not null)
        {
            return new WorkQueueMutationResult(
                Ok: false,
                Action: StatusDone,
                WorkspaceId: parsed.WorkspaceId,
                IssueNumber: parsed.IssueNumber,
                Changed: false,
                Item: item,
                Reason: "guard_mismatch");
        }

        return new WorkQueueMutationResult(
            Ok: true,
            Action: StatusDone,
            WorkspaceId: parsed.WorkspaceId,
            IssueNumber: parsed.IssueNumber,
            Changed: changed,
            Item: item);
    }

    private static (string WorkspaceId, string? StatusFilter) ValidateQueueListArgs(string? status, string? workspaceId)
    {
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        var statusFilter = string.IsNullOrWhiteSpace(status) ? null : status.Trim().ToLowerInvariant();
        if (statusFilter is not null && !SwarmBusConstants.ValidQueueStatuses.Contains(statusFilter))
        {
            throw new ArgumentException($"Invalid status '{statusFilter}'. Expected: queued, claimed, done, removed.", nameof(status));
        }

        return (normalizedWorkspace, statusFilter);
    }

    private static WorkQueueListResult ReadQueueListSnapshot(SqliteConnection connection, string normalizedWorkspace, string? statusFilter)
    {
        var items = ReadWorkQueueItems(connection, normalizedWorkspace, statusFilter);
        var meta = ReadMetaMap(connection, normalizedWorkspace);
        var codeWip = meta.TryGetValue(CodeWipMetaKey, out var rawWip) && int.TryParse(rawWip, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

        return new WorkQueueListResult(
            Ok: true,
            WorkspaceId: normalizedWorkspace,
            CodeWip: codeWip,
            Meta: meta,
            Items: items);
    }

    private static void UpsertMetaInTx(SqliteConnection connection, string workspaceId, string key, string value, string nowIso)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO meta (workspace_id, key, value, updated_at_utc)
            VALUES (@workspaceId, @key, @value, @updatedAt)
            ON CONFLICT(workspace_id, key) DO UPDATE SET
                value = excluded.value,
                updated_at_utc = excluded.updated_at_utc
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamKey, key);
        cmd.Parameters.AddWithValue(ParamValue, value);
        cmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Collapses <c>work_queue</c> rows for one issue that were written under legacy workspace aliases
    /// (e.g. <c>mobadev</c>) into a single row stored under the canonical workspace ID, so that a later
    /// <c>INSERT ... ON CONFLICT(workspace_id, issue_number)</c> updates in place instead of adding a second row.
    /// The surviving row prefers an active claim, then the canonical row, then the oldest row; other rows are deleted.
    /// </summary>
    private void CanonicalizeQueueIssueInTx(SqliteConnection connection, string workspaceId, int issueNumber)
    {
        if (WorkspaceIdAliases.GetAliasGroup(workspaceId).Count <= 1)
        {
            return;
        }

        var nowUtc = _timeProvider.GetUtcNow();
        var candidates = new List<(long Id, string WorkspaceId, int Rank)>();
        using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.CommandText = """
                SELECT id, workspace_id, status, lease_expires_utc
                FROM work_queue
                WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2) AND issue_number = @issueNumber
                """;
            AddWorkspaceIdParameters(selectCmd, workspaceId);
            selectCmd.Parameters.AddWithValue(ParamIssueNumber, issueNumber);
            using var reader = selectCmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var rowWorkspaceId = reader.GetString(1);
                var status = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                var leaseExpiresStr = reader.IsDBNull(3) ? null : reader.GetString(3);
                var rank = 2;
                if (string.Equals(status, "claimed", StringComparison.Ordinal))
                {
                    var isActive = leaseExpiresStr is null ||
                        (DateTimeOffset.TryParse(leaseExpiresStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var expiresAt) &&
                         expiresAt > nowUtc);
                    rank = isActive ? 0 : 1;
                }

                candidates.Add((id, rowWorkspaceId, rank));
            }
        }

        var rows = candidates
            .OrderBy(c => c.Rank)
            .ThenBy(c => string.Equals(c.WorkspaceId, workspaceId, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(c => c.Id)
            .Select(c => (c.Id, c.WorkspaceId))
            .ToList();

        if (rows.Count == 0 || (rows.Count == 1 && string.Equals(rows[0].WorkspaceId, workspaceId, StringComparison.Ordinal)))
        {
            return;
        }

        foreach (var duplicate in rows.Skip(1))
        {
            using var deleteCmd = connection.CreateCommand();
            deleteCmd.CommandText = "DELETE FROM work_queue WHERE id = @id";
            deleteCmd.Parameters.AddWithValue(ParamId, duplicate.Id);
            deleteCmd.ExecuteNonQuery();
        }

        if (!string.Equals(rows[0].WorkspaceId, workspaceId, StringComparison.Ordinal))
        {
            using var updateCmd = connection.CreateCommand();
            updateCmd.CommandText = "UPDATE work_queue SET workspace_id = @workspaceId WHERE id = @id";
            updateCmd.Parameters.AddWithValue(ParamWorkspaceId, workspaceId);
            updateCmd.Parameters.AddWithValue(ParamId, rows[0].Id);
            updateCmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Applies <see cref="CanonicalizeQueueIssueInTx"/> to every issue in the workspace that still has a legacy-alias row.
    /// </summary>
    private void CanonicalizeQueueWorkspaceInTx(SqliteConnection connection, string workspaceId)
    {
        if (WorkspaceIdAliases.GetAliasGroup(workspaceId).Count <= 1)
        {
            return;
        }

        var issueNumbers = new List<int>();
        using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.CommandText = """
                SELECT DISTINCT issue_number
                FROM work_queue
                WHERE workspace_id IN (@workspaceIdAlias1, @workspaceIdAlias2) AND workspace_id <> @workspaceId
                """;
            AddWorkspaceIdParameters(selectCmd, workspaceId);
            using var reader = selectCmd.ExecuteReader();
            while (reader.Read())
            {
                issueNumbers.Add(reader.GetInt32(0));
            }
        }

        foreach (var issueNumber in issueNumbers)
        {
            CanonicalizeQueueIssueInTx(connection, workspaceId, issueNumber);
        }
    }

    private static WorkQueueItem? ReadWorkQueueItem(SqliteConnection connection, string workspaceId, int issueNumber)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, issue_number, title, priority, risk_class, status,
                   claimed_by, claimed_at_utc, lease_expires_utc, updated_at_utc
            FROM work_queue
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2) AND issue_number = @issueNumber
            ORDER BY CASE WHEN workspace_id = @workspaceId THEN 0 ELSE 1 END
            LIMIT 1
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamIssueNumber, issueNumber);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapWorkQueueItem(reader) : null;
    }

    private static WorkQueueItem? ReadWorkQueueItemById(SqliteConnection connection, long id)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, issue_number, title, priority, risk_class, status,
                   claimed_by, claimed_at_utc, lease_expires_utc, updated_at_utc
            FROM work_queue
            WHERE id = @id
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue(ParamId, id);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapWorkQueueItem(reader) : null;
    }

    private static List<WorkQueueItem> ReadWorkQueueItems(SqliteConnection connection, string workspaceId, string? statusFilter)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, issue_number, title, priority, risk_class, status,
                   claimed_by, claimed_at_utc, lease_expires_utc, updated_at_utc
            FROM work_queue
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND (@status IS NULL OR status = @status)
            ORDER BY priority ASC, id ASC
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamStatus, (object?)statusFilter ?? DBNull.Value);

        var items = new List<WorkQueueItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(MapWorkQueueItem(reader));
        }

        return items;
    }

    private static WorkQueueItem MapWorkQueueItem(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            IssueNumber: reader.GetInt32(2),
            Title: reader.GetString(3),
            Priority: reader.GetInt32(4),
            RiskClass: GetNullableString(reader, 5),
            Status: reader.GetString(6),
            ClaimedBy: GetNullableString(reader, 7),
            ClaimedAtUtc: GetNullableUtc(reader, 8),
            LeaseExpiresUtc: GetNullableUtc(reader, 9),
            UpdatedAtUtc: ParseUtcOrMin(reader.GetString(10)),
            WorkspaceId: GetStringOrDefault(reader, 1, SwarmBusConstants.DefaultWorkspaceId));

    private static Dictionary<string, string> ReadMetaMap(SqliteConnection connection, string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT key, value
            FROM meta
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
            ORDER BY key ASC
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetString(1);
        }

        return map;
    }

    private static int ReadMetaInt(SqliteConnection connection, string workspaceId, string key)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2) AND key = @key ORDER BY CASE WHEN workspace_id = @workspaceId THEN 0 ELSE 1 END LIMIT 1";
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamKey, key);
        var raw = cmd.ExecuteScalar() as string;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }
}

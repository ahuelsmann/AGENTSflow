using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static List<LegacyLockRow> ReadLegacyLocks(SqliteConnection conn)
    {
        if (!TableExists(conn, TableLocks))
        {
            return [];
        }

        var hasWorkspace = GetTableColumns(conn, TableLocks).Contains(ColWorkspaceId);
        var rows = new List<LegacyLockRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = hasWorkspace
            ? "SELECT workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc FROM locks ORDER BY id ASC"
            : "SELECT 'default', agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc FROM locks ORDER BY id ASC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var agent = GetNullableString(reader, 1);
            var pathPattern = GetNullableString(reader, 2);
            if (string.IsNullOrWhiteSpace(agent) || string.IsNullOrWhiteSpace(pathPattern))
            {
                continue;
            }

            rows.Add(new LegacyLockRow(
                WorkspaceId: PathPatternMatcher.NormalizeWorkspaceId(GetNullableString(reader, 0)),
                Agent: agent.Trim(),
                PathPattern: pathPattern.Trim(),
                PrNumber: GetNullableInt32(reader, 3),
                ClaimedAtUtc: GetStringOrDefault(reader, 4, FormatUtc(DateTimeOffset.UtcNow)),
                ExpiresAtUtc: GetStringOrDefault(reader, 5, FormatUtc(DateTimeOffset.UtcNow))));
        }

        return rows;
    }

    private static List<LegacyReviewClaimRow> ReadLegacyReviewClaims(SqliteConnection conn)
    {
        if (!TableExists(conn, TableReviewClaims))
        {
            return [];
        }

        var cols = GetTableColumns(conn, TableReviewClaims);
        var hasWorkspace = cols.Contains(ColWorkspaceId);
        var hasStatus = cols.Contains(ColStatus);
        var hasExpires = cols.Contains("expires_at_utc");
        var hasCompleted = cols.Contains("completed_at_utc");

        var rows = new List<LegacyReviewClaimRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = hasWorkspace
            ? "SELECT id, workspace_id, pr_number, head_sha, role, agent, claimed_at_utc FROM review_claims ORDER BY id ASC"
            : "SELECT id, 'default', pr_number, head_sha, role, agent, claimed_at_utc FROM review_claims ORDER BY id ASC";
        var statusById = hasStatus ? ReadColumnById(conn, "SELECT id, status FROM review_claims") : [];
        var expiresById = hasExpires ? ReadColumnById(conn, "SELECT id, expires_at_utc FROM review_claims") : [];
        var completedById = hasCompleted ? ReadColumnById(conn, "SELECT id, completed_at_utc FROM review_claims") : [];

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            var prNumber = reader.GetInt32(2);
            var rawSha = GetNullableString(reader, 3);
            var rawRole = GetNullableString(reader, 4);
            var agent = GetNullableString(reader, 5);
            if (prNumber <= 0 || string.IsNullOrWhiteSpace(rawSha) || !HeadShaRegex().IsMatch(rawSha.Trim()) ||
                string.IsNullOrWhiteSpace(rawRole) || string.IsNullOrWhiteSpace(agent))
            {
                continue;
            }

            statusById.TryGetValue(id, out var rawStatus);
            expiresById.TryGetValue(id, out var expiresAt);
            completedById.TryGetValue(id, out var completedAt);

            rows.Add(new LegacyReviewClaimRow(
                WorkspaceId: PathPatternMatcher.NormalizeWorkspaceId(GetNullableString(reader, 1)),
                PrNumber: prNumber,
                HeadSha: rawSha.Trim().ToLowerInvariant(),
                Role: rawRole.Trim().ToLowerInvariant(),
                Agent: agent.Trim(),
                ClaimedAtUtc: GetStringOrDefault(reader, 6, FormatUtc(DateTimeOffset.UtcNow)),
                Status: NormalizeLegacyReviewClaimStatus(rawStatus),
                ExpiresAtUtc: expiresAt,
                CompletedAtUtc: completedAt));
        }

        return rows;
    }

    private static List<LegacyWorkQueueRow> ReadLegacyWorkQueue(SqliteConnection conn)
    {
        if (!TableExists(conn, TableWorkQueue))
        {
            return [];
        }

        var hasWorkspace = GetTableColumns(conn, TableWorkQueue).Contains(ColWorkspaceId);
        var rows = new List<LegacyWorkQueueRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = hasWorkspace
            ? "SELECT workspace_id, issue_number, title, priority, risk_class, status, claimed_by, claimed_at_utc, lease_expires_utc, updated_at_utc FROM work_queue ORDER BY id ASC"
            : "SELECT 'default', issue_number, title, priority, risk_class, status, claimed_by, claimed_at_utc, lease_expires_utc, updated_at_utc FROM work_queue ORDER BY id ASC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var issueNumber = reader.GetInt32(1);
            var title = GetNullableString(reader, 2);
            if (issueNumber <= 0 || string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            var normalizedStatus = NormalizeLegacyWorkQueueStatus(GetNullableString(reader, 5));
            var claimedBy = normalizedStatus == StatusClaimed ? GetNullableString(reader, 6) : null;
            var claimedAt = normalizedStatus == StatusClaimed ? GetNullableString(reader, 7) : null;
            var leaseExpires = normalizedStatus == StatusClaimed ? GetNullableString(reader, 8) : null;

            rows.Add(new LegacyWorkQueueRow(
                WorkspaceId: PathPatternMatcher.NormalizeWorkspaceId(GetNullableString(reader, 0)),
                IssueNumber: issueNumber,
                Title: title.Trim(),
                Priority: reader.IsDBNull(3) ? 2 : reader.GetInt32(3),
                RiskClass: GetNullableString(reader, 4),
                Status: normalizedStatus,
                ClaimedBy: claimedBy,
                ClaimedAtUtc: claimedAt,
                LeaseExpiresUtc: leaseExpires,
                UpdatedAtUtc: GetStringOrDefault(reader, 9, FormatUtc(DateTimeOffset.UtcNow))));
        }

        return rows;
    }

    private static List<LegacyMetaRow> ReadLegacyMeta(SqliteConnection conn)
    {
        if (!TableExists(conn, TableMeta))
        {
            return [];
        }

        var hasWorkspace = GetTableColumns(conn, TableMeta).Contains(ColWorkspaceId);
        var rows = new List<LegacyMetaRow>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = hasWorkspace
            ? "SELECT workspace_id, key, value, updated_at_utc FROM meta"
            : "SELECT 'default', key, value, updated_at_utc FROM meta";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var key = GetNullableString(reader, 1);
            var value = GetNullableString(reader, 2);
            if (string.IsNullOrWhiteSpace(key) || value is null)
            {
                continue;
            }

            rows.Add(new LegacyMetaRow(
                WorkspaceId: PathPatternMatcher.NormalizeWorkspaceId(GetNullableString(reader, 0)),
                Key: key.Trim(),
                Value: value,
                UpdatedAtUtc: GetStringOrDefault(reader, 3, FormatUtc(DateTimeOffset.UtcNow))));
        }

        return rows;
    }

    private static LegacyImportResult WriteLegacyImportInTx(SqliteConnection connection, string sourcePath, LegacyDbSnapshot snapshot)
    {
        var msgCount = ImportMessagesInTx(connection, snapshot.Messages);
        var lockCount = ImportLocksInTx(connection, snapshot.Locks);
        var claimCount = ImportReviewClaimsInTx(connection, snapshot.ReviewClaims);
        var queueCount = ImportWorkQueueInTx(connection, snapshot.WorkQueueItems);
        var metaCount = ImportMetaInTx(connection, snapshot.MetaEntries);

        return new LegacyImportResult(
            SourcePath: sourcePath,
            MessagesImported: msgCount,
            LocksImported: lockCount,
            ReviewClaimsImported: claimCount,
            WorkQueueItemsImported: queueCount,
            MetaEntriesImported: metaCount);
    }

    private static int ImportMessagesInTx(SqliteConnection connection, IReadOnlyList<LegacyMessageRow> rows)
    {
        var imported = 0;
        foreach (var row in rows)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO messages (
                    id, workspace_id, created_at_utc, sender, recipient, topic, body,
                    pr_number, issue_number, priority, reply_to_id, status,
                    acked_by, acked_at_utc, state, wake_ok, wake_state, wake_attempt_expires_at_utc)
                VALUES (
                    @id, @workspaceId, @createdAt, @sender, @recipient, @topic, @body,
                    @prNumber, @issueNumber, @priority, @replyToId, @status,
                    @ackedBy, @ackedAt, @state, @wakeOk, @wakeState, @wakeExpires)
                ON CONFLICT(id) DO NOTHING
                """;
            cmd.Parameters.AddWithValue(ParamId, row.Id);
            AddWorkspaceIdParameters(cmd, row.WorkspaceId);
            cmd.Parameters.AddWithValue(ParamCreatedAt, row.CreatedAtUtc);
            cmd.Parameters.AddWithValue(ParamSender, row.Sender);
            cmd.Parameters.AddWithValue(ParamRecipient, row.Recipient);
            cmd.Parameters.AddWithValue(ParamTopic, row.Topic);
            cmd.Parameters.AddWithValue(ParamBody, row.Body);
            cmd.Parameters.AddWithValue(ParamPrNumber, (object?)row.PrNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamIssueNumber, (object?)row.IssueNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamPriority, row.Priority);
            cmd.Parameters.AddWithValue(ParamReplyToId, (object?)row.ReplyToId ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamStatus, row.Status);
            cmd.Parameters.AddWithValue(ParamAckedBy, (object?)row.AckedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamAckedAt, (object?)row.AckedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamState, (object?)row.State ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamWakeOk, (object?)row.WakeOk ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamWakeState, (object?)row.WakeState ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamWakeExpires, (object?)row.WakeAttemptExpiresAtUtc ?? DBNull.Value);
            imported += cmd.ExecuteNonQuery();
        }

        return imported;
    }

    private static int ImportLocksInTx(SqliteConnection connection, IReadOnlyList<LegacyLockRow> rows)
    {
        var imported = 0;
        foreach (var row in rows)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
                VALUES (@workspaceId, @agent, @pathPattern, @prNumber, @claimedAt, @expiresAt)
                ON CONFLICT(workspace_id, path_pattern) DO NOTHING
                """;
            AddWorkspaceIdParameters(cmd, row.WorkspaceId);
            cmd.Parameters.AddWithValue(ParamAgent, row.Agent);
            cmd.Parameters.AddWithValue(ParamPathPattern, row.PathPattern);
            cmd.Parameters.AddWithValue(ParamPrNumber, (object?)row.PrNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamClaimedAt, row.ClaimedAtUtc);
            cmd.Parameters.AddWithValue(ParamExpiresAt, row.ExpiresAtUtc);
            imported += cmd.ExecuteNonQuery();
        }

        return imported;
    }

    private static int ImportReviewClaimsInTx(SqliteConnection connection, IReadOnlyList<LegacyReviewClaimRow> rows)
    {
        var imported = 0;
        foreach (var row in rows)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO review_claims (workspace_id, pr_number, head_sha, role, agent, claimed_at_utc, status, expires_at_utc, completed_at_utc)
                VALUES (@workspaceId, @prNumber, @headSha, @role, @agent, @claimedAt, @status, @expiresAt, @completedAt)
                ON CONFLICT(workspace_id, pr_number, head_sha, role) DO NOTHING
                """;
            AddWorkspaceIdParameters(cmd, row.WorkspaceId);
            cmd.Parameters.AddWithValue(ParamPrNumber, row.PrNumber);
            cmd.Parameters.AddWithValue(ParamHeadSha, row.HeadSha);
            cmd.Parameters.AddWithValue(ParamRole, row.Role);
            cmd.Parameters.AddWithValue(ParamAgent, row.Agent);
            cmd.Parameters.AddWithValue(ParamClaimedAt, row.ClaimedAtUtc);
            cmd.Parameters.AddWithValue(ParamStatus, row.Status);
            cmd.Parameters.AddWithValue(ParamExpiresAt, (object?)row.ExpiresAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamCompletedAt, (object?)row.CompletedAtUtc ?? DBNull.Value);
            imported += cmd.ExecuteNonQuery();
        }

        return imported;
    }

    private static int ImportWorkQueueInTx(SqliteConnection connection, IReadOnlyList<LegacyWorkQueueRow> rows)
    {
        var imported = 0;
        foreach (var row in rows)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO work_queue (workspace_id, issue_number, title, priority, risk_class, status, claimed_by, claimed_at_utc, lease_expires_utc, updated_at_utc)
                VALUES (@workspaceId, @issueNumber, @title, @priority, @riskClass, @status, @claimedBy, @claimedAt, @leaseExpires, @updatedAt)
                ON CONFLICT(workspace_id, issue_number) DO NOTHING
                """;
            AddWorkspaceIdParameters(cmd, row.WorkspaceId);
            cmd.Parameters.AddWithValue(ParamIssueNumber, row.IssueNumber);
            cmd.Parameters.AddWithValue(ParamTitle, row.Title);
            cmd.Parameters.AddWithValue(ParamPriority, row.Priority);
            cmd.Parameters.AddWithValue(ParamRiskClass, (object?)row.RiskClass ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamStatus, row.Status);
            cmd.Parameters.AddWithValue(ParamClaimedBy, (object?)row.ClaimedBy ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamClaimedAt, (object?)row.ClaimedAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamLeaseExpires, (object?)row.LeaseExpiresUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue(ParamUpdatedAt, row.UpdatedAtUtc);
            imported += cmd.ExecuteNonQuery();
        }

        return imported;
    }

    private static int ImportMetaInTx(SqliteConnection connection, IReadOnlyList<LegacyMetaRow> rows)
    {
        var imported = 0;
        foreach (var row in rows)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO meta (workspace_id, key, value, updated_at_utc)
                VALUES (@workspaceId, @key, @value, @updatedAt)
                ON CONFLICT(workspace_id, key) DO NOTHING
                """;
            AddWorkspaceIdParameters(cmd, row.WorkspaceId);
            cmd.Parameters.AddWithValue(ParamKey, row.Key);
            cmd.Parameters.AddWithValue(ParamValue, row.Value);
            cmd.Parameters.AddWithValue(ParamUpdatedAt, row.UpdatedAtUtc);
            imported += cmd.ExecuteNonQuery();
        }

        return imported;
    }
}

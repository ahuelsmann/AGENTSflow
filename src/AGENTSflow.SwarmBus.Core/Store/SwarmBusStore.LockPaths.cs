using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static void UpsertLockPathInTx(
        SqliteConnection connection,
        IReadOnlyList<PathLockLease> existingLocks,
        LockUpsertEntry entry)
    {
        var normalizedReq = PathPatternMatcher.NormalizePath(entry.PathPattern);
        var matchingLocks = existingLocks
            .Where(l => string.Equals(PathPatternMatcher.NormalizePath(l.PathPattern), normalizedReq, StringComparison.Ordinal))
            .OrderBy(l => string.Equals(l.WorkspaceId, entry.WorkspaceId, StringComparison.Ordinal) &&
                          string.Equals(l.PathPattern, entry.PathPattern, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(l => l.Id)
            .ToList();

        if (matchingLocks.Count > 0)
        {
            var survivor = matchingLocks[0];
            var duplicateIds = matchingLocks.Skip(1).Select(l => l.Id).ToList();
            DeleteLocksByIdInTx(connection, duplicateIds);

            using var update = connection.CreateCommand();
            update.CommandText = """
                UPDATE locks
                SET workspace_id = @workspaceId,
                    path_pattern = @pathPattern,
                    agent = @agent,
                    pr_number = @prNumber,
                    claimed_at_utc = @claimedAt,
                    expires_at_utc = @expiresAt
                WHERE id = @id
                """;
            update.Parameters.AddWithValue(ParamId, survivor.Id);
            AddWorkspaceIdParameters(update, entry.WorkspaceId);
            update.Parameters.AddWithValue(ParamAgent, entry.Agent);
            update.Parameters.AddWithValue(ParamPathPattern, entry.PathPattern);
            update.Parameters.AddWithValue(ParamPrNumber, (object?)entry.PrNumber ?? DBNull.Value);
            update.Parameters.AddWithValue(ParamClaimedAt, entry.ClaimedAtIso);
            update.Parameters.AddWithValue(ParamExpiresAt, entry.ExpiresAtIso);
            update.ExecuteNonQuery();
            return;
        }

        using var upsert = connection.CreateCommand();
        upsert.CommandText = """
            INSERT INTO locks (workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc)
            VALUES (@workspaceId, @agent, @pathPattern, @prNumber, @claimedAt, @expiresAt)
            ON CONFLICT(workspace_id, path_pattern) DO UPDATE SET
                agent = excluded.agent,
                pr_number = excluded.pr_number,
                claimed_at_utc = excluded.claimed_at_utc,
                expires_at_utc = excluded.expires_at_utc
            """;
        AddWorkspaceIdParameters(upsert, entry.WorkspaceId);
        upsert.Parameters.AddWithValue(ParamAgent, entry.Agent);
        upsert.Parameters.AddWithValue(ParamPathPattern, entry.PathPattern);
        upsert.Parameters.AddWithValue(ParamPrNumber, (object?)entry.PrNumber ?? DBNull.Value);
        upsert.Parameters.AddWithValue(ParamClaimedAt, entry.ClaimedAtIso);
        upsert.Parameters.AddWithValue(ParamExpiresAt, entry.ExpiresAtIso);
        upsert.ExecuteNonQuery();
    }

    private static bool MatchesReleaseFilter(
        PathLockLease candidate,
        string? agent,
        int? prNumber,
        HashSet<string> cleanPaths)
    {
        if (agent is not null && !candidate.Agent.Equals(agent, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (prNumber.HasValue && candidate.PrNumber != prNumber.Value)
        {
            return false;
        }

        return cleanPaths.Count == 0 || cleanPaths.Contains(PathPatternMatcher.NormalizePath(candidate.PathPattern));
    }

    private static void DeleteLocksByIdInTx(SqliteConnection connection, IReadOnlyList<long> ids)
    {
        foreach (var id in ids)
        {
            using var delCmd = connection.CreateCommand();
            delCmd.CommandText = DeleteLockByIdSql;
            delCmd.Parameters.AddWithValue(ParamId, id);
            delCmd.ExecuteNonQuery();
        }
    }

    private static void PruneExpiredLocksInTx(SqliteConnection connection, DateTimeOffset now)
    {
        var expiredIds = new List<long>();
        using (var selectCmd = connection.CreateCommand())
        {
            selectCmd.CommandText = "SELECT id, expires_at_utc FROM locks";
            using var reader = selectCmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                var expiresAt = GetNullableUtc(reader, 1) ?? DateTimeOffset.MinValue;
                if (expiresAt <= now)
                {
                    expiredIds.Add(id);
                }
            }
        }

        DeleteLocksByIdInTx(connection, expiredIds);
    }

    private static List<PathLockLease> ReadLocksInWorkspace(SqliteConnection connection, string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc
            FROM locks
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
            ORDER BY id ASC
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        return ReadLocksFromCommand(cmd);
    }

    private static List<PathLockLease> ReadAllLocks(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc
            FROM locks
            ORDER BY id ASC
            """;
        return ReadLocksFromCommand(cmd);
    }

    private static List<PathLockLease> ReadLocksFromCommand(SqliteCommand cmd)
    {
        var locks = new List<PathLockLease>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            locks.Add(new PathLockLease(
                Id: reader.GetInt64(0),
                Agent: reader.GetString(2),
                PathPattern: reader.GetString(3),
                PrNumber: GetNullableInt32(reader, 4),
                ClaimedAtUtc: ParseUtcOrMin(reader.GetString(5)),
                ExpiresAtUtc: ParseUtcOrMin(reader.GetString(6)),
                WorkspaceId: GetStringOrDefault(reader, 1, SwarmBusConstants.DefaultWorkspaceId)));
        }

        return locks;
    }
}

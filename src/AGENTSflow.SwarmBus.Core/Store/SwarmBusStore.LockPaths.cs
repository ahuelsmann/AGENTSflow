using System.Text.Json;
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
        var expired = new List<PathLockLease>();
        foreach (var lease in ReadAllLocks(connection))
        {
            if (lease.ExpiresAtUtc <= now)
            {
                expired.Add(lease);
            }
        }

        if (expired.Count == 0)
        {
            return;
        }

        DeleteLocksByIdInTx(connection, [.. expired.Select(static l => l.Id)]);
        RecordReleasedLocksMetaInTx(connection, expired, now, useExpiryAsReleaseTime: true);
    }

    private static void RecordReleasedLocksMetaInTx(
        SqliteConnection connection,
        IReadOnlyList<PathLockLease> released,
        DateTimeOffset now,
        bool useExpiryAsReleaseTime = false)
    {
        if (released.Count == 0)
        {
            return;
        }

        var nowIso = FormatUtc(now);
        var cutoff = now - TimeSpan.FromHours(24);
        foreach (var group in released.GroupBy(static l => PathPatternMatcher.NormalizeWorkspaceId(l.WorkspaceId), StringComparer.OrdinalIgnoreCase))
        {
            var entries = ReadReleasedLockMetaEntries(connection, group.Key, cutoff);
            foreach (var lease in group)
            {
                var at = useExpiryAsReleaseTime ? lease.ExpiresAtUtc : now;
                if (at < cutoff)
                {
                    continue;
                }

                var atIso = FormatUtc(at);
                entries.RemoveAll(e =>
                    string.Equals(e.Agent, lease.Agent, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.Path, lease.PathPattern, StringComparison.OrdinalIgnoreCase) &&
                    e.Pr == lease.PrNumber);
                entries.Add(new ReleasedLockMetaEntry(lease.Agent, lease.PathPattern, lease.PrNumber, atIso));
            }

            if (entries.Count > 128)
            {
                entries.Sort(static (a, b) => string.CompareOrdinal(a.At, b.At));
                entries.RemoveRange(0, entries.Count - 128);
            }

            var json = JsonSerializer.Serialize(entries);
            UpsertMetaInTx(connection, group.Key, "kanban.released_locks", json, nowIso);
        }
    }

    private static List<ReleasedLockMetaEntry> ReadReleasedLockMetaEntries(
        SqliteConnection connection,
        string workspaceId,
        DateTimeOffset cutoff)
    {
        var result = new List<ReleasedLockMetaEntry>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE lower(workspace_id) = lower(@workspaceId) AND key = @key LIMIT 1;";
        cmd.Parameters.AddWithValue("@workspaceId", workspaceId);
        cmd.Parameters.AddWithValue(ParamKey, "kanban.released_locks");
        if (cmd.ExecuteScalar() is not string raw || string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<List<ReleasedLockMetaEntry>>(raw);
            if (parsed is null)
            {
                return result;
            }

            foreach (var item in parsed)
            {
                if (DateTimeOffset.TryParse(item.At, out var at) && at >= cutoff)
                {
                    result.Add(item);
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed metadata entry and reset cleanly.
        }

        return result;
    }

    private sealed record ReleasedLockMetaEntry(string? Agent, string? Path, int? Pr, string At);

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

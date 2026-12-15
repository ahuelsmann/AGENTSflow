using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

public static partial class SwarmBusKanbanSignalReader
{
    private static void AppendLocksFingerprint(
        SqliteConnection connection,
        DateTimeOffset now,
        HashSet<string>? allowedWorkspaces,
        StringBuilder sb)
    {
        if (!TableExists(connection, "locks"))
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT workspace_id, agent, path_pattern, pr_number, expires_at_utc FROM locks ORDER BY id ASC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ws = GetNullableString(reader, 0);
            if (allowedWorkspaces is not null && (string.IsNullOrWhiteSpace(ws) || !allowedWorkspaces.Contains(ws)))
            {
                continue;
            }

            var expires = ParseUtc(GetNullableString(reader, 4));
            if (expires.HasValue && expires.Value > now)
            {
                sb.Append("L|")
                  .Append(ws).Append('|')
                  .Append(GetNullableString(reader, 1)).Append('|')
                  .Append(GetNullableString(reader, 2)).Append('|')
                  .Append(GetNullableInt32(reader, 3)).Append(';');
            }
        }
    }

    private static void AppendReviewClaimsFingerprint(
        SqliteConnection connection,
        HashSet<string>? allowedWorkspaces,
        StringBuilder sb)
    {
        if (!TableExists(connection, "review_claims"))
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT workspace_id, pr_number, role, agent, status FROM review_claims ORDER BY id ASC;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ws = GetNullableString(reader, 0);
            if (allowedWorkspaces is not null && (string.IsNullOrWhiteSpace(ws) || !allowedWorkspaces.Contains(ws)))
            {
                continue;
            }

            sb.Append("R|")
              .Append(ws).Append('|')
              .Append(GetNullableInt32(reader, 1)).Append('|')
              .Append(GetNullableString(reader, 2)).Append('|')
              .Append(GetNullableString(reader, 3)).Append('|')
              .Append(GetNullableString(reader, 4)).Append(';');
        }
    }

    private static void AppendSessionsFingerprint(
        SqliteConnection connection,
        DateTimeOffset now,
        HashSet<string>? allowedWorkspaces,
        StringBuilder sb)
    {
        if (!TableExists(connection, "agent_sessions"))
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT workspace_id, agent, state, issue_number, branch, activity_expires_utc FROM agent_sessions ORDER BY workspace_id, agent;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ws = GetNullableString(reader, 0);
            if (allowedWorkspaces is not null && (string.IsNullOrWhiteSpace(ws) || !allowedWorkspaces.Contains(ws)))
            {
                continue;
            }

            var expires = ParseUtc(GetNullableString(reader, 5));
            var active = expires.HasValue && expires.Value > now ? "1" : "0";
            sb.Append("S|")
              .Append(ws).Append('|')
              .Append(GetNullableString(reader, 1)).Append('|')
              .Append(GetNullableString(reader, 2)).Append('|')
              .Append(GetNullableInt32(reader, 3)).Append('|')
              .Append(GetNullableString(reader, 4)).Append('|')
              .Append(active).Append(';');
        }
    }

    private static void AppendMessagesFingerprint(
        SqliteConnection connection,
        HashSet<string>? allowedWorkspaces,
        StringBuilder sb)
    {
        if (!TableExists(connection, "messages"))
        {
            return;
        }

        if (!HasColumn(connection, "messages", "workspace_id"))
        {
            return;
        }

        var hasState = HasColumn(connection, "messages", "state");
        var wsList = allowedWorkspaces is { Count: > 0 }
            ? allowedWorkspaces.Select(static w => w.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList()
            : null;
        var wsFilter = wsList is not null
            ? $" AND lower(workspace_id) IN ({BuildInClause(wsList)})"
            : string.Empty;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = hasState
            ? $"""
              SELECT COALESCE(MAX(id), 0)
              FROM messages
              WHERE (lower(topic) IN ('delivered','delivery','slice-delivered','ready-for-review','review-request','review-claim','branch-quality','quality-gate','lock-released','locks-released','paused','work-paused')
                 OR lower(coalesce(state, '')) IN ('delivered','in-review','paused','ready'))
                {wsFilter};
              """
            : $"""
              SELECT COALESCE(MAX(id), 0)
              FROM messages
              WHERE lower(topic) IN ('delivered','delivery','slice-delivered','ready-for-review','review-request','review-claim','branch-quality','quality-gate','lock-released','locks-released','paused','work-paused')
                {wsFilter};
              """;
        if (wsList is not null)
        {
            BindAliasParams(cmd, wsList);
        }

        var maxId = cmd.ExecuteScalar();
        if (maxId is not null && maxId != DBNull.Value)
        {
            sb.Append("M|").Append(maxId).Append(';');
        }
    }

    private static void AppendReleasedLockMetaFingerprint(
        SqliteConnection connection,
        HashSet<string>? allowedWorkspaces,
        StringBuilder sb)
    {
        if (!TableExists(connection, "meta") || !HasColumn(connection, "meta", "workspace_id"))
        {
            return;
        }

        var wsList = allowedWorkspaces is { Count: > 0 }
            ? allowedWorkspaces.Select(static w => w.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList()
            : null;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = wsList is not null
            ? $"SELECT workspace_id, updated_at_utc FROM meta WHERE key = 'kanban.released_locks' AND lower(workspace_id) IN ({BuildInClause(wsList)}) ORDER BY workspace_id;"
            : "SELECT workspace_id, updated_at_utc FROM meta WHERE key = 'kanban.released_locks' ORDER BY workspace_id;";
        if (wsList is not null)
        {
            BindAliasParams(cmd, wsList);
        }

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            sb.Append("RL|").Append(GetNullableString(reader, 0)).Append('|').Append(GetNullableString(reader, 1)).Append(';');
        }
    }

    private static bool HasIssueCoordinationHistory(
        SqliteConnection connection,
        IReadOnlyList<string> aliases,
        int issueNumber,
        DateTimeOffset now)
    {
        var cutoff = now - TimeSpan.FromHours(24);
        if (TableExists(connection, "agent_sessions") && HasColumn(connection, "agent_sessions", "workspace_id"))
        {
            var hasUpdated = HasColumn(connection, "agent_sessions", "updated_at_utc");
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT issue_number, branch{(hasUpdated ? ", updated_at_utc" : ", NULL")} FROM agent_sessions WHERE lower(workspace_id) IN ({BuildInClause(aliases)});";
            BindAliasParams(cmd, aliases);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var updated = ParseUtc(GetNullableString(reader, 2));
                if (hasUpdated && (!updated.HasValue || updated.Value < cutoff))
                {
                    continue;
                }

                var explicitIssue = GetNullableInt32(reader, 0);
                var branch = GetNullableString(reader, 1);
                if (explicitIssue == issueNumber || ParseIssueNumberFromRef(branch) == issueNumber)
                {
                    return true;
                }
            }
        }

        if (TableExists(connection, "messages") && HasColumn(connection, "messages", "workspace_id"))
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT created_at_utc FROM messages WHERE lower(workspace_id) IN ({BuildInClause(aliases)}) AND (issue_number = @issue OR pr_number = @issue) ORDER BY id DESC LIMIT 20;";
            BindAliasParams(cmd, aliases);
            cmd.Parameters.AddWithValue("@issue", issueNumber);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var created = ParseUtc(GetNullableString(reader, 0));
                if (created.HasValue && created.Value >= cutoff)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void ReadReleasedLocksMeta(
        SqliteConnection connection,
        IReadOnlyList<string> aliases,
        DateTimeOffset now,
        IReadOnlyDictionary<string, (int? IssueNumber, bool IsActive)> sessionsByAgent,
        IReadOnlyDictionary<int, int>? prToIssueMap,
        Dictionary<int, SignalAccumulator> acc)
    {
        if (!TableExists(connection, "meta") || !HasColumn(connection, "meta", "workspace_id"))
        {
            return;
        }

        var cutoff = now - TimeSpan.FromHours(24);
        var noSessionFallback = new Dictionary<string, (int? IssueNumber, bool IsActive)>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT value FROM meta WHERE key = 'kanban.released_locks' AND lower(workspace_id) IN ({BuildInClause(aliases)});";
        BindAliasParams(cmd, aliases);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var raw = GetNullableString(reader, 0);
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            List<ReleasedLockRecord>? entries;
            try
            {
                entries = JsonSerializer.Deserialize<List<ReleasedLockRecord>>(raw);
            }
            catch (JsonException)
            {
                continue;
            }

            if (entries is null)
            {
                continue;
            }

            foreach (var item in entries)
            {
                var releasedAt = ParseUtc(item.At);
                if (!releasedAt.HasValue || releasedAt.Value < cutoff)
                {
                    continue;
                }

                // Resolve strictly from the historical lock entry itself (never fall back to the agent's later session).
                var issueNum = ResolveIssueFromLock(item.Agent, item.Path, item.Pr, noSessionFallback, prToIssueMap);
                if (issueNum is null or <= 0)
                {
                    continue;
                }

                var entry = GetOrCreate(acc, issueNum.Value);
                entry.LocksReleasedWithoutDelivery = true;
                entry.LatestPauseOrIdleAtUtc = MaxUtc(entry.LatestPauseOrIdleAtUtc, releasedAt);
            }
        }
    }

    private sealed record ReleasedLockRecord(string? Agent, string? Path, int? Pr, string? At);
}

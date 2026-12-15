using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

public static partial class SwarmBusKanbanSignalReader
{
    private static Dictionary<string, (int? IssueNumber, bool IsActive)> ReadSessions(
        SqliteConnection connection,
        IReadOnlyList<string> aliases,
        DateTimeOffset now,
        Dictionary<int, SignalAccumulator> acc)
    {
        var byAgent = new Dictionary<string, (int? IssueNumber, bool IsActive)>(StringComparer.OrdinalIgnoreCase);
        if (!TableExists(connection, "agent_sessions"))
        {
            return byAgent;
        }

        var hasUpdatedAt = HasColumn(connection, "agent_sessions", "updated_at_utc");
        var releaseCutoff = now - TimeSpan.FromHours(24);
        using var cmd = connection.CreateCommand();
        if (hasUpdatedAt)
        {
            cmd.CommandText = """
                SELECT agent, state, issue_number, branch, activity_expires_utc, registered_at_utc, updated_at_utc
                FROM agent_sessions
                WHERE lower(workspace_id) IN (@ws0, @ws1, @ws2, @ws3)
                ORDER BY updated_at_utc DESC;
                """;
        }
        else
        {
            cmd.CommandText = """
                SELECT agent, state, issue_number, branch, activity_expires_utc, registered_at_utc, NULL
                FROM agent_sessions
                WHERE lower(workspace_id) IN (@ws0, @ws1, @ws2, @ws3);
                """;
        }
        BindFixedAliasParams(cmd, aliases);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var agent = GetNullableString(reader, 0);
            if (string.IsNullOrWhiteSpace(agent))
            {
                continue;
            }

            var state = (GetNullableString(reader, 1) ?? "idle").Trim().ToLowerInvariant();
            var explicitIssue = GetNullableInt32(reader, 2);
            var branch = GetNullableString(reader, 3);
            var issueNum = explicitIssue is > 0 ? explicitIssue : ParseIssueNumberFromRef(branch);
            var expiresAt = ParseUtc(GetNullableString(reader, 4));
            var registeredAt = ParseUtc(GetNullableString(reader, 5));
            var updatedAt = ParseUtc(GetNullableString(reader, 6));
            var isActiveWork = state is "building" or "testing" &&
                               expiresAt.HasValue &&
                               expiresAt.Value > now;
            var isActiveReview = state is "reviewing" &&
                                 expiresAt.HasValue &&
                                 expiresAt.Value > now;

            byAgent.TryAdd(agent, (issueNum, isActiveWork));

            if (issueNum is > 0)
            {
                var entry = GetOrCreate(acc, issueNum.Value);
                if (state is "building" or "testing")
                {
                    // Keep initial start for Ready comparison, and updatedAt separately so reused sessions beat stale pauses.
                    entry.LatestActiveAtUtc = MaxUtc(entry.LatestActiveAtUtc, registeredAt ?? updatedAt);
                    entry.LatestWorkActivityAtUtc = MaxUtc(entry.LatestWorkActivityAtUtc, updatedAt ?? registeredAt);
                }

                if (isActiveWork)
                {
                    entry.HasActiveLock = true;
                    entry.ActiveWriter ??= agent.Trim();
                }
                else if (isActiveReview)
                {
                    entry.HasActiveReviewClaimTable = true;
                    entry.ActiveReviewInfo ??= $"reviewing:{agent.Trim()}";
                }
                else if (string.Equals(state, "idle", StringComparison.Ordinal) &&
                         updatedAt.HasValue &&
                         updatedAt.Value >= releaseCutoff)
                {
                    entry.SawPausedOrIdleSession = true;
                    entry.LatestPauseOrIdleAtUtc = MaxUtc(entry.LatestPauseOrIdleAtUtc, updatedAt);
                }
            }
        }

        return byAgent;
    }

    private static void ReadActiveLocks(
        SqliteConnection connection,
        IReadOnlyList<string> aliases,
        DateTimeOffset now,
        IReadOnlyDictionary<string, (int? IssueNumber, bool IsActive)> sessionsByAgent,
        IReadOnlyDictionary<int, int>? prToIssueMap,
        Dictionary<int, SignalAccumulator> acc)
    {
        if (!TableExists(connection, "locks") || !HasColumn(connection, "locks", "workspace_id"))
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT agent, path_pattern, pr_number, claimed_at_utc, expires_at_utc FROM locks WHERE lower(workspace_id) IN (@ws0, @ws1, @ws2, @ws3) ORDER BY id ASC;";
        BindFixedAliasParams(cmd, aliases);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var agent = GetNullableString(reader, 0)?.Trim();
            var pathPattern = GetNullableString(reader, 1)?.Trim();
            var prOrIssue = GetNullableInt32(reader, 2);
            var claimedAt = ParseUtc(GetNullableString(reader, 3));
            var expiresAt = ParseUtc(GetNullableString(reader, 4));
            var issueNum = ResolveIssueFromLock(agent, pathPattern, prOrIssue, sessionsByAgent, prToIssueMap);
            if (issueNum is null or <= 0)
            {
                continue;
            }

            if (!expiresAt.HasValue || expiresAt.Value <= now)
            {
                // Keep expired claim timestamp so stale pauses predating this work cannot resurrect later.
                if (claimedAt.HasValue)
                {
                    var expiredEntry = GetOrCreate(acc, issueNum.Value);
                    expiredEntry.LatestActiveAtUtc = MaxUtc(expiredEntry.LatestActiveAtUtc, claimedAt);
                }

                continue;
            }

            var entry = GetOrCreate(acc, issueNum.Value);
            entry.HasActiveLock = true;
            if (!string.IsNullOrWhiteSpace(agent))
            {
                entry.ActiveWriter ??= agent;
            }

            if (!string.IsNullOrWhiteSpace(pathPattern))
            {
                entry.LockedAreas.Add(pathPattern);
            }

            entry.LatestActiveAtUtc = MaxUtc(entry.LatestActiveAtUtc, claimedAt);
        }
    }

    private static void ReadReviewClaims(
        SqliteConnection connection,
        IReadOnlyList<string> aliases,
        DateTimeOffset now,
        IReadOnlyDictionary<int, int>? prToIssueMap,
        Dictionary<int, SignalAccumulator> acc)
    {
        if (!TableExists(connection, "review_claims") || !HasColumn(connection, "review_claims", "workspace_id"))
        {
            return;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT pr_number, role, agent, status, expires_at_utc FROM review_claims WHERE lower(workspace_id) IN (@ws0, @ws1, @ws2, @ws3) ORDER BY id DESC;";
        BindFixedAliasParams(cmd, aliases);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var prNumber = GetNullableInt32(reader, 0);
            var role = GetNullableString(reader, 1)?.Trim();
            var agent = GetNullableString(reader, 2)?.Trim();
            var status = (GetNullableString(reader, 3) ?? string.Empty).Trim().ToLowerInvariant();
            var expiresAt = ParseUtc(GetNullableString(reader, 4));

            if (!string.Equals(status, "claimed", StringComparison.Ordinal) ||
                !expiresAt.HasValue ||
                expiresAt.Value <= now ||
                prNumber is null or <= 0)
            {
                continue;
            }

            var issueNum = MapPrOrIssueNumber(prNumber.Value, prToIssueMap);
            var entry = GetOrCreate(acc, issueNum);
            entry.HasActiveReviewClaimTable = true;
            if (string.IsNullOrWhiteSpace(entry.ActiveReviewInfo))
            {
                entry.ActiveReviewInfo = !string.IsNullOrWhiteSpace(role) && !string.IsNullOrWhiteSpace(agent)
                    ? $"{role}:{agent}"
                    : agent ?? role ?? "claimed";
            }
        }
    }

    private static void ReadMessages(
        SqliteConnection connection,
        IReadOnlyList<string> aliases,
        DateTimeOffset now,
        IReadOnlyDictionary<int, int>? prToIssueMap,
        Dictionary<int, SignalAccumulator> acc)
    {
        if (!TableExists(connection, "messages") || !HasColumn(connection, "messages", "workspace_id"))
        {
            return;
        }

        var hasState = HasColumn(connection, "messages", "state");
        using var cmd = connection.CreateCommand();
        if (hasState)
        {
            cmd.CommandText = "SELECT created_at_utc, sender, topic, pr_number, issue_number, state FROM messages WHERE lower(workspace_id) IN (@ws0, @ws1, @ws2, @ws3) ORDER BY id DESC LIMIT 200;";
        }
        else
        {
            cmd.CommandText = "SELECT created_at_utc, sender, topic, pr_number, issue_number, NULL FROM messages WHERE lower(workspace_id) IN (@ws0, @ws1, @ws2, @ws3) ORDER BY id DESC LIMIT 200;";
        }
        BindFixedAliasParams(cmd, aliases);

        var reviewMsgCutoff = now - TimeSpan.FromHours(24);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var createdAt = ParseUtc(GetNullableString(reader, 0));
            var sender = GetNullableString(reader, 1)?.Trim();
            var topic = (GetNullableString(reader, 2) ?? string.Empty).Trim().ToLowerInvariant();
            var prNumber = GetNullableInt32(reader, 3);
            var explicitIssue = GetNullableInt32(reader, 4);
            var state = (GetNullableString(reader, 5) ?? string.Empty).Trim().ToLowerInvariant();

            var issueNum = explicitIssue is > 0
                ? explicitIssue
                : prNumber is > 0
                    ? MapPrOrIssueNumber(prNumber.Value, prToIssueMap)
                    : ParseIssueNumberFromRef(topic) ?? ParseIssueNumberFromRef(state);

            if (issueNum is null or <= 0)
            {
                continue;
            }

            var entry = GetOrCreate(acc, issueNum.Value);
            if (topic is "delivered" or "delivery" or "slice-delivered" or "ready-for-review" ||
                state is "delivered" or "in-review")
            {
                entry.MarkDelivered(createdAt, sender);
            }
            else if (topic is "review-claim" or "review-request" or "branch-quality" or "quality-gate")
            {
                if (createdAt.HasValue && createdAt.Value >= reviewMsgCutoff)
                {
                    entry.HasReviewMessage = true;
                    entry.LatestReviewMessageAtUtc = MaxUtc(entry.LatestReviewMessageAtUtc, createdAt);
                    entry.ActiveReviewInfo ??= !string.IsNullOrWhiteSpace(sender) ? $"{topic}:{sender}" : topic;
                }
            }
            else if ((topic is "lock-released" or "locks-released" or "paused" or "work-paused" ||
                      state is "paused" or "ready") &&
                     createdAt.HasValue &&
                     createdAt.Value >= reviewMsgCutoff)
            {
                entry.SawPauseMessage = true;
                entry.LatestExplicitPauseAtUtc = MaxUtc(entry.LatestExplicitPauseAtUtc, createdAt);
                entry.LatestPauseOrIdleAtUtc = MaxUtc(entry.LatestPauseOrIdleAtUtc, createdAt);
            }
        }
    }

    private static SqliteConnection OpenReadOnly(string databasePath)
    {
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 2,
        }.ToString();
        var conn = new SqliteConnection(connStr);
        conn.Open();
        return conn;
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = @name LIMIT 1;";
        cmd.Parameters.AddWithValue("@name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static bool HasColumn(SqliteConnection connection, string tableName, string columnName)
    {
        var pragmaSql = tableName switch
        {
            "agent_sessions" => "PRAGMA table_info(agent_sessions);",
            "locks" => "PRAGMA table_info(locks);",
            "review_claims" => "PRAGMA table_info(review_claims);",
            "messages" => "PRAGMA table_info(messages);",
            "meta" => "PRAGMA table_info(meta);",
            _ => throw new ArgumentOutOfRangeException(nameof(tableName), tableName, "Unsupported table name."),
        };

        using var cmd = connection.CreateCommand();
        cmd.CommandText = pragmaSql;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void BindFixedAliasParams(SqliteCommand cmd, IReadOnlyList<string> aliases)
    {
        var fallback = aliases.Count > 0 ? aliases[0].ToLowerInvariant() : string.Empty;
        cmd.Parameters.AddWithValue("@ws0", aliases.Count > 0 ? aliases[0].ToLowerInvariant() : fallback);
        cmd.Parameters.AddWithValue("@ws1", aliases.Count > 1 ? aliases[1].ToLowerInvariant() : fallback);
        cmd.Parameters.AddWithValue("@ws2", aliases.Count > 2 ? aliases[2].ToLowerInvariant() : fallback);
        cmd.Parameters.AddWithValue("@ws3", aliases.Count > 3 ? aliases[3].ToLowerInvariant() : fallback);
    }

    private static string? GetNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static int? GetNullableInt32(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    private static DateTimeOffset? ParseUtc(string? raw) =>
        DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
}

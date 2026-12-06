using System.Globalization;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private const int MaxParentWalkHops = 8;
    private static readonly TimeSpan NotFullyIdleMaxAge = TimeSpan.FromHours(12);

    internal static bool IsConversationActive(
        string status,
        bool notFullyIdle,
        bool killed,
        string? lastModifiedRaw,
        DateTimeOffset now)
    {
        if (string.Equals(status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!notFullyIdle || killed)
        {
            return false;
        }

        var lastModifiedUtc = ParseLastActivityUtc(lastModifiedRaw);
        return !lastModifiedUtc.HasValue || (now - lastModifiedUtc.Value) <= NotFullyIdleMaxAge;
    }

    internal static string ResolveRootAncestorId(
        string conversationId,
        IReadOnlyDictionary<string, string> parentById)
    {
        var current = conversationId;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current };

        for (var hop = 0; hop < MaxParentWalkHops; hop++)
        {
            if (!parentById.TryGetValue(current, out var parentId) ||
                string.IsNullOrWhiteSpace(parentId) ||
                !visited.Add(parentId))
            {
                break;
            }

            current = parentId;
        }

        return current;
    }

    private static bool IsDescendantOfForeignRoot(
        string conversationId,
        IReadOnlyDictionary<string, string> parentById,
        IReadOnlySet<string> foreignRootIds)
    {
        if (foreignRootIds.Count == 0)
        {
            return false;
        }

        var rootAncestorId = ResolveRootAncestorId(conversationId, parentById);
        return foreignRootIds.Contains(rootAncestorId);
    }

    private static void AttributeSubAgentsByLineage(
        IReadOnlyList<string> subAgentIds,
        IReadOnlyDictionary<string, string> parentById,
        string? argonRootId,
        string? opusRootId,
        HashSet<string> argonSpawnedIds,
        HashSet<string> opusSpawnedIds)
    {
        foreach (var subId in subAgentIds)
        {
            var rootAncestorId = ResolveRootAncestorId(subId, parentById);
            if (!string.IsNullOrWhiteSpace(opusRootId) &&
                string.Equals(rootAncestorId, opusRootId, StringComparison.OrdinalIgnoreCase))
            {
                opusSpawnedIds.Add(subId);
                argonSpawnedIds.Remove(subId);
            }
            else if (!string.IsNullOrWhiteSpace(argonRootId) &&
                     string.Equals(rootAncestorId, argonRootId, StringComparison.OrdinalIgnoreCase))
            {
                argonSpawnedIds.Add(subId);
                opusSpawnedIds.Remove(subId);
            }
        }
    }

    private static HashSet<string> ReadConversationSummaryColumns(SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var pragmaCommand = connection.CreateCommand();
        pragmaCommand.CommandText = "PRAGMA table_info(conversation_summaries)";
        using var reader = pragmaCommand.ExecuteReader();
        while (reader.Read())
        {
            var columnName = ReadOptionalString(reader, 1);
            if (!string.IsNullOrWhiteSpace(columnName))
            {
                columns.Add(columnName);
            }
        }

        return columns;
    }

    private static bool ReadOptionalBool(SqliteDataReader reader, int ordinal)
    {
        if (ordinal < 0 || reader.IsDBNull(ordinal))
        {
            return false;
        }

        var value = reader.GetValue(ordinal);
        return value switch
        {
            bool b => b,
            long l => l != 0,
            int i => i != 0,
            short s => s != 0,
            byte bt => bt != 0,
            double d => d != 0,
            float f => f != 0,
            decimal m => m != 0m,
            string str => ParseBoolString(str),
            _ => false,
        };
    }

    private static bool ParseBoolString(string value)
    {
        var trimmed = value.Trim();
        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) &&
               numeric != 0;
    }
}

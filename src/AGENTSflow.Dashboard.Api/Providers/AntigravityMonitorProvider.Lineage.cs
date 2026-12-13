using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Contracts;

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
        if (killed)
        {
            return false;
        }

        if (string.Equals(status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!notFullyIdle)
        {
            return false;
        }

        var lastModifiedUtc = ParseLastActivityUtc(lastModifiedRaw);
        return !lastModifiedUtc.HasValue || (now - lastModifiedUtc.Value) <= NotFullyIdleMaxAge;
    }

    internal static bool TryResolveRootAncestorId(
        string conversationId,
        IReadOnlyDictionary<string, string> parentById,
        out string rootAncestorId,
        IReadOnlySet<string>? knownConversationIds = null)
    {
        var current = conversationId;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current };

        for (var hop = 0; hop < MaxParentWalkHops; hop++)
        {
            if (!parentById.TryGetValue(current, out var parentId) ||
                string.IsNullOrWhiteSpace(parentId))
            {
                rootAncestorId = current;
                return hop == 0 || knownConversationIds is null || knownConversationIds.Contains(current);
            }

            if (!visited.Add(parentId))
            {
                rootAncestorId = current;
                return false;
            }

            current = parentId;
        }

        rootAncestorId = current;
        var isRoot = !parentById.TryGetValue(current, out var nextParent) ||
                     string.IsNullOrWhiteSpace(nextParent);
        return isRoot && (knownConversationIds is null || knownConversationIds.Contains(current));
    }

    private static bool IsExcludedSubAgent(
        string conversationId,
        IReadOnlyDictionary<string, string> parentById,
        IReadOnlySet<string> knownConversationIds,
        IReadOnlySet<string> foreignRootIds,
        IReadOnlySet<string> inScopeRootIds)
    {
        if (!parentById.ContainsKey(conversationId))
        {
            return foreignRootIds.Contains(conversationId);
        }

        if (!TryResolveRootAncestorId(conversationId, parentById, out var rootAncestorId, knownConversationIds))
        {
            return true;
        }

        return foreignRootIds.Contains(rootAncestorId) || !inScopeRootIds.Contains(rootAncestorId);
    }

    private static HashSet<string> BuildInScopeRootIdSet(
        IReadOnlyList<AntigravityConversationRecord> mobaDesktopConversations,
        IReadOnlySet<string> humanMonitorIds,
        IReadOnlySet<string> extraInScopeRoots)
    {
        var inScopeRootIds = new HashSet<string>(humanMonitorIds, StringComparer.OrdinalIgnoreCase);
        foreach (var id in extraInScopeRoots)
        {
            inScopeRootIds.Add(id);
        }

        foreach (var conversation in mobaDesktopConversations)
        {
            if (!string.IsNullOrWhiteSpace(conversation.Id))
            {
                inScopeRootIds.Add(conversation.Id);
            }
        }

        return inScopeRootIds;
    }

    private sealed record HostModelRuntimeState(
        string? ArgonDetectedModel,
        bool HostFallbackRunning,
        DateTimeOffset? HostFallbackActivityUtc,
        string? HostFallbackModel,
        string? HostFallbackConversationId);

    private static bool IsHostConversationRunning(AntigravityConversationRecord conversation)
    {
        return !conversation.Killed &&
               string.Equals(conversation.Status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFreshRunningHost(
        AntigravityConversationRecord conversation,
        DateTimeOffset now,
        TimeSpan busyIdleThreshold,
        out DateTimeOffset? activityUtc)
    {
        activityUtc = ParseLastActivityUtc(conversation.LastModifiedRaw);
        return IsHostConversationRunning(conversation) &&
               activityUtc.HasValue &&
               (now - activityUtc.Value) <= busyIdleThreshold;
    }

    private static HostModelRuntimeState ResolveHostModelRuntimeState(
        string antigravityHomePath,
        AntigravityConversationRecord? argonSelected,
        IReadOnlyList<AntigravityConversationRecord> humanMonitorConversations,
        DateTimeOffset now,
        TimeSpan busyIdleThreshold)
    {
        string? argonDetectedModel = null;
        DateTimeOffset? fallbackActivityUtc = null;
        string? fallbackModel = null;
        string? fallbackConversationId = null;
        var fallbackRunning = false;

        if (argonSelected is not null)
        {
            argonDetectedModel = TryInspectConversationModel(antigravityHomePath, argonSelected.Id);
            if (IsFreshRunningHost(argonSelected, now, busyIdleThreshold, out var argonActivityUtc) &&
                IsRecognizedClaudeModel(argonDetectedModel))
            {
                fallbackRunning = true;
                fallbackActivityUtc = argonActivityUtc;
                fallbackModel = SubAgentModelCatalog.Normalize(argonDetectedModel, DefaultOpusModel).Model;
                fallbackConversationId = argonSelected.Id;
            }
        }

        foreach (var humanConv in humanMonitorConversations)
        {
            if (!IsFreshRunningHost(humanConv, now, busyIdleThreshold, out var activityUtc))
            {
                continue;
            }

            var detectedModel = TryInspectConversationModel(antigravityHomePath, humanConv.Id);
            if (!IsRecognizedClaudeModel(detectedModel))
            {
                continue;
            }

            if (!fallbackRunning ||
                !fallbackActivityUtc.HasValue ||
                activityUtc!.Value > fallbackActivityUtc.Value)
            {
                fallbackRunning = true;
                fallbackActivityUtc = activityUtc;
                fallbackModel = SubAgentModelCatalog.Normalize(detectedModel, DefaultOpusModel).Model;
                fallbackConversationId = humanConv.Id;
            }
        }

        return new HostModelRuntimeState(
            ArgonDetectedModel: argonDetectedModel,
            HostFallbackRunning: fallbackRunning,
            HostFallbackActivityUtc: fallbackActivityUtc,
            HostFallbackModel: fallbackModel,
            HostFallbackConversationId: fallbackConversationId);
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
            double d => double.IsFinite(d) && d != 0,
            float f => float.IsFinite(f) && f != 0,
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
               double.IsFinite(numeric) &&
               numeric != 0;
    }
}

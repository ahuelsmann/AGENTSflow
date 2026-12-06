using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private static ConversationSummarySnapshot LoadConversations(string dbPath, DateTimeOffset now)
    {
        using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);
        var columns = ReadConversationSummaryColumns(connection);
        var hasNotFullyIdle = columns.Contains("not_fully_idle");
        var hasKilled = columns.Contains("killed");
        var hasParentConversationId = columns.Contains("parent_conversation_id");

        using var command = connection.CreateCommand();
        switch (hasNotFullyIdle, hasKilled, hasParentConversationId)
        {
            case (true, true, true):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, not_fully_idle, killed, parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            case (true, true, false):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, not_fully_idle, killed, '' AS parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            case (true, false, true):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, not_fully_idle, 0 AS killed, parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            case (false, true, true):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, 0 AS not_fully_idle, killed, parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            case (true, false, false):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, not_fully_idle, 0 AS killed, '' AS parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            case (false, true, false):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, 0 AS not_fully_idle, killed, '' AS parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            case (false, false, true):
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, 0 AS not_fully_idle, 0 AS killed, parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
            default:
                command.CommandText = """
                    SELECT conversation_id, title, status, last_modified_time, source, 0 AS not_fully_idle, 0 AS killed, '' AS parent_conversation_id
                    FROM conversation_summaries
                    ORDER BY last_modified_time DESC
                    """;
                break;
        }

        var rawRows = new List<RawConversationRow>();
        var knownConversationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var id = ReadOptionalString(reader, 0);
            var title = ReadOptionalString(reader, 1);
            var status = ReadOptionalString(reader, 2);
            var lastModifiedRaw = ReadOptionalString(reader, 3);
            var source = ReadOptionalString(reader, 4);
            var notFullyIdle = ReadOptionalBool(reader, 5);
            var killed = ReadOptionalBool(reader, 6);
            var parentConversationId = ReadOptionalString(reader, 7);

            rawRows.Add(new RawConversationRow(
                id,
                title,
                status,
                lastModifiedRaw,
                source,
                notFullyIdle,
                killed,
                parentConversationId));

            if (!string.IsNullOrWhiteSpace(id))
            {
                knownConversationIds.Add(id);
                if (!string.IsNullOrWhiteSpace(parentConversationId))
                {
                    parentById[id] = parentConversationId;
                }
            }
        }

        var activeConversationIds = new List<string>();
        var foreignRootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var humanMonitorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extraInScopeRoots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var mobaDesktopConversations = new List<AntigravityConversationRecord>();
        foreach (var row in rawRows)
        {
            ClassifyConversationRow(
                row,
                now,
                hasParentConversationId,
                activeConversationIds,
                foreignRootIds,
                humanMonitorIds,
                extraInScopeRoots,
                mobaDesktopConversations);
        }

        return new ConversationSummarySnapshot(
            activeConversationIds,
            foreignRootIds,
            humanMonitorIds,
            extraInScopeRoots,
            knownConversationIds,
            mobaDesktopConversations,
            parentById);
    }

    private static void ClassifyConversationRow(
        RawConversationRow row,
        DateTimeOffset now,
        bool hasParentConversationId,
        List<string> activeConversationIds,
        HashSet<string> foreignRootIds,
        HashSet<string> humanMonitorIds,
        Dictionary<string, bool> extraInScopeRoots,
        List<AntigravityConversationRecord> mobaDesktopConversations)
    {
        if (HumanMonitorSessions.IsHumanMonitorName(row.Title))
        {
            if (!string.IsNullOrWhiteSpace(row.Id))
            {
                humanMonitorIds.Add(row.Id);
            }

            return;
        }

        var hasParent = !string.IsNullOrWhiteSpace(row.ParentConversationId);
        var isCliSource = string.Equals(row.Source, "CORTEX_TRAJECTORY_SOURCE_CLI", StringComparison.OrdinalIgnoreCase);

        if (!hasParent)
        {
            var isForeignOrUntracked = hasParentConversationId
                ? !IsMobaAntigravityTitle(row.Title)
                : (!isCliSource && !string.IsNullOrWhiteSpace(row.Title) && !IsMobaAntigravityTitle(row.Title));

            if (isForeignOrUntracked)
            {
                if (!string.IsNullOrWhiteSpace(row.Id))
                {
                    foreignRootIds.Add(row.Id);
                }

                return;
            }

            if (hasParentConversationId && isCliSource && IsMobaAntigravityTitle(row.Title))
            {
                if (!string.IsNullOrWhiteSpace(row.Id))
                {
                    extraInScopeRoots[row.Id] = IsOpusCandidateTitle(row.Title);
                }

                return;
            }

            if (!isCliSource && !string.IsNullOrWhiteSpace(row.Title))
            {
                mobaDesktopConversations.Add(new AntigravityConversationRecord(
                    row.Id,
                    row.Title,
                    row.Status,
                    row.LastModifiedRaw,
                    row.Killed));
            }
        }

        if (!string.IsNullOrWhiteSpace(row.Id) &&
            IsConversationActive(row.Status, row.NotFullyIdle, row.Killed, row.LastModifiedRaw, now))
        {
            activeConversationIds.Add(row.Id);
        }
    }

    private static string ReadOptionalString(SqliteDataReader reader, int ordinal)
    {
        return ordinal < 0 || reader.IsDBNull(ordinal) ? string.Empty : reader.GetString(ordinal);
    }

    private static (AntigravityConversationRecord? ArgonSelected, AntigravityConversationRecord? OpusSelected) SelectRootHeads(
        IReadOnlyList<AntigravityConversationRecord> mobaDesktopConversations)
    {
        var opusSelected = mobaDesktopConversations
            .Where(c => IsOpusCandidateTitle(c.Title))
            .OrderByDescending(c => GetOpusPriorityRank(c.Title))
            .FirstOrDefault();

        var argonSelected = mobaDesktopConversations
            .Where(c => opusSelected is null || !string.Equals(c.Id, opusSelected.Id, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => GetGeminiPriorityRank(c.Title))
            .FirstOrDefault();

        return (argonSelected, opusSelected);
    }

    private static HashSet<string> BuildRootIdSet(
        IEnumerable<string> foreignRootIds,
        IEnumerable<AntigravityConversationRecord> mobaDesktopConversations)
    {
        var rootIds = new HashSet<string>(foreignRootIds, StringComparer.OrdinalIgnoreCase);
        foreach (var conversation in mobaDesktopConversations)
        {
            if (!string.IsNullOrWhiteSpace(conversation.Id))
            {
                rootIds.Add(conversation.Id);
            }
        }

        return rootIds;
    }

    private sealed record ConversationSummarySnapshot(
        List<string> ActiveConversationIds,
        HashSet<string> ForeignRootIds,
        HashSet<string> HumanMonitorIds,
        Dictionary<string, bool> ExtraInScopeRoots,
        HashSet<string> KnownConversationIds,
        List<AntigravityConversationRecord> MobaDesktopConversations,
        Dictionary<string, string> ParentById);

    private static (IReadOnlyDictionary<string, int> ArgonByModel, IReadOnlyDictionary<string, int> OpusByModel) ClassifyAntigravitySubAgents(
        string antigravityHomePath,
        IReadOnlyList<string> subAgentIds,
        bool hasOpusHead,
        IReadOnlySet<string> argonSpawnedIds,
        IReadOnlySet<string> opusSpawnedIds)
    {
        var argonCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var opusCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var subId in subAgentIds)
        {
            var rawModel = InspectConversationModel(antigravityHomePath, subId, DefaultArgonModel);
            var (canonicalModel, _) = SubAgentModelCatalog.Normalize(rawModel, DefaultArgonModel);

            bool assignToOpus;
            if (!SubAgentModelCatalog.IsClaudeModel(canonicalModel))
            {
                assignToOpus = false;
            }
            else if (opusSpawnedIds.Contains(subId) && !argonSpawnedIds.Contains(subId))
            {
                assignToOpus = true;
            }
            else if (argonSpawnedIds.Contains(subId))
            {
                assignToOpus = false;
            }
            else
            {
                assignToOpus = hasOpusHead;
            }

            var target = assignToOpus ? opusCounts : argonCounts;
            target[canonicalModel] = target.GetValueOrDefault(canonicalModel) + 1;
        }

        return (argonCounts, opusCounts);
    }

    private static bool IsMobaAntigravityTitle(string? title)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return string.Equals(trimmed, ArgonDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, OpusDisplayName, StringComparison.OrdinalIgnoreCase) ||
               (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase)) ||
               trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase) ||
               trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyArgonHeadName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyOpusHeadName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOpusCandidateTitle(string title)
    {
        var trimmed = title.Trim();
        return string.Equals(trimmed, OpusDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyOpusHeadName, StringComparison.OrdinalIgnoreCase) ||
               (((trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase)) ||
                 trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase) ||
                 trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase)) &&
                trimmed.Contains("Opus", StringComparison.OrdinalIgnoreCase));
    }

    private static int GetOpusPriorityRank(string title)
    {
        var trimmed = title.Trim();
        if (string.Equals(trimmed, OpusDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowOpusDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, LegacyAiSwarmXOpusDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 6;
        }

        if (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 5;
        }

        if (string.Equals(trimmed, LegacyMobaiOpusDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return string.Equals(trimmed, LegacyOpusHeadName, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static int GetGeminiPriorityRank(string title)
    {
        var trimmed = title.Trim();
        if (string.Equals(trimmed, ArgonDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowGeminiDisplayName, StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, LegacyAiSwarmXGeminiDisplayName, StringComparison.OrdinalIgnoreCase))
        {
            return 7;
        }

        if (trimmed.StartsWith(AGENTSflowNamespacePrefix, StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith(LegacyAiSwarmXNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Carbon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Argon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Neon", StringComparison.OrdinalIgnoreCase)
                ? 6
                : 5;
        }

        if (trimmed.StartsWith(MobaNamespacePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Carbon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Argon", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Contains("Neon", StringComparison.OrdinalIgnoreCase)
                ? 4
                : 3;
        }

        if (trimmed.StartsWith(MobaAltPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return string.Equals(trimmed, LegacyArgonHeadName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyDisplayName, StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
    }

    private sealed record AntigravityConversationRecord(
        string Id,
        string Title,
        string Status,
        string LastModifiedRaw,
        bool Killed = false);

    private sealed record RawConversationRow(
        string Id,
        string Title,
        string Status,
        string LastModifiedRaw,
        string Source,
        bool NotFullyIdle,
        bool Killed,
        string ParentConversationId);
}

using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private static ConversationSummarySnapshot LoadConversations(string dbPath)
    {
        using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT conversation_id, title, status, last_modified_time, source
            FROM conversation_summaries
            ORDER BY last_modified_time DESC
            """;

        var runningConversationIds = new List<string>();
        var foreignRootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mobaDesktopConversations = new List<AntigravityConversationRecord>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            AddConversationRow(reader, runningConversationIds, foreignRootIds, mobaDesktopConversations);
        }

        return new ConversationSummarySnapshot(runningConversationIds, foreignRootIds, mobaDesktopConversations);
    }

    private static void AddConversationRow(
        SqliteDataReader reader,
        List<string> runningConversationIds,
        HashSet<string> foreignRootIds,
        List<AntigravityConversationRecord> mobaDesktopConversations)
    {
        var id = ReadOptionalString(reader, 0);
        var title = ReadOptionalString(reader, 1);
        var status = ReadOptionalString(reader, 2);
        var lastModifiedRaw = ReadOptionalString(reader, 3);
        var source = ReadOptionalString(reader, 4);

        if (HumanMonitorSessions.IsHumanMonitorName(title))
        {
            return;
        }

        var isCliSource = string.Equals(source, "CORTEX_TRAJECTORY_SOURCE_CLI", StringComparison.OrdinalIgnoreCase);
        if (!isCliSource && !string.IsNullOrWhiteSpace(title) && !IsMobaAntigravityTitle(title))
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                foreignRootIds.Add(id);
            }

            return;
        }

        if (string.Equals(status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(id))
        {
            runningConversationIds.Add(id);
        }

        if (!isCliSource && !string.IsNullOrWhiteSpace(title))
        {
            mobaDesktopConversations.Add(new AntigravityConversationRecord(id, title, status, lastModifiedRaw));
        }
    }

    private static string ReadOptionalString(SqliteDataReader reader, int ordinal)
    {
        return reader.IsDBNull(ordinal) ? string.Empty : reader.GetString(ordinal);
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
        string? argonId,
        string? opusId)
    {
        var rootIds = new HashSet<string>(foreignRootIds, StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(argonId))
        {
            rootIds.Add(argonId);
        }

        if (!string.IsNullOrWhiteSpace(opusId))
        {
            rootIds.Add(opusId);
        }

        return rootIds;
    }

    private sealed record ConversationSummarySnapshot(
        List<string> RunningConversationIds,
        HashSet<string> ForeignRootIds,
        List<AntigravityConversationRecord> MobaDesktopConversations);

    private static (IReadOnlyDictionary<string, int> ArgonByModel, IReadOnlyDictionary<string, int> OpusByModel) ClassifyAntigravitySubAgents(
        string antigravityHomePath,
        IReadOnlyList<string> subAgentIds,
        bool hasArgonHead,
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
            if (opusSpawnedIds.Contains(subId) && !argonSpawnedIds.Contains(subId))
            {
                assignToOpus = true;
            }
            else if (argonSpawnedIds.Contains(subId))
            {
                assignToOpus = false;
            }
            else
            {
                assignToOpus = hasOpusHead && (SubAgentModelCatalog.IsClaudeModel(canonicalModel) || !hasArgonHead);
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
        string LastModifiedRaw);
}

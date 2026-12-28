using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Selects strictly from hardcoded column and fallback literals based on PRAGMA table_info column presence.")]
    private static ConversationSummarySnapshot LoadConversations(
        string dbPath,
        ResolvedDashboardPaths paths,
        DateTimeOffset now,
        TimeSpan busyIdleThreshold)
    {
        var antigravityHomePath = paths.AntigravityHomePath;
        if (!IsContainedSqliteDbWithSidecars(dbPath, antigravityHomePath))
        {
            throw new IOException("Antigravity conversation summaries database failed physical containment check.");
        }

        using var guardStream = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (!Security.PathWhitelistGuard.IsOpenedFileHandleContained(guardStream.SafeFileHandle, antigravityHomePath))
        {
            throw new IOException("Antigravity conversation summaries database handle failed physical containment check.");
        }

        using var connection = SqliteReadOnlyHelper.OpenReadOnly(dbPath);
        var columns = ReadConversationSummaryColumns(connection);
        var hasParentConversationId = columns.Contains("parent_conversation_id");
        var notFullyIdleColumn = columns.Contains("not_fully_idle") ? "not_fully_idle" : "0 AS not_fully_idle";
        var killedColumn = columns.Contains("killed") ? "killed" : "0 AS killed";
        var parentColumn = hasParentConversationId ? "parent_conversation_id" : "'' AS parent_conversation_id";

        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT conversation_id, title, status, last_modified_time, source, {notFullyIdleColumn}, {killedColumn}, {parentColumn}
            FROM conversation_summaries
            ORDER BY last_modified_time DESC
            """;

        var knownConversationIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parentById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var activeConversationIds = new List<string>();
        var subAgentStatusById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var foreignRootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var foreignRootRows = new List<RawConversationRow>();
        var humanMonitorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var extraInScopeRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var humanMonitorConversations = new List<AntigravityConversationRecord>();
        var mobaDesktopConversations = new List<AntigravityConversationRecord>();
        var titleById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = new RawConversationRow(
                ReadOptionalString(reader, 0),
                ReadOptionalString(reader, 1),
                ReadOptionalString(reader, 2),
                ReadOptionalString(reader, 3),
                ReadOptionalString(reader, 4),
                ReadOptionalBool(reader, 5),
                ReadOptionalBool(reader, 6),
                ReadOptionalString(reader, 7));

            if (!string.IsNullOrWhiteSpace(row.Id))
            {
                knownConversationIds.Add(row.Id);
                if (!string.IsNullOrWhiteSpace(row.Title))
                {
                    titleById[row.Id] = row.Title.Trim();
                }

                if (!string.IsNullOrWhiteSpace(row.ParentConversationId))
                {
                    parentById[row.Id] = row.ParentConversationId;
                }
            }

            ClassifyConversationRow(
                row,
                now,
                busyIdleThreshold,
                hasParentConversationId,
                activeConversationIds,
                subAgentStatusById,
                foreignRootIds,
                foreignRootRows,
                humanMonitorIds,
                humanMonitorConversations,
                extraInScopeRoots,
                mobaDesktopConversations);
        }

        var parentIdsWithChildren = new HashSet<string>(parentById.Values, StringComparer.OrdinalIgnoreCase);
        if (parentIdsWithChildren.Count > 0)
        {
            activeConversationIds.RemoveAll(id =>
                subAgentStatusById.TryGetValue(id, out var st) &&
                string.Equals(st, "Recent", StringComparison.Ordinal) &&
                parentIdsWithChildren.Contains(id) &&
                !HasConversationTranscript(antigravityHomePath, id));
        }

        ReclassifyForeignRootsByTranscriptWorkspace(
            paths,
            now,
            activeConversationIds,
            parentById,
            knownConversationIds,
            foreignRootIds,
            foreignRootRows,
            extraInScopeRoots,
            mobaDesktopConversations);

        return new ConversationSummarySnapshot(
            activeConversationIds,
            foreignRootIds,
            humanMonitorIds,
            humanMonitorConversations,
            extraInScopeRoots,
            knownConversationIds,
            mobaDesktopConversations,
            parentById,
            titleById,
            subAgentStatusById);
    }

    private static void ClassifyConversationRow(
        RawConversationRow row,
        DateTimeOffset now,
        TimeSpan busyIdleThreshold,
        bool hasParentConversationId,
        List<string> activeConversationIds,
        Dictionary<string, string> subAgentStatusById,
        HashSet<string> foreignRootIds,
        List<RawConversationRow> foreignRootRows,
        HashSet<string> humanMonitorIds,
        List<AntigravityConversationRecord> humanMonitorConversations,
        HashSet<string> extraInScopeRoots,
        List<AntigravityConversationRecord> mobaDesktopConversations)
    {
        var hasParent = !string.IsNullOrWhiteSpace(row.ParentConversationId);
        if (!hasParent && HumanMonitorSessions.IsHumanMonitorName(row.Title))
        {
            if (hasParentConversationId && !string.IsNullOrWhiteSpace(row.Id))
            {
                humanMonitorIds.Add(row.Id);
                humanMonitorConversations.Add(new AntigravityConversationRecord(
                    row.Id,
                    row.Title,
                    row.Status,
                    row.LastModifiedRaw,
                    row.Killed,
                    row.NotFullyIdle));
            }

            return;
        }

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
                    if (!row.Killed)
                    {
                        foreignRootRows.Add(row);
                    }
                }

                return;
            }

            if (hasParentConversationId && isCliSource && IsMobaAntigravityTitle(row.Title))
            {
                if (!string.IsNullOrWhiteSpace(row.Id))
                {
                    extraInScopeRoots.Add(row.Id);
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
                    row.Killed,
                    row.NotFullyIdle));
            }
        }

        var isActive = IsConversationActive(row.Status, row.NotFullyIdle, row.Killed, row.LastModifiedRaw, now, busyIdleThreshold);
        var isRecentChild = !isActive &&
                            hasParent &&
                            !row.Killed &&
                            IsWithinRecentWindow(row.LastModifiedRaw, now, SubAgentRecentWindow);

        if (!string.IsNullOrWhiteSpace(row.Id) && (isActive || isRecentChild))
        {
            activeConversationIds.Add(row.Id);
            subAgentStatusById[row.Id] = isActive ? "Active" : "Recent";
        }
    }

    private static string ReadOptionalString(SqliteDataReader reader, int ordinal)
    {
        return ordinal < 0 || reader.IsDBNull(ordinal) ? string.Empty : reader.GetString(ordinal);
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
        if (ordinal < 0 || reader.IsDBNull(ordinal)) return false;
        return reader.GetValue(ordinal) switch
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
        return string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) ||
               (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric) &&
                double.IsFinite(numeric) &&
                numeric != 0);
    }

    private static (AntigravityConversationRecord? ArgonSelected, AntigravityConversationRecord? OpusSelected) SelectRootHeads(
        IReadOnlyList<AntigravityConversationRecord> mobaDesktopConversations,
        DateTimeOffset now)
    {
        var opusSelected = mobaDesktopConversations
            .Where(c => IsOpusCandidateTitle(c.Title))
            .OrderByDescending(c => IsActiveRootSession(c, now) ? 1 : 0)
            .ThenByDescending(c => GetOpusPriorityRank(c.Title))
            .ThenByDescending(c => ParseLastActivityUtc(c.LastModifiedRaw) ?? DateTimeOffset.MinValue)
            .FirstOrDefault();

        var argonSelected = mobaDesktopConversations
            .Where(c => opusSelected is null || !string.Equals(c.Id, opusSelected.Id, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => IsActiveRootSession(c, now) ? 1 : 0)
            .ThenByDescending(c => GetGeminiPriorityRank(c.Title))
            .ThenByDescending(c => ParseLastActivityUtc(c.LastModifiedRaw) ?? DateTimeOffset.MinValue)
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
        List<AntigravityConversationRecord> HumanMonitorConversations,
        HashSet<string> ExtraInScopeRoots,
        HashSet<string> KnownConversationIds,
        List<AntigravityConversationRecord> MobaDesktopConversations,
        Dictionary<string, string> ParentById,
        Dictionary<string, string> TitleById,
        Dictionary<string, string> SubAgentStatusById);

    private static bool IsMobaAntigravityTitle(string? title)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        return string.Equals(trimmed, ArgonDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyCarbonDisplayName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, NovaHeadTitle, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, LegacyDesktopModel, StringComparison.OrdinalIgnoreCase) ||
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
            string.Equals(trimmed, NovaHeadTitle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, LegacyCarbonDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, BrandedAGENTSflowGeminiDisplayName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, LegacyAiSwarmXGeminiDisplayName, StringComparison.OrdinalIgnoreCase))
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
        bool Killed = false,
        bool NotFullyIdle = false);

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

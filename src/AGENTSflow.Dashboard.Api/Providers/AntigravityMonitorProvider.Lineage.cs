using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private const int MaxParentWalkHops = 8;
    private static readonly TimeSpan NotFullyIdleMaxAge = TimeSpan.FromHours(12);
    private static readonly TimeSpan SubAgentRecentWindow = TimeSpan.FromMinutes(DashboardOptions.DefaultBusyIdleAfterMinutes);
    private static readonly TimeSpan StaleIdleRootSessionMaxAge = TimeSpan.FromHours(12);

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

    internal static bool IsWithinRecentWindow(string? lastModifiedRaw, DateTimeOffset now, TimeSpan window)
    {
        var lastModifiedUtc = ParseLastActivityUtc(lastModifiedRaw);
        if (!lastModifiedUtc.HasValue)
        {
            return false;
        }

        var age = now - lastModifiedUtc.Value;
        return age >= TimeSpan.FromMinutes(-1) && age <= window;
    }

    private static bool IsActiveRootSession(AntigravityConversationRecord conversation, DateTimeOffset now)
    {
        if (IsHostConversationRunning(conversation))
        {
            return true;
        }

        var lastModifiedUtc = ParseLastActivityUtc(conversation.LastModifiedRaw);
        return lastModifiedUtc.HasValue && (now - lastModifiedUtc.Value) <= StaleIdleRootSessionMaxAge;
    }

    private static bool HasConversationTranscript(string antigravityHomePath, string conversationId)
    {
        return TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript.jsonl", out _) ||
               TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript_full.jsonl", out _);
    }

    private static void ReclassifyForeignRootsByTranscriptWorkspace(
        ResolvedDashboardPaths paths,
        DateTimeOffset now,
        IReadOnlyList<string> activeConversationIds,
        IReadOnlyDictionary<string, string> parentById,
        IReadOnlySet<string> knownConversationIds,
        HashSet<string> foreignRootIds,
        List<RawConversationRow> foreignRootRows,
        HashSet<string> extraInScopeRoots,
        List<AntigravityConversationRecord> mobaDesktopConversations)
    {
        if (foreignRootRows.Count == 0)
        {
            return;
        }

        var workspaceTokens = BuildKnownWorkspaceTranscriptTokens(paths);
        if (workspaceTokens.Count == 0)
        {
            return;
        }

        var activeChildRootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var activeId in activeConversationIds)
        {
            if (parentById.ContainsKey(activeId) &&
                TryResolveRootAncestorId(activeId, parentById, out var ancestorId, knownConversationIds))
            {
                activeChildRootIds.Add(ancestorId);
            }
        }

        foreach (var row in foreignRootRows)
        {
            if (!IsValidConversationIdSegment(row.Id))
            {
                continue;
            }

            var lastModifiedUtc = ParseLastActivityUtc(row.LastModifiedRaw);
            var isRecentlyActiveRoot =
                string.Equals(row.Status, "CASCADE_RUN_STATUS_RUNNING", StringComparison.OrdinalIgnoreCase) ||
                row.NotFullyIdle ||
                (lastModifiedUtc.HasValue && (now - lastModifiedUtc.Value) <= StaleIdleRootSessionMaxAge);
            if (!isRecentlyActiveRoot && !activeChildRootIds.Contains(row.Id))
            {
                continue;
            }

            var headText = ReadTranscriptHeadText(paths.AntigravityHomePath, row.Id);
            var tailText = ReadTranscriptTailText(paths.AntigravityHomePath, row.Id);
            if (!TranscriptMentionsKnownWorkspace(headText, tailText, workspaceTokens))
            {
                continue;
            }

            foreignRootIds.Remove(row.Id);
            var isCliSource = string.Equals(row.Source, "CORTEX_TRAJECTORY_SOURCE_CLI", StringComparison.OrdinalIgnoreCase);
            if (isCliSource)
            {
                extraInScopeRoots.Add(row.Id);
            }
            else
            {
                mobaDesktopConversations.Add(new AntigravityConversationRecord(
                    row.Id,
                    string.IsNullOrWhiteSpace(row.Title) ? NovaHeadTitle : row.Title,
                    row.Status,
                    row.LastModifiedRaw,
                    row.Killed));
            }
        }
    }

    private static List<string> BuildKnownWorkspaceTranscriptTokens(ResolvedDashboardPaths paths)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRepoPath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return;
            }

            var normalized = rawPath.Trim()
                .Replace('\\', '/')
                .TrimEnd('/');
            if (normalized.Length >= 4)
            {
                tokens.Add(normalized);
            }
        }

        AddRepoPath(paths.AgentsFlowRepoPath);
        AddRepoPath(paths.MobaFlowRepoPath);
        if (paths.Workspaces is { Count: > 0 })
        {
            foreach (var ws in paths.Workspaces)
            {
                AddRepoPath(ws.RepoPath);
            }
        }

        return tokens.ToList();
    }

    private static bool TranscriptMentionsKnownWorkspace(
        string? headText,
        string? tailText,
        IReadOnlyList<string> workspaceTokens)
    {
        foreach (var slice in new[] { headText, tailText })
        {
            if (string.IsNullOrWhiteSpace(slice))
            {
                continue;
            }

            var normalized = UnescapeJsonFragment(slice).Replace('\\', '/');
            foreach (var token in workspaceTokens)
            {
                if (ContainsWorkspacePathToken(normalized, token))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsWorkspacePathToken(string normalizedText, string token)
    {
        var searchStart = 0;
        while (searchStart <= normalizedText.Length - token.Length)
        {
            var idx = normalizedText.IndexOf(token, searchStart, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            var hasPrev = idx > 0;
            var prevChar = hasPrev ? normalizedText[idx - 1] : '\0';
            var validBefore = !hasPrev || IsLeadingPathBoundary(prevChar);
            var endIdx = idx + token.Length;
            var validAfter = endIdx == normalizedText.Length ||
                             IsTrailingPathBoundary(normalizedText[endIdx], hasPrev ? prevChar : null);
            if (validBefore && validAfter)
            {
                return true;
            }

            searchStart = idx + 1;
        }

        return false;
    }

    private static bool IsLeadingPathBoundary(char c) =>
        c is '"' or '\'' or '=' or ':' or '(' or '[' or '{' or '<' || char.IsWhiteSpace(c);

    private static bool IsTrailingPathBoundary(char c, char? leadingChar)
    {
        if (leadingChar is '"' or '\'')
        {
            return c == '/' || c == leadingChar.Value;
        }

        return c is '/' or '"' or '\'' or ',' or ';' or ')' or ']' or '}' or '>' || char.IsWhiteSpace(c);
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
}

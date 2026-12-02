using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ClaudeMonitorProvider
{
    private static List<string?> CollectActiveSubagentFileModels(string claudeHomePath, DateTimeOffset nowUtc)
    {
        var projectsDir = Path.Combine(claudeHomePath, "projects");
        if (!Directory.Exists(projectsDir))
        {
            return [];
        }

        var cutoffUtc = nowUtc.UtcDateTime - SubAgentActiveWindow;
        var models = new List<string?>();

        try
        {
            foreach (var subagentsDir in Directory.EnumerateDirectories(projectsDir, "subagents", SearchOption.AllDirectories))
            {
                foreach (var jsonlFile in Directory.EnumerateFiles(subagentsDir, "*.jsonl", SearchOption.TopDirectoryOnly))
                {
                    if (!PathWhitelistGuard.IsAllowedFilePath(jsonlFile))
                    {
                        continue;
                    }

                    try
                    {
                        if (File.GetLastWriteTimeUtc(jsonlFile) >= cutoffUtc)
                        {
                            var subInspection = InspectTranscriptTailFromFile(jsonlFile);
                            models.Add(subInspection.Model);
                        }
                    }
                    catch
                    {
                        // Ignore transiently removed or locked subagent metadata.
                    }
                }
            }
        }
        catch
        {
            // Ignore directory enumeration races.
        }

        return models;
    }

    private sealed record HeadlessTranscriptActivity(
        List<string?> AllSwarmModels,
        List<string?> AgentsFlowModels,
        DateTimeOffset? LatestWriteUtc,
        DateTimeOffset? LatestAgentsFlowWriteUtc,
        string? LatestModel);

    private static HeadlessTranscriptActivity CollectActiveHeadlessProjectTranscripts(
        ResolvedDashboardPaths paths,
        DateTimeOffset nowUtc,
        HashSet<string> interactiveSessionIds)
    {
        var projectsDir = Path.Combine(paths.ClaudeHomePath, "projects");
        if (!Directory.Exists(projectsDir))
        {
            return new HeadlessTranscriptActivity([], [], null, null, null);
        }

        var cutoffUtc = nowUtc.UtcDateTime - SubAgentActiveWindow;
        var allModels = new List<string?>();
        var agentsFlowModels = new List<string?>();
        DateTimeOffset? latestWriteUtc = null;
        DateTimeOffset? latestAgentsFlowWriteUtc = null;
        string? latestModel = null;

        try
        {
            foreach (var projectDir in Directory.EnumerateDirectories(projectsDir, "*", SearchOption.TopDirectoryOnly))
            {
                var folderName = Path.GetFileName(projectDir);
                if (!IsMonitoredProjectFolder(folderName, paths, out var isAgentsFlowFolder))
                {
                    continue;
                }

                foreach (var jsonlFile in Directory.EnumerateFiles(projectDir, "*.jsonl", SearchOption.TopDirectoryOnly))
                {
                    if (!PathWhitelistGuard.IsAllowedFilePath(jsonlFile))
                    {
                        continue;
                    }

                    var fileSessionId = Path.GetFileNameWithoutExtension(jsonlFile);
                    if (!string.IsNullOrWhiteSpace(fileSessionId) && interactiveSessionIds.Contains(fileSessionId))
                    {
                        continue;
                    }

                    try
                    {
                        var lastWriteUtc = File.GetLastWriteTimeUtc(jsonlFile);
                        if (lastWriteUtc < cutoffUtc || lastWriteUtc > nowUtc.UtcDateTime.AddMinutes(5))
                        {
                            continue;
                        }

                        var inspection = InspectTranscriptTailFromFile(jsonlFile);
                        if (!string.IsNullOrEmpty(inspection.RateLimitResetLabel) ||
                            inspection.ActivityState != TranscriptActivityState.Active)
                        {
                            continue;
                        }

                        allModels.Add(inspection.Model);
                        if (isAgentsFlowFolder)
                        {
                            agentsFlowModels.Add(inspection.Model);
                        }

                        var writeOffset = new DateTimeOffset(DateTime.SpecifyKind(lastWriteUtc, DateTimeKind.Utc));
                        if (!latestWriteUtc.HasValue || writeOffset > latestWriteUtc.Value)
                        {
                            latestWriteUtc = writeOffset;
                            latestModel = inspection.Model;
                        }

                        if (isAgentsFlowFolder && (!latestAgentsFlowWriteUtc.HasValue || writeOffset > latestAgentsFlowWriteUtc.Value))
                        {
                            latestAgentsFlowWriteUtc = writeOffset;
                        }
                    }
                    catch
                    {
                        // Ignore transiently removed or locked transcript files.
                    }
                }
            }
        }
        catch
        {
            // Ignore directory enumeration races.
        }

        return new HeadlessTranscriptActivity(
            allModels,
            agentsFlowModels,
            latestWriteUtc,
            latestAgentsFlowWriteUtc,
            latestModel);
    }

    private static List<ClaudeSessionRecord> LoadSessionRecords(string sessionsDir)
    {
        var results = new List<ClaudeSessionRecord>();
        foreach (var filePath in Directory.EnumerateFiles(sessionsDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            if (!PathWhitelistGuard.IsAllowedFilePath(filePath))
            {
                continue;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var sessionId = GetString(root, "sessionId");
                if (string.IsNullOrWhiteSpace(sessionId))
                {
                    continue;
                }

                var name = GetString(root, "name");
                var status = GetString(root, "status") ?? "idle";
                var cwd = GetString(root, "cwd");
                var updatedAt = GetInt64(root, "updatedAt") ?? GetInt64(root, "startedAt") ?? 0;

                results.Add(new ClaudeSessionRecord(sessionId, name, status, cwd, updatedAt));
            }
            catch
            {
                // Ignore transient half-written session files.
            }
        }

        return results;
    }

    private static TranscriptTailInspection InspectTranscriptTail(
        string claudeHomePath,
        ClaudeSessionRecord session)
    {
        return InspectTranscriptTailFromFile(ResolveTranscriptPath(claudeHomePath, session));
    }

    private static TranscriptTailInspection InspectTranscriptTailFromFile(string? transcriptPath)
    {
        if (transcriptPath is null || !File.Exists(transcriptPath) || !PathWhitelistGuard.IsAllowedFilePath(transcriptPath))
        {
            return default;
        }

        try
        {
            using var stream = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > TailReadBytes)
            {
                stream.Seek(-TailReadBytes, SeekOrigin.End);
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var tailText = reader.ReadToEnd();
            var lines = tailText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

            string? latestModel = null;
            string? latestRateLimitReset = null;
            DateTimeOffset? latestRateLimitEventTimestampUtc = null;
            var activityState = TranscriptActivityState.Unknown;

            foreach (var line in lines)
            {
                ProcessTranscriptLine(
                    line,
                    ref latestModel,
                    ref latestRateLimitReset,
                    ref latestRateLimitEventTimestampUtc,
                    ref activityState);
            }

            return new TranscriptTailInspection(latestModel, latestRateLimitReset, latestRateLimitEventTimestampUtc, activityState);
        }
        catch
        {
            return default;
        }
    }

    private static void ProcessTranscriptLine(
        string line,
        ref string? latestModel,
        ref string? latestRateLimitReset,
        ref DateTimeOffset? latestRateLimitEventTimestampUtc,
        ref TranscriptActivityState activityState)
    {
        var trimmed = line.Trim();
        if (!trimmed.StartsWith('{'))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            var entryType = GetString(root, "type");

            if (string.Equals(entryType, "last-prompt", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entryType, "cost-state", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entryType, "result", StringComparison.OrdinalIgnoreCase))
            {
                activityState = TranscriptActivityState.Terminal;
            }
            else if (string.Equals(entryType, "user", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entryType, "api-request", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entryType, "progress", StringComparison.OrdinalIgnoreCase))
            {
                activityState = TranscriptActivityState.Active;
            }

            if (TryGetAssistantMessage(root, out var message))
            {
                var model = GetString(message, "model");
                if (!string.IsNullOrWhiteSpace(model))
                {
                    latestModel = model;
                }

                var stopReason = GetString(message, "stop_reason");
                if (string.Equals(stopReason, "end_turn", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stopReason, "stop_sequence", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stopReason, "max_tokens", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stopReason, "refusal", StringComparison.OrdinalIgnoreCase))
                {
                    activityState = TranscriptActivityState.Terminal;
                }
                else
                {
                    activityState = TranscriptActivityState.Active;
                }

                var limitMatch = ExtractRateLimitReset(message);
                if (limitMatch is not null)
                {
                    latestRateLimitReset = limitMatch;
                    latestRateLimitEventTimestampUtc = TryGetTimestamp(root);
                }
                else if (HasAssistantText(message))
                {
                    // A subsequent normal assistant response clears any earlier rate-limit notice.
                    latestRateLimitReset = null;
                    latestRateLimitEventTimestampUtc = null;
                }
            }
            else if (root.TryGetProperty("params", out var paramsEl) &&
                     paramsEl.ValueKind == JsonValueKind.Object)
            {
                var model = GetString(paramsEl, "model");
                if (!string.IsNullOrWhiteSpace(model))
                {
                    latestModel = model;
                }
            }
        }
        catch
        {
            // Skip truncated first line from byte-seek tail or malformed line.
        }
    }

    private static string? ResolveTranscriptPath(string claudeHomePath, ClaudeSessionRecord session)
    {
        var projectsDir = Path.Combine(claudeHomePath, "projects");
        if (!Directory.Exists(projectsDir))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(session.Cwd))
        {
            var encoded = EncodeProjectFolder(session.Cwd);
            var candidate = Path.Combine(projectsDir, encoded, $"{session.SessionId}.jsonl");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (var projectSubDir in Directory.EnumerateDirectories(projectsDir))
        {
            var candidate = Path.Combine(projectSubDir, $"{session.SessionId}.jsonl");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static bool TryGetAssistantMessage(JsonElement root, out JsonElement message)
    {
        if (root.TryGetProperty("message", out message) &&
            message.ValueKind == JsonValueKind.Object &&
            string.Equals(GetString(message, "role"), "assistant", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        message = default;
        return false;
    }

    private static bool HasAssistantText(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object &&
                string.Equals(GetString(item, "type"), "text", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(GetString(item, "text")))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetString(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static long? GetInt64(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.TryGetInt64(out var val)
            ? val
            : null;
    }

    private enum TranscriptActivityState
    {
        Unknown = 0,
        Active = 1,
        Terminal = 2
    }

    private readonly record struct TranscriptTailInspection(
        string? Model,
        string? RateLimitResetLabel,
        DateTimeOffset? RateLimitEventTimestampUtc,
        TranscriptActivityState ActivityState = TranscriptActivityState.Unknown);

    private sealed record ClaudeSessionRecord(
        string SessionId,
        string? Name,
        string Status,
        string? Cwd,
        long UpdatedAtMs);
}

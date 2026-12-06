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
                            if (!subInspection.HasValidJsonLines ||
                                (!subInspection.LastEventTimestampUtc.HasValue && subInspection.HasUnparseableTimestamp))
                            {
                                continue;
                            }

                            if (subInspection.LastEventTimestampUtc is { } lastEventUtc &&
                                lastEventUtc.UtcDateTime < cutoffUtc)
                            {
                                continue;
                            }

                            if (!string.IsNullOrEmpty(subInspection.RateLimitResetLabel))
                            {
                                continue;
                            }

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

    private sealed record ClaudeSessionRecord(
        string SessionId,
        string? Name,
        string Status,
        string? Cwd,
        long UpdatedAtMs);
}

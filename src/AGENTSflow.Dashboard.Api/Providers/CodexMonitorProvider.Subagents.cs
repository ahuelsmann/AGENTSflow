using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class CodexMonitorProvider
{
    private const int SubagentRolloutHeadReadBytes = 32 * 1024;

    private static void ConfigureCodexThreadsCommand(SqliteCommand command, SqliteConnection connection)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var pragmaCommand = connection.CreateCommand();
        pragmaCommand.CommandText = "PRAGMA table_info(threads)";
        using var reader = pragmaCommand.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(1))
            {
                var col = reader.GetString(1);
                if (!string.IsNullOrWhiteSpace(col))
                {
                    columns.Add(col);
                }
            }
        }

        var hasCwd = columns.Contains("cwd");
        var hasTitle = columns.Contains("title");
        if (hasCwd && hasTitle)
        {
            command.CommandText = "SELECT id, name, model, updated_at, cwd, title FROM threads WHERE archived = 0 ORDER BY updated_at DESC";
        }
        else if (hasCwd)
        {
            command.CommandText = "SELECT id, name, model, updated_at, cwd, NULL AS title FROM threads WHERE archived = 0 ORDER BY updated_at DESC";
        }
        else if (hasTitle)
        {
            command.CommandText = "SELECT id, name, model, updated_at, NULL AS cwd, title FROM threads WHERE archived = 0 ORDER BY updated_at DESC";
        }
        else
        {
            command.CommandText = "SELECT id, name, model, updated_at, NULL AS cwd, NULL AS title FROM threads WHERE archived = 0 ORDER BY updated_at DESC";
        }
    }

    private static IReadOnlyList<ActiveSubAgentInfo> BuildActiveSubAgents(
        string codexHomePath,
        IReadOnlyList<CodexThreadRecord> threads,
        string fallbackModel,
        DateTimeOffset now)
    {
        if (threads.Count == 0)
        {
            return [];
        }

        var nowUnix = now.ToUnixTimeSeconds();
        var list = new List<ActiveSubAgentInfo>(threads.Count);
        foreach (var thread in threads)
        {
            var (canonicalModel, profile) = SubAgentModelCatalog.Normalize(thread.Model, fallbackModel);
            var shortId = thread.Id.Length > 8 ? thread.Id[..8] : thread.Id;
            var (cwd, promptSnippet) = string.IsNullOrWhiteSpace(thread.Name) || string.IsNullOrWhiteSpace(thread.Cwd)
                ? InspectSubagentRolloutContext(codexHomePath, thread.Id)
                : (null, null);

            var effectiveCwd = !string.IsNullOrWhiteSpace(thread.Cwd) ? thread.Cwd : cwd;
            var preferredLabel = !string.IsNullOrWhiteSpace(thread.Name)
                ? thread.Name
                : !string.IsNullOrWhiteSpace(thread.Title)
                    ? thread.Title
                    : promptSnippet;
            var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(
                preferredLabel,
                effectiveCwd);
            var role = ResolveSubagentRole(preferredLabel, effectiveCwd);
            var ageSeconds = Math.Max(0, nowUnix - thread.UpdatedAtSeconds);
            var status = ageSeconds <= 120 ? "Active" : "Recent";

            list.Add(new ActiveSubAgentInfo(
                ConversationId: thread.Id,
                ShortId: shortId,
                Model: canonicalModel,
                Profile: profile,
                Role: role,
                Status: status,
                WorkspaceId: workspaceId,
                IssueNumber: issueNumber,
                EvidenceSource: "Codex"));
        }

        return list;
    }

    private static string ResolveSubagentRole(string? preferredLabel, string? cwd)
    {
        if (!string.IsNullOrWhiteSpace(preferredLabel))
        {
            return AntigravityMonitorProvider.SanitizeRoleLabel(preferredLabel);
        }

        if (!string.IsNullOrWhiteSpace(cwd))
        {
            var trimmed = cwd.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var leaf = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(leaf))
            {
                return AntigravityMonitorProvider.SanitizeRoleLabel($"Codex · {leaf}");
            }
        }

        return "Codex Subagent";
    }

    private static (string? Cwd, string? PromptSnippet) InspectSubagentRolloutContext(
        string codexHomePath,
        string threadId)
    {
        if (string.IsNullOrWhiteSpace(codexHomePath) || string.IsNullOrWhiteSpace(threadId))
        {
            return (null, null);
        }

        var rolloutPath = ResolveThreadRolloutPath(codexHomePath, threadId);
        if (rolloutPath is null || !PathWhitelistGuard.IsAllowedContainedFilePath(rolloutPath, codexHomePath))
        {
            return (null, null);
        }

        try
        {
            using var stream = new FileStream(
                rolloutPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, codexHomePath))
            {
                return (null, null);
            }

            var byteCap = (int)Math.Min(stream.Length, SubagentRolloutHeadReadBytes);
            var buffer = new byte[byteCap];
            var read = stream.Read(buffer, 0, byteCap);
            var headText = Encoding.UTF8.GetString(buffer, 0, read);

            string? cwd = null;
            string? prompt = null;
            foreach (var rawLine in headText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = rawLine.Trim();
                if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    var root = doc.RootElement;
                    var type = GetString(root, "type");
                    if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (cwd is null && string.Equals(type, "session_meta", StringComparison.OrdinalIgnoreCase))
                    {
                        cwd = GetString(payload, "cwd");
                    }
                    else if (prompt is null && string.Equals(type, "event_msg", StringComparison.OrdinalIgnoreCase))
                    {
                        var payloadType = GetString(payload, "type");
                        if (string.Equals(payloadType, "user_message", StringComparison.OrdinalIgnoreCase))
                        {
                            prompt = GetString(payload, "message") ?? GetString(payload, "text");
                        }
                    }

                    if (cwd is not null && prompt is not null)
                    {
                        break;
                    }
                }
                catch (JsonException)
                {
                    // Ignore partial trailing line in the fixed 32 KB slice.
                }
            }

            return (cwd, prompt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    private static string? ResolveThreadRolloutPath(string codexHomePath, string threadId)
    {
        var sessionsDir = Path.Combine(codexHomePath, "sessions");
        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(sessionsDir, codexHomePath))
        {
            return null;
        }

        var suffix = $"{threadId}.jsonl";
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(sessionsDir, $"*{suffix}", SearchOption.AllDirectories))
            {
                if (PathWhitelistGuard.IsAllowedContainedFilePath(filePath, codexHomePath))
                {
                    return filePath;
                }
            }
        }
        catch
        {
            return null;
        }

        return null;
    }
}

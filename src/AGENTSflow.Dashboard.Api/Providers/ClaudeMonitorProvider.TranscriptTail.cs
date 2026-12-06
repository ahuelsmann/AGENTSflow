using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ClaudeMonitorProvider
{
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
            DateTimeOffset? lastEventTimestampUtc = null;
            var activityState = TranscriptActivityState.Unknown;
            var hasValidJsonLines = false;
            var hasUnparseableTimestamp = false;

            foreach (var line in lines)
            {
                ProcessTranscriptLine(
                    line,
                    ref latestModel,
                    ref latestRateLimitReset,
                    ref latestRateLimitEventTimestampUtc,
                    ref lastEventTimestampUtc,
                    ref activityState,
                    ref hasValidJsonLines,
                    ref hasUnparseableTimestamp);
            }

            return new TranscriptTailInspection(
                latestModel,
                latestRateLimitReset,
                latestRateLimitEventTimestampUtc,
                activityState,
                lastEventTimestampUtc,
                hasValidJsonLines,
                hasUnparseableTimestamp);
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
        ref DateTimeOffset? lastEventTimestampUtc,
        ref TranscriptActivityState activityState,
        ref bool hasValidJsonLines,
        ref bool hasUnparseableTimestamp)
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
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            using (var props = root.EnumerateObject())
            {
                if (props.MoveNext())
                {
                    hasValidJsonLines = true;
                }
            }

            var entryTimestamp = TryGetTimestamp(root);
            if (entryTimestamp.HasValue)
            {
                hasUnparseableTimestamp = false;
                if (!lastEventTimestampUtc.HasValue || entryTimestamp.Value >= lastEventTimestampUtc.Value)
                {
                    lastEventTimestampUtc = entryTimestamp.Value;
                }
            }
            else if (root.TryGetProperty("timestamp", out var tsProp) && tsProp.ValueKind != JsonValueKind.Null)
            {
                hasUnparseableTimestamp = true;
            }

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
                    latestRateLimitEventTimestampUtc = entryTimestamp;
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
        TranscriptActivityState ActivityState = TranscriptActivityState.Unknown,
        DateTimeOffset? LastEventTimestampUtc = null,
        bool HasValidJsonLines = false,
        bool HasUnparseableTimestamp = false);
}

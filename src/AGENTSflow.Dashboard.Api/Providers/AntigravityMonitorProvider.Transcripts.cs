using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    internal static string? DetectAntigravityRateLimit(
        string antigravityHomePath,
        string conversationId,
        string monitorModel,
        DateTimeOffset? lastActivityUtc,
        IReadOnlyList<string> transcriptCandidateIds,
        DateTimeOffset now)
    {
        var quotaPrefix = GetModelQuotaKeyPrefix(monitorModel);
        var hasPositiveQuotaSnapshot = false;
        DateTimeOffset? positiveSnapshotUtc = null;
        DateTimeOffset? latestExpiredResetUtc = null;

        if (!string.IsNullOrWhiteSpace(quotaPrefix) && transcriptCandidateIds.Count > 0)
        {
            var snapshots = new List<(DateTimeOffset LastWriteUtc, string Text)>();
            foreach (var candidateId in transcriptCandidateIds)
            {
                var (text, lastWriteUtc) = ReadBestTranscriptTailText(antigravityHomePath, candidateId);
                if (!string.IsNullOrEmpty(text))
                {
                    snapshots.Add((lastWriteUtc ?? DateTimeOffset.MinValue, text));
                }
            }

            foreach (var (lastWriteUtc, text) in snapshots.OrderByDescending(s => s.LastWriteUtc))
            {
                Match? lastMatchingEntry = null;
                foreach (Match match in AntigravityQuotaEntryRegex().Matches(text))
                {
                    var entryModel = match.Groups["model"].Value;
                    if (entryModel.StartsWith(quotaPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        lastMatchingEntry = match;
                    }
                }

                if (lastMatchingEntry is null)
                {
                    continue;
                }

                var remainingRaw = lastMatchingEntry.Groups["rem"].Value;
                var resetRaw = lastMatchingEntry.Groups["reset"].Value;
                if (int.TryParse(remainingRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var remainingPct) &&
                    remainingPct > 0)
                {
                    hasPositiveQuotaSnapshot = true;
                    positiveSnapshotUtc = lastWriteUtc;
                    break;
                }

                if (remainingPct == 0 &&
                    DateTimeOffset.TryParse(resetRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var resetUtc))
                {
                    if (resetUtc > now)
                    {
                        return FormatAntigravityResetLabel(resetUtc, now);
                    }

                    latestExpiredResetUtc = resetUtc;
                }

                break;
            }
        }

        var positiveBeatsActivity = hasPositiveQuotaSnapshot &&
            (!lastActivityUtc.HasValue || !positiveSnapshotUtc.HasValue || lastActivityUtc.Value <= positiveSnapshotUtc.Value);
        if (positiveBeatsActivity)
        {
            return null;
        }

        if (latestExpiredResetUtc.HasValue &&
            (!lastActivityUtc.HasValue || lastActivityUtc.Value <= latestExpiredResetUtc.Value))
        {
            return null;
        }

        if (lastActivityUtc.HasValue && (now - lastActivityUtc.Value) > TimeSpan.FromDays(7))
        {
            return null;
        }

        return InspectConversationDbRateLimit(antigravityHomePath, conversationId);
    }

    private static string? InspectConversationDbRateLimit(string antigravityHomePath, string conversationId)
    {
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        var convDbPath = Path.Combine(antigravityHomePath, "conversations", $"{conversationId}.db");
        if (!File.Exists(convDbPath) || !PathWhitelistGuard.IsAllowedFilePath(convDbPath))
        {
            return null;
        }

        try
        {
            using var connection = SqliteReadOnlyHelper.OpenReadOnly(convDbPath);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT step_type, step_payload FROM steps WHERE step_type IN (15, 17) ORDER BY idx DESC LIMIT 1";
            using var reader = command.ExecuteReader();
            if (!reader.Read() || reader.IsDBNull(0))
            {
                return null;
            }

            var stepType = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (stepType != 17 || reader.IsDBNull(1))
            {
                return null;
            }

            var payloadText = reader.GetValue(1) switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string str => str,
                _ => string.Empty
            };

            if (payloadText.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase) ||
                payloadText.Contains("INSUFFICIENT_G1_CREDITS_BALANCE", StringComparison.OrdinalIgnoreCase) ||
                payloadText.Contains("credits balance is too low", StringComparison.OrdinalIgnoreCase))
            {
                return "Quota exhausted (HTTP 429)";
            }

            return null;
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string FormatAntigravityResetLabel(DateTimeOffset resetUtc, DateTimeOffset nowUtc)
    {
        var resetLocal = resetUtc.ToLocalTime();
        var nowLocal = nowUtc.ToLocalTime();
        return resetLocal.Date == nowLocal.Date
            ? $"{resetLocal.ToString("HH:mm", CultureInfo.InvariantCulture)} · quota exhausted"
            : $"{resetLocal.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture)} · quota exhausted";
    }

    private static string? GetModelQuotaKeyPrefix(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return null;
        }

        if (model.Contains("Opus", StringComparison.OrdinalIgnoreCase))
        {
            return "claude-opus-5-5";
        }

        if (model.Contains("Sonnet", StringComparison.OrdinalIgnoreCase))
        {
            return "claude-sonnet-5-5";
        }

        if (model.Contains("GPT-OSS", StringComparison.OrdinalIgnoreCase) ||
            model.Contains("120B", StringComparison.OrdinalIgnoreCase))
        {
            return "gpt-oss-120b";
        }

        if (model.Contains("Carbon", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-carbon";
        }

        if (model.Contains("Argon", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-argon";
        }

        if (model.Contains("Hydrogen", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-hydrogen";
        }

        if (model.Contains("Neon", StringComparison.OrdinalIgnoreCase))
        {
            return "gemini-4-neon";
        }

        return null;
    }

    private static HashSet<string> ExtractSpawnedSubAgentIds(string antigravityHomePath, string? rootConversationId)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tail = ReadTranscriptTailText(antigravityHomePath, rootConversationId);
        if (string.IsNullOrEmpty(tail))
        {
            return ids;
        }

        foreach (Match match in SpawnedConversationIdRegex().Matches(tail))
        {
            var id = match.Groups["id"].Value;
            if (!string.IsNullOrWhiteSpace(id))
            {
                ids.Add(id);
            }
        }

        return ids;
    }

    internal static string InspectConversationModel(
        string antigravityHomePath,
        string conversationId,
        string fallbackModel,
        bool claudeFamilyOnly = false)
    {
        var tail = ReadTranscriptTailText(antigravityHomePath, conversationId);
        if (string.IsNullOrEmpty(tail))
        {
            return fallbackModel;
        }

        string? primaryModel = null;
        string? lastAnyModel = null;
        foreach (Match match in ModelFieldRegex().Matches(tail))
        {
            var candidate = match.Groups["m"].Value;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (claudeFamilyOnly &&
                !candidate.Contains("opus", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Contains("sonnet", StringComparison.OrdinalIgnoreCase) &&
                !candidate.Contains("claude", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            lastAnyModel = candidate;
            // Prefer the primary Head model over inner Gemini Hydrogen execution helper turns.
            if (!candidate.Contains("hydrogen", StringComparison.OrdinalIgnoreCase))
            {
                primaryModel = candidate;
            }
        }

        var selectedModel = primaryModel ?? lastAnyModel;
        return string.IsNullOrWhiteSpace(selectedModel)
            ? fallbackModel
            : FormatAntigravityModel(selectedModel, fallbackModel);
    }

    private static string? ReadTranscriptTailText(string antigravityHomePath, string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        var transcriptPath = Path.Combine(
            antigravityHomePath,
            "brain",
            conversationId,
            ".system_generated",
            "logs",
            "transcript.jsonl");

        return ReadFileTailText(transcriptPath);
    }

    private static (string? Text, DateTimeOffset? LastWriteUtc) ReadBestTranscriptTailText(
        string antigravityHomePath,
        string? conversationId)
    {
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return (null, null);
        }

        var logsDir = Path.Combine(antigravityHomePath, "brain", conversationId, ".system_generated", "logs");
        var fullPath = Path.Combine(logsDir, "transcript_full.jsonl");
        var compactPath = Path.Combine(logsDir, "transcript.jsonl");

        var chosenPath = File.Exists(fullPath) && PathWhitelistGuard.IsAllowedFilePath(fullPath)
            ? fullPath
            : File.Exists(compactPath) && PathWhitelistGuard.IsAllowedFilePath(compactPath)
                ? compactPath
                : null;

        if (chosenPath is null)
        {
            return (null, null);
        }

        DateTimeOffset? lastWriteUtc = null;
        try
        {
            lastWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(chosenPath), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Continue with null timestamp if file metadata is transiently inaccessible.
        }

        return (ReadFileTailText(chosenPath), lastWriteUtc);
    }

    private static string? ReadFileTailText(string filePath)
    {
        if (!File.Exists(filePath) || !PathWhitelistGuard.IsAllowedFilePath(filePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            var offset = Math.Max(0, length - TailReadBytes);
            stream.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[(int)(length - offset)];
            var totalRead = 0;
            while (totalRead < buffer.Length)
            {
                var read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    break;
                }

                totalRead += read;
            }

            return Encoding.UTF8.GetString(buffer, 0, totalRead);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string FormatAntigravityModel(string rawModel, string fallbackModel)
    {
        var normalized = rawModel.Trim().ToLowerInvariant();
        if (normalized.Contains("gpt-oss", StringComparison.Ordinal) ||
            normalized.Contains("120b", StringComparison.Ordinal))
        {
            return "GPT-OSS 120B";
        }

        if (normalized.Contains("opus", StringComparison.Ordinal))
        {
            return "Claude Opus 5.5";
        }

        if (normalized.Contains("sonnet", StringComparison.Ordinal))
        {
            return "Claude Sonnet 5.5";
        }

        if (normalized.Contains("carbon", StringComparison.Ordinal))
        {
            return "Gemini 4 Carbon";
        }

        if (normalized.Contains("argon", StringComparison.Ordinal))
        {
            return "Gemini 4 Argon";
        }

        if (normalized.Contains("hydrogen", StringComparison.Ordinal))
        {
            return "Gemini 4 Hydrogen";
        }

        if (normalized.Contains("neon", StringComparison.Ordinal))
        {
            return "Gemini 4 Neon";
        }

        return string.IsNullOrWhiteSpace(rawModel) ? fallbackModel : rawModel;
    }

    [GeneratedRegex("\"model\"\\s*:\\s*\"(?<m>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ModelFieldRegex();

    [GeneratedRegex(@"\\?""conversationId\\?""\s*:\s*\\?""(?<id>[A-Za-z0-9\-_]+)\\?""", RegexOptions.CultureInvariant)]
    private static partial Regex SpawnedConversationIdRegex();

    [GeneratedRegex(@"(?:\\)*""(?<model>[a-z0-9.\-]+)(?:\\)*""\s*:\s*\{\s*(?:\\)*""quota_remaining(?:\\)*""\s*:\s*(?:\\)*""(?<rem>\d+)%(?:\\)*""\s*,\s*(?:\\)*""quota_resets(?:\\)*""\s*:\s*(?:\\)*""(?<reset>[^""\\]+)(?:\\)*""\s*\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AntigravityQuotaEntryRegex();
}

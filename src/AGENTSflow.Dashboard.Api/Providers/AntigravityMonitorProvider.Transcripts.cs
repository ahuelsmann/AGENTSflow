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
        var quotaPrefixes = GetModelQuotaKeyPrefixes(monitorModel);
        var hasPositiveQuotaSnapshot = false;
        DateTimeOffset? positiveSnapshotUtc = null;
        DateTimeOffset? latestExpiredResetUtc = null;

        if (quotaPrefixes.Count > 0 && transcriptCandidateIds.Count > 0)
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
                    if (quotaPrefixes.Any(prefix =>
                        string.Equals(entryModel, prefix, StringComparison.OrdinalIgnoreCase) ||
                        entryModel.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase)) &&
                        (lastMatchingEntry is null ||
                         !IsSupersededClaudeQuotaKey(entryModel) ||
                         IsSupersededClaudeQuotaKey(lastMatchingEntry.Groups["model"].Value)))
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
        if (!TryBuildContainedConversationDbPath(antigravityHomePath, conversationId, out var convDbPath) ||
            convDbPath is null)
        {
            return null;
        }

        try
        {
            using var guardStream = new FileStream(convDbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(guardStream.SafeFileHandle, antigravityHomePath))
            {
                return null;
            }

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

    // While Antigravity lists Claude 5.5 beside 5.6, the 5.5 quota must not be shown as the quota of 5.6.
    private static bool IsSupersededClaudeQuotaKey(string modelKey) =>
        modelKey.StartsWith("claude-opus-5-5", StringComparison.OrdinalIgnoreCase) ||
        modelKey.StartsWith("claude-sonnet-5-5", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> GetModelQuotaKeyPrefixes(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return [];
        }

        var lower = model.Trim().ToLowerInvariant();
        if (RecognizedOpusRegex().IsMatch(lower))
        {
            return ["claude-opus-5-6", "claude-opus-5-5"];
        }

        if (RecognizedSonnetRegex().IsMatch(lower))
        {
            return ["claude-sonnet-5-6", "claude-sonnet-5-5"];
        }

        if (RecognizedGptOssRegex().IsMatch(lower))
        {
            return ["gpt-oss-120b"];
        }

        if (RecognizedNeonRegex().IsMatch(lower) ||
            RecognizedCarbonRegex().IsMatch(lower) ||
            RecognizedArgonRegex().IsMatch(lower))
        {
            return ["gemini-4-neon", "gemini-4-carbon", "gemini-4-argon"];
        }

        if (RecognizedHydrogenRegex().IsMatch(lower))
        {
            return ["gemini-4-hydrogen"];
        }

        return [];
    }

    internal static string InspectConversationModel(
        string antigravityHomePath,
        string conversationId,
        string fallbackModel,
        bool claudeFamilyOnly = false)
    {
        return TryInspectConversationModel(antigravityHomePath, conversationId, claudeFamilyOnly)
            ?? fallbackModel;
    }

    internal static string? TryInspectConversationModel(
        string antigravityHomePath,
        string conversationId,
        bool claudeFamilyOnly = false)
    {
        var tail = ReadTranscriptTailText(antigravityHomePath, conversationId);
        if (string.IsNullOrEmpty(tail))
        {
            return null;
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

            if (claudeFamilyOnly && !IsRecognizedClaudeModel(candidate))
            {
                continue;
            }

            lastAnyModel = candidate;
            // Prefer the primary Head model over inner Gemini Hydrogen execution helper turns.
            if (!RecognizedHydrogenRegex().IsMatch(candidate.ToLowerInvariant()))
            {
                primaryModel = candidate;
            }
        }

        var selectedModel = primaryModel ?? lastAnyModel;
        return string.IsNullOrWhiteSpace(selectedModel)
            ? null
            : FormatAntigravityModel(selectedModel, string.Empty);
    }

    private static string? ReadTranscriptTailText(string antigravityHomePath, string? conversationId)
    {
        // Prefer compact transcript.jsonl for model-tag scanning; fall back to transcript_full.jsonl only when absent.
        if (TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript.jsonl", out var compactPath) &&
            compactPath is not null)
        {
            return ReadFileSliceText(compactPath, antigravityHomePath, fromTail: true, TailReadBytes);
        }

        if (TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript_full.jsonl", out var fullPath) &&
            fullPath is not null)
        {
            return ReadFileSliceText(fullPath, antigravityHomePath, fromTail: true, TailReadBytes);
        }

        return null;
    }

    private static (string? Text, DateTimeOffset? LastWriteUtc) ReadBestTranscriptTailText(
        string antigravityHomePath,
        string? conversationId)
    {
        // Prefer transcript_full.jsonl for quota snapshots because Antigravity writes quota payloads there.
        string? chosenPath = null;
        if (TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript_full.jsonl", out var fullPath) &&
            fullPath is not null)
        {
            chosenPath = fullPath;
        }
        else if (TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript.jsonl", out var compactPath) &&
                 compactPath is not null)
        {
            chosenPath = compactPath;
        }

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

        return (ReadFileSliceText(chosenPath, antigravityHomePath, fromTail: true, TailReadBytes), lastWriteUtc);
    }

    [GeneratedRegex("\"model\"\\s*:\\s*\"(?<m>[^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ModelFieldRegex();

    [GeneratedRegex(@"(?:\\)*""(?<model>[a-z0-9.\-]+)(?:\\)*""\s*:\s*\{\s*(?:\\)*""quota_remaining(?:\\)*""\s*:\s*(?:\\)*""(?<rem>\d+)%(?:\\)*""\s*,\s*(?:\\)*""quota_resets(?:\\)*""\s*:\s*(?:\\)*""(?<reset>[^""\\]+)(?:\\)*""\s*\}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AntigravityQuotaEntryRegex();
}

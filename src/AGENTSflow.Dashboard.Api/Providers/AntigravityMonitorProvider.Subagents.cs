using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private const int SubagentHeadReadBytes = 128 * 1024;
    internal const int MaxSubagentRoleLength = 56;

    private static (
        IReadOnlyDictionary<string, int> ArgonByModel,
        IReadOnlyDictionary<string, int> OpusByModel,
        IReadOnlyList<ActiveSubAgentInfo> ArgonSubAgents,
        IReadOnlyList<ActiveSubAgentInfo> OpusSubAgents,
        bool HasAffirmativeGeminiSubAgent)
        ClassifyAntigravitySubAgentsWithDetails(
            string antigravityHomePath,
            IReadOnlyList<string> subAgentIds,
            IReadOnlyDictionary<string, string> titleById,
            IReadOnlyDictionary<string, string>? statusById = null)
    {
        var argonCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var opusCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var argonDetails = new List<ActiveSubAgentInfo>();
        var opusDetails = new List<ActiveSubAgentInfo>();
        var hasAffirmativeGeminiSubAgent = false;

        foreach (var subId in subAgentIds)
        {
            var detectedModel = TryInspectConversationModel(antigravityHomePath, subId);
            var rawModel = detectedModel ?? DefaultArgonModel;
            var assignToOpus = ShouldAssignSubagentToOpus(rawModel);
            var isAffirmativeGemini = !assignToOpus &&
                !string.IsNullOrWhiteSpace(detectedModel) &&
                IsRecognizedGeminiOrOssModel(detectedModel);
            if (isAffirmativeGemini)
            {
                hasAffirmativeGeminiSubAgent = true;
            }

            var (canonicalModel, profile) = assignToOpus || isAffirmativeGemini
                ? SubAgentModelCatalog.Normalize(rawModel, DefaultArgonModel)
                : (rawModel, SwarmRoleCatalog.Creative);

            var subStatus = statusById is not null && statusById.TryGetValue(subId, out var resolvedStatus)
                ? resolvedStatus
                : "Active";
            if (string.Equals(subStatus, "Active", StringComparison.OrdinalIgnoreCase))
            {
                var targetCounts = assignToOpus ? opusCounts : argonCounts;
                targetCounts[canonicalModel] = targetCounts.GetValueOrDefault(canonicalModel) + 1;
            }

            var title = titleById.TryGetValue(subId, out var rawTitle) ? rawTitle : string.Empty;
            var headText = ReadTranscriptHeadText(antigravityHomePath, subId);
            var tailText = headText is null || !ParseSubagentIssueContext(title, headText).IssueNumber.HasValue
                ? ReadTranscriptTailText(antigravityHomePath, subId)
                : null;
            var detail = BuildActiveSubAgentInfo(subId, canonicalModel, profile, title, headText, tailText, subStatus);
            (assignToOpus ? opusDetails : argonDetails).Add(detail);
        }

        return (argonCounts, opusCounts, argonDetails, opusDetails, hasAffirmativeGeminiSubAgent);
    }

    private static bool ShouldAssignSubagentToOpus(string? model)
    {
        return IsRecognizedClaudeModel(model);
    }

    internal static ActiveSubAgentInfo BuildActiveSubAgentInfo(
        string conversationId,
        string canonicalModel,
        string profile,
        string? title,
        string? transcriptHeadText,
        string? transcriptTailText = null,
        string status = "Active")
    {
        var shortId = conversationId.Length > 8 ? conversationId[..8] : conversationId;
        var (workspaceId, issueNumber) = ParseSubagentIssueContext(title, transcriptHeadText, transcriptTailText);
        var role = ExtractSubagentRole(title, transcriptHeadText ?? transcriptTailText);

        return new ActiveSubAgentInfo(
            ConversationId: conversationId,
            ShortId: shortId,
            Model: canonicalModel,
            Profile: profile,
            Role: role,
            Status: status,
            WorkspaceId: workspaceId,
            IssueNumber: issueNumber,
            EvidenceSource: "Antigravity");
    }

    private static string ExtractSubagentRole(string? title, string? transcriptHeadText)
    {
        if (!string.IsNullOrWhiteSpace(title))
        {
            return SanitizeRoleLabel(title);
        }

        var cleanHead = UnescapeJsonFragment(transcriptHeadText);
        if (!string.IsNullOrWhiteSpace(cleanHead))
        {
            var roleMatch = PromptBoldRoleRegex().Match(cleanHead);
            if (roleMatch.Success)
            {
                return SanitizeRoleLabel(roleMatch.Groups["role"].Value);
            }

            var roleHeaderMatch = PromptRoleHeaderRegex().Match(cleanHead);
            if (roleHeaderMatch.Success)
            {
                return SanitizeRoleLabel(roleHeaderMatch.Groups["role"].Value);
            }
        }

        return "Subagent";
    }

    internal static string NormalizeRoleFormatting(string raw)
    {
        var cleaned = raw.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        return MultiWhitespaceRegex().Replace(cleaned, " ");
    }

    internal static string SanitizeRoleLabel(string raw)
    {
        var cleaned = NormalizeRoleFormatting(raw);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return "Subagent";
        }

        return cleaned.Length > MaxSubagentRoleLength
            ? string.Concat(cleaned.AsSpan(0, MaxSubagentRoleLength - 1).TrimEnd(), "…")
            : cleaned;
    }

    private static string UnescapeJsonFragment(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return text
            .Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\n", "\n", StringComparison.Ordinal)
            .Replace("\\r", "\r", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    private static string? ReadTranscriptHeadText(string antigravityHomePath, string? conversationId)
    {
        if (TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript.jsonl", out var compactPath) &&
            compactPath is not null)
        {
            return ReadFileSliceText(compactPath, antigravityHomePath, fromTail: false, SubagentHeadReadBytes);
        }

        if (TryBuildContainedTranscriptPath(antigravityHomePath, conversationId, "transcript_full.jsonl", out var fullPath) &&
            fullPath is not null)
        {
            return ReadFileSliceText(fullPath, antigravityHomePath, fromTail: false, SubagentHeadReadBytes);
        }

        return null;
    }

    [GeneratedRegex(@"You\s+are\s+(?:the\s+)?\*\*(?<role>[^*\r\n]{3,80})\*\*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptBoldRoleRegex();

    [GeneratedRegex(@"(?:^|\n)\s*Role\s*:\s*(?<role>[^\r\n]{3,60})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptRoleHeaderRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiWhitespaceRegex();
}

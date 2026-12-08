using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    private const int SubagentHeadReadBytes = 128 * 1024;
    private const int MaxSubagentRoleLength = 56;

    private static (
        IReadOnlyDictionary<string, int> ArgonByModel,
        IReadOnlyDictionary<string, int> OpusByModel,
        IReadOnlyList<ActiveSubAgentInfo> ArgonSubAgents,
        IReadOnlyList<ActiveSubAgentInfo> OpusSubAgents)
        ClassifyAntigravitySubAgentsWithDetails(
            string antigravityHomePath,
            IReadOnlyList<string> subAgentIds,
            bool hasOpusHead,
            IReadOnlySet<string> argonSpawnedIds,
            IReadOnlySet<string> opusSpawnedIds,
            IReadOnlyDictionary<string, string> titleById)
    {
        var argonCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var opusCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var argonDetails = new List<ActiveSubAgentInfo>();
        var opusDetails = new List<ActiveSubAgentInfo>();

        foreach (var subId in subAgentIds)
        {
            var rawModel = InspectConversationModel(antigravityHomePath, subId, DefaultArgonModel);
            var (canonicalModel, profile) = SubAgentModelCatalog.Normalize(rawModel, DefaultArgonModel);
            var assignToOpus = ShouldAssignSubagentToOpus(canonicalModel, subId, hasOpusHead, argonSpawnedIds, opusSpawnedIds);

            var targetCounts = assignToOpus ? opusCounts : argonCounts;
            targetCounts[canonicalModel] = targetCounts.GetValueOrDefault(canonicalModel) + 1;

            var title = titleById.TryGetValue(subId, out var rawTitle) ? rawTitle : string.Empty;
            var headText = ReadTranscriptHeadText(antigravityHomePath, subId);
            var tailText = headText is null || !ParseSubagentIssueContext(title, headText).IssueNumber.HasValue
                ? ReadTranscriptTailText(antigravityHomePath, subId)
                : null;
            var detail = BuildActiveSubAgentInfo(subId, canonicalModel, profile, title, headText, tailText);
            (assignToOpus ? opusDetails : argonDetails).Add(detail);
        }

        return (argonCounts, opusCounts, argonDetails, opusDetails);
    }

    private static bool ShouldAssignSubagentToOpus(
        string canonicalModel,
        string subId,
        bool hasOpusHead,
        IReadOnlySet<string> argonSpawnedIds,
        IReadOnlySet<string> opusSpawnedIds)
    {
        if (!SubAgentModelCatalog.IsClaudeModel(canonicalModel))
        {
            return false;
        }

        if (opusSpawnedIds.Contains(subId) && !argonSpawnedIds.Contains(subId))
        {
            return true;
        }

        if (argonSpawnedIds.Contains(subId))
        {
            return false;
        }

        return hasOpusHead;
    }

    internal static ActiveSubAgentInfo BuildActiveSubAgentInfo(
        string conversationId,
        string canonicalModel,
        string profile,
        string? title,
        string? transcriptHeadText,
        string? transcriptTailText = null)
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
            Status: "Active",
            WorkspaceId: workspaceId,
            IssueNumber: issueNumber,
            EvidenceSource: "Antigravity");
    }

    internal static (string? WorkspaceId, int? IssueNumber) ParseSubagentIssueContext(
        string? title,
        string? transcriptHeadText,
        string? transcriptTailText = null)
    {
        var cleanTitle = UnescapeJsonFragment(title);
        var cleanHead = UnescapeJsonFragment(transcriptHeadText);
        var cleanTail = UnescapeJsonFragment(transcriptTailText);

        var (wsFromTitle, issueFromTitle) = ParseExplicitProjectIssue(cleanTitle);
        var titleWs = wsFromTitle ?? InferWorkspaceId(cleanTitle);
        if (issueFromTitle.HasValue)
        {
            return (titleWs, issueFromTitle);
        }

        var fallbackTitleIssue = ParseFallbackIssueNumber(cleanTitle);
        if (fallbackTitleIssue.HasValue)
        {
            var resolvedWs = titleWs ?? InferWorkspaceId(cleanHead) ?? InferWorkspaceId(cleanTail);
            return (resolvedWs, fallbackTitleIssue);
        }

        var extractedRole = string.IsNullOrWhiteSpace(cleanTitle)
            ? ExtractSubagentRole(null, string.IsNullOrWhiteSpace(cleanHead) ? cleanTail : cleanHead)
            : null;
        var roleWs = !string.IsNullOrWhiteSpace(extractedRole) && !string.Equals(extractedRole, "Subagent", StringComparison.Ordinal)
            ? InferWorkspaceId(extractedRole)
            : null;

        var (wsFromHead, issueFromHead) = ParseExplicitProjectIssue(cleanHead);
        if (issueFromHead.HasValue &&
            (titleWs is null || wsFromHead is null || string.Equals(titleWs, wsFromHead, StringComparison.OrdinalIgnoreCase)))
        {
            return (titleWs ?? wsFromHead ?? roleWs, issueFromHead);
        }

        var effectiveWs = titleWs ?? roleWs;
        var filteredHead = StripConflictingProjectIssueTokens(cleanHead, effectiveWs);
        var fallbackHeadIssue = ParseFallbackIssueNumber(filteredHead);
        if (fallbackHeadIssue.HasValue)
        {
            var resolvedWs = effectiveWs ?? wsFromHead ?? InferWorkspaceId(filteredHead) ?? InferWorkspaceId(cleanTail);
            return (resolvedWs, fallbackHeadIssue);
        }

        var (wsFromTail, issueFromTail) = ParseExplicitProjectIssue(cleanTail);
        if (issueFromTail.HasValue &&
            (effectiveWs is null || wsFromTail is null || string.Equals(effectiveWs, wsFromTail, StringComparison.OrdinalIgnoreCase)))
        {
            return (effectiveWs ?? wsFromTail, issueFromTail);
        }

        var filteredTail = StripConflictingProjectIssueTokens(cleanTail, effectiveWs);
        var inferredWs = effectiveWs ?? wsFromHead ?? wsFromTail ?? InferWorkspaceId(filteredHead) ?? InferWorkspaceId(filteredTail);
        var inferredIssue = ParseFallbackIssueNumber(filteredTail);
        return (inferredWs, inferredIssue);
    }

    private static string StripConflictingProjectIssueTokens(string text, string? targetWorkspace)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(targetWorkspace))
        {
            return text;
        }

        string ReplaceIfConflicting(Match match)
        {
            var ws = NormalizeWorkspaceToken(match.Groups["ws"].Value);
            return !string.IsNullOrWhiteSpace(ws) && !string.Equals(ws, targetWorkspace, StringComparison.OrdinalIgnoreCase)
                ? " "
                : match.Value;
        }

        var result = ProjectIssueRegex().Replace(text, ReplaceIfConflicting);
        result = RepoSlugIssueRegex().Replace(result, ReplaceIfConflicting);
        return WorkspaceIssueSlugRegex().Replace(result, ReplaceIfConflicting);
    }

    private static (string? WorkspaceId, int? IssueNumber) ParseExplicitProjectIssue(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (null, null);
        }

        var projectMatch = ProjectIssueRegex().Match(text);
        if (projectMatch.Success &&
            int.TryParse(projectMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
            num > 0)
        {
            return (NormalizeWorkspaceToken(projectMatch.Groups["ws"].Value), num);
        }

        var slugIssueMatch = RepoSlugIssueRegex().Match(text);
        if (slugIssueMatch.Success &&
            int.TryParse(slugIssueMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var slugNum) &&
            slugNum > 0)
        {
            return (NormalizeWorkspaceToken(slugIssueMatch.Groups["ws"].Value), slugNum);
        }

        var agentIssueMatch = WorkspaceIssueSlugRegex().Match(text);
        if (agentIssueMatch.Success &&
            int.TryParse(agentIssueMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var agentNum) &&
            agentNum > 0)
        {
            return (NormalizeWorkspaceToken(agentIssueMatch.Groups["ws"].Value), agentNum);
        }

        return (null, null);
    }

    private static int? ParseFallbackIssueNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (Match match in BranchOrFolderIssueRegex().Matches(text))
        {
            if (int.TryParse(match.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var branchNum) &&
                branchNum > 0)
            {
                return branchNum;
            }
        }

        var explicitIssue = ExplicitIssueReferenceRegex().Match(text);
        if (explicitIssue.Success &&
            int.TryParse(explicitIssue.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var refNum) &&
            refNum > 0)
        {
            return refNum;
        }

        return null;
    }

    private static string? InferWorkspaceId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var wsPropMatch = WorkspaceIdPropertyRegex().Match(text);
        if (wsPropMatch.Success)
        {
            var candidate = NormalizeWorkspaceToken(wsPropMatch.Groups["ws"].Value);
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        var slugMatch = RepoSlugRegex().Match(text);
        if (slugMatch.Success)
        {
            return NormalizeWorkspaceToken(slugMatch.Groups["ws"].Value);
        }

        var tokenMatch = ProjectNameTokenRegex().Match(text);
        if (tokenMatch.Success)
        {
            return NormalizeWorkspaceToken(tokenMatch.Groups["ws"].Value);
        }

        return null;
    }

    private static string? NormalizeWorkspaceToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return WorkspaceIdAliases.Normalize(raw.Trim().ToLowerInvariant());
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

    private static string SanitizeRoleLabel(string raw)
    {
        var cleaned = raw.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
        cleaned = MultiWhitespaceRegex().Replace(cleaned, " ");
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
        if (string.IsNullOrWhiteSpace(antigravityHomePath) || string.IsNullOrWhiteSpace(conversationId))
        {
            return null;
        }

        var logsDir = Path.Combine(antigravityHomePath, "brain", conversationId, ".system_generated", "logs");
        var compactPath = Path.Combine(logsDir, "transcript.jsonl");
        var fullPath = Path.Combine(logsDir, "transcript_full.jsonl");

        var chosenPath = File.Exists(compactPath) && PathWhitelistGuard.IsAllowedFilePath(compactPath)
            ? compactPath
            : File.Exists(fullPath) && PathWhitelistGuard.IsAllowedFilePath(fullPath)
                ? fullPath
                : null;

        if (chosenPath is null)
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(chosenPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var toRead = (int)Math.Min(SubagentHeadReadBytes, stream.Length);
            if (toRead <= 0)
            {
                return null;
            }

            var buffer = new byte[toRead];
            var totalRead = 0;
            while (totalRead < toRead)
            {
                var read = stream.Read(buffer, totalRead, toRead - totalRead);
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

    [GeneratedRegex(@"\b(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|MOBAdev|AiSwarmX|SentiX)\s*(?:#|issue\s*#?)(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectIssueRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9_.\-]+/(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|MOBAdev|AiSwarmX|SentiX)\b[^\r\n]{0,80}?(?:issues/|#)(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlugIssueRegex();

    [GeneratedRegex(@"\b(?<ws>agentsflow|mobaflow|moneyflow|civitas|mobadev|aiswarmx|sentix)-issue-(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorkspaceIssueSlugRegex();

    [GeneratedRegex(@"(?:(?:feat|fix|chore|docs|refactor|test|ci|build|issue)/(?:issue[-_])?|(?:^|[\\/\s`""'(:\[])(?:[a-z0-9_\-]+-)?issue[-_])(?<num>\d{1,6})(?=[-_/\\\s`""'),.:;\]]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BranchOrFolderIssueRegex();

    [GeneratedRegex(@"\b(?:Closes|Fixes|Resolves|Refs?|References|Tracks|Addresses|Related\s+to|Part\s+of|Issue)\s*:?\s*#?(?<num>\d{1,6})\b|\b(?:See|For|On|About)\s+#(?<num>\d{1,6})\b|\(\s*#(?<num>\d{1,6})\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitIssueReferenceRegex();

    [GeneratedRegex(@"workspace_id\s*[:=]\s*[""']?(?<ws>[a-z0-9_\-]+)[""']?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorkspaceIdPropertyRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9_.\-]+/(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|MOBAdev|AiSwarmX|SentiX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlugRegex();

    [GeneratedRegex(@"\b(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|MOBAdev|AiSwarmX|SentiX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectNameTokenRegex();

    [GeneratedRegex(@"You\s+are\s+(?:the\s+)?\*\*(?<role>[^*\r\n]{3,80})\*\*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptBoldRoleRegex();

    [GeneratedRegex(@"(?:^|\n)\s*Role\s*:\s*(?<role>[^\r\n]{3,60})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PromptRoleHeaderRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiWhitespaceRegex();
}

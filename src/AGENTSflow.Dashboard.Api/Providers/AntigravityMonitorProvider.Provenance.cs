using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class AntigravityMonitorProvider
{
    internal static (string? WorkspaceId, int? IssueNumber) ParseSubagentIssueContext(
        string? title,
        string? transcriptHeadText,
        string? transcriptTailText = null)
    {
        var cleanTitle = UnescapeJsonFragment(title);
        var (wsFromTitle, issueFromTitle) = ParseExplicitProjectIssue(cleanTitle);
        var titleWs = wsFromTitle ?? InferWorkspaceId(cleanTitle);
        if (issueFromTitle.HasValue)
        {
            return (titleWs, issueFromTitle);
        }

        var cleanHeadRaw = UnescapeJsonFragment(transcriptHeadText);
        var cleanTailRaw = UnescapeJsonFragment(transcriptTailText);
        var fallbackTitleIssue = ParseFallbackIssueNumber(cleanTitle);
        if (fallbackTitleIssue.HasValue)
        {
            var resolvedWs = titleWs ?? InferWorkspaceId(cleanHeadRaw) ?? InferWorkspaceId(cleanTailRaw);
            return (resolvedWs, fallbackTitleIssue);
        }

        var extractedRole = string.IsNullOrWhiteSpace(cleanTitle)
            ? ExtractSubagentRole(null, string.IsNullOrWhiteSpace(cleanHeadRaw) ? cleanTailRaw : cleanHeadRaw)
            : null;
        var roleWs = !string.IsNullOrWhiteSpace(extractedRole) && !string.Equals(extractedRole, "Subagent", StringComparison.Ordinal)
            ? InferWorkspaceId(extractedRole)
            : null;
        var effectiveWs = titleWs ?? roleWs;

        var cleanedHead = StripCollateralGitNoise(cleanHeadRaw);
        var cleanedTail = StripCollateralGitNoise(cleanTailRaw);
        var intentHead = ExtractTranscriptIntentText(transcriptHeadText);

        if (!string.IsNullOrWhiteSpace(intentHead))
        {
            var intentResult = TryResolveIssueFromSection(intentHead, titleWs, effectiveWs, cleanedTail);
            if (intentResult.IssueNumber.HasValue)
            {
                return intentResult;
            }

            effectiveWs ??= InferWorkspaceId(intentHead);
        }

        var headResult = TryResolveIssueFromSection(cleanedHead, titleWs, effectiveWs, cleanedTail);
        if (headResult.IssueNumber.HasValue)
        {
            return headResult;
        }

        var wsFromHead = headResult.WorkspaceId;
        var intentTail = ExtractTranscriptIntentText(transcriptTailText);
        if (!string.IsNullOrWhiteSpace(intentTail))
        {
            var intentTailResult = TryResolveIssueFromSection(intentTail, titleWs, effectiveWs ?? wsFromHead, null);
            if (intentTailResult.IssueNumber.HasValue)
            {
                return intentTailResult;
            }
        }

        var tailResult = TryResolveIssueFromSection(cleanedTail, titleWs, effectiveWs ?? wsFromHead, null);
        if (tailResult.IssueNumber.HasValue)
        {
            return tailResult;
        }

        var inferredWs = effectiveWs ?? wsFromHead ?? tailResult.WorkspaceId ?? InferWorkspaceId(cleanedHead) ?? InferWorkspaceId(cleanedTail);
        return (inferredWs, null);
    }

    private static (string? WorkspaceId, int? IssueNumber) TryResolveIssueFromSection(
        string sectionText,
        string? titleWs,
        string? effectiveWs,
        string? secondaryWsText)
    {
        if (string.IsNullOrWhiteSpace(sectionText))
        {
            return (effectiveWs, null);
        }

        var scopeWs = titleWs ?? effectiveWs;
        var (wsFromSection, issueFromSection) = ParseExplicitProjectIssue(sectionText);
        if (issueFromSection.HasValue &&
            (scopeWs is null || wsFromSection is null || string.Equals(scopeWs, wsFromSection, StringComparison.OrdinalIgnoreCase)))
        {
            return (scopeWs ?? wsFromSection ?? effectiveWs, issueFromSection);
        }

        var filtered = StripConflictingProjectIssueTokens(sectionText, scopeWs);
        var fallbackIssue = ParseFallbackIssueNumber(filtered);
        if (fallbackIssue.HasValue)
        {
            var resolvedWs = scopeWs ?? wsFromSection ?? InferWorkspaceId(filtered) ?? InferWorkspaceId(secondaryWsText);
            return (resolvedWs, fallbackIssue);
        }

        return (wsFromSection, null);
    }

    private static string ExtractTranscriptIntentText(string? rawTranscriptText)
    {
        if (string.IsNullOrWhiteSpace(rawTranscriptText))
        {
            return string.Empty;
        }

        var lines = rawTranscriptText.Split('\n');
        var builder = new StringBuilder();
        var sawJsonlStep = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (!trimmed.StartsWith('{') || !trimmed.Contains("\"step_index\"", StringComparison.Ordinal))
            {
                continue;
            }

            sawJsonlStep = true;
            if (trimmed.Contains("\"type\":\"GENERIC\"", StringComparison.Ordinal) ||
                trimmed.Contains("\"type\": \"GENERIC\"", StringComparison.Ordinal))
            {
                continue;
            }

            builder.AppendLine(UnescapeJsonFragment(trimmed));
        }

        return sawJsonlStep ? builder.ToString() : string.Empty;
    }

    private static string StripCollateralGitNoise(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var result = GitWorktreeListRowRegex().Replace(text, " ");
        return GitCheckoutBaseHeadRegex().Replace(result, " ");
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
        result = GhCliIssueBeforeRepoRegex().Replace(result, ReplaceIfConflicting);
        result = GhCliRepoBeforeIssueRegex().Replace(result, ReplaceIfConflicting);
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

        var ghIssueMatch = GhCliIssueBeforeRepoRegex().Match(text);
        if (ghIssueMatch.Success &&
            int.TryParse(ghIssueMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ghNum) &&
            ghNum > 0)
        {
            return (NormalizeWorkspaceToken(ghIssueMatch.Groups["ws"].Value), ghNum);
        }

        var ghRepoFirstMatch = GhCliRepoBeforeIssueRegex().Match(text);
        if (ghRepoFirstMatch.Success &&
            int.TryParse(ghRepoFirstMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ghRepoNum) &&
            ghRepoNum > 0)
        {
            return (NormalizeWorkspaceToken(ghRepoFirstMatch.Groups["ws"].Value), ghRepoNum);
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

    [GeneratedRegex(@"\b(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\s*(?:#|issue\s*#?)(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectIssueRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9_.\-]+/(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\b[^\r\n]{0,80}?(?:issues/|#)(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlugIssueRegex();

    [GeneratedRegex(@"\bgh\s+(?:issue|pr)\s+(?:view|edit|comment|close|reopen|checkout|diff)\s+(?<num>\d{1,6})\b[^\r\n]{0,160}?(?:--repo(?:=|\s+)|-R\s+)[A-Za-z0-9_.\-]+/(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GhCliIssueBeforeRepoRegex();

    [GeneratedRegex(@"\bgh\s+(?:issue|pr)\s+(?:view|edit|comment|close|reopen|checkout|diff)\b[^\r\n]{0,120}?(?:--repo(?:=|\s+)|-R\s+)[A-Za-z0-9_.\-]+/(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\s+(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GhCliRepoBeforeIssueRegex();

    [GeneratedRegex(@"\b(?<ws>agentsflow|mobaflow|moneyflow|civitas|nucleora|mobadev|aiswarmx|sentix)-issue-(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorkspaceIssueSlugRegex();

    [GeneratedRegex(@"(?:(?:feat|fix|chore|docs|refactor|test|ci|build|issue)/(?:issue[-_])?|(?:^|[\\/\s`""'(:\[])(?:[a-z0-9_\-]+-)?issue[-_])(?<num>\d{1,6})(?=[-_/\\\s`""'),.:;\]]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BranchOrFolderIssueRegex();

    [GeneratedRegex(@"\b(?:Closes|Fixes|Resolves|Refs?|References|Tracks|Addresses|Related\s+to|Part\s+of|Issue)\s*:?\s*#?(?<num>\d{1,6})\b|\b(?:See|For|On|About)\s+#(?<num>\d{1,6})\b|\(\s*#(?<num>\d{1,6})\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitIssueReferenceRegex();

    [GeneratedRegex(@"workspace_id\s*[:=]\s*[""']?(?<ws>[a-z0-9_\-]+)[""']?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorkspaceIdPropertyRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9_.\-]+/(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepoSlugRegex();

    [GeneratedRegex(@"\b(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectNameTokenRegex();

    [GeneratedRegex(@"^\s*(?:[A-Za-z]:)?[/\\][^\r\n]+\s+[0-9a-f]{7,40}\s+\[[^\]\r\n]+\]\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitWorktreeListRowRegex();

    [GeneratedRegex(@"^\s*(?:HEAD is now at|Previous HEAD position was)\s+[0-9a-f]{7,40}\b[^\r\n]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitCheckoutBaseHeadRegex();
}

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
        var headIntent = ExtractTranscriptIntentText(transcriptHeadText);
        var tailIntent = ExtractTranscriptIntentText(transcriptTailText);

        var effectiveHeadUserText = headIntent.HasJsonlSteps
            ? StripCollateralGitNoise(StripSystemPromptBoilerplate(headIntent.UserInputText))
            : string.Empty;
        var effectiveHeadText = headIntent.HasJsonlSteps
            ? StripCollateralGitNoise(StripSystemPromptBoilerplate(headIntent.IntentText))
            : StripCollateralGitNoise(StripSystemPromptBoilerplate(cleanHeadRaw));

        var effectiveTailUserText = tailIntent.HasJsonlSteps
            ? StripCollateralGitNoise(StripSystemPromptBoilerplate(tailIntent.UserInputText))
            : string.Empty;
        var effectiveTailText = tailIntent.HasJsonlSteps
            ? StripCollateralGitNoise(StripSystemPromptBoilerplate(tailIntent.IntentText))
            : StripCollateralGitNoise(StripSystemPromptBoilerplate(cleanTailRaw));

        var fallbackTitleIssue = ParseFallbackIssueNumber(cleanTitle);
        if (fallbackTitleIssue.HasValue)
        {
            var resolvedWs = titleWs
                ?? InferWorkspaceId(effectiveHeadUserText)
                ?? InferWorkspaceId(effectiveHeadText)
                ?? InferWorkspaceId(effectiveTailUserText)
                ?? InferWorkspaceId(effectiveTailText);
            return (resolvedWs, fallbackTitleIssue);
        }

        var extractedRole = string.IsNullOrWhiteSpace(cleanTitle)
            ? ExtractSubagentRole(null, !string.IsNullOrWhiteSpace(effectiveHeadText) ? effectiveHeadText : effectiveTailText)
            : null;
        var roleWs = !string.IsNullOrWhiteSpace(extractedRole) && !string.Equals(extractedRole, "Subagent", StringComparison.Ordinal)
            ? InferWorkspaceId(extractedRole)
            : null;
        var effectiveWs = titleWs ?? roleWs;

        if (!string.IsNullOrWhiteSpace(effectiveHeadUserText))
        {
            var userHeadResult = TryResolveIssueFromSection(effectiveHeadUserText, titleWs, effectiveWs, effectiveTailText);
            if (userHeadResult.IssueNumber.HasValue)
            {
                return userHeadResult;
            }

            effectiveWs ??= userHeadResult.WorkspaceId ?? InferWorkspaceId(effectiveHeadUserText);
        }

        var headResult = TryResolveIssueFromSection(effectiveHeadText, titleWs, effectiveWs, effectiveTailText);
        if (headResult.IssueNumber.HasValue)
        {
            return headResult;
        }

        var wsFromHead = headResult.WorkspaceId ?? InferWorkspaceId(effectiveHeadText);

        if (!string.IsNullOrWhiteSpace(effectiveTailUserText))
        {
            var userTailResult = TryResolveIssueFromSection(effectiveTailUserText, titleWs, effectiveWs ?? wsFromHead, null);
            if (userTailResult.IssueNumber.HasValue)
            {
                return userTailResult;
            }

            effectiveWs ??= userTailResult.WorkspaceId ?? InferWorkspaceId(effectiveTailUserText);
        }

        var tailResult = TryResolveIssueFromSection(effectiveTailText, titleWs, effectiveWs ?? wsFromHead, null);
        if (tailResult.IssueNumber.HasValue)
        {
            return tailResult;
        }

        var wsFromTail = tailResult.WorkspaceId ?? InferWorkspaceId(effectiveTailText);
        var inferredWs = effectiveWs ?? wsFromHead ?? wsFromTail;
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

    private static (bool HasJsonlSteps, string UserInputText, string IntentText) ExtractTranscriptIntentText(string? rawTranscriptText)
    {
        if (string.IsNullOrWhiteSpace(rawTranscriptText))
        {
            return (false, string.Empty, string.Empty);
        }

        var lines = rawTranscriptText.Split('\n');
        var userBuilder = new StringBuilder();
        var intentBuilder = new StringBuilder();
        var sawJsonlStep = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (!trimmed.StartsWith('{') || !trimmed.Contains("\"step_index\"", StringComparison.Ordinal))
            {
                continue;
            }

            sawJsonlStep = true;
            if (IsIgnoredSystemOrGenericStep(trimmed))
            {
                continue;
            }

            var unescaped = UnescapeJsonFragment(trimmed);
            intentBuilder.AppendLine(unescaped);
            if (IsUserInputStep(trimmed))
            {
                userBuilder.AppendLine(unescaped);
            }
        }

        return sawJsonlStep
            ? (true, userBuilder.ToString(), intentBuilder.ToString())
            : (false, string.Empty, string.Empty);
    }

    private static bool IsIgnoredSystemOrGenericStep(string trimmedJsonLine) =>
        trimmedJsonLine.Contains("\"type\":\"GENERIC\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\": \"GENERIC\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\":\"SYSTEM\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\": \"SYSTEM\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\":\"CORTEX_STEP_TYPE_SYSTEM\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\": \"CORTEX_STEP_TYPE_SYSTEM\"", StringComparison.Ordinal);

    private static bool IsUserInputStep(string trimmedJsonLine) =>
        trimmedJsonLine.Contains("\"type\":\"CORTEX_STEP_TYPE_USER_INPUT\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\": \"CORTEX_STEP_TYPE_USER_INPUT\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\":\"USER_INPUT\"", StringComparison.Ordinal) ||
        trimmedJsonLine.Contains("\"type\": \"USER_INPUT\"", StringComparison.Ordinal);

    private static string StripSystemPromptBoilerplate(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var result = ClosedSystemPromptBlockRegex().Replace(text, " ");
        result = UnclosedSystemPromptBlockRegex().Replace(result, " ");
        result = McpSwarmBusIdentifierRegex().Replace(result, " ");
        result = LegacySwarmBusDataPathRegex().Replace(result, " ");
        return result;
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

        var propWs = ResolveSingleCanonicalWorkspace(WorkspaceIdPropertyRegex().Matches(text));
        if (propWs is not null)
        {
            return propWs;
        }

        var slugWs = ResolveSingleCanonicalWorkspace(RepoSlugRegex().Matches(text));
        if (slugWs is not null)
        {
            return slugWs;
        }

        var pathWs = ResolveSingleCanonicalWorkspace(RepoOrWorktreePathRegex().Matches(text));
        if (pathWs is not null)
        {
            return pathWs;
        }

        return ResolveSingleCanonicalWorkspace(ProjectNameTokenRegex().Matches(text));
    }

    private static string? ResolveSingleCanonicalWorkspace(MatchCollection matches)
    {
        string? resolved = null;
        foreach (Match match in matches)
        {
            var candidate = NormalizeWorkspaceToken(match.Groups["ws"].Value);
            if (string.IsNullOrWhiteSpace(candidate) || !IsKnownCanonicalWorkspace(candidate))
            {
                continue;
            }

            if (resolved is null)
            {
                resolved = candidate;
            }
            else if (!string.Equals(resolved, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return resolved;
    }

    private static bool IsKnownCanonicalWorkspace(string canonicalWorkspaceId) =>
        string.Equals(canonicalWorkspaceId, WorkspaceIdAliases.MobaFlow, StringComparison.Ordinal) ||
        string.Equals(canonicalWorkspaceId, WorkspaceIdAliases.AgentsFlow, StringComparison.Ordinal) ||
        string.Equals(canonicalWorkspaceId, WorkspaceIdAliases.MoneyFlow, StringComparison.Ordinal) ||
        string.Equals(canonicalWorkspaceId, WorkspaceIdAliases.Civitas, StringComparison.Ordinal) ||
        string.Equals(canonicalWorkspaceId, WorkspaceIdAliases.Nucleora, StringComparison.Ordinal);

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

    [GeneratedRegex(@"(?:[A-Za-z]:)?[\\/](?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|MOBAdev|AiSwarmX|SentiX)(?:-wt)?(?=[\\/""'`\s),.;:\]]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RepoOrWorktreePathRegex();

    [GeneratedRegex(@"\b(?<ws>AGENTSflow|MOBAflow|MONEYflow|Civitas|Nucleora|AiSwarmX|SentiX)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ProjectNameTokenRegex();

    [GeneratedRegex(@"<(?<tag>mcp_servers|skills|subagents|user_rules|identity|artifacts|guidelines|work_efficiently|communication_style|messaging|conversation_transcript)\b[^>]*>[\s\S]*?</\k<tag>>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClosedSystemPromptBlockRegex();

    [GeneratedRegex(@"<(?:mcp_servers|skills|subagents|user_rules|identity|artifacts|guidelines|work_efficiently|communication_style|messaging|conversation_transcript)\b[^>]*>[\s\S]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UnclosedSystemPromptBlockRegex();

    [GeneratedRegex(@"\b(?:mcp_)?mobai[-_]swarm[-_]bus(?:_[a-z0-9_\-]+)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex McpSwarmBusIdentifierRegex();

    [GeneratedRegex(@"(?:[A-Za-z]:)?[^\r\n""'`\s]*[\\/](?:AppData[\\/]Local|LOCALAPPDATA%?)[\\/]MOBAdev(?:[\\/][^\r\n""'`\s]*)?|[^\r\n""'`\s]*[\\/]MOBAdev[\\/]swarm-bus[^\r\n""'`\s]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacySwarmBusDataPathRegex();

    [GeneratedRegex(@"^\s*(?:[A-Za-z]:)?[/\\][^\r\n]+\s+[0-9a-f]{7,40}\s+\[[^\]\r\n]+\]\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitWorktreeListRowRegex();

    [GeneratedRegex(@"^\s*(?:HEAD is now at|Previous HEAD position was)\s+[0-9a-f]{7,40}\b[^\r\n]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GitCheckoutBaseHeadRegex();
}

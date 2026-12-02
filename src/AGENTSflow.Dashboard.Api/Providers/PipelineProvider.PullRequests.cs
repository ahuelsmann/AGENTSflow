using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class PipelineProvider
{
    private static HashSet<int> CollectPrNumbers(string openJson, string? mergedJson)
    {
        var set = new HashSet<int>();
        AddPrNumbersFromJson(openJson, set);
        if (!string.IsNullOrWhiteSpace(mergedJson))
        {
            AddPrNumbersFromJson(mergedJson, set);
        }

        return set;
    }

    private static void AddPrNumbersFromJson(string json, HashSet<int> target)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.Object &&
                    el.TryGetProperty("number", out var prop) &&
                    prop.TryGetInt32(out var num))
                {
                    target.Add(num);
                }
            }
        }
        catch (JsonException)
        {
            // Ignore; caller handles JSON errors when building pull requests.
        }
    }

    private static List<PullRequestInfo> ParseMergedSafe(
        string json,
        string repository,
        IReadOnlyDictionary<int, LinkedIssueInfo> issuesByNumber,
        IReadOnlySet<int> knownPrNumbers)
    {
        try
        {
            var merged = ParsePullRequests(
                json,
                isMergedList: true,
                repository,
                projectStatuses: new Dictionary<string, string>(StringComparer.Ordinal),
                issuesByNumber,
                knownPrNumbers);
            return merged
                .OrderByDescending(static p => p.MergedAtUtc ?? p.UpdatedAtUtc)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static List<PullRequestInfo> ParsePullRequests(
        string json,
        bool isMergedList,
        string repository,
        IReadOnlyDictionary<string, string> projectStatuses,
        IReadOnlyDictionary<int, LinkedIssueInfo> issuesByNumber,
        IReadOnlySet<int> knownPrNumbers)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<PullRequestInfo>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var number = el.TryGetProperty("number", out var n) && n.TryGetInt32(out var num) ? num : 0;
            var title = GetString(el, "title") ?? string.Empty;
            var url = GetString(el, "url") ?? string.Empty;
            var branch = GetString(el, "headRefName") ?? string.Empty;
            var isDraft = !isMergedList && el.TryGetProperty("isDraft", out var d) && d.ValueKind == JsonValueKind.True;
            var autoMergeEnabled = !isMergedList &&
                                   el.TryGetProperty("autoMergeRequest", out var am) &&
                                   am.ValueKind == JsonValueKind.Object;
            var mergeState = isMergedList ? "MERGED" : GetString(el, "mergeStateStatus") ?? "UNKNOWN";
            var body = GetString(el, "body") ?? string.Empty;

            var updatedAt = ParseDateTimeOffset(el, "updatedAt") ?? DateTimeOffset.UtcNow;
            var mergedAt = isMergedList ? ParseDateTimeOffset(el, "mergedAt") : null;

            var stateLabel = isMergedList
                ? "Merged"
                : autoMergeEnabled
                    ? "Auto-Merge"
                    : isDraft
                        ? "Draft"
                        : "Ready";

            var (ciStatus, sonarStatus) = isMergedList ? ("pass", "pass") : ClassifyChecks(el);
            var riskClass = ExtractRiskClass(body, title);
            var lockedAreas = ExtractLockedAreas(body);

            string? projectStatus = null;
            if (!isMergedList)
            {
                var statusKey = BuildPrStatusKey(repository, number);
                if (statusKey is null ||
                    !projectStatuses.TryGetValue(statusKey, out projectStatus) ||
                    string.IsNullOrWhiteSpace(projectStatus))
                {
                    projectStatus = ExtractInlineProjectStatus(el, repository);
                }
            }

            var comments = ParseComments(el);
            var participants = PrParticipantExtractor.Extract(branch, body, comments);
            var linkedIssues = ExtractLinkedIssues(el, number, repository, branch, body, issuesByNumber, knownPrNumbers);
            var mergeBlockReasons = isMergedList
                ? []
                : ExtractMergeBlockReasons(el, isDraft, mergeState, participants);

            list.Add(new PullRequestInfo(
                Number: number,
                Title: title,
                Url: url,
                Branch: branch,
                State: isMergedList ? "MERGED" : "OPEN",
                StateLabel: stateLabel,
                IsDraft: isDraft,
                AutoMergeEnabled: autoMergeEnabled,
                MergeState: mergeState,
                CiStatus: ciStatus,
                SonarStatus: sonarStatus,
                RiskClass: riskClass,
                LockedAreas: lockedAreas,
                UpdatedAtUtc: updatedAt,
                MergedAtUtc: mergedAt,
                ProjectStatus: projectStatus,
                Participants: participants,
                LinkedIssues: linkedIssues,
                MergeBlockReasons: mergeBlockReasons));
        }

        return list.OrderByDescending(static p => p.Number).ToList();
    }

    private static List<LinkedIssueInfo> ExtractLinkedIssues(
        JsonElement prElement,
        int prNumber,
        string repository,
        string branch,
        string body,
        IReadOnlyDictionary<int, LinkedIssueInfo> issuesByNumber,
        IReadOnlySet<int> knownPrNumbers)
    {
        var results = new List<LinkedIssueInfo>();
        var seen = new HashSet<int>();

        void TryAddIssue(int issueNumber, string? fallbackUrl = null)
        {
            if (issueNumber <= 0 || issueNumber == prNumber || seen.Contains(issueNumber))
            {
                return;
            }

            if (issuesByNumber.TryGetValue(issueNumber, out var resolved))
            {
                seen.Add(issueNumber);
                results.Add(resolved);
                return;
            }

            if (knownPrNumbers.Contains(issueNumber))
            {
                return;
            }

            seen.Add(issueNumber);
            var url = !string.IsNullOrWhiteSpace(fallbackUrl)
                ? fallbackUrl
                : $"https://github.com/{repository}/issues/{issueNumber}";
            results.Add(new LinkedIssueInfo(issueNumber, Title: null, Url: url, State: null));
        }

        if (prElement.TryGetProperty("closingIssuesReferences", out var closingRefs) &&
            closingRefs.ValueKind == JsonValueKind.Array)
        {
            foreach (var refEl in closingRefs.EnumerateArray())
            {
                if (refEl.ValueKind == JsonValueKind.Object &&
                    refEl.TryGetProperty("number", out var numProp) &&
                    numProp.TryGetInt32(out var issueNum) &&
                    seen.Add(issueNum) &&
                    issueNum != prNumber)
                {
                    if (issuesByNumber.TryGetValue(issueNum, out var enriched))
                    {
                        results.Add(enriched);
                    }
                    else
                    {
                        var refUrl = GetString(refEl, "url");
                        var fallback = !string.IsNullOrWhiteSpace(refUrl)
                            ? refUrl
                            : $"https://github.com/{repository}/issues/{issueNum}";
                        results.Add(new LinkedIssueInfo(issueNum, Title: null, Url: fallback, State: null));
                    }
                }
            }
        }

        foreach (Match lineMatch in IssueHeaderLineRegex().Matches(body))
        {
            var lineValue = lineMatch.Groups[1].Value.Trim();
            if (lineValue.StartsWith("none", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var isFollowUpOnly = lineValue.Contains("follow-up to #", StringComparison.OrdinalIgnoreCase);
            foreach (Match numMatch in HashNumberRegex().Matches(lineValue))
            {
                if (int.TryParse(numMatch.Groups[1].Value, out var issueNum) &&
                    (!isFollowUpOnly || issuesByNumber.ContainsKey(issueNum)))
                {
                    TryAddIssue(issueNum);
                }
            }
        }

        foreach (Match kwMatch in ExplicitIssueRefRegex().Matches(body))
        {
            if (int.TryParse(kwMatch.Groups[1].Value, out var issueNum))
            {
                TryAddIssue(issueNum);
            }
        }

        foreach (Match branchMatch in BranchIssueRegex().Matches(branch))
        {
            if (int.TryParse(branchMatch.Groups[1].Value, out var issueNum))
            {
                TryAddIssue(issueNum);
            }
        }

        return results;
    }

    private static List<PrCommentInput> ParseComments(JsonElement prElement)
    {
        if (!prElement.TryGetProperty("comments", out var comments) ||
            comments.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<PrCommentInput>();
        foreach (var comment in comments.EnumerateArray())
        {
            if (comment.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var author = comment.TryGetProperty("author", out var authorEl) && authorEl.ValueKind == JsonValueKind.Object
                ? GetString(authorEl, "login") ?? string.Empty
                : string.Empty;

            var commentBody = GetString(comment, "body") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(commentBody))
            {
                result.Add(new PrCommentInput(author, commentBody));
            }
        }

        return result;
    }

    private static DateTimeOffset? ParseDateTimeOffset(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) &&
        prop.ValueKind == JsonValueKind.String &&
        DateTimeOffset.TryParse(prop.GetString(), out var dt)
            ? dt
            : null;

    private static string? GetString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    [GeneratedRegex(@"^[-*]\s*Issue\s*:\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex IssueHeaderLineRegex();

    [GeneratedRegex(@"\b(?:Closes|Fixes|Resolves|Part\s+of|Refs)\s+#(\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitIssueRefRegex();

    [GeneratedRegex(@"(?:^|[-_/])issue[-_]?(\d+)(?:[-_/]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BranchIssueRegex();

    [GeneratedRegex(@"#(\d+)")]
    private static partial Regex HashNumberRegex();
}

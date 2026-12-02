using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class PipelineProvider
{
    private static IReadOnlyList<ActiveIssueInfo> BuildActiveIssues(
        IReadOnlyList<RawKanbanItem> kanbanItems,
        bool projectBoardAvailable,
        IReadOnlyList<PullRequestInfo> openPullRequests,
        IReadOnlyList<PullRequestInfo> recentlyMerged,
        DateTimeOffset now)
    {
        var results = new List<(bool HasOpenPr, ActiveIssueInfo Info)>();
        var seenItems = new HashSet<(string ItemKind, int Number)>();

        if (projectBoardAvailable)
        {
            foreach (var item in kanbanItems)
            {
                if (!seenItems.Add((item.ItemKind, item.Number)))
                {
                    continue;
                }

                if (string.Equals(item.ItemKind, "PullRequest", StringComparison.OrdinalIgnoreCase))
                {
                    var driftReason = item.GitHubState is "MERGED" or "CLOSED"
                        ? "Merged/Closed on GitHub — move to Done on Kanban"
                        : null;

                    if (driftReason is null)
                    {
                        continue;
                    }

                    var matchingOpenPr = openPullRequests.FirstOrDefault(p => p.Number == item.Number);
                    var matchingMergedPr = recentlyMerged.FirstOrDefault(p => p.Number == item.Number);
                    var matchedPr = matchingOpenPr ?? matchingMergedPr;

                    var riskClass = item.RiskClass ??
                                    (matchedPr?.RiskClass is "H" or "M" or "L" ? matchedPr.RiskClass : null);

                    var writer = !string.IsNullOrWhiteSpace(item.Writer)
                        ? item.Writer
                        : matchedPr?.Participants
                            .FirstOrDefault(static pt => string.Equals(pt.Role, "Writer", StringComparison.OrdinalIgnoreCase))
                            ?.Agent;

                    var lockedAreas = item.LockedAreas.Count > 0
                        ? item.LockedAreas
                        : matchedPr?.LockedAreas ?? [];

                    var prParticipants = matchedPr?.Participants ?? [];
                    var kanbanPrParticipants = PrParticipantExtractor.ParseKanbanParticipants(writer);
                    var participants = MergePrAndKanbanParticipants(prParticipants, kanbanPrParticipants);
                    var linkedIssues = matchedPr?.LinkedIssues ?? [];

                    results.Add((matchingOpenPr is not null, new ActiveIssueInfo(
                        Number: item.Number,
                        ItemKind: "PullRequest",
                        Title: item.Title,
                        Url: item.Url,
                        GitHubState: item.GitHubState,
                        KanbanStatus: item.KanbanStatus,
                        Priority: item.Priority,
                        Area: item.Area,
                        IssueType: item.IssueType,
                        RiskClass: riskClass,
                        Writer: writer,
                        LockedAreas: lockedAreas,
                        UpdatedAtUtc: item.UpdatedAtUtc,
                        LinkedPullRequests: [],
                        LinkedIssues: linkedIssues,
                        Participants: participants,
                        BoardDriftReason: driftReason)));
                    continue;
                }

                var linkedOpenPrs = openPullRequests
                    .Where(p => p.LinkedIssues.Any(li => li.Number == item.Number))
                    .OrderByDescending(static p => p.Number)
                    .ToList();

                var linkedMergedPrs = recentlyMerged
                    .Where(p => p.LinkedIssues.Any(li => li.Number == item.Number))
                    .OrderByDescending(static p => p.Number)
                    .ToList();

                var linkedPullRequests = BuildLinkedPrRefs(linkedOpenPrs, linkedMergedPrs);
                var prIssueParticipants =
                    MergeParticipants(linkedOpenPrs.Count > 0 ? linkedOpenPrs : linkedMergedPrs);

                var issueRiskClass = item.RiskClass ??
                                     linkedOpenPrs
                                         .Select(static p => p.RiskClass)
                                         .FirstOrDefault(static r => r is "H" or "M" or "L");

                var issueWriter = !string.IsNullOrWhiteSpace(item.Writer)
                    ? item.Writer
                    : linkedOpenPrs
                        .SelectMany(static p => p.Participants)
                        .FirstOrDefault(static pt => string.Equals(pt.Role, "Writer", StringComparison.OrdinalIgnoreCase))
                        ?.Agent;

                var kanbanIssueParticipants = PrParticipantExtractor.ParseKanbanParticipants(issueWriter);
                var issueParticipants = MergePrAndKanbanParticipants(prIssueParticipants, kanbanIssueParticipants);

                var issueLockedAreas = item.LockedAreas.Count > 0
                    ? item.LockedAreas
                    : linkedOpenPrs
                        .SelectMany(static p => p.LockedAreas)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                var issueDriftReason = ComputeBoardDriftReason(
                    item.GitHubState,
                    item.KanbanStatus,
                    hasOpenPr: linkedOpenPrs.Count > 0,
                    effectiveWriter: issueWriter,
                    effectiveRiskClass: issueRiskClass,
                    updatedAtUtc: item.UpdatedAtUtc,
                    now: now);

                results.Add((linkedOpenPrs.Count > 0, new ActiveIssueInfo(
                    Number: item.Number,
                    ItemKind: "Issue",
                    Title: item.Title,
                    Url: item.Url,
                    GitHubState: item.GitHubState,
                    KanbanStatus: item.KanbanStatus,
                    Priority: item.Priority,
                    Area: item.Area,
                    IssueType: item.IssueType,
                    RiskClass: issueRiskClass,
                    Writer: issueWriter,
                    LockedAreas: issueLockedAreas,
                    UpdatedAtUtc: item.UpdatedAtUtc,
                    LinkedPullRequests: linkedPullRequests,
                    LinkedIssues: [],
                    Participants: issueParticipants,
                    BoardDriftReason: issueDriftReason)));
            }
        }
        else
        {
            var prReferencedIssues = openPullRequests
                .SelectMany(static p => p.LinkedIssues)
                .Where(static li => li.Number > 0 && !string.Equals(li.State, "CLOSED", StringComparison.OrdinalIgnoreCase))
                .GroupBy(static li => li.Number)
                .Select(static g => g.First());

            foreach (var li in prReferencedIssues)
            {
                if (!seenItems.Add(("Issue", li.Number)))
                {
                    continue;
                }

                var linkedOpenPrs = openPullRequests
                    .Where(p => p.LinkedIssues.Any(x => x.Number == li.Number))
                    .OrderByDescending(static p => p.Number)
                    .ToList();

                var linkedMergedPrs = recentlyMerged
                    .Where(p => p.LinkedIssues.Any(x => x.Number == li.Number))
                    .OrderByDescending(static p => p.Number)
                    .ToList();

                var riskClass = linkedOpenPrs
                    .Select(static p => p.RiskClass)
                    .FirstOrDefault(static r => r is "H" or "M" or "L");

                var writer = linkedOpenPrs
                    .SelectMany(static p => p.Participants)
                    .FirstOrDefault(static pt => string.Equals(pt.Role, "Writer", StringComparison.OrdinalIgnoreCase))
                    ?.Agent;

                var lockedAreas = linkedOpenPrs
                    .SelectMany(static p => p.LockedAreas)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                results.Add((true, new ActiveIssueInfo(
                    Number: li.Number,
                    ItemKind: "Issue",
                    Title: !string.IsNullOrWhiteSpace(li.Title) ? li.Title! : $"Issue #{li.Number}",
                    Url: li.Url,
                    GitHubState: li.State ?? "OPEN",
                    KanbanStatus: "Via Open PR",
                    Priority: null,
                    Area: null,
                    IssueType: null,
                    RiskClass: riskClass,
                    Writer: writer,
                    LockedAreas: lockedAreas,
                    UpdatedAtUtc: linkedOpenPrs.Max(static p => p.UpdatedAtUtc),
                    LinkedPullRequests: BuildLinkedPrRefs(linkedOpenPrs, linkedMergedPrs),
                    LinkedIssues: [],
                    Participants: MergeParticipants(linkedOpenPrs),
                    BoardDriftReason: null)));
            }
        }

        return results
            .OrderBy(static item => KanbanStatusRank(item.Info.KanbanStatus))
            .ThenBy(static item => item.Info.BoardDriftReason is null ? 0 : 1)
            .ThenBy(static item => string.Equals(item.Info.ItemKind, "PullRequest", StringComparison.OrdinalIgnoreCase) || item.HasOpenPr ? 0 : 1)
            .ThenByDescending(static item => item.Info.UpdatedAtUtc)
            .Select(static item => item.Info)
            .ToList();
    }

    private static List<LinkedPullRequestRef> BuildLinkedPrRefs(
        List<PullRequestInfo> openPrs,
        List<PullRequestInfo> mergedPrs)
    {
        var refs = new List<LinkedPullRequestRef>();
        var seen = new HashSet<int>();

        foreach (var pr in openPrs)
        {
            if (seen.Add(pr.Number))
            {
                refs.Add(new LinkedPullRequestRef(pr.Number, pr.Title, pr.Url, pr.StateLabel, IsMerged: false));
            }
        }

        foreach (var pr in mergedPrs)
        {
            if (seen.Add(pr.Number))
            {
                refs.Add(new LinkedPullRequestRef(pr.Number, pr.Title, pr.Url, pr.StateLabel, IsMerged: true));
            }
        }

        return refs;
    }

    private static List<TaskParticipantInfo> MergeParticipants(IReadOnlyList<PullRequestInfo> prs) =>
        prs
            .SelectMany(static p => p.Participants)
            .GroupBy(static pt => (pt.Role, pt.Tool, pt.Profile))
            .Select(static g => g.First())
            .ToList();

    private static IReadOnlyList<TaskParticipantInfo> MergePrAndKanbanParticipants(
        IReadOnlyList<TaskParticipantInfo> prParticipants,
        IReadOnlyList<TaskParticipantInfo> kanbanParticipants)
    {
        if (prParticipants.Count == 0)
        {
            return kanbanParticipants;
        }

        if (kanbanParticipants.Count == 0)
        {
            return prParticipants;
        }

        var merged = new List<TaskParticipantInfo>(prParticipants);
        foreach (var kp in kanbanParticipants)
        {
            var alreadyCovered = merged.Any(p =>
                string.Equals(p.Profile, kp.Profile, StringComparison.OrdinalIgnoreCase) &&
                (string.Equals(p.Tool, kp.Tool, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(p.Role, kp.Role, StringComparison.OrdinalIgnoreCase)));
            if (!alreadyCovered)
            {
                merged.Add(kp);
            }
        }

        return merged;
    }
}

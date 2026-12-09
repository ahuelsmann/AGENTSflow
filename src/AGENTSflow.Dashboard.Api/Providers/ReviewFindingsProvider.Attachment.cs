using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class ReviewFindingsProvider
{
    public static PipelineResponse AttachToPipeline(
        PipelineResponse pipeline,
        ReviewFindingsSnapshot? snapshot,
        IReadOnlyCollection<string>? selectedWorkspaceIds = null)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        if (snapshot is null)
        {
            return pipeline;
        }

        var scopedIssues = FilterIssuesByWorkspace(snapshot.Issues, selectedWorkspaceIds);
        var lookupByRepoIssue = new Dictionary<(string Repo, int IssueNumber), IssueReviewFindingsSummary>();
        var lookupByWsIssue = new Dictionary<(string WorkspaceId, int IssueNumber), IssueReviewFindingsSummary>();

        foreach (var summary in snapshot.Issues)
        {
            lookupByRepoIssue[(summary.Repo.ToLowerInvariant(), summary.IssueNumber)] = summary;
            if (!string.IsNullOrWhiteSpace(summary.WorkspaceId))
            {
                lookupByWsIssue[(WorkspaceIdAliases.Normalize(summary.WorkspaceId), summary.IssueNumber)] = summary;
            }
        }

        var updatedActiveIssues = pipeline.ActiveIssues.Count == 0
            ? pipeline.ActiveIssues
            : pipeline.ActiveIssues.Select(issue =>
            {
                IssueReviewFindingsSummary? matched = null;
                if (!string.IsNullOrWhiteSpace(issue.WorkspaceId))
                {
                    lookupByWsIssue.TryGetValue((WorkspaceIdAliases.Normalize(issue.WorkspaceId), issue.Number), out matched);
                }

                if (matched is null &&
                    string.IsNullOrWhiteSpace(issue.WorkspaceId) &&
                    !string.IsNullOrWhiteSpace(pipeline.Repository) &&
                    pipeline.Repository.Contains('/', StringComparison.Ordinal))
                {
                    lookupByRepoIssue.TryGetValue((pipeline.Repository.Trim().ToLowerInvariant(), issue.Number), out matched);
                }

                if (matched is null)
                {
                    return issue;
                }

                var enriched = matched with
                {
                    IssueTitle = string.IsNullOrWhiteSpace(matched.IssueTitle) ? issue.Title : matched.IssueTitle
                };
                return issue with { ReviewFindings = enriched };
            }).ToList();

        var activeTitleMap = updatedActiveIssues
            .Where(static i => !string.IsNullOrWhiteSpace(i.WorkspaceId))
            .GroupBy(static i => (WorkspaceIdAliases.Normalize(i.WorkspaceId!), i.Number))
            .ToDictionary(static g => g.Key, static g => g.First().Title);

        var enrichedScopedIssues = scopedIssues.Select(summary =>
        {
            if (string.IsNullOrWhiteSpace(summary.IssueTitle) &&
                !string.IsNullOrWhiteSpace(summary.WorkspaceId) &&
                activeTitleMap.TryGetValue((WorkspaceIdAliases.Normalize(summary.WorkspaceId), summary.IssueNumber), out var activeTitle))
            {
                return summary with { IssueTitle = activeTitle };
            }

            return summary;
        }).ToList();

        var scopedCatchSummary = BuildMultiModelCatchSummary(enrichedScopedIssues);
        return pipeline with
        {
            ActiveIssues = updatedActiveIssues,
            ReviewFindingsSummary = scopedCatchSummary,
            ReviewedIssues = enrichedScopedIssues
        };
    }

    internal static IReadOnlyList<IssueReviewFindingsSummary> FilterIssuesByWorkspace(
        IReadOnlyList<IssueReviewFindingsSummary> issues,
        IReadOnlyCollection<string>? selectedWorkspaceIds)
    {
        if (selectedWorkspaceIds is null || selectedWorkspaceIds.Count == 0)
        {
            return issues;
        }

        var allowed = selectedWorkspaceIds
            .Where(static id => !string.IsNullOrWhiteSpace(id))
            .Select(WorkspaceIdAliases.Normalize)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (allowed.Count == 0)
        {
            return issues;
        }

        return issues
            .Where(i => !string.IsNullOrWhiteSpace(i.WorkspaceId) && allowed.Contains(WorkspaceIdAliases.Normalize(i.WorkspaceId)))
            .ToList();
    }
}

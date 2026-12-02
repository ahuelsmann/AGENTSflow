using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Queries open and recently merged pull requests, GitHub Project Kanban items, issues, and workflow runs
/// strictly read-only via <c>gh</c> CLI, retaining a last-known cache fallback if GitHub is temporarily unreachable.
/// </summary>
public sealed partial class PipelineProvider
{
    private readonly ICommandRunner _commandRunner;
    private readonly object _fallbackLock = new();
    private readonly Dictionary<string, PipelineResponse> _lastSuccessfulResponses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WorkflowRunsCacheEntry> _lastSuccessfulWorkflowRuns = new(StringComparer.OrdinalIgnoreCase);

    public PipelineProvider(ICommandRunner commandRunner)
    {
        _commandRunner = commandRunner;
    }

    public async Task<PipelineResponse> GetPipelineAsync(DashboardOptions options, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;

        var openPrTask = _commandRunner.RunAsync(
            "gh",
            [
                "pr", "list",
                "--repo", options.GitHubRepository,
                "--state", "open",
                "--json", "number,title,url,headRefName,isDraft,mergeStateStatus,mergeable,reviewDecision,autoMergeRequest,updatedAt,body,statusCheckRollup,comments,closingIssuesReferences,projectItems"
            ],
            workingDirectory: null,
            timeout: TimeSpan.FromSeconds(12),
            cancellationToken);

        var mergedPrTask = _commandRunner.RunAsync(
            "gh",
            [
                "pr", "list",
                "--repo", options.GitHubRepository,
                "--state", "merged",
                "--limit", "5",
                "--json", "number,title,url,headRefName,mergedAt,updatedAt,body,comments,closingIssuesReferences"
            ],
            workingDirectory: null,
            timeout: TimeSpan.FromSeconds(12),
            cancellationToken);

        var projectTask = TryLoadActiveKanbanBoardAsync(options, cancellationToken);
        var issuesTask = TryLoadIssuesAsync(options, cancellationToken);
        var workflowRunsTask = TryLoadWorkflowRunsAsync(options, cancellationToken);

        await Task.WhenAll(openPrTask, mergedPrTask, projectTask, issuesTask, workflowRunsTask).ConfigureAwait(false);

        var openResult = openPrTask.Result;
        var pullRequestsDisabled = await IsPullRequestsDisabledAsync(
            openResult,
            options.GitHubRepository,
            cancellationToken).ConfigureAwait(false);
        if (!openResult.Succeeded && !pullRequestsDisabled)
        {
            return BuildUnavailableOrCached(options, now, openResult, workflowRunsTask.Result);
        }

        var (projectAvailable, projectNotice, projectStatuses, kanbanItems) = projectTask.Result;
        var issuesByNumber = issuesTask.Result;

        try
        {
            var mergedResult = mergedPrTask.Result;
            var openJson = openResult.Succeeded ? openResult.StdOut : "[]";
            var mergedJson = mergedResult.Succeeded ? mergedResult.StdOut : null;
            var knownPrNumbers = CollectPrNumbers(openJson, mergedJson);

            var openPullRequests = openResult.Succeeded
                ? ParsePullRequests(
                    openResult.StdOut,
                    isMergedList: false,
                    options.GitHubRepository,
                    projectStatuses,
                    issuesByNumber,
                    knownPrNumbers)
                : [];

            var recentlyMerged = mergedResult.Succeeded
                ? ParseMergedSafe(mergedResult.StdOut, options.GitHubRepository, issuesByNumber, knownPrNumbers)
                : [];

            var activeIssues = BuildActiveIssues(
                kanbanItems,
                projectAvailable,
                openPullRequests,
                recentlyMerged,
                now);

            var projectBoardUrl = options.GitHubProjectNumber > 0 &&
                                  !string.IsNullOrWhiteSpace(options.GitHubProjectOwner)
                ? $"https://github.com/users/{options.GitHubProjectOwner}/projects/{options.GitHubProjectNumber}"
                : null;

            var sourceNotice = pullRequestsDisabled
                ? "Pull requests are disabled on this repository; showing issues and project board only."
                : null;

            var cacheKey = BuildCacheKey(options);
            var workflowState = ResolveWorkflowRunsState(cacheKey, now, workflowRunsTask.Result);
            var response = new PipelineResponse(
                GeneratedAtUtc: now,
                Repository: options.GitHubRepository,
                PullRequests: openPullRequests,
                RecentlyMerged: recentlyMerged,
                ActiveIssues: activeIssues,
                ProjectBoardAvailable: projectAvailable,
                ProjectBoardNotice: projectNotice,
                ProjectBoardUrl: projectBoardUrl,
                Source: new SourceHealth("ok", now, sourceNotice),
                WorkflowRuns: workflowState.Runs,
                WorkflowRunsSource: workflowState.Source);

            lock (_fallbackLock)
            {
                _lastSuccessfulResponses[cacheKey] = response;
            }

            return response;
        }
        catch (JsonException ex)
        {
            return BuildUnavailableOrCached(
                options,
                now,
                new CommandResult(-1, string.Empty, ex.Message),
                workflowRunsTask.Result);
        }
    }

    private async Task<bool> IsPullRequestsDisabledAsync(
        CommandResult result,
        string repository,
        CancellationToken cancellationToken)
    {
        var (definitelyDisabled, needs404Confirmation) = ClassifyPullRequestsError(result);
        if (definitelyDisabled)
        {
            return true;
        }

        if (!needs404Confirmation || string.IsNullOrWhiteSpace(repository))
        {
            return false;
        }

        var metadataResult = await _commandRunner.RunAsync(
            "gh",
            ["api", $"repos/{repository.Trim()}", "--jq", ".has_pull_requests"],
            workingDirectory: null,
            timeout: TimeSpan.FromSeconds(8),
            cancellationToken).ConfigureAwait(false);

        return metadataResult.Succeeded &&
               string.Equals(metadataResult.StdOut.Trim(), "false", StringComparison.OrdinalIgnoreCase);
    }

    internal static (bool DefinitelyDisabled, bool Needs404Confirmation) ClassifyPullRequestsError(CommandResult result)
    {
        if (result.Succeeded || result.NotFound || result.TimedOut || string.IsNullOrWhiteSpace(result.StdErr))
        {
            return (false, false);
        }

        var err = result.StdErr;
        if (err.Contains("Pull requests are disabled", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("Pull requests have been disabled", StringComparison.OrdinalIgnoreCase) ||
            err.Contains("disabled pull requests", StringComparison.OrdinalIgnoreCase))
        {
            return (true, false);
        }

        var mentionsPullsEndpoint = err.Contains("/pulls", StringComparison.OrdinalIgnoreCase);
        if (err.Contains("HTTP 410", StringComparison.OrdinalIgnoreCase) ||
            (mentionsPullsEndpoint && err.Contains("410", StringComparison.Ordinal)))
        {
            return (true, false);
        }

        var has404 = err.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase) ||
                     (mentionsPullsEndpoint && err.Contains("404", StringComparison.Ordinal));
        return (false, has404);
    }

    private (IReadOnlyList<WorkflowRunInfo>? Runs, SourceHealth? Source) ResolveWorkflowRunsState(
        string cacheKey,
        DateTimeOffset now,
        WorkflowRunLoadResult workflowFetch)
    {
        lock (_fallbackLock)
        {
            if (workflowFetch.Succeeded)
            {
                _lastSuccessfulWorkflowRuns[cacheKey] = new WorkflowRunsCacheEntry(workflowFetch.Runs, now);
                return (workflowFetch.Runs, new SourceHealth("ok", now));
            }

            if (_lastSuccessfulWorkflowRuns.TryGetValue(cacheKey, out var cachedRuns))
            {
                return (
                    cachedRuns.Runs,
                    new SourceHealth(
                        "degraded",
                        cachedRuns.UpdatedAtUtc,
                        "GitHub Actions query failed — showing cached workflow runs.",
                        FromCache: true));
            }

            return (null, null);
        }
    }

    private PipelineResponse BuildUnavailableOrCached(
        DashboardOptions options,
        DateTimeOffset now,
        CommandResult failedResult,
        WorkflowRunLoadResult workflowFetch)
    {
        var cacheKey = BuildCacheKey(options);
        var workflowState = ResolveWorkflowRunsState(cacheKey, now, workflowFetch);

        PipelineResponse? cached;
        lock (_fallbackLock)
        {
            _lastSuccessfulResponses.TryGetValue(cacheKey, out cached);
        }

        var reason = failedResult.NotFound
            ? "GitHub CLI (gh) is not installed."
            : failedResult.TimedOut
                ? "GitHub query timed out."
                : "GitHub is unreachable.";

        if (cached is not null)
        {
            return cached with
            {
                GeneratedAtUtc = now,
                WorkflowRuns = workflowState.Runs,
                WorkflowRunsSource = workflowState.Source,
                Source = new SourceHealth(
                    "degraded",
                    cached.Source.UpdatedAtUtc,
                    $"{reason} Showing last cached snapshot.",
                    FromCache: true)
            };
        }

        return new PipelineResponse(
            GeneratedAtUtc: now,
            Repository: options.GitHubRepository,
            PullRequests: [],
            RecentlyMerged: [],
            ActiveIssues: [],
            ProjectBoardAvailable: false,
            ProjectBoardNotice: null,
            ProjectBoardUrl: null,
            Source: new SourceHealth("unavailable", now, reason),
            WorkflowRuns: workflowState.Runs,
            WorkflowRunsSource: workflowState.Source);
    }

    private sealed record WorkflowRunsCacheEntry(IReadOnlyList<WorkflowRunInfo> Runs, DateTimeOffset UpdatedAtUtc);

    internal static string BuildCacheKey(DashboardOptions options)
    {
        var validatedRepos = options.ResolveMonitoredRepositories()
            .Where(IsValidGitHubRepositorySlug);
        var monitoredRepos = string.Join(";", validatedRepos);
        return $"{options.GitHubRepository?.Trim()}|{options.GitHubProjectOwner?.Trim()}|{options.GitHubProjectNumber}|{monitoredRepos}";
    }
}

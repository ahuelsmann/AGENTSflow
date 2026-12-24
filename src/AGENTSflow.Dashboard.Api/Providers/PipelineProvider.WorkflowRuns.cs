using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class PipelineProvider
{
    private readonly record struct WorkflowRunLoadResult(bool Succeeded, IReadOnlyList<WorkflowRunInfo> Runs);
    private readonly record struct RepoWorkflowRunLoadResult(bool Succeeded, List<WorkflowRunInfo> Runs);

    private async Task<Dictionary<int, LinkedIssueInfo>> TryLoadIssuesAsync(
        DashboardOptions options,
        CancellationToken cancellationToken)
    {
        var issues = new Dictionary<int, LinkedIssueInfo>();
        if (string.IsNullOrWhiteSpace(options.GitHubRepository))
        {
            return issues;
        }

        var issueResult = await _commandRunner.RunAsync(
            "gh",
            [
                "issue", "list",
                "--repo", options.GitHubRepository,
                "--state", "all",
                "--limit", "100",
                "--json", "number,title,url,state"
            ],
            workingDirectory: null,
            timeout: TimeSpan.FromSeconds(8),
            cancellationToken).ConfigureAwait(false);

        if (!issueResult.Succeeded || string.IsNullOrWhiteSpace(issueResult.StdOut))
        {
            return issues;
        }

        try
        {
            using var doc = JsonDocument.Parse(issueResult.StdOut);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return issues;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("number", out var numberProp) ||
                    !numberProp.TryGetInt32(out var issueNumber))
                {
                    continue;
                }

                var title = GetString(item, "title");
                var url = GetString(item, "url") ?? $"https://github.com/{options.GitHubRepository}/issues/{issueNumber}";
                var state = GetString(item, "state");

                issues[issueNumber] = new LinkedIssueInfo(
                    Number: issueNumber,
                    Title: string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
                    Url: url,
                    State: string.IsNullOrWhiteSpace(state) ? null : state.Trim().ToUpperInvariant());
            }
        }
        catch (JsonException)
        {
            // Keep graceful empty map on malformed CLI output.
        }

        return issues;
    }

    private async Task<WorkflowRunLoadResult> TryLoadWorkflowRunsAsync(
        DashboardOptions options,
        CancellationToken cancellationToken)
    {
        var repos = options.ResolveMonitoredRepositories();
        if (repos.Count == 0)
        {
            return new WorkflowRunLoadResult(false, []);
        }

        var tasks = repos.Select(repo => TryLoadRepoWorkflowRunsAsync(repo, cancellationToken)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var anySucceeded = results.Any(static r => r.Succeeded);

        var runs = results
            .SelectMany(static list => list.Runs)
            .OrderByDescending(static run => IsActiveWorkflowStatus(run.Status))
            .ThenByDescending(static run => run.UpdatedAtUtc)
            .Take(12)
            .ToList();
        return new WorkflowRunLoadResult(anySucceeded, runs);
    }

    private async Task<RepoWorkflowRunLoadResult> TryLoadRepoWorkflowRunsAsync(
        string repository,
        CancellationToken cancellationToken)
    {
        if (!IsValidGitHubRepositorySlug(repository))
        {
            return new RepoWorkflowRunLoadResult(false, []);
        }

        try
        {
            var result = await _commandRunner.RunAsync(
                "gh",
                [
                    "run", "list",
                    "--repo", repository,
                    "--limit", "5",
                    "--json", "databaseId,workflowDatabaseId,workflowName,displayTitle,headBranch,status,conclusion,url,createdAt,updatedAt"
                ],
                workingDirectory: null,
                timeout: TimeSpan.FromSeconds(10),
                cancellationToken).ConfigureAwait(false);

            if (!result.Succeeded || string.IsNullOrWhiteSpace(result.StdOut))
            {
                return new RepoWorkflowRunLoadResult(false, []);
            }

            return new RepoWorkflowRunLoadResult(true, ParseWorkflowRuns(result.StdOut, repository));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new RepoWorkflowRunLoadResult(false, []);
        }
    }

    internal static List<WorkflowRunInfo> ParseWorkflowRuns(string json, string repository)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var runs = new List<WorkflowRunInfo>();
        foreach (var el in doc.RootElement.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = el.TryGetProperty("databaseId", out var idProp) && idProp.TryGetInt64(out var parsedId)
                ? parsedId
                : 0L;
            long? workflowId = el.TryGetProperty("workflowDatabaseId", out var workflowIdProp) &&
                               workflowIdProp.ValueKind == JsonValueKind.Number &&
                               workflowIdProp.TryGetInt64(out var parsedWorkflowId) &&
                               parsedWorkflowId > 0
                ? parsedWorkflowId
                : null;
            var workflowName = GetString(el, "workflowName") ?? "CI";
            var displayTitle = GetString(el, "displayTitle") ?? workflowName;
            var headBranch = GetString(el, "headBranch") ?? string.Empty;
            var status = GetString(el, "status") ?? "unknown";
            var conclusion = GetString(el, "conclusion");
            var url = GetString(el, "url") ?? string.Empty;
            var createdAt = ParseDateTimeOffset(el, "createdAt") ?? DateTimeOffset.UtcNow;
            var updatedAt = ParseDateTimeOffset(el, "updatedAt") ?? createdAt;

            runs.Add(new WorkflowRunInfo(
                DatabaseId: id,
                Repository: repository,
                WorkflowName: workflowName,
                DisplayTitle: displayTitle,
                HeadBranch: headBranch,
                Status: status,
                Conclusion: conclusion,
                Url: url,
                CreatedAtUtc: createdAt,
                UpdatedAtUtc: updatedAt,
                WorkflowId: workflowId));
        }

        return runs;
    }

    internal static bool IsActiveWorkflowStatus(string? status) =>
        status is not null &&
        (string.Equals(status, "in_progress", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(status, "queued", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(status, "waiting", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(status, "requested", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(status, "pending", StringComparison.OrdinalIgnoreCase));

    internal static bool IsValidGitHubRepositorySlug(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            return false;
        }

        var trimmed = repository.Trim();
        var slashIndex = trimmed.IndexOf('/', StringComparison.Ordinal);
        if (slashIndex <= 0 || slashIndex != trimmed.LastIndexOf('/') || slashIndex == trimmed.Length - 1)
        {
            return false;
        }

        var repo = trimmed[(slashIndex + 1)..];
        if (repo is "." or ".." || trimmed.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return GitHubRepoSlugRegex().IsMatch(trimmed);
    }

    [GeneratedRegex(@"^[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?/[A-Za-z0-9._-]+$")]
    private static partial Regex GitHubRepoSlugRegex();
}

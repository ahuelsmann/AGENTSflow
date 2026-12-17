using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed record ReviewFindingsSnapshot(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<IssueReviewFindingsSummary> Issues,
    MultiModelCatchSummary Summary,
    SourceHealth Source);

/// <summary>
/// Aggregates real, zero-trust cross-family review findings per <c>(Repo, IssueNumber)</c> from:
/// SwarmBus review messages/claims, structured review ledgers &amp; read-only review session verdicts,
/// and git commit trailers/history. Never invents or fabricates mock findings.
/// </summary>
public sealed partial class ReviewFindingsProvider
{
    public const int MaxFindingsPerIssue = 20;
    public const int MaxIssuesPerWorkspace = 20;
    public const int MaxFindingsPerWorkspace = 100;
    public const int MaxTotalIssues = 60;
    public const int MaxTotalFindings = 300;

    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SessionLookbackWindow = TimeSpan.FromDays(14);

    private readonly ICommandRunner _commandRunner;
    private readonly TimeProvider _timeProvider;

    public ReviewFindingsProvider(ICommandRunner commandRunner, TimeProvider? timeProvider = null)
    {
        _commandRunner = commandRunner ?? throw new ArgumentNullException(nameof(commandRunner));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    internal sealed record ParsedFindingCandidate(
        string Repo,
        string WorkspaceId,
        int IssueNumber,
        string ModelFamily,
        string Role,
        string Severity,
        string Category,
        string Summary,
        string Status,
        int Round,
        DateTimeOffset TimestampUtc,
        string Source,
        string? IssueTitle = null);

    internal sealed record ReviewPassMarker(
        string Repo,
        int IssueNumber,
        string ModelFamily,
        DateTimeOffset TimestampUtc,
        int Round);

    internal sealed record ClosedIssueInfo(
        string Repo,
        int IssueNumber,
        string? Title,
        DateTimeOffset ClosedAtUtc);

    public async Task<ReviewFindingsSnapshot> GetFindingsAsync(
        DashboardOptions options,
        ResolvedDashboardPaths paths,
        SwarmBusResponse? swarmBus,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(paths);
        cancellationToken.ThrowIfCancellationRequested();

        var now = _timeProvider.GetUtcNow();
        var workspaces = MultiWorkspaceProvider.ResolveWorkspaces(options, paths);
        var notices = new List<string>();

        var busTask = SafeRunSourceAsync(
            () => ReadSwarmBusFindingsAsync(paths, swarmBus, workspaces, notices, cancellationToken),
            ([], []),
            "SwarmBus findings source degraded",
            notices,
            cancellationToken);
        var gitTask = SafeRunSourceAsync(
            () => ReadGitLogMetadataAsync(workspaces, notices, cancellationToken),
            ([], []),
            "Git log metadata source degraded",
            notices,
            cancellationToken);
        var ledgerTask = SafeRunSourceAsync(
            () => ReadLedgerAndSessionFindingsAsync(paths, workspaces, now, notices, cancellationToken),
            ([], []),
            "Review ledger source degraded",
            notices,
            cancellationToken);

        await Task.WhenAll(busTask, gitTask, ledgerTask).ConfigureAwait(false);

        var (busFindings, busPasses) = busTask.Result;
        var (gitFindings, closedIssues) = gitTask.Result;
        var (ledgerFindings, ledgerPasses) = ledgerTask.Result;

        var allFindings = new List<ParsedFindingCandidate>(busFindings.Count + gitFindings.Count + ledgerFindings.Count);
        allFindings.AddRange(busFindings);
        allFindings.AddRange(gitFindings);
        allFindings.AddRange(ledgerFindings);

        var allPasses = new List<ReviewPassMarker>(busPasses.Count + ledgerPasses.Count);
        allPasses.AddRange(busPasses);
        allPasses.AddRange(ledgerPasses);

        var issueSummaries = AggregateIssueSummaries(allFindings, allPasses, closedIssues, workspaces);
        var catchSummary = BuildMultiModelCatchSummary(issueSummaries);
        var source = notices.Count > 0
            ? new SourceHealth("degraded", now, string.Join(" · ", notices.Distinct(StringComparer.Ordinal).Take(4)))
            : new SourceHealth("ok", now);

        return new ReviewFindingsSnapshot(now, issueSummaries, catchSummary, source);
    }

    private static void AddNoticeThreadSafe(List<string> notices, string message)
    {
        lock (notices)
        {
            notices.Add(message);
        }
    }

    private static async Task<T> SafeRunSourceAsync<T>(
        Func<Task<T>> action,
        T fallback,
        string noticePrefix,
        List<string> notices,
        CancellationToken cancellationToken)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            AddNoticeThreadSafe(notices, $"{noticePrefix}: {ex.Message}");
            return fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or ArgumentException or NotSupportedException or FormatException or OverflowException or System.Text.Json.JsonException)
        {
            AddNoticeThreadSafe(notices, $"{noticePrefix}: {ex.Message}");
            return fallback;
        }
    }

    private static List<IssueReviewFindingsSummary> AggregateIssueSummaries(
        List<ParsedFindingCandidate> candidates,
        List<ReviewPassMarker> passMarkers,
        Dictionary<(string Repo, int IssueNumber), ClosedIssueInfo> closedIssues,
        IReadOnlyList<MultiWorkspaceProvider.ResolvedWorkspace> workspaces)
    {
        var passLookup = passMarkers
            .GroupBy(static p => (p.Repo.ToLowerInvariant(), p.IssueNumber, p.ModelFamily.ToLowerInvariant()))
            .ToDictionary(
                static g => g.Key,
                static g => (LatestUtc: g.Max(static x => x.TimestampUtc), MaxRound: g.Max(static x => x.Round)));

        var deduped = new Dictionary<string, ReviewFindingInfo>(StringComparer.OrdinalIgnoreCase);
        var titleByKey = new Dictionary<(string Repo, int IssueNumber), string>();
        var wsByKey = new Dictionary<(string Repo, int IssueNumber), string>();

        foreach (var kvp in closedIssues)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Value.Title))
            {
                titleByKey[kvp.Key] = kvp.Value.Title!;
            }
        }

        foreach (var candidate in candidates)
        {
            var repoKey = candidate.Repo.ToLowerInvariant();
            var issueKey = (repoKey, candidate.IssueNumber);
            if (!string.IsNullOrWhiteSpace(candidate.IssueTitle) && !titleByKey.ContainsKey(issueKey))
            {
                titleByKey[issueKey] = candidate.IssueTitle!;
            }

            if (!string.IsNullOrWhiteSpace(candidate.WorkspaceId) && !wsByKey.ContainsKey(issueKey))
            {
                wsByKey[issueKey] = candidate.WorkspaceId;
            }

            var hasCandidateTime = candidate.TimestampUtc > DateTimeOffset.MinValue;
            var isClosedIssue = hasCandidateTime &&
                                closedIssues.TryGetValue(issueKey, out var closedInfo) &&
                                closedInfo.ClosedAtUtc >= candidate.TimestampUtc;
            var hasLaterPass = hasCandidateTime &&
                               passLookup.TryGetValue((repoKey, candidate.IssueNumber, candidate.ModelFamily.ToLowerInvariant()), out var passInfo) &&
                               (passInfo.LatestUtc > candidate.TimestampUtc ||
                                (passInfo.MaxRound > candidate.Round && passInfo.LatestUtc >= candidate.TimestampUtc));

            var resolvedStatus = candidate.Status;
            if (!string.Equals(resolvedStatus, "fixed", StringComparison.OrdinalIgnoreCase) &&
                (isClosedIssue || hasLaterPass))
            {
                resolvedStatus = "fixed";
            }

            var findingId = BuildDeterministicId(candidate.Repo, candidate.IssueNumber, candidate.ModelFamily, candidate.Round, candidate.Summary);
            var dedupKey = BuildDedupKey(candidate.Repo, candidate.IssueNumber, candidate.ModelFamily, candidate.Summary);
            var info = new ReviewFindingInfo(
                Id: findingId,
                Repo: candidate.Repo,
                IssueNumber: candidate.IssueNumber,
                ModelFamily: candidate.ModelFamily,
                Role: candidate.Role,
                Severity: candidate.Severity,
                Category: candidate.Category,
                Summary: candidate.Summary,
                Status: resolvedStatus,
                Round: candidate.Round,
                TimestampUtc: candidate.TimestampUtc,
                Source: candidate.Source);

            if (!deduped.TryGetValue(dedupKey, out var existing) || ShouldReplaceFinding(existing, info))
            {
                deduped[dedupKey] = info;
            }
        }

        var repoToWorkspace = workspaces
            .Where(static w => !string.IsNullOrWhiteSpace(w.GitHubRepository))
            .GroupBy(static w => w.GitHubRepository.ToLowerInvariant())
            .ToDictionary(static g => g.Key, static g => g.First().WorkspaceId);

        var allIssues = deduped.Values
            .GroupBy(static f => (Repo: f.Repo.ToLowerInvariant(), f.IssueNumber))
            .Select(g =>
            {
                var orderedFindings = g
                    .OrderBy(static f => SeverityRank(f.Severity))
                    .ThenBy(static f => string.Equals(f.Status, "open", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenByDescending(static f => f.Round)
                    .ThenByDescending(static f => f.TimestampUtc)
                    .Take(MaxFindingsPerIssue)
                    .ToList();

                var canonicalRepo = orderedFindings[0].Repo;
                var wsId = wsByKey.GetValueOrDefault(g.Key) ?? repoToWorkspace.GetValueOrDefault(g.Key.Repo);
                var title = titleByKey.GetValueOrDefault(g.Key);
                var models = OrderModels(orderedFindings.Select(static f => f.ModelFamily));

                return new IssueReviewFindingsSummary(
                    Repo: canonicalRepo,
                    IssueNumber: g.Key.IssueNumber,
                    IssueTitle: title,
                    WorkspaceId: wsId,
                    TotalCount: orderedFindings.Count,
                    HighCount: orderedFindings.Count(static f => f.Severity == "high"),
                    MediumCount: orderedFindings.Count(static f => f.Severity == "medium"),
                    LowCount: orderedFindings.Count(static f => f.Severity == "low"),
                    NitCount: orderedFindings.Count(static f => f.Severity == "nit"),
                    FixedCount: orderedFindings.Count(static f => f.Status == "fixed"),
                    OpenCount: orderedFindings.Count(static f => f.Status == "open"),
                    ModelFamilies: models,
                    Findings: orderedFindings);
            })
            .ToList();

        // Interleave workspaces round-robin so three busy projects cannot crowd out a quiet fourth workspace.
        var perWorkspaceQueues = allIssues
            .GroupBy(static s => (s.WorkspaceId ?? string.Empty).ToLowerInvariant())
            .Select(static g => g
                .OrderByDescending(static s => s.Findings.Max(static f => f.TimestampUtc))
                .ThenByDescending(static s => s.HighCount)
                .ThenByDescending(static s => s.TotalCount)
                .Take(MaxIssuesPerWorkspace)
                .ToList())
            .OrderByDescending(static list => list[0].Findings.Max(static f => f.TimestampUtc))
            .ToList();

        var roundRobinSelected = new List<IssueReviewFindingsSummary>(Math.Min(MaxTotalIssues, allIssues.Count));
        var roundIndex = 0;
        while (roundRobinSelected.Count < MaxTotalIssues)
        {
            var addedInRound = false;
            foreach (var queue in perWorkspaceQueues)
            {
                if (roundIndex >= queue.Count)
                {
                    continue;
                }

                roundRobinSelected.Add(queue[roundIndex]);
                addedInRound = true;
                if (roundRobinSelected.Count >= MaxTotalIssues)
                {
                    break;
                }
            }

            if (!addedInRound)
            {
                break;
            }

            roundIndex++;
        }

        return EnforceTotalFindingBudget(roundRobinSelected)
            .OrderByDescending(static s => s.Findings.Max(static f => f.TimestampUtc))
            .ThenByDescending(static s => s.HighCount)
            .ThenByDescending(static s => s.TotalCount)
            .ToList();
    }

    private static List<IssueReviewFindingsSummary> EnforceTotalFindingBudget(List<IssueReviewFindingsSummary> issues)
    {
        var result = new List<IssueReviewFindingsSummary>(issues.Count);
        var perWorkspaceRemaining = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxTotalFindings;
        foreach (var issue in issues)
        {
            if (remaining <= 0)
            {
                break;
            }

            var wsKey = issue.WorkspaceId ?? string.Empty;
            var wsBudget = perWorkspaceRemaining.GetValueOrDefault(wsKey, MaxFindingsPerWorkspace);
            var allowed = Math.Min(remaining, wsBudget);
            if (allowed <= 0)
            {
                continue;
            }

            if (issue.Findings.Count <= allowed)
            {
                result.Add(issue);
                remaining -= issue.Findings.Count;
                perWorkspaceRemaining[wsKey] = wsBudget - issue.Findings.Count;
                continue;
            }

            var sliced = issue.Findings.Take(allowed).ToList();
            result.Add(issue with
            {
                TotalCount = sliced.Count,
                HighCount = sliced.Count(static f => f.Severity == "high"),
                MediumCount = sliced.Count(static f => f.Severity == "medium"),
                LowCount = sliced.Count(static f => f.Severity == "low"),
                NitCount = sliced.Count(static f => f.Severity == "nit"),
                FixedCount = sliced.Count(static f => f.Status == "fixed"),
                OpenCount = sliced.Count(static f => f.Status == "open"),
                ModelFamilies = OrderModels(sliced.Select(static f => f.ModelFamily)),
                Findings = sliced
            });
            remaining -= sliced.Count;
            perWorkspaceRemaining[wsKey] = 0;
        }

        return result;
    }

    private static List<string> OrderModels(IEnumerable<string> models) =>
        models
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static m => ModelDisplayRank(m))
            .ThenBy(static m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();

    internal static MultiModelCatchSummary BuildMultiModelCatchSummary(IReadOnlyList<IssueReviewFindingsSummary> issues)
    {
        var allFindings = issues.SelectMany(static i => i.Findings).ToList();
        var byModel = allFindings
            .GroupBy(static f => f.ModelFamily, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ModelCatchSummary(
                ModelFamily: g.First().ModelFamily,
                TotalFindings: g.Count(),
                HighCount: g.Count(static f => f.Severity == "high"),
                MediumCount: g.Count(static f => f.Severity == "medium"),
                LowCount: g.Count(static f => f.Severity == "low"),
                NitCount: g.Count(static f => f.Severity == "nit"),
                FixedCount: g.Count(static f => f.Status == "fixed"),
                OpenCount: g.Count(static f => f.Status == "open"),
                IssuesReviewed: g.Select(static f => (f.Repo.ToLowerInvariant(), f.IssueNumber)).Distinct().Count()))
            .OrderByDescending(static m => m.TotalFindings)
            .ThenBy(static m => ModelDisplayRank(m.ModelFamily))
            .ToList();

        return new MultiModelCatchSummary(
            TotalFindings: allFindings.Count,
            FixedCount: allFindings.Count(static f => f.Status == "fixed"),
            OpenCount: allFindings.Count(static f => f.Status == "open"),
            ReviewedIssueCount: issues.Count,
            ByModel: byModel);
    }

    private static bool ShouldReplaceFinding(ReviewFindingInfo existing, ReviewFindingInfo candidate)
    {
        if (string.Equals(existing.Status, "open", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(candidate.Status, "fixed", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (candidate.Round > existing.Round)
        {
            return true;
        }

        return candidate.TimestampUtc > existing.TimestampUtc &&
               string.Equals(candidate.Status, existing.Status, StringComparison.OrdinalIgnoreCase);
    }

    private static int SeverityRank(string severity) => severity switch
    {
        "high" => 0,
        "medium" => 1,
        "low" => 2,
        "nit" => 3,
        _ => 4
    };

    private static int ModelDisplayRank(string model)
    {
        if (model.Contains("Sol", StringComparison.OrdinalIgnoreCase)) return 0;
        if (model.Contains("Opus", StringComparison.OrdinalIgnoreCase)) return 1;
        if (model.Contains("Neon", StringComparison.OrdinalIgnoreCase) ||
            model.Contains("Carbon", StringComparison.OrdinalIgnoreCase)) return 2;
        return 3;
    }
}

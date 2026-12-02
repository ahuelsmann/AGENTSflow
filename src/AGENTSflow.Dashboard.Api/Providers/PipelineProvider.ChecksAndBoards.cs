using System.Globalization;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class PipelineProvider
{
    private static (string CiStatus, string SonarStatus) ClassifyChecks(JsonElement prElement)
    {
        if (!prElement.TryGetProperty("statusCheckRollup", out var checks) ||
            checks.ValueKind != JsonValueKind.Array)
        {
            return ("none", "none");
        }

        var ciChecks = new List<string>();
        var sonarChecks = new List<string>();

        foreach (var check in checks.EnumerateArray())
        {
            if (check.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = GetString(check, "name") ?? GetString(check, "context") ?? string.Empty;
            var outcome = ClassifySingleCheck(check);
            if (outcome == "skip")
            {
                continue;
            }

            if (name.Contains("sonar", StringComparison.OrdinalIgnoreCase))
            {
                sonarChecks.Add(outcome);
            }
            else
            {
                ciChecks.Add(outcome);
            }
        }

        return (AggregateOutcome(ciChecks), AggregateOutcome(sonarChecks));
    }

    internal static string? BuildPrStatusKey(string? repository, int number)
    {
        if (number <= 0 || string.IsNullOrWhiteSpace(repository))
        {
            return null;
        }

        var mapped = WorkspaceIdAliases.MapGitHubRepository(repository.Trim()).Trim();
        if (!IsValidGitHubRepositorySlug(mapped))
        {
            return null;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{mapped.ToLowerInvariant()}#{number}");
    }

    internal static string? ReadContentRepository(JsonElement contentEl)
    {
        if (contentEl.TryGetProperty("repository", out var repoEl) &&
            repoEl.ValueKind == JsonValueKind.Object &&
            GetString(repoEl, "nameWithOwner") is { } nameWithOwner &&
            !string.IsNullOrWhiteSpace(nameWithOwner))
        {
            return nameWithOwner.Trim();
        }

        if (GetString(contentEl, "url") is { } url &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 2)
            {
                return segments[0] + "/" + segments[1];
            }
        }

        return null;
    }

    internal static string? ExtractInlineProjectStatus(JsonElement prElement, string? repository)
    {
        if (!prElement.TryGetProperty("projectItems", out var projectItems) ||
            projectItems.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var productBoardTitle = BuildProductKanbanTitle(repository);
        (int Rank, string Title, string Status)? best = null;
        foreach (var item in projectItems.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("status", out var statusEl) ||
                statusEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var statusName = GetString(statusEl, "name");
            if (string.IsNullOrWhiteSpace(statusName))
            {
                continue;
            }

            var projectTitle = GetString(item, "title")?.Trim() ?? string.Empty;
            var candidate = (Rank: RankProjectTitle(projectTitle, productBoardTitle), Title: projectTitle, Status: statusName.Trim());
            if (best is null || IsBetterCandidate(candidate, best.Value))
            {
                best = candidate;
            }
        }

        return best?.Status;
    }

    private static bool IsBetterCandidate((int Rank, string Title, string Status) candidate, (int Rank, string Title, string Status) current)
    {
        if (candidate.Rank != current.Rank)
        {
            return candidate.Rank < current.Rank;
        }

        var titleOrder = string.CompareOrdinal(candidate.Title, current.Title);
        return titleOrder != 0
            ? titleOrder < 0
            : string.CompareOrdinal(candidate.Status, current.Status) < 0;
    }

    private static int RankProjectTitle(string projectTitle, string? productBoardTitle)
    {
        if (productBoardTitle is not null && string.Equals(projectTitle, productBoardTitle, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.Equals(projectTitle, "Kanban", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        return IsKanbanProjectTitle(projectTitle) ? 2 : 3;
    }

    private static string? BuildProductKanbanTitle(string? repository)
    {
        if (string.IsNullOrWhiteSpace(repository))
        {
            return null;
        }

        var mapped = WorkspaceIdAliases.MapGitHubRepository(repository.Trim());
        var slash = mapped.LastIndexOf('/');
        var product = slash >= 0 ? mapped[(slash + 1)..] : mapped;
        return string.IsNullOrWhiteSpace(product) ? null : product + " Kanban";
    }

    internal static bool IsKanbanProjectTitle(string? projectTitle)
    {
        var trimmed = projectTitle?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               (string.Equals(trimmed, "Kanban", StringComparison.OrdinalIgnoreCase) ||
                trimmed.EndsWith(" Kanban", StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlyList<string> ExtractMergeBlockReasons(
        JsonElement prElement,
        bool isDraft,
        string mergeState,
        IReadOnlyList<TaskParticipantInfo> participants)
    {
        var normalizedState = mergeState.ToUpperInvariant();
        if (normalizedState is not ("BLOCKED" or "DIRTY" or "UNSTABLE" or "BEHIND"))
        {
            return [];
        }

        var reasons = new List<string>();
        if (isDraft)
        {
            reasons.Add("Draft PR (not yet marked Ready for review)");
        }

        var mergeable = GetString(prElement, "mergeable") ?? string.Empty;
        if (string.Equals(mergeable, "CONFLICTING", StringComparison.OrdinalIgnoreCase) ||
            normalizedState == "DIRTY")
        {
            reasons.Add("Merge conflict with main — merge main and resolve conflicts");
        }
        else if (normalizedState == "BEHIND")
        {
            reasons.Add("Branch is behind main — merge current main");
        }

        var reviewDecision = GetString(prElement, "reviewDecision") ?? string.Empty;
        if (string.Equals(reviewDecision, "CHANGES_REQUESTED", StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add("Changes requested in GitHub review");
        }
        else if (string.Equals(reviewDecision, "REVIEW_REQUIRED", StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add("Required approving review missing");
        }

        if (participants.Any(static p => string.Equals(p.Status, "Blocked", StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add("Review/Model gate marked BLOCKED (see PR comments)");
        }

        var failingChecks = CollectCheckNames(prElement, "fail");
        if (failingChecks.Count > 0)
        {
            reasons.Add(FormatCheckReason(failingChecks, "Check failing", "checks failing"));
        }

        var runningChecks = CollectCheckNames(prElement, "pending");
        if (runningChecks.Count > 0)
        {
            reasons.Add(FormatCheckReason(runningChecks, "Check running", "checks running"));
        }

        if (normalizedState == "BLOCKED" && reasons.Count == 0)
        {
            reasons.Add("Blocked by GitHub branch protection rule or required check/review");
        }

        return reasons;
    }

    private static List<string> CollectCheckNames(JsonElement prElement, string targetOutcome)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!prElement.TryGetProperty("statusCheckRollup", out var checks) ||
            checks.ValueKind != JsonValueKind.Array)
        {
            return names;
        }

        foreach (var check in checks.EnumerateArray())
        {
            if (check.ValueKind != JsonValueKind.Object ||
                !string.Equals(ClassifySingleCheck(check), targetOutcome, StringComparison.Ordinal))
            {
                continue;
            }

            var name = GetString(check, "name") ?? GetString(check, "context");
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name.Trim()))
            {
                names.Add(name.Trim());
            }
        }

        return names;
    }

    private static string FormatCheckReason(IReadOnlyList<string> checkNames, string singularPrefix, string pluralSuffix) =>
        checkNames.Count switch
        {
            1 => $"{singularPrefix}: {checkNames[0]}",
            2 => $"2 {pluralSuffix}: {checkNames[0]}, {checkNames[1]}",
            _ => $"{checkNames.Count} {pluralSuffix}: {checkNames[0]}, {checkNames[1]} (+{checkNames.Count - 2} more)"
        };

    private static string ClassifySingleCheck(JsonElement check)
    {
        var status = GetString(check, "status");
        var conclusion = GetString(check, "conclusion");
        var state = GetString(check, "state");

        if (!string.IsNullOrEmpty(status) &&
            !string.Equals(status, "COMPLETED", StringComparison.OrdinalIgnoreCase))
        {
            return "pending";
        }

        var normalized = conclusion ?? state ?? string.Empty;
        return normalized.ToUpperInvariant() switch
        {
            "FAILURE" or "TIMED_OUT" or "CANCELLED" or "ACTION_REQUIRED" or "STARTUP_FAILURE" or "ERROR" => "fail",
            "PENDING" or "EXPECTED" or "IN_PROGRESS" or "QUEUED" => "pending",
            "SKIPPED" => "skip",
            "SUCCESS" or "NEUTRAL" => "pass",
            _ => "none"
        };
    }

    private static string AggregateOutcome(List<string> outcomes)
    {
        if (outcomes.Count == 0) return "none";
        if (outcomes.Contains("fail")) return "fail";
        if (outcomes.Contains("pending")) return "pending";
        return outcomes.Contains("pass") ? "pass" : "none";
    }
}

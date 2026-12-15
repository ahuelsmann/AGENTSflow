using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.Scheduler.Core.KanbanSync;

/// <summary>
/// Strictly read-only (<see cref="SqliteOpenMode.ReadOnly"/>) reader aggregating SwarmBus locks, sessions,
/// review claims, messages, and optional recent <c>main</c> git commits into per-issue sync signals.
/// </summary>
public static partial class SwarmBusKanbanSignalReader
{
    public sealed record GitCommitSignal(int IssueNumber, DateTimeOffset CommittedAtUtc, string? Author);

    public static string ComputeSyncSignalFingerprint(
        string? databasePath,
        DateTimeOffset now,
        IReadOnlyList<string>? workspaceIds = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return "no-db";
        }

        try
        {
            using var connection = OpenReadOnly(databasePath);
            var allowedWorkspaces = BuildAllowedWorkspaceSet(workspaceIds);
            var sb = new StringBuilder();
            AppendLocksFingerprint(connection, now, allowedWorkspaces, sb);
            AppendReviewClaimsFingerprint(connection, allowedWorkspaces, sb);
            AppendSessionsFingerprint(connection, now, allowedWorkspaces, sb);
            AppendMessagesFingerprint(connection, allowedWorkspaces, sb);
            AppendReleasedLockMetaFingerprint(connection, allowedWorkspaces, sb);

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(bytes);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            return "error:" + ex.GetType().Name;
        }
    }

    private static HashSet<string>? BuildAllowedWorkspaceSet(IReadOnlyList<string>? workspaceIds)
    {
        if (workspaceIds is null || workspaceIds.Count == 0)
        {
            return null;
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in workspaceIds)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            foreach (var alias in WorkspaceIdAliases.GetAliasGroup(id))
            {
                set.Add(alias);
            }
        }

        return set;
    }

    public static IReadOnlyDictionary<int, SwarmBusIssueSignal> ReadWorkspaceSignals(
        string? databasePath,
        string workspaceId,
        DateTimeOffset now,
        IReadOnlyDictionary<int, int>? prToIssueMap = null,
        IReadOnlySet<int>? boardInProgressWithSwarmLocks = null,
        IReadOnlyList<GitCommitSignal>? recentMainCommits = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return new Dictionary<int, SwarmBusIssueSignal>();
        }

        var acc = new Dictionary<int, SignalAccumulator>();
        var aliases = WorkspaceIdAliases.GetAliasGroup(workspaceId);
        var issuesWithSwarmHistory = new HashSet<int>();

        using (var connection = OpenReadOnly(databasePath))
        {
            var hasLocksTable = TableExists(connection, "locks");
            var sessionsByAgent = ReadSessions(connection, aliases, now, acc);
            ReadActiveLocks(connection, aliases, now, sessionsByAgent, prToIssueMap, acc);
            ReadReviewClaims(connection, aliases, now, prToIssueMap, acc);
            ReadMessages(connection, aliases, now, prToIssueMap, acc);
            ReadReleasedLocksMeta(connection, aliases, now, sessionsByAgent, prToIssueMap, acc);
            if (hasLocksTable && boardInProgressWithSwarmLocks is { Count: > 0 })
            {
                foreach (var issueNumber in boardInProgressWithSwarmLocks)
                {
                    if (HasIssueCoordinationHistory(connection, aliases, issueNumber, now))
                    {
                        issuesWithSwarmHistory.Add(issueNumber);
                    }
                }
            }
        }

        if (recentMainCommits is { Count: > 0 })
        {
            foreach (var commit in recentMainCommits)
            {
                var entry = GetOrCreate(acc, commit.IssueNumber);
                entry.MarkDelivered(commit.CommittedAtUtc, commit.Author);
            }
        }

        if (issuesWithSwarmHistory.Count > 0)
        {
            foreach (var issueNumber in issuesWithSwarmHistory)
            {
                var entry = GetOrCreate(acc, issueNumber);
                if (!entry.HasActiveLock && !entry.HasActiveReviewClaim && !entry.HasDelivery)
                {
                    entry.LocksReleasedWithoutDelivery = true;
                }
            }
        }

        var result = new Dictionary<int, SwarmBusIssueSignal>(acc.Count);
        foreach (var (issueNum, item) in acc)
        {
            result[issueNum] = item.ToSignal(issueNum);
        }

        return result;
    }

    public static int? ParseIssueNumberFromRef(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var branchMatch = BranchIssueRegex().Match(text.Trim());
        if (branchMatch.Success &&
            int.TryParse(branchMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var branchIssue) &&
            branchIssue > 0)
        {
            return branchIssue;
        }

        var issueMatch = ExplicitIssueSegmentRegex().Match(text.Trim());
        if (issueMatch.Success &&
            int.TryParse(issueMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var segIssue) &&
            segIssue > 0)
        {
            return segIssue;
        }

        return null;
    }

    public static IReadOnlyList<int> ParseCommitIssueReferences(string? subject)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return [];
        }

        var numbers = new HashSet<int>();
        foreach (Match m in CommitIssueRefRegex().Matches(subject))
        {
            if (int.TryParse(m.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) &&
                num > 0)
            {
                numbers.Add(num);
            }
        }

        return [.. numbers];
    }

    private static int? ResolveIssueFromLock(
        string? agent,
        string? pathPattern,
        int? prOrIssue,
        IReadOnlyDictionary<string, (int? IssueNumber, bool IsActive)> sessionsByAgent,
        IReadOnlyDictionary<int, int>? prToIssueMap)
    {
        var fromAgent = ParseIssueNumberFromRef(agent);
        if (fromAgent is > 0)
        {
            return fromAgent;
        }

        var fromPath = ParseIssueNumberFromRef(pathPattern);
        if (fromPath is > 0)
        {
            return fromPath;
        }

        if (prOrIssue is > 0)
        {
            return MapPrOrIssueNumber(prOrIssue.Value, prToIssueMap);
        }

        if (!string.IsNullOrWhiteSpace(agent) &&
            sessionsByAgent.TryGetValue(agent, out var sessionInfo) &&
            sessionInfo.IssueNumber is > 0)
        {
            return sessionInfo.IssueNumber;
        }

        return null;
    }

    private static int MapPrOrIssueNumber(int prOrIssue, IReadOnlyDictionary<int, int>? prToIssueMap) =>
        prToIssueMap is not null && prToIssueMap.TryGetValue(prOrIssue, out var mappedIssue) && mappedIssue > 0
            ? mappedIssue
            : prOrIssue;

    private static SignalAccumulator GetOrCreate(Dictionary<int, SignalAccumulator> acc, int issueNumber)
    {
        if (!acc.TryGetValue(issueNumber, out var entry))
        {
            entry = new SignalAccumulator();
            acc[issueNumber] = entry;
        }

        return entry;
    }

    private static DateTimeOffset? MaxUtc(DateTimeOffset? current, DateTimeOffset? candidate)
    {
        if (!candidate.HasValue) return current;
        if (!current.HasValue) return candidate;
        return candidate.Value > current.Value ? candidate : current;
    }

    private sealed class SignalAccumulator
    {
        public bool HasActiveLock { get; set; }
        public string? ActiveWriter { get; set; }
        public SortedSet<string> LockedAreas { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool HasActiveReviewClaimTable { get; set; }
        public bool HasReviewMessage { get; set; }
        public DateTimeOffset? LatestReviewMessageAtUtc { get; set; }
        public string? ActiveReviewInfo { get; set; }
        public bool HasDelivery { get; private set; }
        public DateTimeOffset? DeliveredAtUtc { get; private set; }
        public string? DeliveryWriter { get; private set; }
        public bool SawPausedOrIdleSession { get; set; }
        public bool SawPauseMessage { get; set; }
        public bool LocksReleasedWithoutDelivery { get; set; }
        public DateTimeOffset? LatestActiveAtUtc { get; set; }
        public DateTimeOffset? LatestWorkActivityAtUtc { get; set; }
        public DateTimeOffset? LatestExplicitPauseAtUtc { get; set; }
        public DateTimeOffset? LatestPauseOrIdleAtUtc { get; set; }

        public bool HasActiveReviewClaim =>
            HasActiveReviewClaimTable ||
            (HasReviewMessage &&
             !(LatestExplicitPauseAtUtc.HasValue && LatestReviewMessageAtUtc.HasValue && LatestExplicitPauseAtUtc.Value > LatestReviewMessageAtUtc.Value));

        public void MarkDelivered(DateTimeOffset? atUtc, string? writer)
        {
            HasDelivery = true;
            if (!DeliveredAtUtc.HasValue || (atUtc.HasValue && atUtc.Value >= DeliveredAtUtc.Value))
            {
                DeliveredAtUtc = atUtc ?? DeliveredAtUtc;
                if (!string.IsNullOrWhiteSpace(writer))
                {
                    DeliveryWriter = writer.Trim();
                }
            }
        }

        public SwarmBusIssueSignal ToSignal(int issueNumber)
        {
            var effectiveReview = HasActiveReviewClaim;
            var supersededByNewerPause = LatestExplicitPauseAtUtc.HasValue &&
                                         DeliveredAtUtc.HasValue &&
                                         LatestExplicitPauseAtUtc.Value > DeliveredAtUtc.Value;
            var supersededByNewerWork = LatestActiveAtUtc.HasValue &&
                                        DeliveredAtUtc.HasValue &&
                                        LatestActiveAtUtc.Value > DeliveredAtUtc.Value;
            var effectiveDelivery = HasDelivery && !supersededByNewerPause && !supersededByNewerWork;
            var latestWorkOrStart = MaxUtc(LatestActiveAtUtc, LatestWorkActivityAtUtc);
            var releaseOverriddenByNewerWork = latestWorkOrStart.HasValue &&
                                               LatestPauseOrIdleAtUtc.HasValue &&
                                               latestWorkOrStart.Value > LatestPauseOrIdleAtUtc.Value;
            var pausedWithoutDelivery =
                !HasActiveLock &&
                !effectiveReview &&
                !effectiveDelivery &&
                !releaseOverriddenByNewerWork &&
                (LocksReleasedWithoutDelivery || SawPausedOrIdleSession || SawPauseMessage);

            return new SwarmBusIssueSignal(
                IssueNumber: issueNumber,
                HasActiveLock: HasActiveLock,
                ActiveWriter: ActiveWriter,
                LockedAreas: [.. LockedAreas],
                HasActiveReviewClaim: effectiveReview,
                ActiveReviewInfo: ActiveReviewInfo,
                IsDelivered: effectiveDelivery && !HasActiveLock,
                LocksReleasedWithoutDelivery: pausedWithoutDelivery,
                DeliveredAtUtc: effectiveDelivery ? DeliveredAtUtc : null,
                DeliveryWriter: effectiveDelivery ? DeliveryWriter : null,
                ActiveStartedAtUtc: LatestActiveAtUtc);
        }
    }

    [GeneratedRegex(@"(?:^|[\\/])(?<num>\d{1,6})(?:[-_]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BranchIssueRegex();

    [GeneratedRegex(@"(?:^|[-_/\\])issue[-_](?<num>\d{1,6})(?:[-_/\\]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitIssueSegmentRegex();

    [GeneratedRegex(@"\b(?:Closes|Fixes|Resolves|Delivered)\s*:?\s*#(?<num>\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommitIssueRefRegex();
}

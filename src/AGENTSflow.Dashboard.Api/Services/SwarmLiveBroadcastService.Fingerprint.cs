using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class SwarmLiveBroadcastService
{
    internal static string BuildSnapshotChangeKey(DashboardSnapshot snapshot)
    {
        var workflowKey = snapshot.Pipeline.WorkflowRuns is { Count: > 0 } runs
            ? string.Join(",", runs.Select(static r => $"{r.Repository}:{r.DatabaseId}:{r.Status}:{r.Conclusion ?? string.Empty}"))
            : string.Empty;

        var prKey = snapshot.Pipeline.PullRequests is { Count: > 0 } prs
            ? string.Join(",", prs.Select(static p => $"{p.WorkspaceId ?? string.Empty}#{p.Number}:{p.State}:{p.MergeState}:{p.CiStatus}:{p.SonarStatus}"))
            : string.Empty;

        var monitorKey = snapshot.Monitors.Monitors is { Count: > 0 } monitors
            ? string.Join(",", monitors.Select(static m =>
            {
                var subSummary = m.ActiveSubAgentsByModel is { Count: > 0 }
                    ? string.Join("+", m.ActiveSubAgentsByModel
                        .OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(static kv => $"{kv.Key}={kv.Value}"))
                    : string.Empty;
                var subIds = m.ActiveSubAgents is { Count: > 0 }
                    ? string.Join("+", m.ActiveSubAgents.Select(static s =>
                        $"{s.ConversationId}:{s.ShortId}:{s.Model}:{s.Profile}:{s.Role}:{s.Status}:{s.WorkspaceId ?? string.Empty}:{s.IssueNumber}:{s.EvidenceSource}"))
                    : string.Empty;
                return $"{m.Id}:{m.State}:{m.Model}:{m.LastActivityUtc?.UtcTicks ?? 0}:{m.ActiveSessionCount}:{m.ActiveSubAgentCount}:[{subSummary}]:[{subIds}]";
            }))
            : string.Empty;

        var issueStateKey = snapshot.Pipeline.ActiveIssues is { Count: > 0 } activeIssues
            ? string.Join(",", activeIssues.Select(static i => $"{i.WorkspaceId ?? string.Empty}#{i.Number}:{i.KanbanStatus}:{i.GitHubState}:{i.Title}:{i.Priority ?? string.Empty}:{i.Writer ?? string.Empty}:{i.RiskClass ?? string.Empty}"))
            : string.Empty;

        var issueSubAgentKey = snapshot.Pipeline.ActiveIssues is { Count: > 0 } issuesWithSubs
            ? string.Join(",", issuesWithSubs
                .Where(static i => i.ActiveSubAgents is { Count: > 0 })
                .Select(static i => $"{i.WorkspaceId ?? string.Empty}#{i.Number}=[{string.Join("+", i.ActiveSubAgents!.Select(static s => $"{s.ConversationId}:{s.ShortId}:{s.Model}:{s.Profile}:{s.Role}:{s.Status}:{s.WorkspaceId ?? string.Empty}:{s.IssueNumber}:{s.EvidenceSource}"))}]"))
            : string.Empty;

        var reviewKey = BuildReviewFindingsFingerprint(snapshot.Pipeline);

        var kanbanDriftKey = snapshot.Hygiene.KanbanDrift is { Count: > 0 } driftItems
            ? string.Join(",", driftItems.Select(static d => $"{d.WorkspaceId}#{d.IssueNumber}:{d.BranchName}:{d.CurrentKanbanStatus ?? "missing"}"))
            : string.Empty;

        var buildFreshnessKey = snapshot.BuildFreshness is { } bf
            ? $"{bf.Status}:{bf.BuildCommitShort ?? string.Empty}:{bf.MainCommitShort ?? string.Empty}:{bf.CommitsBehind?.ToString(CultureInfo.InvariantCulture) ?? string.Empty}"
            : string.Empty;

        var stuckHandoffKey = snapshot.SwarmBus?.StuckHandoffs is { Count: > 0 } stuckHandoffs
            ? string.Join(",", stuckHandoffs.Select(static s => $"{s.MessageId}:{s.AgeMinutes}"))
            : string.Empty;

        var codexWakeHealthKey = snapshot.SwarmBus?.CodexWakeHealth is { } wakeHealth
            ? $"{wakeHealth.Status}:{wakeHealth.Reason}:{wakeHealth.UnhealthyWorkspaceCount}:[{string.Join(",", wakeHealth.Workspaces.Select(static w => $"{w.WorkspaceId}={w.Status}/{w.Reason}/{w.RouteSource}/{w.LastWakeAttemptAtUtc?.UtcTicks ?? 0}/{w.LastDispatchFailureCode ?? string.Empty}"))}]"
            : string.Empty;

        return string.Join('|',
            snapshot.OverallStatus,
            snapshot.WarningCount,
            snapshot.Pipeline.PullRequests.Count,
            prKey,
            snapshot.Pipeline.RecentlyMerged.FirstOrDefault()?.Number ?? 0,
            snapshot.Pipeline.ActiveIssues.Count,
            issueStateKey,
            issueSubAgentKey,
            reviewKey,
            kanbanDriftKey,
            workflowKey,
            monitorKey,
            snapshot.SwarmBus?.UnreadCount ?? 0,
            snapshot.SwarmBus?.ActiveLockCount ?? 0,
            snapshot.SwarmBus?.RecentMessages.FirstOrDefault()?.Id ?? 0,
            stuckHandoffKey,
            snapshot.SwarmBus?.Sessions?.Count ?? 0,
            codexWakeHealthKey,
            snapshot.KanbanSync?.LastSyncAtUtc.UtcTicks ?? 0,
            snapshot.KanbanSync?.WarningCount ?? 0,
            buildFreshnessKey,
            BuildMultiWorkspaceFingerprint(snapshot.MultiWorkspace));
    }

    private static string BuildReviewFindingsFingerprint(PipelineResponse pipeline)
    {
        var sb = new StringBuilder();
        if (pipeline.ReviewFindingsSummary is { } summary)
        {
            sb.Append(summary.TotalFindings)
              .Append(':').Append(summary.FixedCount)
              .Append(':').Append(summary.OpenCount)
              .Append(':').Append(summary.ReviewedIssueCount);
            foreach (var model in summary.ByModel)
            {
                sb.Append('|').Append(model.ModelFamily)
                  .Append(':').Append(model.TotalFindings)
                  .Append(':').Append(model.HighCount)
                  .Append(':').Append(model.MediumCount)
                  .Append(':').Append(model.LowCount)
                  .Append(':').Append(model.NitCount)
                  .Append(':').Append(model.FixedCount)
                  .Append(':').Append(model.OpenCount);
            }
        }

        foreach (var issue in pipeline.ReviewedIssues ?? [])
        {
            AppendIssueReviewFindings(sb, issue);
        }

        foreach (var issue in pipeline.ActiveIssues ?? [])
        {
            if (issue.ReviewFindings is { } activeReview)
            {
                sb.Append(";active:");
                AppendIssueReviewFindings(sb, activeReview);
            }
        }

        if (sb.Length == 0)
        {
            return string.Empty;
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    private static void AppendIssueReviewFindings(StringBuilder sb, IssueReviewFindingsSummary issue)
    {
        sb.Append("||").Append(issue.Repo).Append('#').Append(issue.IssueNumber)
          .Append(':').Append(issue.WorkspaceId ?? string.Empty)
          .Append(':').Append(issue.TotalCount)
          .Append(':').Append(issue.HighCount)
          .Append(':').Append(issue.MediumCount)
          .Append(':').Append(issue.LowCount)
          .Append(':').Append(issue.NitCount)
          .Append(':').Append(issue.FixedCount)
          .Append(':').Append(issue.OpenCount);

        foreach (var finding in issue.Findings)
        {
            sb.Append(';').Append(finding.Id)
              .Append(':').Append(finding.ModelFamily)
              .Append(':').Append(finding.Role)
              .Append(':').Append(finding.Severity)
              .Append(':').Append(finding.Category)
              .Append(':').Append(finding.Status)
              .Append(':').Append(finding.Round)
              .Append(':').Append(finding.TimestampUtc.UtcTicks)
              .Append(':').Append(finding.Source)
              .Append(':').Append(finding.Summary);
        }
    }

    internal static string BuildMultiWorkspaceFingerprint(MultiWorkspaceSummary? summary)
    {
        if (summary is null)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.Append(summary.TotalCommits24h)
          .Append('|').Append(summary.ActiveWorkspaces24h)
          .Append('|').Append(summary.Source.Status)
          .Append('|').Append(summary.CrossProjectMessages.Count)
          .Append('|').Append(summary.CrossProjectMessages.FirstOrDefault()?.Id ?? 0);

        foreach (var c in summary.RecentShipped24h)
        {
            sb.Append('|').Append(c.WorkspaceId).Append(':').Append(c.CommitSha);
        }

        foreach (var pod in summary.Projects)
        {
            sb.Append("||").Append(pod.WorkspaceId)
              .Append(':').Append(pod.RepoAvailable ? '1' : '0')
              .Append(':').Append(pod.HeadShort ?? string.Empty)
              .Append(':').Append(pod.LeadAgent ?? string.Empty)
              .Append(':').Append(pod.IsLeadActive ? '1' : '0')
              .Append(':').Append(pod.ActiveGoal ?? string.Empty)
              .Append(':').Append(pod.CurrentSlice ?? string.Empty)
              .Append(':').Append(pod.Decisions.Count)
              .Append(':').Append(pod.Decisions.LastOrDefault() ?? string.Empty)
              .Append(':').Append(pod.Commits24hCount)
              .Append(':').Append(pod.ActiveLockCount)
              .Append(':').Append(pod.QueuedIdeaCount)
              .Append(':').Append(pod.StatusNotice ?? string.Empty)
              .Append(':').Append(pod.LastAuditSha ?? string.Empty)
              .Append(':').Append(pod.LastAuditAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty)
              .Append(':').Append(pod.CommitsSinceLastAudit?.ToString(CultureInfo.InvariantCulture) ?? string.Empty)
              .Append(':').Append(pod.AuditDue ? '1' : '0');

            if (pod.RoundState is { } round)
            {
                sb.Append(";round:").Append(round.LifecyclePhase)
                  .Append('/').Append(round.RoundNumber)
                  .Append('/').Append(round.SolStatus)
                  .Append('/').Append(round.OpusStatus)
                  .Append('/').Append(round.GeminiStatus);
            }

            foreach (var seat in pod.Seats)
            {
                sb.Append(';').Append(seat.SeatId)
                  .Append('=').Append(seat.Model)
                  .Append('/').Append(seat.EffectiveState)
                  .Append('/').Append(seat.IsLead ? '1' : '0')
                  .Append('/').Append(seat.Activity ?? string.Empty)
                  .Append('/').Append(seat.ActiveLockCount);
            }

            foreach (var wt in pod.ActiveWorktrees)
            {
                sb.Append(';').Append("wt:").Append(wt.Branch).Append('@').Append(wt.HeadShort);
            }

            foreach (var idea in pod.QueuedIdeas)
            {
                sb.Append(';').Append("idea:").Append(idea.Id).Append(':').Append(idea.Priority).Append(':').Append(idea.Title);
            }

            foreach (var task in pod.ActiveSubTasks ?? [])
            {
                sb.Append(';').Append("st:").Append(task.Id)
                  .Append(':').Append(task.Status)
                  .Append(':').Append(task.ExecutionMode)
                  .Append(':').Append(task.AssignedFamily)
                  .Append(':').Append(task.RiskClass)
                  .Append(':').Append(task.Title);
            }

            if (pod.FamilyCoverage is { } fc)
            {
                sb.Append(';').Append("fam:")
                  .Append(fc.OpenAi ? '1' : '0')
                  .Append(fc.Claude ? '1' : '0')
                  .Append(fc.Gemini ? '1' : '0')
                  .Append(fc.RiskClass);
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }
}

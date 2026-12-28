using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.Scheduler.Core.Options;
using AGENTSflow.Scheduler.Core.Runners;
using AGENTSflow.SwarmBus.Core.ReadModel;
using Microsoft.Extensions.Options;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Thin adapter mapping <see cref="ISwarmBusReadModel"/> snapshots to <see cref="SwarmBusResponse"/> contracts.
/// </summary>
public class SwarmBusProvider(
    ISwarmBusReadModel? readModel = null,
    IOptionsMonitor<RoutineSchedulerOptions>? schedulerOptionsMonitor = null)
{
    private readonly ISwarmBusReadModel _readModel = readModel ?? new SqliteSwarmBusReadModel();
    private readonly IOptionsMonitor<RoutineSchedulerOptions>? _schedulerOptionsMonitor = schedulerOptionsMonitor;

    public virtual async Task<SwarmBusResponse> GetSwarmBusAsync(
        ResolvedDashboardPaths paths,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dbPath = paths.SwarmBusDbPath;
        if (!string.IsNullOrWhiteSpace(dbPath) && File.Exists(dbPath))
        {
            try
            {
                PathWhitelistGuard.ThrowIfForbidden(dbPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                var blockedAt = DateTimeOffset.UtcNow;
                return MapSnapshot(SwarmBusReadSnapshot.CreateDegraded(
                    blockedAt,
                    $"Swarm bus read failed: {ex.Message}"));
            }
        }

        var snapshot = await _readModel.ReadSnapshotAsync(dbPath, cancellationToken).ConfigureAwait(false);
        return MapSnapshot(snapshot);
    }

    private SwarmBusResponse MapSnapshot(SwarmBusReadSnapshot snapshot)
    {
        var schedulerOptions = _schedulerOptionsMonitor?.CurrentValue ?? new RoutineSchedulerOptions();
        var stuckHandoffs = StuckHandoffEvaluator.Evaluate(
            snapshot.RecentMessages,
            snapshot.GeneratedAtUtc,
            schedulerOptions);

        return new SwarmBusResponse(
            GeneratedAtUtc: snapshot.GeneratedAtUtc,
            UnreadCount: snapshot.UnreadCount,
            ActiveLockCount: snapshot.ActiveLockCount,
            RecentMessages: snapshot.RecentMessages
                .Select(m => new SwarmBusMessageInfo(
                    m.Id, m.CreatedAtUtc, m.Sender, m.Recipient, m.Topic, m.Body,
                    m.PrNumber, m.IssueNumber, m.Priority, m.ReplyToId, m.Status, m.AckedBy, m.WorkspaceId,
                    m.AckedAtUtc))
                .ToList(),
            ActiveLocks: snapshot.ActiveLocks
                .Select(l => new SwarmBusLockInfo(
                    l.Id, l.Agent, l.PathPattern, l.PrNumber, l.ClaimedAtUtc, l.ExpiresAtUtc, l.WorkspaceId))
                .ToList(),
            Source: new SourceHealth(snapshot.Source.Status, snapshot.Source.UpdatedAtUtc, snapshot.Source.Notice),
            Sessions: snapshot.Sessions
                .Select(s => new SwarmBusSessionInfo(
                    s.WorkspaceId,
                    s.Agent,
                    SessionId: null,
                    s.Tool,
                    s.Model,
                    s.State,
                    s.EffectiveState,
                    s.Activity,
                    s.IssueNumber,
                    s.Branch,
                    s.RegisteredAtUtc,
                    s.UpdatedAtUtc,
                    s.ActivityExpiresUtc,
                    HasSessionId: !string.IsNullOrWhiteSpace(s.SessionId)))
                .ToList(),
            Projects: snapshot.Projects
                .Select(p => new SwarmBusProjectStateInfo(
                    p.WorkspaceId, p.ActiveGoal, p.CurrentSlice, p.LeadAgent, p.LeadLeaseExpiresUtc,
                    p.IsLeadActive, p.Decisions, p.UpdatedAtUtc, p.UpdatedBy,
                    new TriFamilyRoundInfo(
                        p.RoundState.LifecyclePhase,
                        p.RoundState.RoundNumber,
                        p.RoundState.SolStatus,
                        p.RoundState.OpusStatus,
                        p.RoundState.GeminiStatus),
                    p.LastAuditSha,
                    p.LastAuditAtUtc))
                .ToList(),
            QueuedIdeas: snapshot.QueuedIdeas
                .Select(i => new SwarmBusIdeaInfo(
                    i.Id, i.WorkspaceId, i.Title, i.Details, i.Priority, i.Status,
                    i.IssueNumber, i.CreatedBy, i.CreatedAtUtc, i.UpdatedAtUtc))
                .ToList(),
            SubTasks: snapshot.SubTasks
                .Select(t => new ProjectSubTaskInfo(
                    t.Id, t.WorkspaceId, t.IssueNumber, t.Title, t.ExecutionMode, t.Status,
                    t.AssignedFamily, t.AssignedModel, t.Role, t.OwnerAgent, t.RiskClass, t.UpdatedAtUtc))
                .ToList(),
            UnreadCountByWorkspace: snapshot.UnreadCountByWorkspace,
            StuckHandoffs: stuckHandoffs,
            CodexWakeHealth: snapshot.CodexWakeHealth is { } wakeHealth
                ? new CodexWakeHealthInfo(
                    Status: wakeHealth.Status,
                    Reason: wakeHealth.Reason,
                    UnhealthyWorkspaceCount: wakeHealth.UnhealthyWorkspaceCount,
                    Workspaces: wakeHealth.Workspaces
                        .Select(static w => new CodexWakeWorkspaceHealthInfo(
                            WorkspaceId: w.WorkspaceId,
                            Status: w.Status,
                            Reason: w.Reason,
                            RouteSource: w.RouteSource,
                            HasStandingCodexSession: w.HasStandingCodexSession,
                            HasResolvableRoute: w.HasResolvableRoute,
                            RouteExpired: w.RouteExpired,
                            SessionUpdatedAtUtc: w.SessionUpdatedAtUtc,
                            LastWakeAttemptAtUtc: w.LastWakeAttemptAtUtc,
                            LastWakeOk: w.LastWakeOk,
                            LastDispatchFailureCode: w.LastDispatchFailureCode,
                            Guidance: w.Guidance))
                        .ToList())
                : null);
    }
}

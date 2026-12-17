using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    /// <summary>
    /// Reads shared workspace project state, active sessions, queued ideas, and unread messages in one snapshot.
    /// </summary>
    public ProjectSyncResult GetProjectSync(string? workspaceId = null, string? agent = null)
    {
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        var trimmedAgent = NormalizeOptionalText(agent);
        return ExecuteReadTransaction(connection =>
            BuildProjectSyncResultInTx(connection, "get", normalizedWorkspace, trimmedAgent, previousLeadAgent: null));
    }

    /// <summary>
    /// Asynchronously reads shared workspace project state, active sessions, queued ideas, and unread messages in one snapshot.
    /// </summary>
    public Task<ProjectSyncResult> GetProjectSyncAsync(
        string? workspaceId = null,
        string? agent = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        var trimmedAgent = NormalizeOptionalText(agent);
        return ExecuteReadTransactionAsync(
            connection => BuildProjectSyncResultInTx(connection, "get", normalizedWorkspace, trimmedAgent, previousLeadAgent: null),
            cancellationToken);
    }

    /// <summary>
    /// Atomically claims the workspace <c>Lead-on-Input</c> baton, updates shared project state,
    /// optionally touches/upserts the agent's session heartbeat, and returns the full sync snapshot.
    /// </summary>
    public ProjectSyncResult ClaimProjectTurn(ProjectTurnClaimRequest request)
    {
        ValidateClaimProjectTurnRequest(request);
        return ExecuteInImmediateTransaction(connection => ClaimProjectTurnInTx(connection, request));
    }

    /// <summary>
    /// Asynchronously claims the workspace <c>Lead-on-Input</c> baton and returns the full sync snapshot.
    /// </summary>
    public Task<ProjectSyncResult> ClaimProjectTurnAsync(
        ProjectTurnClaimRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateClaimProjectTurnRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ClaimProjectTurnInTx(connection, request),
            cancellationToken);
    }

    /// <summary>
    /// Updates shared workspace project state and optionally releases the active lead baton when owned or expired.
    /// </summary>
    public ProjectSyncResult UpdateProjectState(ProjectStateUpdateRequest request)
    {
        ValidateUpdateProjectStateRequest(request);
        return ExecuteInImmediateTransaction(connection => UpdateProjectStateInTx(connection, request));
    }

    /// <summary>
    /// Asynchronously updates shared workspace project state and optionally releases the active lead baton.
    /// </summary>
    public Task<ProjectSyncResult> UpdateProjectStateAsync(
        ProjectStateUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateUpdateProjectStateRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => UpdateProjectStateInTx(connection, request),
            cancellationToken);
    }

    /// <summary>
    /// Lists shared project state records for a workspace or <c>"*"</c> across all workspaces.
    /// </summary>
    public ProjectStateListResult ListProjectStates(string? workspaceId = null)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var projects = ExecuteReadTransaction(connection =>
            ReadProjectStatesInTx(connection, allWorkspaces, normalizedWorkspace, _timeProvider.GetUtcNow()));
        return new ProjectStateListResult(Ok: true, WorkspaceId: normalizedWorkspace, Projects: projects);
    }

    /// <summary>
    /// Asynchronously lists shared project state records for a workspace or <c>"*"</c> across all workspaces.
    /// </summary>
    public async Task<ProjectStateListResult> ListProjectStatesAsync(
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var projects = await ExecuteReadTransactionAsync(
            connection => ReadProjectStatesInTx(connection, allWorkspaces, normalizedWorkspace, _timeProvider.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
        return new ProjectStateListResult(Ok: true, WorkspaceId: normalizedWorkspace, Projects: projects);
    }

    private static void ValidateClaimProjectTurnRequest(ProjectTurnClaimRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = RequireNonEmpty(request.Agent, "bus_project_sync claim-turn requires non-empty \"agent\".", nameof(request));
        _ = NormalizeOptionalSessionState(request.State, nameof(request));
        ValidateRoundFields(
            request.LifecyclePhase,
            request.RoundNumber,
            request.SolStatus,
            request.OpusStatus,
            request.GeminiStatus,
            request.LastAuditSha);
    }

    private static void ValidateUpdateProjectStateRequest(ProjectStateUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = RequireNonEmpty(request.Agent, "bus_project_sync update requires non-empty \"agent\".", nameof(request));
        ValidateRoundFields(
            request.LifecyclePhase,
            request.RoundNumber,
            request.SolStatus,
            request.OpusStatus,
            request.GeminiStatus,
            request.LastAuditSha);
    }

    private ProjectSyncResult ClaimProjectTurnInTx(SqliteConnection connection, ProjectTurnClaimRequest request)
    {
        var agent = request.Agent.Trim();
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var ttlMinutes = Math.Clamp(
            request.TtlMinutes,
            SwarmBusConstants.MinLeadTurnTtlMinutes,
            SwarmBusConstants.MaxLeadTurnTtlMinutes);

        var now = _timeProvider.GetUtcNow();
        var existing = ReadSingleProjectStateInTx(connection, workspaceId, now);
        ValidateProjectRoundVerdictsInTx(
            existing,
            request.LifecyclePhase,
            request.SolStatus,
            request.OpusStatus,
            request.GeminiStatus,
            request.LastAuditSha,
            request.WriterFamilies,
            request.ReviewerFamily,
            request.ReviewerModel,
            request.RiskClass,
            request.SolModel,
            request.OpusModel,
            request.GeminiModel);
        var previousLeadAgent = existing is not null && existing.IsLeadActive ? existing.LeadAgent : null;

        var activeGoal = NormalizeOptionalText(request.ActiveGoal) ?? existing?.ActiveGoal;
        var currentSlice = NormalizeOptionalText(request.CurrentSlice) ?? existing?.CurrentSlice;
        var decisions = AppendDecision(existing?.Decisions, request.Decision);
        var leaseExpiresIso = FormatUtc(now.AddMinutes(ttlMinutes));

        UpsertProjectStateRowInTx(
            connection,
            workspaceId,
            activeGoal,
            currentSlice,
            leadAgent: agent,
            leadLeaseExpiresIso: leaseExpiresIso,
            decisions: decisions,
            updatedAtIso: FormatUtc(now),
            updatedBy: agent,
            round: MergeRoundFields(
                existing,
                request.LifecyclePhase,
                request.RoundNumber,
                request.SolStatus,
                request.OpusStatus,
                request.GeminiStatus,
                request.LastAuditSha,
                request.LastAuditAtUtc,
                now));

        var hasSessionFields = !string.IsNullOrWhiteSpace(request.SessionId) ||
                               !string.IsNullOrWhiteSpace(request.Tool) ||
                               !string.IsNullOrWhiteSpace(request.Model) ||
                               !string.IsNullOrWhiteSpace(request.State) ||
                               !string.IsNullOrWhiteSpace(request.Activity) ||
                               request.IssueNumber.HasValue ||
                               !string.IsNullOrWhiteSpace(request.Branch);

        if (hasSessionFields || ReadSingleSessionInTx(connection, workspaceId, agent, now) is not null)
        {
            var sessionUpsert = new ValidatedSessionUpsert(
                WorkspaceId: workspaceId,
                Agent: agent,
                Action: "heartbeat",
                SessionId: NormalizeOptionalText(request.SessionId),
                Tool: NormalizeOptionalText(request.Tool),
                Model: NormalizeOptionalText(request.Model),
                State: NormalizeOptionalSessionState(request.State, nameof(request)),
                Activity: NormalizeOptionalText(request.Activity),
                IssueNumber: request.IssueNumber,
                Branch: NormalizeOptionalText(request.Branch),
                TtlMinutes: SwarmBusConstants.DefaultSessionHeartbeatTtlMinutes);
            UpsertSessionInTx(connection, sessionUpsert);
        }

        return BuildProjectSyncResultInTx(connection, "claim-turn", workspaceId, agent, previousLeadAgent);
    }

    private ProjectSyncResult UpdateProjectStateInTx(SqliteConnection connection, ProjectStateUpdateRequest request)
    {
        var agent = request.Agent.Trim();
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var now = _timeProvider.GetUtcNow();
        var existing = ReadSingleProjectStateInTx(connection, workspaceId, now);
        ValidateProjectRoundVerdictsInTx(
            existing,
            request.LifecyclePhase,
            request.SolStatus,
            request.OpusStatus,
            request.GeminiStatus,
            request.LastAuditSha,
            request.WriterFamilies,
            request.ReviewerFamily,
            request.ReviewerModel,
            request.RiskClass,
            request.SolModel,
            request.OpusModel,
            request.GeminiModel);

        var activeGoal = NormalizeOptionalText(request.ActiveGoal) ?? existing?.ActiveGoal;
        var currentSlice = NormalizeOptionalText(request.CurrentSlice) ?? existing?.CurrentSlice;

        IReadOnlyList<string> decisions;
        if (request.Decisions is not null)
        {
            decisions = NormalizeDecisionsList(request.Decisions);
        }
        else if (!string.IsNullOrWhiteSpace(request.Decision))
        {
            decisions = AppendDecision(existing?.Decisions, request.Decision);
        }
        else
        {
            decisions = existing?.Decisions ?? [];
        }

        string? leadAgent = existing?.LeadAgent;
        string? leadLeaseExpiresIso = existing?.LeadLeaseExpiresUtc is DateTimeOffset exp ? FormatUtc(exp) : null;
        string? previousLeadAgent = null;

        if (request.ReleaseLead)
        {
            var canRelease = existing is null ||
                             string.IsNullOrWhiteSpace(existing.LeadAgent) ||
                             !existing.IsLeadActive ||
                             string.Equals(existing.LeadAgent, agent, StringComparison.OrdinalIgnoreCase);

            if (!canRelease)
            {
                return BuildProjectSyncResultInTx(connection, "update", workspaceId, agent, previousLeadAgent: null) with
                {
                    Ok = false,
                    Reason = "lead_held_by_other"
                };
            }

            if (existing is not null && existing.IsLeadActive)
            {
                previousLeadAgent = existing.LeadAgent;
            }

            leadAgent = null;
            leadLeaseExpiresIso = null;
        }

        UpsertProjectStateRowInTx(
            connection,
            workspaceId,
            activeGoal,
            currentSlice,
            leadAgent,
            leadLeaseExpiresIso,
            decisions,
            updatedAtIso: FormatUtc(now),
            updatedBy: agent,
            round: MergeRoundFields(
                existing,
                request.LifecyclePhase,
                request.RoundNumber,
                request.SolStatus,
                request.OpusStatus,
                request.GeminiStatus,
                request.LastAuditSha,
                request.LastAuditAtUtc,
                now));

        return BuildProjectSyncResultInTx(connection, "update", workspaceId, agent, previousLeadAgent);
    }

    private ProjectSyncResult BuildProjectSyncResultInTx(
        SqliteConnection connection,
        string action,
        string workspaceId,
        string? agent,
        string? previousLeadAgent)
    {
        var now = _timeProvider.GetUtcNow();
        var projectState = ReadSingleProjectStateInTx(connection, workspaceId, now);
        var sessions = ReadAgentSessionsInTx(connection, allWorkspaces: false, workspaceId, now);
        var queuedIdeas = ReadIdeasInTx(connection, allWorkspaces: false, workspaceId, IdeaStatusQueued);

        var effectiveAgent = string.IsNullOrWhiteSpace(agent) ? AllRecipient : agent.Trim();
        var includeAllRecipients = effectiveAgent.Equals(AllRecipient, StringComparison.OrdinalIgnoreCase) ||
                                   effectiveAgent == AllWildcard;
        var unreadMessages = ReadInboxMessages(
            connection,
            allWorkspaces: false,
            workspaceId,
            includeAllRecipients,
            effectiveAgent,
            unreadOnly: true,
            limit: 20);

        return new ProjectSyncResult(
            Ok: true,
            Action: action,
            WorkspaceId: workspaceId,
            ProjectState: projectState,
            PreviousLeadAgent: previousLeadAgent,
            Sessions: sessions,
            QueuedIdeas: queuedIdeas,
            UnreadMessages: unreadMessages);
    }
}

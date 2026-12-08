using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static readonly string[] ValidFinishWorkSessionActions = ["idle", "unregister"];

    /// <summary>
    /// Single-roundtrip completion: releases locks owned by <see cref="SwarmFinishWorkRequest.Agent"/>,
    /// transitions or unregisters its session, and updates <c>project_state</c> (<c>lifecycle_phase</c>
    /// and optional lead release) in one atomic transaction when the caller owns or may claim the lead baton.
    /// </summary>
    public SwarmFinishWorkResult FinishWork(SwarmFinishWorkRequest request)
    {
        var parsed = ValidateFinishWorkRequest(request);
        return ExecuteInImmediateTransaction(connection => ExecuteFinishWorkInTx(connection, parsed));
    }

    /// <summary>
    /// Asynchronously executes single-roundtrip <see cref="FinishWork"/>.
    /// </summary>
    public Task<SwarmFinishWorkResult> FinishWorkAsync(
        SwarmFinishWorkRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parsed = ValidateFinishWorkRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => ExecuteFinishWorkInTx(connection, parsed),
            cancellationToken);
    }

    private sealed record ValidatedFinishWork(
        string Agent,
        string WorkspaceId,
        HashSet<string> CleanPaths,
        int? PrNumber,
        string? LifecyclePhase,
        string? Decision,
        string? CurrentSlice,
        string SessionAction,
        bool ReleaseLead,
        string? ExpectedSessionId);

    private static ValidatedFinishWork ValidateFinishWorkRequest(SwarmFinishWorkRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var agent = RequireNonEmpty(request.Agent, "bus_finish_work requires non-empty \"agent\".", nameof(request));
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);

        if (request.PrNumber is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_finish_work \"pr\" filter must be a positive integer.");
        }

        var cleanPaths = new HashSet<string>(StringComparer.Ordinal);
        if (request.Paths is { Count: > 0 } rawPaths)
        {
            foreach (var rawPath in rawPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    throw new ArgumentException("bus_finish_work \"paths\" filter must not contain blank entries.", nameof(request));
                }

                var normalizedPath = PathPatternMatcher.NormalizePath(rawPath);
                if (string.IsNullOrWhiteSpace(normalizedPath))
                {
                    throw new ArgumentException($"bus_finish_work received invalid path filter '{rawPath}'.", nameof(request));
                }

                cleanPaths.Add(normalizedPath);
            }
        }

        var lifecyclePhase = NormalizeOptionalEnum(request.LifecyclePhase, ValidLifecyclePhases, "lifecycle_phase");

        var rawSessionAction = string.IsNullOrWhiteSpace(request.SessionAction)
            ? "idle"
            : request.SessionAction.Trim().ToLowerInvariant();
        if (!ValidFinishWorkSessionActions.Contains(rawSessionAction))
        {
            throw new ArgumentException(
                $"Invalid session_action '{request.SessionAction}'. Expected one of: {string.Join(", ", ValidFinishWorkSessionActions)}.",
                nameof(request));
        }

        return new ValidatedFinishWork(
            Agent: agent,
            WorkspaceId: workspaceId,
            CleanPaths: cleanPaths,
            PrNumber: request.PrNumber,
            LifecyclePhase: lifecyclePhase,
            Decision: NormalizeOptionalText(request.Decision),
            CurrentSlice: NormalizeOptionalText(request.CurrentSlice),
            SessionAction: rawSessionAction,
            ReleaseLead: request.ReleaseLead,
            ExpectedSessionId: NormalizeOptionalText(request.ExpectedSessionId));
    }

    private SwarmFinishWorkResult ExecuteFinishWorkInTx(SqliteConnection connection, ValidatedFinishWork input)
    {
        var now = _timeProvider.GetUtcNow();

        var existingSession = ReadSingleSessionInTx(connection, input.WorkspaceId, input.Agent, now);
        if (!string.IsNullOrWhiteSpace(input.ExpectedSessionId))
        {
            if (existingSession is null ||
                !string.Equals(existingSession.SessionId, input.ExpectedSessionId, StringComparison.OrdinalIgnoreCase))
            {
                var currentLocks = ReadLocksInWorkspace(connection, input.WorkspaceId);
                var currentProject = ReadSingleProjectStateInTx(connection, input.WorkspaceId, now);
                return new SwarmFinishWorkResult(
                    Ok: false,
                    WorkspaceId: input.WorkspaceId,
                    Agent: input.Agent,
                    ReleasedLockCount: 0,
                    RemainingLocks: currentLocks,
                    SessionAction: input.SessionAction,
                    SessionChanged: false,
                    Session: existingSession,
                    ProjectState: currentProject,
                    LeadReleased: false,
                    PreviousLeadAgent: null,
                    ProjectStateUpdated: false,
                    ProjectStateNotice: "session_mismatch");
            }
        }

        var lockRelease = ReleaseLocksInTx(connection, input.Agent, input.CleanPaths, input.PrNumber, input.WorkspaceId);

        bool sessionChanged;
        AgentSessionRecord? savedSession;
        if (string.Equals(input.SessionAction, "unregister", StringComparison.Ordinal))
        {
            var unreg = UnregisterSessionInTx(connection, input.Agent, input.WorkspaceId);
            sessionChanged = unreg.Changed;
            savedSession = null;
        }
        else
        {
            if (existingSession is not null)
            {
                var idleUpsert = new ValidatedSessionUpsert(
                    WorkspaceId: input.WorkspaceId,
                    Agent: input.Agent,
                    Action: "heartbeat",
                    SessionId: null,
                    Tool: null,
                    Model: null,
                    State: SessionStateIdle,
                    Activity: null,
                    IssueNumber: null,
                    Branch: null,
                    TtlMinutes: SwarmBusConstants.DefaultSessionHeartbeatTtlMinutes);
                var result = UpsertSessionInTx(connection, idleUpsert);
                sessionChanged = !string.Equals(existingSession.State, SessionStateIdle, StringComparison.OrdinalIgnoreCase) ||
                                 !string.IsNullOrWhiteSpace(existingSession.Activity) ||
                                 existingSession.ActivityExpiresUtc.HasValue;
                savedSession = result.Session;
            }
            else
            {
                sessionChanged = false;
                savedSession = null;
            }
        }

        var existingProject = ReadSingleProjectStateInTx(connection, input.WorkspaceId, now);
        var canUpdateProjectState = existingProject is null ||
                                    string.IsNullOrWhiteSpace(existingProject.LeadAgent) ||
                                    !existingProject.IsLeadActive ||
                                    string.Equals(existingProject.LeadAgent, input.Agent, StringComparison.OrdinalIgnoreCase);

        if (!canUpdateProjectState)
        {
            return new SwarmFinishWorkResult(
                Ok: true,
                WorkspaceId: input.WorkspaceId,
                Agent: input.Agent,
                ReleasedLockCount: lockRelease.RemovedCount,
                RemainingLocks: lockRelease.RemainingLocks,
                SessionAction: input.SessionAction,
                SessionChanged: sessionChanged,
                Session: savedSession,
                ProjectState: existingProject,
                LeadReleased: false,
                PreviousLeadAgent: null,
                ProjectStateUpdated: false,
                ProjectStateNotice: $"lead_held_by_other ({existingProject!.LeadAgent})");
        }

        var activeGoal = existingProject?.ActiveGoal;
        var currentSlice = input.CurrentSlice ?? existingProject?.CurrentSlice;
        var decisions = AppendDecision(existingProject?.Decisions, input.Decision);

        var leadAgent = existingProject?.LeadAgent;
        var leadLeaseExpiresIso = existingProject?.LeadLeaseExpiresUtc is DateTimeOffset exp ? FormatUtc(exp) : null;
        var leadReleased = false;
        string? previousLeadAgent = null;

        if (input.ReleaseLead)
        {
            if (existingProject is not null && existingProject.IsLeadActive)
            {
                leadReleased = true;
                previousLeadAgent = existingProject.LeadAgent;
            }

            leadAgent = null;
            leadLeaseExpiresIso = null;
        }

        var round = MergeRoundFields(
            existingProject,
            input.LifecyclePhase,
            round: null,
            sol: null,
            opus: null,
            gemini: null,
            lastAuditSha: null,
            lastAuditAtUtc: null,
            now: now);

        UpsertProjectStateRowInTx(
            connection,
            input.WorkspaceId,
            activeGoal,
            currentSlice,
            leadAgent,
            leadLeaseExpiresIso,
            decisions,
            updatedAtIso: FormatUtc(now),
            updatedBy: input.Agent,
            round: round);

        var savedProject = ReadSingleProjectStateInTx(connection, input.WorkspaceId, now);

        return new SwarmFinishWorkResult(
            Ok: true,
            WorkspaceId: input.WorkspaceId,
            Agent: input.Agent,
            ReleasedLockCount: lockRelease.RemovedCount,
            RemainingLocks: lockRelease.RemainingLocks,
            SessionAction: input.SessionAction,
            SessionChanged: sessionChanged,
            Session: savedSession,
            ProjectState: savedProject,
            LeadReleased: leadReleased,
            PreviousLeadAgent: previousLeadAgent,
            ProjectStateUpdated: true);
    }
}

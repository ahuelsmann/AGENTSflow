using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private const string SessionStateIdle = "idle";

    private sealed record ValidatedSessionUpsert(
        string WorkspaceId,
        string Agent,
        string Action,
        string? SessionId,
        string? Tool,
        string? Model,
        string? State,
        string? Activity,
        int? IssueNumber,
        string? Branch,
        int TtlMinutes);

    /// <summary>
    /// Registers or refreshes an agent session heartbeat within a workspace.
    /// </summary>
    public AgentSessionMutationResult UpsertSession(AgentSessionUpsertRequest request, string action = "register")
    {
        var parsed = ValidateSessionUpsertRequest(request, action);
        return ExecuteInImmediateTransaction(connection => UpsertSessionInTx(connection, parsed));
    }

    /// <summary>
    /// Asynchronously registers or refreshes an agent session heartbeat within a workspace.
    /// </summary>
    public Task<AgentSessionMutationResult> UpsertSessionAsync(
        AgentSessionUpsertRequest request,
        string action = "register",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parsed = ValidateSessionUpsertRequest(request, action);
        return ExecuteInImmediateTransactionAsync(
            connection => UpsertSessionInTx(connection, parsed),
            cancellationToken);
    }

    /// <summary>
    /// Removes a registered agent session from a workspace.
    /// </summary>
    public AgentSessionMutationResult UnregisterSession(string agent, string? workspaceId = null)
    {
        var (normalizedAgent, normalizedWorkspace) = ValidateUnregisterSessionArgs(agent, workspaceId);
        return ExecuteInImmediateTransaction(connection =>
            UnregisterSessionInTx(connection, normalizedAgent, normalizedWorkspace));
    }

    /// <summary>
    /// Asynchronously removes a registered agent session from a workspace.
    /// </summary>
    public Task<AgentSessionMutationResult> UnregisterSessionAsync(
        string agent,
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (normalizedAgent, normalizedWorkspace) = ValidateUnregisterSessionArgs(agent, workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => UnregisterSessionInTx(connection, normalizedAgent, normalizedWorkspace),
            cancellationToken);
    }

    /// <summary>
    /// Lists registered agent sessions for a workspace or <c>"*"</c> across all workspaces.
    /// </summary>
    public AgentSessionListResult ListSessions(string? workspaceId = null)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var sessions = ExecuteReadTransaction(connection =>
            ReadAgentSessionsInTx(connection, allWorkspaces, normalizedWorkspace, _timeProvider.GetUtcNow()));
        return new AgentSessionListResult(Ok: true, WorkspaceId: normalizedWorkspace, Sessions: sessions);
    }

    /// <summary>
    /// Asynchronously lists registered agent sessions for a workspace or <c>"*"</c> across all workspaces.
    /// </summary>
    public async Task<AgentSessionListResult> ListSessionsAsync(
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var sessions = await ExecuteReadTransactionAsync(
            connection => ReadAgentSessionsInTx(connection, allWorkspaces, normalizedWorkspace, _timeProvider.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);
        return new AgentSessionListResult(Ok: true, WorkspaceId: normalizedWorkspace, Sessions: sessions);
    }

    private static ValidatedSessionUpsert ValidateSessionUpsertRequest(AgentSessionUpsertRequest request, string action)
    {
        ArgumentNullException.ThrowIfNull(request);

        var agent = RequireNonEmpty(request.Agent, "bus_sessions requires non-empty \"agent\".", nameof(request));
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var normalizedAction = string.Equals(action?.Trim(), "heartbeat", StringComparison.OrdinalIgnoreCase)
            ? "heartbeat"
            : "register";
        var normalizedState = NormalizeOptionalSessionState(request.State, nameof(request));
        var ttlMinutes = Math.Clamp(
            request.TtlMinutes,
            SwarmBusConstants.MinSessionHeartbeatTtlMinutes,
            SwarmBusConstants.MaxSessionHeartbeatTtlMinutes);

        return new ValidatedSessionUpsert(
            WorkspaceId: workspaceId,
            Agent: agent,
            Action: normalizedAction,
            SessionId: NormalizeOptionalText(request.SessionId),
            Tool: NormalizeOptionalText(request.Tool),
            Model: NormalizeOptionalText(request.Model),
            State: normalizedState,
            Activity: NormalizeOptionalText(request.Activity),
            IssueNumber: request.IssueNumber,
            Branch: NormalizeOptionalText(request.Branch),
            TtlMinutes: ttlMinutes);
    }

    private static (string Agent, string WorkspaceId) ValidateUnregisterSessionArgs(string agent, string? workspaceId)
    {
        var normalizedAgent = RequireNonEmpty(agent, "bus_sessions unregister requires non-empty \"agent\".", nameof(agent));
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return (normalizedAgent, normalizedWorkspace);
    }

    private AgentSessionMutationResult UpsertSessionInTx(SqliteConnection connection, ValidatedSessionUpsert input)
    {
        var now = _timeProvider.GetUtcNow();
        var existing = ReadSingleSessionInTx(connection, input.WorkspaceId, input.Agent, now);
        var effectiveAgent = existing?.Agent ?? input.Agent;

        var sessionId = input.SessionId ?? existing?.SessionId;
        var tool = input.Tool ?? existing?.Tool;
        var model = input.Model ?? existing?.Model;
        var issueNumber = input.IssueNumber ?? existing?.IssueNumber;
        var branch = input.Branch ?? existing?.Branch;
        var state = input.State ?? existing?.EffectiveState ?? SessionStateIdle;

        string? activity;
        DateTimeOffset? activityExpiresUtc;
        if (string.Equals(state, SessionStateIdle, StringComparison.Ordinal))
        {
            activity = input.Activity;
            activityExpiresUtc = null;
        }
        else
        {
            var inheritedActivity = existing is not null &&
                                    !string.Equals(existing.EffectiveState, SessionStateIdle, StringComparison.Ordinal)
                ? existing.Activity
                : null;
            activity = input.Activity ?? inheritedActivity;
            activityExpiresUtc = now.AddMinutes(input.TtlMinutes);
        }

        var registeredAtIso = FormatUtc(existing?.RegisteredAtUtc ?? now);
        var updatedAtIso = FormatUtc(now);
        var activityExpiresIso = activityExpiresUtc.HasValue ? FormatUtc(activityExpiresUtc.Value) : null;

        using var upsertCmd = connection.CreateCommand();
        upsertCmd.CommandText = """
            INSERT INTO agent_sessions (
                workspace_id, agent, session_id, tool, model, state, activity,
                issue_number, branch, registered_at_utc, updated_at_utc, activity_expires_utc)
            VALUES (
                @workspaceId, @agent, @sessionId, @tool, @model, @state, @activity,
                @issueNumber, @branch, @registeredAt, @updatedAt, @activityExpires)
            ON CONFLICT(workspace_id, agent) DO UPDATE SET
                session_id = excluded.session_id,
                tool = excluded.tool,
                model = excluded.model,
                state = excluded.state,
                activity = excluded.activity,
                issue_number = excluded.issue_number,
                branch = excluded.branch,
                updated_at_utc = excluded.updated_at_utc,
                activity_expires_utc = excluded.activity_expires_utc
            """;
        AddWorkspaceIdParameters(upsertCmd, input.WorkspaceId);
        upsertCmd.Parameters.AddWithValue(ParamAgent, effectiveAgent);
        upsertCmd.Parameters.AddWithValue("@sessionId", (object?)sessionId ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue("@tool", (object?)tool ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue("@model", (object?)model ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue(ParamState, state);
        upsertCmd.Parameters.AddWithValue("@activity", (object?)activity ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue(ParamIssueNumber, (object?)issueNumber ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue("@branch", (object?)branch ?? DBNull.Value);
        upsertCmd.Parameters.AddWithValue("@registeredAt", registeredAtIso);
        upsertCmd.Parameters.AddWithValue(ParamUpdatedAt, updatedAtIso);
        upsertCmd.Parameters.AddWithValue("@activityExpires", (object?)activityExpiresIso ?? DBNull.Value);
        upsertCmd.ExecuteNonQuery();

        var saved = ReadSingleSessionInTx(connection, input.WorkspaceId, effectiveAgent, now);
        return new AgentSessionMutationResult(
            Ok: true,
            Action: input.Action,
            WorkspaceId: input.WorkspaceId,
            Agent: effectiveAgent,
            Changed: true,
            Session: saved);
    }

    private static AgentSessionMutationResult UnregisterSessionInTx(
        SqliteConnection connection,
        string agent,
        string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            DELETE FROM agent_sessions
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND lower(agent) = lower(@agent)
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamAgent, agent);
        var removed = cmd.ExecuteNonQuery();

        return new AgentSessionMutationResult(
            Ok: true,
            Action: "unregister",
            WorkspaceId: workspaceId,
            Agent: agent,
            Changed: removed > 0,
            Session: null);
    }

    private static AgentSessionRecord? ReadSingleSessionInTx(
        SqliteConnection connection,
        string workspaceId,
        string agent,
        DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT workspace_id, agent, session_id, tool, model, state, activity,
                   issue_number, branch, registered_at_utc, updated_at_utc, activity_expires_utc
            FROM agent_sessions
            WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2)
              AND lower(agent) = lower(@agent)
            ORDER BY CASE WHEN workspace_id = @workspaceId THEN 0 ELSE 1 END
            LIMIT 1
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamAgent, agent);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapAgentSession(reader, now) : null;
    }

    private static List<AgentSessionRecord> ReadAgentSessionsInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        DateTimeOffset now)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT workspace_id, agent, session_id, tool, model, state, activity,
                   issue_number, branch, registered_at_utc, updated_at_utc, activity_expires_utc
            FROM agent_sessions
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
            ORDER BY workspace_id ASC, lower(agent) ASC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);

        var rows = new List<AgentSessionRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(MapAgentSession(reader, now));
        }

        return rows;
    }

    private static AgentSessionRecord MapAgentSession(SqliteDataReader reader, DateTimeOffset now)
    {
        var state = GetStringOrDefault(reader, 5, SessionStateIdle).Trim().ToLowerInvariant();
        if (!SwarmBusConstants.ValidSessionStates.Contains(state))
        {
            state = SessionStateIdle;
        }

        var activityExpiresUtc = GetNullableUtc(reader, 11);
        var effectiveState = !string.Equals(state, SessionStateIdle, StringComparison.Ordinal) &&
                             (!activityExpiresUtc.HasValue || activityExpiresUtc.Value <= now)
            ? SessionStateIdle
            : state;

        return new AgentSessionRecord(
            WorkspaceId: reader.GetString(0),
            Agent: reader.GetString(1),
            SessionId: GetNullableString(reader, 2),
            Tool: GetNullableString(reader, 3),
            Model: GetNullableString(reader, 4),
            State: state,
            EffectiveState: effectiveState,
            Activity: GetNullableString(reader, 6),
            IssueNumber: GetNullableInt32(reader, 7),
            Branch: GetNullableString(reader, 8),
            RegisteredAtUtc: ParseUtcOrMin(reader.GetString(9)),
            UpdatedAtUtc: ParseUtcOrMin(reader.GetString(10)),
            ActivityExpiresUtc: activityExpiresUtc);
    }

    private static string? NormalizeOptionalSessionState(string? rawState, string paramName)
    {
        if (string.IsNullOrWhiteSpace(rawState))
        {
            return null;
        }

        var normalized = rawState.Trim().ToLowerInvariant();
        if (!SwarmBusConstants.ValidSessionStates.Contains(normalized))
        {
            throw new ArgumentException(
                $"Invalid session state '{rawState}'. Expected one of: {string.Join(", ", SwarmBusConstants.ValidSessionStates)}.",
                paramName);
        }

        return normalized;
    }
}

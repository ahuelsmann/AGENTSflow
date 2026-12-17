using System.Globalization;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class SwarmBusToolDispatcher
{
    private static async Task<(object Payload, bool IsError)> ExecuteSessionsAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var action = (GetString(args, "action") ?? "list").Trim().ToLowerInvariant();
        var workspaceId = GetString(args, "workspace_id", "workspaceId");

        switch (action)
        {
            case "list":
            {
                var res = await store.ListSessionsAsync(workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "register":
            case "heartbeat":
            {
                var res = await store.UpsertSessionAsync(
                    new AgentSessionUpsertRequest(
                        WorkspaceId: workspaceId ?? string.Empty,
                        Agent: GetString(args, "agent") ?? string.Empty,
                        SessionId: GetString(args, "session_id", "sessionId"),
                        Tool: GetString(args, "tool"),
                        Model: GetString(args, "model"),
                        State: GetString(args, "state"),
                        Activity: GetString(args, "activity"),
                        IssueNumber: GetOptionalInt32(args, "issue_number", "issueNumber", "issue"),
                        Branch: GetString(args, "branch"),
                        TtlMinutes: GetOptionalInt32(args, "ttl_minutes", "ttlMinutes")
                            ?? SwarmBusConstants.DefaultSessionHeartbeatTtlMinutes),
                    action,
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "unregister":
            {
                var res = await store.UnregisterSessionAsync(
                    GetString(args, "agent") ?? string.Empty,
                    workspaceId,
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            default:
                throw new ArgumentException($"Unsupported bus_sessions action '{action}'. Use: list, register, heartbeat, unregister.");
        }
    }

    private static async Task<(object Payload, bool IsError)> ExecuteProjectSyncAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var action = (GetString(args, "action") ?? "get").Trim().ToLowerInvariant();
        var workspaceId = GetString(args, "workspace_id", "workspaceId");

        switch (action)
        {
            case "get":
            {
                var res = await store.GetProjectSyncAsync(
                    workspaceId,
                    GetString(args, "agent"),
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "claim-turn":
            case "claim_turn":
            {
                IReadOnlyList<string>? writerFamilies = TryGetProperty(args, out var wfElem, "writer_families", "writerFamilies") &&
                                                        wfElem.ValueKind == JsonValueKind.Array
                    ? GetStringList(args, "writer_families", "writerFamilies")
                    : null;

                var res = await store.ClaimProjectTurnAsync(
                    new ProjectTurnClaimRequest(
                        WorkspaceId: workspaceId ?? string.Empty,
                        Agent: GetString(args, "agent") ?? string.Empty,
                        ActiveGoal: GetString(args, "active_goal", "activeGoal"),
                        CurrentSlice: GetString(args, "current_slice", "currentSlice"),
                        Decision: GetString(args, "decision"),
                        TtlMinutes: GetOptionalInt32(args, "ttl_minutes", "ttlMinutes")
                            ?? SwarmBusConstants.DefaultLeadTurnTtlMinutes,
                        SessionId: GetString(args, "session_id", "sessionId"),
                        Tool: GetString(args, "tool"),
                        Model: GetString(args, "model"),
                        State: GetString(args, "state"),
                        Activity: GetString(args, "activity"),
                        IssueNumber: GetOptionalInt32(args, "issue_number", "issueNumber", "issue"),
                        Branch: GetString(args, "branch"),
                        LifecyclePhase: GetString(args, "lifecycle_phase", "lifecyclePhase"),
                        RoundNumber: GetOptionalInt32(args, "round_number", "roundNumber", "round"),
                        SolStatus: GetString(args, "sol_status", "solStatus"),
                        OpusStatus: GetString(args, "opus_status", "opusStatus"),
                        GeminiStatus: GetString(args, "gemini_status", "geminiStatus"),
                        LastAuditSha: GetString(args, "last_audit_sha", "lastAuditSha"),
                        LastAuditAtUtc: GetOptionalUtc(args, "last_audit_at_utc", "lastAuditAtUtc"),
                        WriterFamilies: writerFamilies,
                        ReviewerFamily: GetString(args, "reviewer_family", "reviewerFamily"),
                        ReviewerModel: GetString(args, "reviewer_model", "reviewerModel"),
                        RiskClass: GetString(args, "risk_class", "riskClass"),
                        SolModel: GetString(args, "sol_model", "solModel"),
                        OpusModel: GetString(args, "opus_model", "opusModel"),
                        GeminiModel: GetString(args, "gemini_model", "geminiModel")),
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "update":
            {
                IReadOnlyList<string>? decisions = TryGetProperty(args, out var decisionsElem, "decisions") &&
                                                   decisionsElem.ValueKind == JsonValueKind.Array
                    ? GetStringList(args, "decisions")
                    : null;
                IReadOnlyList<string>? writerFamilies = TryGetProperty(args, out var wfElem, "writer_families", "writerFamilies") &&
                                                        wfElem.ValueKind == JsonValueKind.Array
                    ? GetStringList(args, "writer_families", "writerFamilies")
                    : null;

                var res = await store.UpdateProjectStateAsync(
                    new ProjectStateUpdateRequest(
                        WorkspaceId: workspaceId ?? string.Empty,
                        Agent: GetString(args, "agent") ?? string.Empty,
                        ActiveGoal: GetString(args, "active_goal", "activeGoal"),
                        CurrentSlice: GetString(args, "current_slice", "currentSlice"),
                        Decision: GetString(args, "decision"),
                        Decisions: decisions,
                        ReleaseLead: GetBool(args, false, "release_lead", "releaseLead"),
                        LifecyclePhase: GetString(args, "lifecycle_phase", "lifecyclePhase"),
                        RoundNumber: GetOptionalInt32(args, "round_number", "roundNumber", "round"),
                        SolStatus: GetString(args, "sol_status", "solStatus"),
                        OpusStatus: GetString(args, "opus_status", "opusStatus"),
                        GeminiStatus: GetString(args, "gemini_status", "geminiStatus"),
                        LastAuditSha: GetString(args, "last_audit_sha", "lastAuditSha"),
                        LastAuditAtUtc: GetOptionalUtc(args, "last_audit_at_utc", "lastAuditAtUtc"),
                        WriterFamilies: writerFamilies,
                        ReviewerFamily: GetString(args, "reviewer_family", "reviewerFamily"),
                        ReviewerModel: GetString(args, "reviewer_model", "reviewerModel"),
                        RiskClass: GetString(args, "risk_class", "riskClass"),
                        SolModel: GetString(args, "sol_model", "solModel"),
                        OpusModel: GetString(args, "opus_model", "opusModel"),
                        GeminiModel: GetString(args, "gemini_model", "geminiModel")),
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "list":
            {
                var res = await store.ListProjectStatesAsync(workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            default:
                throw new ArgumentException($"Unsupported bus_project_sync action '{action}'. Use: get, claim-turn, update, list.");
        }
    }

    private static async Task<(object Payload, bool IsError)> ExecuteIdeasAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var action = (GetString(args, "action") ?? "list").Trim().ToLowerInvariant();
        var workspaceId = GetString(args, "workspace_id", "workspaceId");

        switch (action)
        {
            case "list":
            {
                var res = await store.ListIdeasAsync(workspaceId, GetString(args, "status"), ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "add":
            {
                var res = await store.AddIdeaAsync(
                    new ProjectIdeaAddRequest(
                        WorkspaceId: workspaceId ?? string.Empty,
                        Title: GetString(args, "title") ?? string.Empty,
                        CreatedBy: GetString(args, "agent", "created_by", "createdBy") ?? string.Empty,
                        Details: GetString(args, "details"),
                        Priority: GetOptionalInt32(args, "priority") ?? 2,
                        IssueNumber: GetOptionalInt32(args, "issue_number", "issueNumber", "issue")),
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "update":
            {
                var id = GetOptionalInt64(args, "id") ?? 0;
                var res = await store.UpdateIdeaAsync(
                    new ProjectIdeaUpdateRequest(
                        Id: id,
                        WorkspaceId: workspaceId,
                        Title: GetString(args, "title"),
                        Details: GetString(args, "details"),
                        Priority: GetOptionalInt32(args, "priority"),
                        Status: GetString(args, "status"),
                        IssueNumber: GetOptionalInt32(args, "issue_number", "issueNumber", "issue")),
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            default:
                throw new ArgumentException($"Unsupported bus_ideas action '{action}'. Use: list, add, update.");
        }
    }

    private static async Task<(object Payload, bool IsError)> ExecuteSubTasksAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var action = (GetString(args, "action") ?? "list").Trim().ToLowerInvariant();
        var workspaceId = GetString(args, "workspace_id", "workspaceId");

        switch (action)
        {
            case "list":
            {
                var res = await store.ListSubTasksAsync(workspaceId, GetString(args, "status"), ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "add":
            case "update":
            {
                var id = GetOptionalInt64(args, "id");
                if (action == "update" && (id is null || id <= 0))
                {
                    throw new ArgumentException("bus_subtasks update requires positive \"id\".");
                }

                var res = await store.UpsertOrAddSubTaskAsync(
                    new ProjectSubTaskUpsertRequest(
                        WorkspaceId: workspaceId ?? string.Empty,
                        Title: GetString(args, "title"),
                        Id: action == "add" ? null : id,
                        IssueNumber: GetOptionalInt32(args, "issue_number", "issueNumber", "issue"),
                        ExecutionMode: GetString(args, "execution_mode", "executionMode"),
                        Status: GetString(args, "status"),
                        AssignedFamily: GetString(args, "assigned_family", "assignedFamily"),
                        AssignedModel: GetString(args, "assigned_model", "assignedModel"),
                        Role: GetString(args, "role"),
                        OwnerAgent: GetString(args, "owner_agent", "ownerAgent", "agent"),
                        RiskClass: GetString(args, "risk_class", "riskClass")),
                    ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "clear_done":
            {
                var res = await store.ClearCompletedSubTasksAsync(workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            default:
                throw new ArgumentException($"Unsupported bus_subtasks action '{action}'. Use: list, add, update, clear_done.");
        }
    }

    private static bool TryGetProperty(JsonElement obj, out JsonElement value, params string[] names)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                if (obj.TryGetProperty(name, out value))
                {
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? GetString(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out var elem, names))
        {
            return null;
        }

        return elem.ValueKind switch
        {
            JsonValueKind.String => elem.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => elem.ToString()
        };
    }

    private static string? GetScalarString(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out var elem, names) || elem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return elem.ValueKind == JsonValueKind.String ? elem.GetString() : elem.GetRawText();
    }

    private static int? GetOptionalInt32(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out var elem, names) || elem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (elem.ValueKind == JsonValueKind.Number && elem.TryGetInt32(out var num))
        {
            return num;
        }

        if (elem.ValueKind == JsonValueKind.String)
        {
            var raw = elem.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        throw new ArgumentException($"Parameter '{names[0]}' must be an integer.");
    }

    private static long? GetOptionalInt64(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out var elem, names) || elem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (elem.ValueKind == JsonValueKind.Number && elem.TryGetInt64(out var num))
        {
            return num;
        }

        if (elem.ValueKind == JsonValueKind.String)
        {
            var raw = elem.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }

        throw new ArgumentException($"Parameter '{names[0]}' must be a 64-bit integer.");
    }

    private static bool GetBool(JsonElement obj, bool defaultValue, params string[] names)
    {
        if (!TryGetProperty(obj, out var elem, names) || elem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return defaultValue;
        }

        return elem.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when bool.TryParse(elem.GetString()?.Trim(), out var parsed) => parsed,
            _ => defaultValue
        };
    }

    private static DateTimeOffset? GetOptionalUtc(JsonElement obj, params string[] names)
    {
        var raw = GetString(obj, names);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(
                raw.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed;
        }

        throw new ArgumentException($"Parameter '{names[0]}' must be a valid ISO-8601 UTC timestamp.");
    }

    private static IReadOnlyList<string> GetStringList(JsonElement obj, params string[] names)
    {
        if (!TryGetProperty(obj, out var elem, names) || elem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return [];
        }

        if (elem.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in elem.EnumerateArray())
            {
                var str = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ToString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    list.Add(str.Trim());
                }
            }

            return list;
        }

        if (elem.ValueKind == JsonValueKind.String)
        {
            var raw = elem.GetString() ?? string.Empty;
            return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return [];
    }
}

using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class SwarmBusToolDispatcher
{
    private static async Task<(object Payload, bool IsError)> ExecuteFlowDeckEventAppendAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var workspaceId = GetString(args, "workspace_id", "workspaceId");
        var threadId = GetString(args, "thread_id", "threadId") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(threadId))
        {
            throw new ArgumentException("flowdeck_event_append requires non-empty \"thread_id\".");
        }

        var kind = GetString(args, "kind") ?? string.Empty;
        var rawRole = (GetString(args, "role") ?? "agent").Trim().ToLowerInvariant();
        if (string.Equals(rawRole, "human", StringComparison.Ordinal))
        {
            throw new ArgumentException("flowdeck_event_append cannot impersonate role 'human' over MCP.");
        }

        var agentId = GetString(args, "agent", "agent_id", "agentId");
        var explicitTurnId = GetString(args, "turn_id", "turnId");
        var threadTitle = GetString(args, "thread_title", "threadTitle", "title");
        var issueNumber = GetOptionalInt32(args, "issue_number", "issueNumber", "issue");

        var ensuredThread = await store.CreateOrEnsureFlowDeckThreadAsync(
            new FlowDeckThreadEnsureRequest(
                Title: string.IsNullOrWhiteSpace(threadTitle)
                    ? $"FlowDeck thread {threadId.Trim()}"
                    : threadTitle.Trim(),
                WorkspaceId: workspaceId,
                ThreadId: threadId.Trim(),
                IssueNumber: issueNumber),
            ct).ConfigureAwait(false);

        FlowDeckTurnRecord turn;
        var turnDeduplicated = false;
        var existingTurn = !string.IsNullOrWhiteSpace(explicitTurnId)
            ? await store.GetFlowDeckTurnAsync(explicitTurnId.Trim(), ct).ConfigureAwait(false)
            : null;

        if (existingTurn is not null)
        {
            if (!string.Equals(existingTurn.ThreadId, ensuredThread.Thread.Id, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"FlowDeck turn '{existingTurn.Id}' belongs to thread '{existingTurn.ThreadId}', not '{ensuredThread.Thread.Id}'.");
            }

            if (string.Equals(existingTurn.Role, "human", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"flowdeck_event_append cannot append to or modify human-authored turn '{existingTurn.Id}' over MCP.");
            }

            turn = existingTurn;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(agentId))
            {
                throw new ArgumentException("flowdeck_event_append requires \"agent\" when starting a new turn.");
            }

            var started = await store.StartFlowDeckTurnAsync(
                new FlowDeckTurnStartRequest(
                    ThreadId: ensuredThread.Thread.Id,
                    AgentId: agentId.Trim(),
                    Role: rawRole,
                    WorkspaceId: ensuredThread.Thread.WorkspaceId,
                    TurnId: explicitTurnId,
                    CommandId: GetString(args, "command_id", "commandId"),
                    Family: GetString(args, "family"),
                    Model: GetString(args, "model"),
                    Adapter: GetString(args, "adapter"),
                    Status: "running",
                    WorktreeSlug: GetString(args, "worktree_slug", "worktreeSlug"),
                    SummaryMd: GetString(args, "summary_md", "summaryMd"),
                    BusMessageId: GetOptionalInt64(args, "bus_message_id", "busMessageId"),
                    Origin: "mcp"),
                ct).ConfigureAwait(false);

            turn = started.Turn!;
            if (string.Equals(turn.Role, "human", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"flowdeck_event_append cannot append to or modify human-authored turn '{turn.Id}' over MCP.");
            }

            turnDeduplicated = started.Deduplicated;
        }

        var payloadJson = ExtractFlowDeckPayloadJson(args);
        var appended = await store.AppendFlowDeckEventAsync(
            new FlowDeckEventAppendRequest(
                ThreadId: ensuredThread.Thread.Id,
                TurnId: turn.Id,
                Kind: kind,
                PayloadJson: payloadJson),
            ct).ConfigureAwait(false);

        var requestedTurnStatus = GetString(args, "turn_status", "turnStatus")?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(requestedTurnStatus) &&
            FlowDeckConstants.ValidTerminalTurnStatuses.Contains(requestedTurnStatus))
        {
            var completed = await store.CompleteFlowDeckTurnAsync(
                new FlowDeckTurnCompleteRequest(
                    TurnId: turn.Id,
                    Status: requestedTurnStatus,
                    ExitCode: GetOptionalInt32(args, "exit_code", "exitCode"),
                    SummaryMd: GetString(args, "summary_md", "summaryMd"),
                    BusMessageId: GetOptionalInt64(args, "bus_message_id", "busMessageId"),
                    WorktreeSlug: GetString(args, "worktree_slug", "worktreeSlug")),
                ct).ConfigureAwait(false);
            if (completed.Turn is not null)
            {
                turn = completed.Turn;
            }
        }

        var refreshedThread = await store.GetFlowDeckThreadAsync(ensuredThread.Thread.Id, ct).ConfigureAwait(false)
            ?? ensuredThread.Thread;

        return (new
        {
            ok = true,
            workspaceId = refreshedThread.WorkspaceId,
            thread = refreshedThread,
            turn,
            turnDeduplicated,
            @event = appended.Event
        }, false);
    }

    private static async Task<(object Payload, bool IsError)> ExecuteFlowDeckApprovalRequestAsync(
        SwarmBusStore store,
        JsonElement args,
        CancellationToken ct)
    {
        var action = (GetString(args, "action") ?? "request").Trim().ToLowerInvariant();
        var workspaceId = GetString(args, "workspace_id", "workspaceId");

        switch (action)
        {
            case "request":
            {
                var created = await store.RequestFlowDeckApprovalAsync(
                    new FlowDeckApprovalCreateRequest(
                        Kind: GetString(args, "kind") ?? string.Empty,
                        RequestedBy: GetString(args, "requested_by", "requestedBy", "agent") ?? string.Empty,
                        Title: GetString(args, "title") ?? string.Empty,
                        SubjectRef: GetString(args, "subject_ref", "subjectRef") ?? string.Empty,
                        SummaryMd: GetString(args, "summary_md", "summaryMd") ?? string.Empty,
                        WorkspaceId: workspaceId,
                        ThreadId: GetString(args, "thread_id", "threadId"),
                        TurnId: GetString(args, "turn_id", "turnId"),
                        ApprovalId: GetString(args, "approval_id", "approvalId"),
                        PayloadJson: ExtractFlowDeckPayloadJson(args),
                        TtlMinutes: GetOptionalInt32(args, "ttl_minutes", "ttlMinutes")),
                    ct).ConfigureAwait(false);
                return (created, !created.Ok);
            }

            case "status":
            {
                var approvalId = GetString(args, "approval_id", "approvalId", "id");
                if (!string.IsNullOrWhiteSpace(approvalId))
                {
                    var single = await store.GetFlowDeckApprovalAsync(approvalId.Trim(), ct).ConfigureAwait(false);
                    if (single is null)
                    {
                        return (new { ok = false, action = "status", approvalId = approvalId.Trim(), reason = "not_found" }, true);
                    }

                    return (new { ok = true, action = "status", approval = single }, false);
                }

                var listRes = await store.ListFlowDeckApprovalsAsync(
                    workspaceId: workspaceId,
                    threadId: GetString(args, "thread_id", "threadId"),
                    status: GetString(args, "status", "status_filter", "statusFilter"),
                    limit: GetOptionalInt32(args, "limit") ?? 50,
                    cancellationToken: ct).ConfigureAwait(false);
                return (new { ok = true, action = "status", workspaceId = listRes.WorkspaceId, approvals = listRes.Approvals }, false);
            }

            default:
                throw new ArgumentException(
                    $"Unsupported flowdeck_approval_request action '{action}'. Agents may only 'request' or check 'status'; approval resolution is restricted to human operators.");
        }
    }

    private static string ExtractFlowDeckPayloadJson(JsonElement args)
    {
        if (TryGetProperty(args, out var rawJsonElem, "payload_json", "payloadJson") &&
            rawJsonElem.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return rawJsonElem.ValueKind == JsonValueKind.String
                ? rawJsonElem.GetString() ?? "{}"
                : rawJsonElem.GetRawText();
        }

        if (TryGetProperty(args, out var payloadElem, "payload") &&
            payloadElem.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return payloadElem.ValueKind == JsonValueKind.String
                ? payloadElem.GetString() ?? "{}"
                : payloadElem.GetRawText();
        }

        return "{}";
    }
}

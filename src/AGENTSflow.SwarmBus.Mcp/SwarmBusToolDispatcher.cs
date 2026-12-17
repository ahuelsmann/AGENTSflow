using System.Text.Json;
using System.Text.Json.Serialization;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Mcp;

/// <summary>
/// Shared tool execution dispatcher used by both the stdio MCP server and <c>--cli</c> mode.
/// </summary>
internal static partial class SwarmBusToolDispatcher
{
    public static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    public static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    public static bool IsKnownTool(string toolName) => toolName switch
    {
        "bus_send" or
        "bus_inbox" or
        "bus_ack" or
        "bus_locks" or
        "bus_review_claim" or
        "bus_queue" or
        "bus_status" or
        "bus_wait" or
        "bus_start_work" or
        "bus_finish_work" or
        "bus_sessions" or
        "bus_project_sync" or
        "bus_ideas" or
        "bus_subtasks" or
        "bus_review_finding" or
        "flowdeck_event_append" or
        "flowdeck_approval_request" => true,
        _ => false
    };

    public static async Task<(object Payload, bool IsError)> ExecuteAsync(
        SwarmBusStore store,
        string toolName,
        JsonElement args,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);

        switch (toolName)
        {
            case "bus_send":
                return (await ExecuteSendAsync(store, args, cancellationToken).ConfigureAwait(false), false);

            case "bus_inbox":
                return (await ExecuteInboxAsync(store, args, cancellationToken).ConfigureAwait(false), false);

            case "bus_ack":
                return (await ExecuteAckAsync(store, args, cancellationToken).ConfigureAwait(false), false);

            case "bus_locks":
                return await ExecuteLocksAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "bus_review_claim":
                return (await ExecuteReviewClaimAsync(store, args, cancellationToken).ConfigureAwait(false), false);

            case "bus_queue":
                return await ExecuteQueueAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "bus_status":
                return (await ExecuteStatusAsync(store, args, cancellationToken).ConfigureAwait(false), false);

            case "bus_wait":
                return (await ExecuteWaitAsync(store, args, cancellationToken).ConfigureAwait(false), false);

            case "bus_start_work":
                var startRes = await ExecuteStartWorkAsync(store, args, cancellationToken).ConfigureAwait(false);
                return (startRes, !startRes.Ok);

            case "bus_finish_work":
                var finishRes = await ExecuteFinishWorkAsync(store, args, cancellationToken).ConfigureAwait(false);
                return (finishRes, !finishRes.Ok);

            case "bus_sessions":
                return await ExecuteSessionsAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "bus_project_sync":
                return await ExecuteProjectSyncAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "bus_ideas":
                return await ExecuteIdeasAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "bus_subtasks":
                return await ExecuteSubTasksAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "bus_review_finding":
                return await ExecuteReviewFindingAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "flowdeck_event_append":
                return await ExecuteFlowDeckEventAppendAsync(store, args, cancellationToken).ConfigureAwait(false);

            case "flowdeck_approval_request":
                return await ExecuteFlowDeckApprovalRequestAsync(store, args, cancellationToken).ConfigureAwait(false);

            default:
                throw new ArgumentException($"Unknown tool: '{toolName}'.", nameof(toolName));
        }
    }

    private static Task<SwarmSendResult> ExecuteSendAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var request = new SwarmSendRequest(
            From: GetString(args, "from", "sender") ?? string.Empty,
            To: GetString(args, "to", "recipient") ?? string.Empty,
            Topic: GetString(args, "topic") ?? string.Empty,
            Body: GetString(args, "body") ?? string.Empty,
            PrNumber: GetOptionalInt32(args, "pr", "pr_number", "prNumber"),
            IssueNumber: GetOptionalInt32(args, "issue", "issue_number", "issueNumber"),
            Priority: GetString(args, "priority"),
            ReplyToId: GetOptionalInt64(args, "reply_to", "reply_to_id", "replyToId"),
            State: GetString(args, "state"),
            Wake: GetBool(args, false, "wake"),
            CodexThreadId: GetString(args, "codex_thread_id", "codexThreadId"),
            WorkspaceId: GetString(args, "workspace_id", "workspaceId"));

        return store.SendMessageAsync(request, ct);
    }

    private static Task<SwarmInboxResult> ExecuteInboxAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var agent = GetString(args, "agent") ?? "all";
        var unreadOnly = GetBool(args, true, "unread_only", "unreadOnly");
        var limit = GetOptionalInt32(args, "limit") ?? 20;
        var workspaceId = GetString(args, "workspace_id", "workspaceId");
        return store.GetInboxAsync(agent, unreadOnly, limit, workspaceId, ct);
    }

    private static Task<SwarmAckResult> ExecuteAckAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var messageId = GetOptionalInt64(args, "message_id", "messageId", "id") ?? 0;
        var agent = GetString(args, "agent") ?? string.Empty;
        var reply = GetString(args, "reply");
        return store.AckMessageAsync(messageId, agent, reply, ct);
    }

    private static async Task<(object Payload, bool IsError)> ExecuteLocksAsync(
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
                var locks = await store.ListLocksAsync(workspaceId, ct).ConfigureAwait(false);
                var normalizedWs = string.Equals(workspaceId?.Trim(), "*", StringComparison.Ordinal)
                    ? "*"
                    : PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
                return (new { ok = true, action = "list", workspaceId = normalizedWs, locks }, false);
            }

            case "claim":
            {
                var claimRes = await store.ClaimLocksAsync(new LockClaimRequest(
                    Agent: GetString(args, "agent") ?? string.Empty,
                    Paths: GetStringList(args, "paths"),
                    PrNumber: GetOptionalInt32(args, "pr", "pr_number", "prNumber"),
                    TtlMinutes: GetOptionalInt32(args, "ttl_minutes", "ttlMinutes") ?? SwarmBusConstants.DefaultLockTtlMinutes,
                    WorkspaceId: workspaceId), ct).ConfigureAwait(false);
                return (claimRes, !claimRes.Ok);
            }

            case "release":
            {
                var releaseRes = await store.ReleaseLocksAsync(new LockReleaseRequest(
                    Agent: GetString(args, "agent"),
                    Paths: GetStringList(args, "paths"),
                    PrNumber: GetOptionalInt32(args, "pr", "pr_number", "prNumber"),
                    WorkspaceId: workspaceId), ct).ConfigureAwait(false);
                return (releaseRes, !releaseRes.Ok);
            }

            default:
                throw new ArgumentException($"Unsupported bus_locks action '{action}'. Use 'list', 'claim', or 'release'.");
        }
    }

    private static Task<ReviewClaimResult> ExecuteReviewClaimAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        IReadOnlyList<string>? writerFamilies = TryGetProperty(args, out var wfElem, "writer_families", "writerFamilies") &&
                                                wfElem.ValueKind == JsonValueKind.Array
            ? GetStringList(args, "writer_families", "writerFamilies")
            : null;

        var request = new ReviewClaimRequest(
            Action: GetString(args, "action") ?? "claim",
            Agent: GetString(args, "agent"),
            PrNumber: GetOptionalInt32(args, "pr_number", "prNumber", "pr"),
            HeadSha: GetString(args, "head_sha", "headSha", "head", "sha"),
            Role: GetString(args, "role"),
            TtlMinutes: GetOptionalInt32(args, "ttl_minutes", "ttlMinutes"),
            WorkspaceId: GetString(args, "workspace_id", "workspaceId"),
            WriterFamilies: writerFamilies,
            ReviewerFamily: GetString(args, "reviewer_family", "reviewerFamily"),
            ReviewerModel: GetString(args, "reviewer_model", "reviewerModel"),
            RiskClass: GetString(args, "risk_class", "riskClass"),
            Verdict: GetString(args, "verdict"));
        return store.ReviewClaimAsync(request, ct);
    }

    private static async Task<(object Payload, bool IsError)> ExecuteQueueAsync(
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
                var res = await store.QueueListAsync(GetString(args, "status"), workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "next":
            {
                var res = await store.QueueNextAsync(GetString(args, "agent") ?? string.Empty, workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "resume":
            {
                var issueNumber = GetOptionalInt32(args, "issue_number", "issueNumber", "issue") ?? 0;
                var owner = GetString(args, "owner", "agent") ?? string.Empty;
                var res = await store.QueueResumeAsync(issueNumber, owner, workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "release":
            {
                var issueNumber = GetOptionalInt32(args, "issue_number", "issueNumber", "issue") ?? 0;
                var res = await store.QueueReleaseAsync(issueNumber, GetString(args, "agent"), workspaceId, ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "done":
            {
                var issueNumber = GetOptionalInt32(args, "issue_number", "issueNumber", "issue") ?? 0;
                var claimedBeforeUtc = GetOptionalUtc(args, "claimed_before_utc", "claimedBeforeUtc");
                var res = await store.QueueDoneAsync(new WorkQueueDoneRequest(
                    IssueNumber: issueNumber,
                    WorkspaceId: workspaceId,
                    ExpectedStatus: GetString(args, "expected_status", "expectedStatus"),
                    ExpectedOwner: GetString(args, "expected_owner", "expectedOwner"),
                    ClaimedBeforeUtc: claimedBeforeUtc), ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "upsert":
            {
                var issueNumber = GetOptionalInt32(args, "issue_number", "issueNumber", "issue") ?? 0;
                var res = await store.QueueUpsertAsync(new WorkQueueUpsertRequest(
                    IssueNumber: issueNumber,
                    Title: GetString(args, "title"),
                    Priority: GetOptionalInt32(args, "priority"),
                    RiskClass: GetString(args, "risk_class", "riskClass"),
                    Status: GetString(args, "status") ?? "queued",
                    WorkspaceId: workspaceId), ct).ConfigureAwait(false);
                return (res, !res.Ok);
            }

            case "sync-meta":
            {
                var metaKey = GetString(args, "meta_key", "metaKey") ?? string.Empty;
                var metaValue = GetScalarString(args, "meta_value", "metaValue");
                if (metaValue is null)
                {
                    throw new ArgumentException("bus_queue sync-meta requires non-empty \"meta_value\".");
                }

                await store.SyncMetaAsync(metaKey, metaValue, workspaceId, ct).ConfigureAwait(false);
                return (new
                {
                    ok = true,
                    action = "sync-meta",
                    workspaceId = PathPatternMatcher.NormalizeWorkspaceId(workspaceId),
                    key = metaKey.Trim(),
                    value = metaValue
                }, false);
            }

            default:
                throw new ArgumentException(
                    $"Unsupported bus_queue action '{action}'. Use: list, next, resume, release, done, upsert, sync-meta.");
        }
    }

    private static Task<SwarmBusStatusSnapshot> ExecuteStatusAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var limit = GetOptionalInt32(args, "limit") ?? 15;
        var workspaceId = GetString(args, "workspace_id", "workspaceId");
        return store.GetStatusAsync(limit, workspaceId, ct);
    }

    private static Task<SwarmWaitResult> ExecuteWaitAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var request = new SwarmWaitRequest(
            Agent: GetString(args, "agent") ?? string.Empty,
            SinceId: GetOptionalInt64(args, "since_id", "sinceId") ?? 0,
            MentionsOnly: GetBool(args, false, "mentions_only", "mentionsOnly"),
            TimeoutMs: GetOptionalInt32(args, "timeout_ms", "timeoutMs") ?? SwarmBusConstants.DefaultWaitTimeoutMs,
            Limit: GetOptionalInt32(args, "limit") ?? 20,
            WorkspaceId: GetString(args, "workspace_id", "workspaceId"));
        return store.WaitForMessagesAsync(request, ct);
    }

    private static Task<SwarmStartWorkResult> ExecuteStartWorkAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var request = new SwarmStartWorkRequest(
            Agent: GetString(args, "agent") ?? string.Empty,
            Paths: GetStringList(args, "paths"),
            PrNumber: GetOptionalInt32(args, "pr", "pr_number", "prNumber"),
            TtlMinutes: GetOptionalInt32(args, "ttl_minutes", "ttlMinutes") ?? SwarmBusConstants.DefaultLockTtlMinutes,
            MessageLimit: GetOptionalInt32(args, "message_limit", "messageLimit") ?? 20,
            WorkspaceId: GetString(args, "workspace_id", "workspaceId"));
        return store.StartWorkAsync(request, ct);
    }

    private static Task<SwarmFinishWorkResult> ExecuteFinishWorkAsync(SwarmBusStore store, JsonElement args, CancellationToken ct)
    {
        var request = new SwarmFinishWorkRequest(
            Agent: GetString(args, "agent") ?? string.Empty,
            WorkspaceId: GetString(args, "workspace_id", "workspaceId"),
            Paths: GetStringList(args, "paths"),
            PrNumber: GetOptionalInt32(args, "pr", "pr_number", "prNumber"),
            LifecyclePhase: GetString(args, "lifecycle_phase", "lifecyclePhase") ?? "done",
            Decision: GetString(args, "decision"),
            CurrentSlice: GetString(args, "current_slice", "currentSlice"),
            SessionAction: GetString(args, "session_action", "sessionAction") ?? "idle",
            ReleaseLead: GetBool(args, true, "release_lead", "releaseLead"),
            ExpectedSessionId: GetString(args, "expected_session_id", "expectedSessionId"));
        return store.FinishWorkAsync(request, ct);
    }
}

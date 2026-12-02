using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Hubs;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.FlowDeck;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

public static partial class FlowDeckEndpointMappings
{
    private const int MaxApprovalIdLength = 128;
    private const int MaxSubjectRefLength = 512;
    private const int MaxTargetAgentIdLength = 128;

    private static void MapOptInCommandEndpoints(RouteGroupBuilder flowDeck)
    {
        var commands = flowDeck.MapGroup("/commands")
            .RequireCors(FlowDeckSecurityHeaders.CommandsCorsPolicyName)
            .AddEndpointFilter<FlowDeckMutationFilter>();

        commands.MapPost("/ping", HandlePingCommandAsync);
        commands.MapPost("/approvals/{approvalId}/resolve", HandleResolveApprovalCommandAsync);
        commands.MapPost("/turns", HandleDispatchTurnCommandAsync);
        commands.MapPost("/turns/{turnId}/cancel", HandleCancelTurnCommandAsync);
    }

    private static async Task<IResult> HandlePingCommandAsync(
        HttpContext httpContext,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var payload = await TryReadJsonObjectAsync<PingCommandRequest>(httpContext.Request.Body, ct);
        if (payload is null)
        {
            return Results.BadRequest(new { error = "Request body must be a valid non-null JSON object." });
        }

        if (payload.ClientCommandId is { } id &&
            (id.Length > MaxClientCommandIdLength || id.Contains('\0', StringComparison.Ordinal)))
        {
            return Results.BadRequest(new { error = "Invalid clientCommandId." });
        }

        return Results.Ok(new PingCommandResponse(
            Ok: true,
            EchoedCommandId: payload.ClientCommandId,
            ServerTimeUtc: timeProvider.GetUtcNow()));
    }

    private static async Task<IResult> HandleResolveApprovalCommandAsync(
        string approvalId,
        HttpContext httpContext,
        FlowDeckStoreAccessor storeAccessor,
        IFlowDeckLiveNotifier liveNotifier,
        CancellationToken ct)
    {
        if (!IsValidBoundedText(approvalId, MaxApprovalIdLength))
        {
            return Results.BadRequest(new { error = "Invalid approvalId." });
        }

        var payload = await TryReadJsonObjectAsync<ResolveApprovalCommandRequest>(httpContext.Request.Body, ct);
        if (payload is null)
        {
            return Results.BadRequest(new { error = "Request body must be a valid non-null JSON object." });
        }

        if (!IsValidBoundedText(payload.CommandId, MaxClientCommandIdLength))
        {
            return Results.BadRequest(new { error = "Non-empty commandId is required." });
        }

        if (payload.ExpectedVersion is null or < 1)
        {
            return Results.BadRequest(new { error = "expectedVersion must be an integer >= 1." });
        }

        if (!IsValidBoundedText(payload.ExpectedSubjectRef, MaxSubjectRefLength))
        {
            return Results.BadRequest(new { error = "Non-empty expectedSubjectRef is required." });
        }

        var rawDecision = payload.Decision?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(rawDecision) || !FlowDeckConstants.ValidApprovalResolutionDecisions.Contains(rawDecision))
        {
            return Results.BadRequest(new { error = "decision must be 'approved' or 'rejected'." });
        }

        if (payload.Note is not null && payload.Note.Contains('\0', StringComparison.Ordinal))
        {
            return Results.BadRequest(new { error = "Invalid note." });
        }

        var origin = httpContext.Request.Headers.Origin.FirstOrDefault() ?? "loopback";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{approvalId.Trim()}|{payload.ExpectedVersion.Value}|{payload.ExpectedSubjectRef.Trim()}|{rawDecision}|{payload.Note ?? string.Empty}"));
        var callerHash = Convert.ToHexStringLower(hashBytes);

        FlowDeckApprovalResolutionResult result;
        try
        {
            var store = storeAccessor.GetActiveStore();
            result = await store.ResolveFlowDeckApprovalAsync(
                approvalId: approvalId.Trim(),
                expectedVersion: payload.ExpectedVersion.Value,
                expectedSubjectRef: payload.ExpectedSubjectRef.Trim(),
                newStatus: rawDecision,
                resolvedBy: "flowdeck-human",
                note: payload.Note,
                commandId: payload.CommandId.Trim(),
                origin: origin,
                payloadHash: callerHash,
                cancellationToken: ct);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { error = ex.Message });
        }

        switch (result.Outcome)
        {
            case FlowDeckApprovalResolutionOutcome.Resolved:
            {
                var dto = FlowDeckDtoMapper.MapApprovalRecord(result.Approval!);
                await liveNotifier.NotifyAsync("approval-resolved", dto.WorkspaceId, dto.ThreadId, cancellationToken: ct);
                return Results.Ok(new ResolveApprovalCommandResponse(Ok: true, Deduplicated: result.Deduplicated, Approval: dto));
            }

            case FlowDeckApprovalResolutionOutcome.VersionConflict:
                return Results.Conflict(new { error = "Approval version conflict; reload before resolving." });

            case FlowDeckApprovalResolutionOutcome.SubjectMismatch:
                return Results.Conflict(new { error = "Approval subject reference changed and has been superseded." });

            case FlowDeckApprovalResolutionOutcome.Expired:
                return Results.Json(
                    new { error = "Approval has expired." },
                    statusCode: StatusCodes.Status410Gone);

            case FlowDeckApprovalResolutionOutcome.NotFound:
            default:
                return Results.NotFound(new { error = "Approval not found." });
        }
    }

    private static async Task<IResult> HandleDispatchTurnCommandAsync(
        HttpContext httpContext,
        FlowDeckStoreAccessor storeAccessor,
        FlowDeckTurnCoordinator coordinator,
        CancellationToken ct)
    {
        var payload = await TryReadJsonObjectAsync<DispatchTurnCommandRequest>(httpContext.Request.Body, ct);
        if (payload is null)
        {
            return Results.BadRequest(new { error = "Request body must be a valid non-null JSON object." });
        }

        if (!IsValidBoundedText(payload.CommandId, MaxClientCommandIdLength))
        {
            return Results.BadRequest(new { error = "Non-empty commandId is required." });
        }

        if (string.IsNullOrWhiteSpace(payload.PromptMarkdown) || payload.PromptMarkdown.Contains('\0', StringComparison.Ordinal))
        {
            return Results.BadRequest(new { error = "Non-empty promptMarkdown is required." });
        }

        if (!IsValidBoundedText(payload.TargetAgentId, MaxTargetAgentIdLength))
        {
            return Results.BadRequest(new { error = "Non-empty targetAgentId is required." });
        }

        if (!string.IsNullOrWhiteSpace(payload.ThreadId) && !FlowDeckHub.IsValidThreadId(payload.ThreadId.Trim()))
        {
            return Results.BadRequest(new { error = "Invalid threadId." });
        }

        string normalizedMode;
        try
        {
            normalizedMode = FlowDeckModelAllowlist.NormalizeSlice5Mode(payload.Mode);
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }

        var origin = httpContext.Request.Headers.Origin.FirstOrDefault() ?? "loopback";
        var (workingDir, repoRoot) = storeAccessor.ResolveTurnWorkingDirectory(payload.WorkspaceId, payload.WorktreeSlug);

        try
        {
            var dispatched = await coordinator.DispatchTurnAsync(
                new FlowDeckTurnDispatchCommand(
                    CommandId: payload.CommandId.Trim(),
                    TargetAgentId: payload.TargetAgentId.Trim(),
                    Mode: normalizedMode,
                    PromptMarkdown: payload.PromptMarkdown,
                    WorkingDirectory: workingDir,
                    WorkspaceId: payload.WorkspaceId,
                    ThreadId: payload.ThreadId,
                    IssueNumber: payload.IssueNumber,
                    Model: payload.Model,
                    WorktreeSlug: payload.WorktreeSlug,
                    RepositoryRootPath: repoRoot,
                    RequireIsolatedWorktree: !string.IsNullOrWhiteSpace(payload.WorktreeSlug),
                    Origin: origin),
                ct);

            var responseBody = new DispatchTurnCommandResponse(
                Ok: true,
                Deduplicated: dispatched.Deduplicated,
                Turn: FlowDeckDtoMapper.MapTurnRecord(dispatched.AgentTurn));

            return dispatched.Deduplicated
                ? Results.Ok(responseBody)
                : Results.Accepted($"/api/flowdeck/threads/{dispatched.Thread.Id}/events", responseBody);
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { error = ex.Message });
        }
    }

    private static async Task<IResult> HandleCancelTurnCommandAsync(
        string turnId,
        HttpContext httpContext,
        FlowDeckTurnCoordinator coordinator,
        CancellationToken ct)
    {
        if (!IsValidBoundedText(turnId, MaxApprovalIdLength))
        {
            return Results.BadRequest(new { error = "Invalid turnId." });
        }

        var payload = await TryReadJsonObjectAsync<CancelTurnCommandRequest>(httpContext.Request.Body, ct);
        if (payload is null)
        {
            return Results.BadRequest(new { error = "Request body must be a valid non-null JSON object." });
        }

        if (payload.CommandId is { } id && (id.Length > MaxClientCommandIdLength || id.Contains('\0', StringComparison.Ordinal)))
        {
            return Results.BadRequest(new { error = "Invalid commandId." });
        }

        var cancelResult = await coordinator.CancelTurnAsync(turnId.Trim(), ct);
        if (!cancelResult.Found || cancelResult.Turn is null)
        {
            return Results.NotFound(new { error = "Turn not found." });
        }

        return Results.Ok(new CancelTurnCommandResponse(
            Ok: true,
            Turn: FlowDeckDtoMapper.MapTurnRecord(cancelResult.Turn)));
    }

    private static bool IsValidBoundedText([NotNullWhen(true)] string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Trim().Length <= maxLength &&
        !value.Contains('\0', StringComparison.Ordinal);

    private static async Task<T?> TryReadJsonObjectAsync<T>(Stream body, CancellationToken ct)
        where T : class
    {
        var buffer = new byte[MaxCommandBodyBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await body.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        if (total == 0 || total > MaxCommandBodyBytes)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, total));
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return doc.RootElement.Deserialize<T>(CommandJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using ChatGptMcpGateway.Auth;
using ChatGptMcpGateway.Domain;

namespace ChatGptMcpGateway.Mcp;

internal sealed class McpToolExecutor
{
    private static readonly HashSet<string> SendAllowedArgs = new(StringComparer.Ordinal)
    {
        "recipient", "sender", "subject", "body", "idempotencyKey",
    };

    private static readonly HashSet<string> ListAllowedArgs = new(StringComparer.Ordinal)
    {
        "recipient", "includeAcked", "limit", "offset",
    };

    private static readonly HashSet<string> AckAllowedArgs = new(StringComparer.Ordinal)
    {
        "messageId",
    };

    private readonly IAgentNexusMailboxPort _mailboxPort;

    public McpToolExecutor(IAgentNexusMailboxPort mailboxPort)
    {
        ArgumentNullException.ThrowIfNull(mailboxPort);
        _mailboxPort = mailboxPort;
    }

    public async Task<JsonObject> ExecuteAsync(
        string toolName,
        CallerContext caller,
        JsonNode? idNode,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            return toolName switch
            {
                McpToolCatalog.SendAdvisoryToolName => await ExecuteSendAdvisoryAsync(caller, idNode, arguments, cancellationToken).ConfigureAwait(false),
                McpToolCatalog.ListMessagesToolName => await ExecuteListMessagesAsync(caller, idNode, arguments, cancellationToken).ConfigureAwait(false),
                McpToolCatalog.AckMessageToolName => await ExecuteAckMessageAsync(caller, idNode, arguments, cancellationToken).ConfigureAwait(false),
                _ => McpJsonRpcModels.BuildErrorResponse(idNode, -32602, $"Unknown advisory tool: '{toolName}'."),
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or NullReferenceException)
        {
            return McpJsonRpcModels.BuildErrorResponse(
                idNode,
                -32603,
                "Internal storage error: advisory operation could not be completed.");
        }
    }

    private async Task<JsonObject> ExecuteSendAdvisoryAsync(
        CallerContext caller,
        JsonNode? idNode,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!McpJsonRpcModels.HasOnlyAllowedProperties(arguments, SendAllowedArgs, out var unknown))
        {
            return McpJsonRpcModels.BuildErrorResponse(idNode, -32602, $"Unknown argument '{unknown}'.");
        }

        if (!McpJsonRpcModels.TryGetRequiredString(arguments, "recipient", out var recipient, out var err) ||
            !McpJsonRpcModels.TryGetOptionalString(arguments, "sender", out var requestedSender, out err) ||
            !McpJsonRpcModels.TryGetRequiredString(arguments, "subject", out var subject, out err) ||
            !McpJsonRpcModels.TryGetRequiredString(arguments, "body", out var body, out err) ||
            !McpJsonRpcModels.TryGetRequiredString(arguments, "idempotencyKey", out var idempotencyKey, out err))
        {
            return McpJsonRpcModels.BuildErrorResponse(idNode, -32602, err ?? "Invalid arguments.");
        }

        var result = await _mailboxPort.SendAdvisoryAsync(
            new SendAdvisoryRequest(caller.ActorId, recipient, requestedSender, subject, body, idempotencyKey),
            cancellationToken).ConfigureAwait(false);

        if (result.Message is null)
        {
            var errorPayload = new
            {
                ok = false,
                errorCode = result.ErrorCode,
                error = result.ErrorMessage,
                deliveryState = result.DeliveryState ?? "rejected",
                outcomeState = result.Status == SendAdvisoryStatus.OutcomeUnknown ? "outcome_unknown" : "rejected",
                httpStatus = result.Status == SendAdvisoryStatus.SenderSpoofRejected ? 403 :
                    result.Status == SendAdvisoryStatus.RateLimited ? 429 :
                    result.Status == SendAdvisoryStatus.IdempotencyConflict ? 409 :
                    result.Status == SendAdvisoryStatus.CapacityExceeded ? 507 :
                    result.Status == SendAdvisoryStatus.BusDeliveryRejected ? 502 :
                    result.Status == SendAdvisoryStatus.OutcomeUnknown ? 503 : 400,
                advisoryOnly = true,
                triggersAction = false,
                triggersWake = false,
            };
            return McpJsonRpcModels.BuildResultResponse(idNode, McpJsonRpcModels.BuildToolCallResult(errorPayload, isError: true));
        }

        var effectiveState = result.DeliveryState ?? (result.Message.IsAcked ? "acked" : "accepted");
        var successPayload = new
        {
            ok = true,
            messageId = result.Message.MessageId,
            sender = result.Message.Sender,
            recipient = result.Message.Recipient,
            subject = result.Message.Subject,
            body = result.Message.Body,
            idempotencyKeyHmacSha256 = result.Message.IdempotencyKeyHmacSha256,
            createdAtUtc = result.Message.CreatedAtUtc,
            deduplicated = result.Status == SendAdvisoryStatus.Deduplicated,
            deliveryState = effectiveState,
            outcomeState = effectiveState,
            storedInMailbox = true,
            busCommitted = true,
            recipientAcked = result.Message.IsAcked,
            simulatedRelayOnly = true,
            busDeliveryId = result.Message.BusDeliveryId,
            busCommitId = result.Message.BusCommitId,
            ackedAtUtc = result.Message.AckedAtUtc,
            redactionsApplied = result.Message.RedactionCount > 0,
            redactionCount = result.Message.RedactionCount,
            advisoryOnly = result.AdvisoryOnly,
            triggersAction = result.TriggersAction,
            triggersWake = result.TriggersWake,
        };
        return McpJsonRpcModels.BuildResultResponse(idNode, McpJsonRpcModels.BuildToolCallResult(successPayload, isError: false));
    }

    private async Task<JsonObject> ExecuteListMessagesAsync(
        CallerContext caller,
        JsonNode? idNode,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!McpJsonRpcModels.HasOnlyAllowedProperties(arguments, ListAllowedArgs, out var unknown))
        {
            return McpJsonRpcModels.BuildErrorResponse(idNode, -32602, $"Unknown argument '{unknown}'.");
        }

        if (!McpJsonRpcModels.TryGetOptionalString(arguments, "recipient", out var requestedRecipient, out var err) ||
            !McpJsonRpcModels.TryGetOptionalBool(arguments, "includeAcked", defaultValue: true, out var includeAcked, out err) ||
            !McpJsonRpcModels.TryGetOptionalIntInRange(arguments, "limit", minValue: 1, defaultValue: null, out var limit, out err) ||
            !McpJsonRpcModels.TryGetOptionalIntInRange(arguments, "offset", minValue: 0, defaultValue: 0, out var offset, out err))
        {
            return McpJsonRpcModels.BuildErrorResponse(idNode, -32602, err ?? "Invalid arguments.");
        }

        var result = await _mailboxPort.ListMessagesAsync(
            new ListMessagesRequest(caller.ActorId, requestedRecipient, includeAcked, limit, offset ?? 0),
            cancellationToken).ConfigureAwait(false);

        if (result.Status == ListMessagesStatus.ForbiddenRecipient)
        {
            var errorPayload = new
            {
                ok = false,
                errorCode = result.ErrorCode,
                error = result.ErrorMessage,
                httpStatus = 403,
                advisoryOnly = true,
                triggersAction = false,
                triggersWake = false,
            };
            return McpJsonRpcModels.BuildResultResponse(idNode, McpJsonRpcModels.BuildToolCallResult(errorPayload, isError: true));
        }

        var items = result.Messages.Select(m => new
        {
            messageId = m.MessageId,
            sender = m.Sender,
            recipient = m.Recipient,
            subject = m.Subject,
            body = m.Body,
            idempotencyKeyHmacSha256 = m.IdempotencyKeyHmacSha256,
            busDeliveryId = m.BusDeliveryId,
            createdAtUtc = m.CreatedAtUtc,
            deliveryState = m.IsAcked ? "acked" : "accepted",
            outcomeState = m.IsAcked ? "acked" : "accepted",
            storedInMailbox = true,
            busCommitted = true,
            recipientAcked = m.IsAcked,
            isAcked = m.IsAcked,
            ackedAtUtc = m.AckedAtUtc,
            busCommitId = m.BusCommitId,
            redactionCount = m.RedactionCount,
            advisoryOnly = m.AdvisoryOnly,
            triggersAction = m.TriggersAction,
            triggersWake = m.TriggersWake,
        }).ToList();

        var successPayload = new
        {
            ok = true,
            recipient = result.Recipient,
            count = items.Count,
            totalCount = result.TotalCount,
            offset = result.Offset,
            hasMore = result.HasMore,
            messages = items,
            advisoryOnly = result.AdvisoryOnly,
            triggersAction = result.TriggersAction,
            triggersWake = result.TriggersWake,
        };
        return McpJsonRpcModels.BuildResultResponse(idNode, McpJsonRpcModels.BuildToolCallResult(successPayload, isError: false));
    }

    private async Task<JsonObject> ExecuteAckMessageAsync(
        CallerContext caller,
        JsonNode? idNode,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        if (!McpJsonRpcModels.HasOnlyAllowedProperties(arguments, AckAllowedArgs, out var unknown))
        {
            return McpJsonRpcModels.BuildErrorResponse(idNode, -32602, $"Unknown argument '{unknown}'.");
        }

        if (!McpJsonRpcModels.TryGetRequiredString(arguments, "messageId", out var messageId, out var err))
        {
            return McpJsonRpcModels.BuildErrorResponse(idNode, -32602, err ?? "Invalid arguments.");
        }

        var result = await _mailboxPort.AckMessageAsync(
            new AckMessageRequest(caller.ActorId, messageId),
            cancellationToken).ConfigureAwait(false);

        if (result.Status is not (AckMessageStatus.Acked or AckMessageStatus.AlreadyAcked))
        {
            var httpStatus = result.Status switch
            {
                AckMessageStatus.NotFoundOrForbidden => 404,
                AckMessageStatus.BusCommitRejected => 502,
                AckMessageStatus.OutcomeUnknown => 503,
                _ => 400,
            };

            var errorPayload = new
            {
                ok = false,
                messageId = result.MessageId,
                outcomeState = result.OutcomeState,
                errorCode = result.ErrorCode,
                error = result.ErrorMessage,
                httpStatus,
                advisoryOnly = true,
                triggersAction = false,
                triggersWake = false,
            };
            return McpJsonRpcModels.BuildResultResponse(idNode, McpJsonRpcModels.BuildToolCallResult(errorPayload, isError: true));
        }

        var successPayload = new
        {
            ok = true,
            messageId = result.MessageId,
            recipient = result.Recipient,
            acked = true,
            alreadyAcked = result.Status == AckMessageStatus.AlreadyAcked,
            deliveryState = "acked",
            storedInMailbox = true,
            busCommitted = true,
            recipientAcked = true,
            outcomeState = result.OutcomeState ?? "acked",
            ackedAtUtc = result.AckedAtUtc,
            busCommitId = result.BusCommitId,
            advisoryOnly = result.AdvisoryOnly,
            triggersAction = result.TriggersAction,
            triggersWake = result.TriggersWake,
        };
        return McpJsonRpcModels.BuildResultResponse(idNode, McpJsonRpcModels.BuildToolCallResult(successPayload, isError: false));
    }
}

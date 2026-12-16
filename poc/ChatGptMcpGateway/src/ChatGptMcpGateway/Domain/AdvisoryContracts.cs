namespace ChatGptMcpGateway.Domain;

internal sealed record SendAdvisoryRequest(
    string CallerActorId,
    string Recipient,
    string? RequestedSender,
    string Subject,
    string Body,
    string IdempotencyKey);

internal enum SendAdvisoryStatus
{
    Created,
    Deduplicated,
    ValidationFailed,
    SenderSpoofRejected,
    IdempotencyConflict,
    RateLimited,
    CapacityExceeded,
    BusDeliveryRejected,
    OutcomeUnknown,
}

internal sealed record SendAdvisoryResult
{
    public required SendAdvisoryStatus Status { get; init; }

    public AdvisoryMessage? Message { get; init; }

    public string? DeliveryState { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public bool AdvisoryOnly { get; init; } = true;

    public bool TriggersAction { get; init; }

    public bool TriggersWake { get; init; }
}

internal sealed record ListMessagesRequest(
    string CallerActorId,
    string? RequestedRecipient,
    bool IncludeAcked = true,
    int? Limit = null,
    int Offset = 0);

internal enum ListMessagesStatus
{
    Ok,
    ForbiddenRecipient,
}

internal sealed record ListMessagesResult
{
    public required ListMessagesStatus Status { get; init; }

    public required string Recipient { get; init; }

    public IReadOnlyList<AdvisoryMessage> Messages { get; init; } = [];

    public int TotalCount { get; init; }

    public int Offset { get; init; }

    public bool HasMore { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public bool AdvisoryOnly { get; init; } = true;

    public bool TriggersAction { get; init; }

    public bool TriggersWake { get; init; }
}

internal sealed record AckMessageRequest(
    string CallerActorId,
    string MessageId);

internal enum AckMessageStatus
{
    Acked,
    AlreadyAcked,
    NotFoundOrForbidden,
    ValidationFailed,
    BusCommitRejected,
    OutcomeUnknown,
}

internal sealed record AckMessageResult
{
    public required AckMessageStatus Status { get; init; }

    public string? MessageId { get; init; }

    public string? Recipient { get; init; }

    public DateTimeOffset? AckedAtUtc { get; init; }

    public string? BusCommitId { get; init; }

    public string? OutcomeState { get; init; }

    public string? ErrorCode { get; init; }

    public string? ErrorMessage { get; init; }

    public bool AdvisoryOnly { get; init; } = true;

    public bool TriggersAction { get; init; }

    public bool TriggersWake { get; init; }
}

namespace ChatGptMcpGateway.Domain;

internal sealed record AdvisoryMessage
{
    public required string MessageId { get; init; }

    public required string Sender { get; init; }

    public required string Recipient { get; init; }

    public required string Subject { get; init; }

    public required string Body { get; init; }

    public required string IdempotencyKeyHmacSha256 { get; init; }

    public required string PayloadHmacSha256 { get; init; }

    public required string BusDeliveryId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    public bool IsAcked { get; init; }

    public DateTimeOffset? AckedAtUtc { get; init; }

    public string? BusCommitId { get; init; }

    public int RedactionCount { get; init; }

    public bool AdvisoryOnly { get; init; } = true;

    public bool TriggersAction { get; init; }

    public bool TriggersWake { get; init; }
}

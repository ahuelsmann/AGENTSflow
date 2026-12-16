namespace ChatGptMcpGateway.Domain;

internal sealed record SimulatedBusSendRequest(
    string MessageId,
    string Recipient,
    string Sender,
    DateTimeOffset RequestedAtUtc);

internal sealed record SimulatedBusDeliveryResult(
    bool Accepted,
    string? DeliveryId,
    string DeliveryState,
    DateTimeOffset? AcceptedAtUtc,
    string? FailureReason);

internal sealed record SimulatedBusDeliveryRecord(
    string DeliveryId,
    string MessageId,
    string Recipient,
    string Sender,
    string DeliveryState,
    DateTimeOffset AcceptedAtUtc);

internal sealed record SimulatedBusAckRequest(
    string MessageId,
    string Recipient,
    string Sender,
    DateTimeOffset RequestedAtUtc);

internal sealed record SimulatedBusCommitResult(
    bool Committed,
    string? CommitId,
    DateTimeOffset? CommittedAtUtc,
    string? FailureReason);

internal sealed record SimulatedBusCommitRecord(
    string CommitId,
    string MessageId,
    string Recipient,
    string Sender,
    DateTimeOffset CommittedAtUtc);

internal interface ISimulatedSwarmBus
{
    Task<SimulatedBusDeliveryResult> RecordAdvisoryAcceptedAsync(
        SimulatedBusSendRequest request,
        CancellationToken cancellationToken);

    Task<SimulatedBusCommitResult> CommitAckAsync(
        SimulatedBusAckRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SimulatedBusCommitRecord>> GetCommittedAcksAsync(
        CancellationToken cancellationToken);
}

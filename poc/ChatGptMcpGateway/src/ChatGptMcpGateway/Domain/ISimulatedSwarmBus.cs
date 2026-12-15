namespace ChatGptMcpGateway.Domain;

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
    Task<SimulatedBusCommitResult> CommitAckAsync(
        SimulatedBusAckRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SimulatedBusCommitRecord>> GetCommittedAcksAsync(
        CancellationToken cancellationToken);
}

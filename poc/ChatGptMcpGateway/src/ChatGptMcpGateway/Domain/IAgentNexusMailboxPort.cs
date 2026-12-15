namespace ChatGptMcpGateway.Domain;

internal interface IAgentNexusMailboxPort
{
    Task<SendAdvisoryResult> SendAdvisoryAsync(
        SendAdvisoryRequest request,
        CancellationToken cancellationToken);

    Task<ListMessagesResult> ListMessagesAsync(
        ListMessagesRequest request,
        CancellationToken cancellationToken);

    Task<AckMessageResult> AckMessageAsync(
        AckMessageRequest request,
        CancellationToken cancellationToken);
}

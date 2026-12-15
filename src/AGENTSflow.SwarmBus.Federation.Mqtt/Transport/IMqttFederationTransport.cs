namespace AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

/// <summary>
/// MQTT 5 message envelope passed across <see cref="IMqttFederationTransport"/>.
/// </summary>
public sealed record MqttFederationMessage(
    string Topic,
    string PayloadJson,
    int QualityOfService = 1,
    bool Retain = false,
    string? ResponseTopic = null,
    string? CorrelationData = null,
    uint? MessageExpirySeconds = null);

/// <summary>
/// Connection parameters passed to <see cref="IMqttFederationTransport.ConnectAsync"/>.
/// </summary>
public sealed record MqttTransportConnectOptions(
    string BrokerHost,
    int BrokerPort,
    bool UseTls,
    string ClientId,
    string? Username = null,
    string? Password = null,
    bool CleanStart = false,
    uint SessionExpirySeconds = 3600,
    MqttFederationMessage? LastWill = null);

/// <summary>
/// Testable abstraction over MQTT 5 client transport, enabling deterministic 100% unit testing
/// without requiring a live MQTT broker.
/// </summary>
public interface IMqttFederationTransport : IAsyncDisposable
{
    bool IsConnected { get; }

    void SetMessageHandler(Func<MqttFederationMessage, Task>? handler);

    Task ConnectAsync(MqttTransportConnectOptions options, CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);

    Task DisconnectAsync(bool publishWill, CancellationToken cancellationToken = default) =>
        DisconnectAsync(cancellationToken);

    Task SubscribeAsync(IReadOnlyList<string> topicFilters, CancellationToken cancellationToken = default);

    Task PublishAsync(MqttFederationMessage message, CancellationToken cancellationToken = default);
}

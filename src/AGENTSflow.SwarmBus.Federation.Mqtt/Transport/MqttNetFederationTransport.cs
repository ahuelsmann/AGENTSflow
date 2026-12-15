using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Authentication;
using System.Text;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

/// <summary>
/// Production <see cref="IMqttFederationTransport"/> implementation backed by <c>MQTTnet</c> 5.x,
/// using MQTT 5.0, TLS 1.3 for non-loopback brokers, QoS 1, Last Will &amp; Testament,
/// ResponseTopic/CorrelationData, and strict SUBACK/PUBACK refusal enforcement.
/// </summary>
public sealed class MqttNetFederationTransport : IMqttFederationTransport
{
    private readonly IMqttClient _client;
    private Func<MqttFederationMessage, Task>? _messageHandler;
    private bool _disposed;

    public MqttNetFederationTransport()
        : this(new MqttClientFactory().CreateMqttClient())
    {
    }

    internal MqttNetFederationTransport(IMqttClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _client.ApplicationMessageReceivedAsync += OnApplicationMessageReceivedAsync;
    }

    public bool IsConnected => !_disposed && _client.IsConnected;

    public void SetMessageHandler(Func<MqttFederationMessage, Task>? handler)
    {
        _messageHandler = handler;
    }

    [SuppressMessage(
        "Security",
        "CA5398:Avoid hardcoding SslProtocols values",
        Justification = "ADR-0007 mandates TLS 1.3 for MQTT 5 team federation transport.")]
    public async Task ConnectAsync(MqttTransportConnectOptions options, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(options);

        if (!options.UseTls && !MqttFederationOptions.IsLoopbackHost(options.BrokerHost))
        {
            throw new InvalidOperationException(
                $"Plaintext MQTT (UseTls=false) is forbidden for non-loopback broker host '{options.BrokerHost}'. TLS 1.3 is required.");
        }

        var builder = new MqttClientOptionsBuilder()
            .WithClientId(options.ClientId)
            .WithTcpServer(options.BrokerHost, options.BrokerPort)
            .WithProtocolVersion(MqttProtocolVersion.V500)
            .WithCleanStart(options.CleanStart)
            .WithSessionExpiryInterval(options.SessionExpirySeconds);

        if (!string.IsNullOrEmpty(options.Username))
        {
            builder.WithCredentials(options.Username, options.Password);
        }

        if (options.UseTls)
        {
            builder.WithTlsOptions(tls =>
            {
                tls.UseTls(true);
                tls.WithSslProtocols(SslProtocols.Tls13);
            });
        }
        else
        {
            builder.WithTlsOptions(tls => tls.UseTls(false));
        }

        if (options.LastWill is { } will)
        {
            builder
                .WithWillTopic(will.Topic)
                .WithWillPayload(will.PayloadJson)
                .WithWillRetain(will.Retain)
                .WithWillQualityOfServiceLevel(ToQosLevel(will.QualityOfService))
                .WithWillPayloadFormatIndicator(MqttPayloadFormatIndicator.CharacterData);
        }

        await _client.ConnectAsync(builder.Build(), cancellationToken).ConfigureAwait(false);
    }

    public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
        DisconnectAsync(publishWill: false, cancellationToken);

    public async Task DisconnectAsync(bool publishWill, CancellationToken cancellationToken = default)
    {
        if (_disposed || !_client.IsConnected)
        {
            return;
        }

        var disconnectOptions = new MqttClientDisconnectOptionsBuilder()
            .WithReason(publishWill
                ? MqttClientDisconnectOptionsReason.DisconnectWithWillMessage
                : MqttClientDisconnectOptionsReason.NormalDisconnection)
            .Build();

        await _client.DisconnectAsync(disconnectOptions, cancellationToken).ConfigureAwait(false);
    }

    public async Task SubscribeAsync(IReadOnlyList<string> topicFilters, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(topicFilters);
        if (topicFilters.Count == 0)
        {
            return;
        }

        var subscribeBuilder = new MqttClientSubscribeOptionsBuilder();
        foreach (var filter in topicFilters)
        {
            subscribeBuilder.WithTopicFilter(filter, MqttQualityOfServiceLevel.AtLeastOnce);
        }

        var subResult = await _client.SubscribeAsync(subscribeBuilder.Build(), cancellationToken).ConfigureAwait(false);
        foreach (var item in subResult.Items)
        {
            if (item.ResultCode is not (
                MqttClientSubscribeResultCode.GrantedQoS0 or
                MqttClientSubscribeResultCode.GrantedQoS1 or
                MqttClientSubscribeResultCode.GrantedQoS2))
            {
                throw new InvalidOperationException(
                    $"MQTT broker refused subscription to '{item.TopicFilter.Topic}' with reason '{item.ResultCode}'.");
            }
        }
    }

    public async Task PublishAsync(MqttFederationMessage message, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(message);

        var msgBuilder = new MqttApplicationMessageBuilder()
            .WithTopic(message.Topic)
            .WithPayload(message.PayloadJson)
            .WithQualityOfServiceLevel(ToQosLevel(message.QualityOfService))
            .WithRetainFlag(message.Retain)
            .WithPayloadFormatIndicator(MqttPayloadFormatIndicator.CharacterData);

        if (!string.IsNullOrWhiteSpace(message.ResponseTopic))
        {
            msgBuilder.WithResponseTopic(message.ResponseTopic);
        }

        if (!string.IsNullOrWhiteSpace(message.CorrelationData))
        {
            msgBuilder.WithCorrelationData(Encoding.UTF8.GetBytes(message.CorrelationData));
        }

        if (message.MessageExpirySeconds.HasValue && message.MessageExpirySeconds.Value > 0)
        {
            msgBuilder.WithMessageExpiryInterval(message.MessageExpirySeconds.Value);
        }

        var pubResult = await _client.PublishAsync(msgBuilder.Build(), cancellationToken).ConfigureAwait(false);
        if (!pubResult.IsSuccess)
        {
            throw new InvalidOperationException(
                $"MQTT broker rejected publish to '{message.Topic}' with reason '{pubResult.ReasonCode}'.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _client.ApplicationMessageReceivedAsync -= OnApplicationMessageReceivedAsync;
        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation on disposal.
        }
        finally
        {
            _client.Dispose();
        }
    }

    private Task OnApplicationMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        var handler = _messageHandler;
        if (handler is null)
        {
            return Task.CompletedTask;
        }

        var appMsg = args.ApplicationMessage;
        var payloadBytes = appMsg.Payload.IsEmpty ? [] : appMsg.Payload.ToArray();
        var payloadJson = Encoding.UTF8.GetString(payloadBytes);
        var correlation = appMsg.CorrelationData is { Length: > 0 }
            ? Encoding.UTF8.GetString(appMsg.CorrelationData)
            : null;

        var message = new MqttFederationMessage(
            Topic: appMsg.Topic ?? string.Empty,
            PayloadJson: payloadJson,
            QualityOfService: (int)appMsg.QualityOfServiceLevel,
            Retain: appMsg.Retain,
            ResponseTopic: appMsg.ResponseTopic,
            CorrelationData: correlation,
            MessageExpirySeconds: appMsg.MessageExpiryInterval > 0 ? appMsg.MessageExpiryInterval : null);

        return handler(message);
    }

    private static MqttQualityOfServiceLevel ToQosLevel(int qos) =>
        qos switch
        {
            0 => MqttQualityOfServiceLevel.AtMostOnce,
            2 => MqttQualityOfServiceLevel.ExactlyOnce,
            _ => MqttQualityOfServiceLevel.AtLeastOnce,
        };
}

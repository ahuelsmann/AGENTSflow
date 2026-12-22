using System.Collections.Concurrent;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

namespace AGENTSflow.SwarmBus.Federation.Tests;

internal static class TestFederationPeers
{
    public static (
        IReadOnlyDictionary<string, TrustedPeerConfig> TrustedPeers,
        string HomePrivateKey,
        string PeerPrivateKey) CreateKeyRing()
    {
        var (homePriv, homePub) = FederationEnvelopeSigner.CreateP256KeyPair();
        var (peerPriv, peerPub) = FederationEnvelopeSigner.CreateP256KeyPair();
        var peers = new Dictionary<string, TrustedPeerConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["home-01"] = new("home-01", "maintainer-home", "ecdsa:home-01", homePub),
            ["peer-02"] = new("peer-02", "collaborator-b", "ecdsa:peer-02", peerPub),
        };
        return (peers, homePriv, peerPriv);
    }
}

internal sealed class TempFederationBusFixture : IDisposable
{
    public string RootPath { get; }
    public string DbPath { get; }

    public TempFederationBusFixture()
    {
        RootPath = Path.Combine(Path.GetTempPath(), "agentsflow-fed-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(RootPath);
        DbPath = Path.Combine(RootPath, "swarm-bus-v2.db");
    }

    public SwarmBusStore CreateStore(TimeProvider? timeProvider = null) =>
        new(DbPath, new SwarmBusStoreOptions { TimeProvider = timeProvider ?? TimeProvider.System });

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootPath))
            {
                Directory.Delete(RootPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup on Windows.
        }
    }
}

/// <summary>
/// Clock that only moves on <see cref="Advance"/>. Its timers follow the same clock, so a slow test machine
/// can never trigger a timeout.
/// </summary>
internal sealed class MutableTestTimeProvider : TimeProvider
{
    private readonly object _timerGate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _utcNow;

    public MutableTestTimeProvider(DateTimeOffset? initialUtc = null)
    {
        _utcNow = initialUtc ?? new DateTimeOffset(2026, 12, 15, 13, 0, 0, TimeSpan.Zero);
    }

    /// <summary>Real time spent on every clock read; imitates a very slow machine while the test clock stands still.</summary>
    public TimeSpan RealDelayPerRead { get; set; }

    public override DateTimeOffset GetUtcNow()
    {
        if (RealDelayPerRead > TimeSpan.Zero)
        {
            Thread.Sleep(RealDelayPerRead);
        }

        return _utcNow;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        List<ManualTimer> due;
        lock (_timerGate)
        {
            _utcNow = _utcNow.Add(delta);
            due = _timers.Where(t => t.DueUtc <= _utcNow).ToList();
            foreach (var timer in due)
            {
                _timers.Remove(timer);
            }
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    /// <summary>One-shot timer; periodic timers are not needed by the federation code and are rejected.</summary>
    private sealed class ManualTimer(MutableTestTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset DueUtc { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan)
            {
                throw new NotSupportedException("Only one-shot timers are supported.");
            }

            lock (owner._timerGate)
            {
                owner._timers.Remove(this);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    DueUtc = owner._utcNow.Add(dueTime);
                    owner._timers.Add(this);
                }
            }

            return true;
        }

        public void Dispose()
        {
            lock (owner._timerGate)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// Deterministic in-memory MQTT 5 broker hub supporting retained messages, topic filter matching,
/// Last Will delivery on unexpected disconnect, and multi-client bridge testing.
/// </summary>
internal sealed class InMemoryMqttFederationHub
{
    private readonly ConcurrentDictionary<string, ClientRegistration> _clients = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, MqttFederationMessage> _retained = new(StringComparer.Ordinal);

    public IMqttFederationTransport CreateClientTransport() => new HubTransport(this);

    public IReadOnlyList<MqttFederationMessage> GetRetainedMessages() =>
        _retained.Values.ToList();

    public async Task SimulateUnexpectedDisconnectAsync(string clientId)
    {
        if (_clients.TryGetValue(clientId, out var reg))
        {
            reg.SetConnected(false);
            if (reg.ConnectOptions?.LastWill is { } will)
            {
                await RoutePublishAsync(will).ConfigureAwait(false);
            }
        }
    }

    private void RegisterClient(string clientId, HubTransport transport, MqttTransportConnectOptions options)
    {
        var reg = new ClientRegistration(transport, options);
        reg.SetConnected(true);
        _clients[clientId] = reg;
    }

    private async Task SubscribeClientAsync(string clientId, IReadOnlyList<string> filters)
    {
        if (!_clients.TryGetValue(clientId, out var reg))
        {
            return;
        }

        reg.AddFilters(filters);

        // Replay matching retained messages immediately upon subscription (MQTT 5 retained semantics).
        foreach (var retainedMsg in _retained.Values)
        {
            if (filters.Any(f => TopicMatchesFilter(retainedMsg.Topic, f)))
            {
                await reg.DeliverAsync(retainedMsg).ConfigureAwait(false);
            }
        }
    }

    private async Task RoutePublishAsync(MqttFederationMessage message)
    {
        if (message.Retain)
        {
            _retained[message.Topic] = message;
        }

        foreach (var client in _clients.Values)
        {
            if (!client.IsConnected)
            {
                continue;
            }

            if (client.MatchesAnyFilter(message.Topic))
            {
                await client.DeliverAsync(message).ConfigureAwait(false);
            }
        }
    }

    private static bool TopicMatchesFilter(string topic, string filter)
    {
        var topicParts = topic.Split('/');
        var filterParts = filter.Split('/');

        for (var i = 0; i < filterParts.Length; i++)
        {
            if (filterParts[i] == "#")
            {
                return true;
            }

            if (i >= topicParts.Length)
            {
                return false;
            }

            if (filterParts[i] != "+" && !string.Equals(filterParts[i], topicParts[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return topicParts.Length == filterParts.Length;
    }

    private sealed class ClientRegistration
    {
        private readonly HubTransport _transport;
        private readonly HashSet<string> _filters = new(StringComparer.Ordinal);
        private readonly object _gate = new();

        public ClientRegistration(HubTransport transport, MqttTransportConnectOptions options)
        {
            _transport = transport;
            ConnectOptions = options;
        }

        public MqttTransportConnectOptions ConnectOptions { get; }
        public bool IsConnected { get; private set; }

        public void SetConnected(bool value) => IsConnected = value;

        public void AddFilters(IEnumerable<string> filters)
        {
            lock (_gate)
            {
                foreach (var f in filters)
                {
                    _filters.Add(f);
                }
            }
        }

        public bool MatchesAnyFilter(string topic)
        {
            lock (_gate)
            {
                return _filters.Any(f => TopicMatchesFilter(topic, f));
            }
        }

        public Task DeliverAsync(MqttFederationMessage message) => _transport.DeliverInboundAsync(message);
    }

    internal sealed class HubTransport : IMqttFederationTransport
    {
        private readonly InMemoryMqttFederationHub _hub;
        private Func<MqttFederationMessage, Task>? _handler;
        private string? _clientId;

        public HubTransport(InMemoryMqttFederationHub hub)
        {
            _hub = hub;
        }

        public bool IsConnected { get; private set; }
        public bool? LastDisconnectPublishWill { get; private set; }
        public MqttTransportConnectOptions? LastConnectOptions { get; private set; }
        public List<MqttFederationMessage> PublishedMessages { get; } = [];
        public List<string> SubscribedFilters { get; } = [];

        public void SetMessageHandler(Func<MqttFederationMessage, Task>? handler) => _handler = handler;

        public Task ConnectAsync(MqttTransportConnectOptions options, CancellationToken cancellationToken = default)
        {
            LastConnectOptions = options;
            _clientId = options.ClientId;
            IsConnected = true;
            _hub.RegisterClient(options.ClientId, this, options);
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default) =>
            DisconnectAsync(publishWill: false, cancellationToken);

        public Task DisconnectAsync(bool publishWill, CancellationToken cancellationToken = default)
        {
            LastDisconnectPublishWill = publishWill;
            IsConnected = false;
            if (_clientId is not null && _hub._clients.TryGetValue(_clientId, out var reg))
            {
                reg.SetConnected(false);
            }

            return Task.CompletedTask;
        }

        public Task SubscribeAsync(IReadOnlyList<string> topicFilters, CancellationToken cancellationToken = default)
        {
            SubscribedFilters.AddRange(topicFilters);
            return _clientId is not null
                ? _hub.SubscribeClientAsync(_clientId, topicFilters)
                : Task.CompletedTask;
        }

        public Task PublishAsync(MqttFederationMessage message, CancellationToken cancellationToken = default)
        {
            if (!IsConnected)
            {
                throw new InvalidOperationException("Transport is disconnected.");
            }

            PublishedMessages.Add(message);
            return _hub.RoutePublishAsync(message);
        }

        public Task DeliverInboundAsync(MqttFederationMessage message) =>
            _handler is not null ? _handler(message) : Task.CompletedTask;

        public ValueTask DisposeAsync()
        {
            IsConnected = false;
            return ValueTask.CompletedTask;
        }
    }
}

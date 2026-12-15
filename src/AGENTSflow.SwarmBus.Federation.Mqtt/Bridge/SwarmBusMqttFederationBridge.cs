using System.Collections.Concurrent;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Coordination;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;
using MQTTnet.Exceptions;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Bridge;

/// <summary>
/// Opt-in MQTT 5 federation bridge mirroring allowlisted <see cref="SwarmBusStore"/> coordination
/// metadata across machines with TLS 1.3 transport enforcement, signed envelopes, deny-by-default ACLs,
/// fail-closed payload redaction, Last Will presence, and untrusted foreign event ingestion.
/// </summary>
public sealed partial class SwarmBusMqttFederationBridge : IAsyncDisposable
{
    private readonly SwarmBusStore _store;
    private readonly IMqttFederationTransport _transport;
    private readonly MqttFederationOptions _options;
    private readonly FederationAccessPolicy _accessPolicy;
    private readonly FederationEnvelopeSigner _signer;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, (FederationProjectStateProjection Projection, DateTimeOffset TimestampUtc)> _mirroredStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, FederationPresencePayload> _peerPresence = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _lastMirroredEventIds = new(StringComparer.OrdinalIgnoreCase);
    private long _acceptedInboundCount;
    private long _rejectedInboundCount;
    private string? _lastRejectedReason;
    private bool _disposed;

    public SwarmBusMqttFederationBridge(
        SwarmBusStore store,
        IMqttFederationTransport transport,
        MqttFederationOptions options,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(options);

        _store = store;
        _transport = transport;
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _accessPolicy = new FederationAccessPolicy(options);
        _signer = new FederationEnvelopeSigner(options, _timeProvider);
        LockCoordinator = new HomeAuthorityLockCoordinator(store, transport, options, _timeProvider);
        _transport.SetMessageHandler(HandleInboundMessageAsync);
    }

    public bool IsEnabled => _options.Enabled;
    public bool IsConnected => _transport.IsConnected;
    public HomeAuthorityLockCoordinator LockCoordinator { get; }
    public long AcceptedInboundCount => Interlocked.Read(ref _acceptedInboundCount);
    public long RejectedInboundCount => Interlocked.Read(ref _rejectedInboundCount);
    public string? LastRejectedReason => Volatile.Read(ref _lastRejectedReason);

    public FederationProjectStateProjection? GetMirroredProjectState(string workspaceId) =>
        _mirroredStates.TryGetValue(PathPatternMatcher.NormalizeWorkspaceId(workspaceId), out var state)
            ? state.Projection
            : null;

    public IReadOnlyList<FederationPresencePayload> GetPeerPresence(string workspaceId)
    {
        var prefix = PathPatternMatcher.NormalizeWorkspaceId(workspaceId) + ":";
        return _peerPresence
            .Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value)
            .OrderBy(p => p.NodeId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Starts the bridge when <see cref="MqttFederationOptions.Enabled"/> is <c>true</c>.
    /// Disabled configurations return without connecting. Validates TLS 1.3, keys, and allowlists fail-closed before connecting.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _options.Validate();

        if (!_options.Enabled)
        {
            return;
        }

        var workspaces = _options.GetNormalizedAllowedWorkspaces();
        var primaryWorkspace = workspaces[0];
        // Share the exact connect timestamp between LWT and online presence so LWT is never discarded as older than online.
        var connectTimestamp = _timeProvider.GetUtcNow();
        var lwtMessage = BuildPresenceMessage(primaryWorkspace, status: "offline", connectTimestamp);

        var connectOptions = new MqttTransportConnectOptions(
            BrokerHost: _options.BrokerHost,
            BrokerPort: _options.BrokerPort,
            UseTls: _options.UseTls,
            ClientId: $"agentsflow-{_options.TeamId}-{_options.NodeId}".ToLowerInvariant(),
            Username: _options.Username,
            Password: _options.Password,
            CleanStart: false,
            SessionExpirySeconds: _options.SessionExpirySeconds,
            LastWill: lwtMessage);

        await _transport.ConnectAsync(connectOptions, cancellationToken).ConfigureAwait(false);
        try
        {
            var filters = BuildSubscriptionFilters(workspaces);
            await _transport.SubscribeAsync(filters, cancellationToken).ConfigureAwait(false);

            foreach (var workspace in workspaces)
            {
                var onlinePresence = BuildPresenceMessage(workspace, status: "online", connectTimestamp);
                await _transport.PublishAsync(onlinePresence, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            var anyCleanupFailed = false;
            using var publishCleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            foreach (var workspace in workspaces)
            {
                try
                {
                    await _transport.PublishAsync(BuildPresenceMessage(workspace, status: "offline"), publishCleanupCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or MqttCommunicationException)
                {
                    anyCleanupFailed = true;
                }
            }

            using var disconnectCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await _transport.DisconnectAsync(publishWill: anyCleanupFailed, disconnectCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or MqttCommunicationException)
            {
                // Best-effort cleanup after startup refusal; preserve original startup exception.
            }

            throw;
        }
    }

    /// <summary>
    /// Publishes offline presence across all allowlisted workspaces, fails closed any pending RPCs,
    /// and gracefully disconnects (triggering Last Will if any offline presence publish failed).
    /// </summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        LockCoordinator.FailAllPending("bridge_stopped", "Federation bridge stopped (fail-closed).");
        if (!_options.Enabled || !_transport.IsConnected)
        {
            return;
        }

        Exception? firstError = null;
        try
        {
            foreach (var workspace in _options.GetNormalizedAllowedWorkspaces())
            {
                try
                {
                    var offline = BuildPresenceMessage(workspace, status: "offline");
                    await _transport.PublishAsync(offline, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or MqttCommunicationException)
                {
                    firstError ??= ex;
                }
            }
        }
        finally
        {
            await _transport.DisconnectAsync(publishWill: firstError is not null, cancellationToken).ConfigureAwait(false);
        }

        if (firstError is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstError).Throw();
        }
    }

    /// <summary>
    /// Mirrors the local <see cref="SwarmBusStore"/> project state projection for <paramref name="workspaceId"/>
    /// as a retained QoS 1 MQTT 5 message (Home Authority only).
    /// </summary>
    public async Task PublishProjectStateAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        EnsureEnabledAndAllowedWorkspace(ws);
        if (!_options.IsHomeAuthorityFor(ws))
        {
            throw new InvalidOperationException($"Only Home Authority may publish authoritative state for '{ws}'.");
        }

        var sync = await _store.GetProjectSyncAsync(ws, cancellationToken: cancellationToken).ConfigureAwait(false);
        var state = sync.ProjectState;
        if (state is null)
        {
            return;
        }

        var projection = new FederationProjectStateProjection(
            WorkspaceId: ws,
            ActiveGoal: FederationPayloadRedactor.SanitizeMetadataLabel(state.ActiveGoal),
            CurrentSlice: FederationPayloadRedactor.SanitizeMetadataLabel(state.CurrentSlice),
            LifecyclePhase: state.LifecyclePhase,
            RoundNumber: state.RoundNumber,
            SolRoundStatus: state.SolRoundStatus,
            OpusRoundStatus: state.OpusRoundStatus,
            GeminiRoundStatus: state.GeminiRoundStatus,
            LastAuditSha: state.LastAuditSha,
            UpdatedAtUtc: state.UpdatedAtUtc,
            UpdatedBy: state.UpdatedBy,
            AuthorityNodeId: _options.NodeId);

        await PublishGuardedEnvelopeAsync(
            ws,
            FederationKinds.State,
            FederationJson.SerializePayload(projection),
            retain: true,
            contextId: $"{ws}/state",
            taskId: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Publishes a coordination metadata event to <c>agentsflow/{team}/{workspace}/events</c> (QoS 1, non-retained)
    /// after passing the fail-closed redaction guard.
    /// </summary>
    public async Task PublishCoordinationEventAsync(
        FederationCoordinationEvent coordinationEvent,
        string? messageId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coordinationEvent);
        var ws = PathPatternMatcher.NormalizeWorkspaceId(coordinationEvent.WorkspaceId);
        EnsureEnabledAndAllowedWorkspace(ws);

        var normalizedEvent = coordinationEvent with { WorkspaceId = ws };
        await PublishGuardedEnvelopeAsync(
            ws,
            FederationKinds.Events,
            FederationJson.SerializePayload(normalizedEvent),
            retain: false,
            contextId: normalizedEvent.IssueNumber.HasValue ? $"{ws}/issue-{normalizedEvent.IssueNumber.Value}" : ws,
            taskId: messageId,
            cancellationToken,
            explicitMessageId: messageId).ConfigureAwait(false);
    }

    /// <summary>
    /// Drains newly queued local <see cref="SwarmBusStore"/> unread messages in ascending ID order
    /// for <paramref name="workspaceId"/>, mirroring metadata-only notifications and advancing the cursor
    /// strictly after confirmed broker publish.
    /// </summary>
    public async Task<int> MirrorLocalEventsAsync(string workspaceId, CancellationToken cancellationToken = default)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        EnsureEnabledAndAllowedWorkspace(ws);

        var cursor = _lastMirroredEventIds.GetValueOrDefault(ws, 0L);
        var published = 0;

        while (true)
        {
            var batch = await _store.WaitForMessagesAsync(
                new SwarmWaitRequest(
                    Agent: "*",
                    SinceId: cursor,
                    MentionsOnly: false,
                    TimeoutMs: 1,
                    Limit: 100,
                    WorkspaceId: ws),
                cancellationToken).ConfigureAwait(false);

            if (batch.Messages.Count == 0)
            {
                break;
            }

            foreach (var msg in batch.Messages)
            {
                if (!msg.Sender.StartsWith("federated:", StringComparison.OrdinalIgnoreCase))
                {
                    var evt = new FederationCoordinationEvent(
                        WorkspaceId: ws,
                        EventType: "swarmbus-message",
                        Topic: FederationPayloadRedactor.SanitizeMetadataLabel(msg.Topic, 64),
                        Status: msg.Status,
                        IssueNumber: msg.IssueNumber,
                        PrNumber: msg.PrNumber,
                        Recipient: FederationPayloadRedactor.SanitizeMetadataLabel(msg.Recipient, 64));

                    await PublishCoordinationEventAsync(
                        evt,
                        messageId: $"local-{_options.NodeId}-{ws}-{msg.Id}",
                        cancellationToken).ConfigureAwait(false);
                    published++;
                }

                cursor = Math.Max(cursor, msg.Id);
                _lastMirroredEventIds[ws] = cursor;
            }

            if (!batch.HasMore)
            {
                break;
            }
        }

        return published;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            await StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // Best-effort offline presence and disconnect during disposal.
        }
        finally
        {
            _transport.SetMessageHandler(null);
            LockCoordinator.Dispose();
            await _transport.DisposeAsync().ConfigureAwait(false);
        }
    }
}

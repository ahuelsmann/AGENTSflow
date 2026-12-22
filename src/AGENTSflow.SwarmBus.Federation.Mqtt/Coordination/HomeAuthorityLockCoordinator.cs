using System.Collections.Concurrent;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Store;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Coordination;

/// <summary>
/// Coordinates distributed path locks and review-claim leases under the ADR-0007 Home-Authority model:
/// - Home Authority executes mutations atomically in SQLite <see cref="SwarmBusStore"/> under a per-workspace gate,
///   allocates monotonic restart-safe <c>LeaseEpoch</c> fencing tokens, enforces caller ownership &amp; provenance,
///   replies via MQTT 5 <c>ResponseTopic</c>/<c>CorrelationId</c>, and publishes retained snapshots.
/// - Remote nodes send signed RPC requests with bounded total timeouts and fail closed when disconnected or timed out.
/// </summary>
public sealed partial class HomeAuthorityLockCoordinator : IDisposable
{
    private sealed record PendingRpcEntry(
        string ExpectedWorkspaceId,
        string ExpectedOperation,
        TaskCompletionSource<FederationAuthorityResponse> Completion);

    private readonly SwarmBusStore _store;
    private readonly IMqttFederationTransport _transport;
    private readonly MqttFederationOptions _options;
    private readonly FederationAccessPolicy _accessPolicy;
    private readonly FederationEnvelopeSigner _signer;
    private readonly IFederationEpochStore _epochStore;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _workspaceGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, FederationLockSnapshot> _mirroredLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, FederationReviewSnapshot> _mirroredReviews = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string? ModelFamily, string? CanonicalModelId)> _reviewProvenance = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PendingRpcEntry> _pendingRpcs = new(StringComparer.Ordinal);
    private int _disposed;

    public HomeAuthorityLockCoordinator(
        SwarmBusStore store,
        IMqttFederationTransport transport,
        MqttFederationOptions options,
        TimeProvider? timeProvider = null,
        IFederationEpochStore? epochStore = null)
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
        if (options.Enabled &&
            options.GetNormalizedAllowedWorkspaces().Any(options.IsHomeAuthorityFor) &&
            (epochStore is InMemoryFederationEpochStore ||
             (epochStore is null && string.IsNullOrWhiteSpace(options.EpochDatabasePath))))
        {
            throw new InvalidOperationException(
                "A durable IFederationEpochStore or EpochDatabasePath is required for an enabled Home Authority.");
        }

        _epochStore = epochStore ?? (string.IsNullOrWhiteSpace(options.EpochDatabasePath)
            ? new InMemoryFederationEpochStore()
            : new SqliteFederationEpochStore(options.EpochDatabasePath));
    }

    public FederationLockSnapshot? GetMirroredLocks(string workspaceId) =>
        _mirroredLocks.TryGetValue(PathPatternMatcher.NormalizeWorkspaceId(workspaceId), out var snapshot)
            ? snapshot
            : null;

    public FederationReviewSnapshot? GetMirroredReviews(string workspaceId) =>
        _mirroredReviews.TryGetValue(PathPatternMatcher.NormalizeWorkspaceId(workspaceId), out var snapshot)
            ? snapshot
            : null;

    public Task<FederationAuthorityResponse> ClaimLocksRemoteAsync(
        LockClaimRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var rpc = new FederationAuthorityRequest(
            Operation: FederationAuthorityOperations.LockClaim,
            WorkspaceId: workspaceId,
            Agent: request.Agent,
            Paths: request.Paths,
            PrNumber: request.PrNumber,
            TtlMinutes: request.TtlMinutes);
        return SendAuthorityRequestAsync(rpc, cancellationToken);
    }

    public Task<FederationAuthorityResponse> ReleaseLocksRemoteAsync(
        LockReleaseRequest request,
        long? expectedLeaseEpoch = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var rpc = new FederationAuthorityRequest(
            Operation: FederationAuthorityOperations.LockRelease,
            WorkspaceId: workspaceId,
            Agent: request.Agent ?? string.Empty,
            Paths: request.Paths,
            PrNumber: request.PrNumber,
            ExpectedLeaseEpoch: expectedLeaseEpoch);
        return SendAuthorityRequestAsync(rpc, cancellationToken);
    }

    public Task<FederationAuthorityResponse> ClaimReviewRemoteAsync(
        ReviewClaimRequest request,
        string? modelFamily = null,
        string? canonicalModelId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendReviewRpcAsync(
            FederationAuthorityOperations.ReviewClaim,
            request,
            expectedLeaseEpoch: null,
            modelFamily ?? _options.ModelFamily,
            canonicalModelId ?? _options.CanonicalModelId,
            cancellationToken);
    }

    public Task<FederationAuthorityResponse> CompleteReviewRemoteAsync(
        ReviewClaimRequest request,
        long? expectedLeaseEpoch = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendReviewRpcAsync(
            FederationAuthorityOperations.ReviewComplete,
            request,
            expectedLeaseEpoch,
            modelFamily: null,
            canonicalModelId: null,
            cancellationToken);
    }

    public Task<FederationAuthorityResponse> ReleaseReviewRemoteAsync(
        ReviewClaimRequest request,
        long? expectedLeaseEpoch = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendReviewRpcAsync(
            FederationAuthorityOperations.ReviewRelease,
            request,
            expectedLeaseEpoch,
            modelFamily: null,
            canonicalModelId: null,
            cancellationToken);
    }

    /// <summary>
    /// Publishes an authoritative retained <c>locks</c> snapshot for <paramref name="workspaceId"/>
    /// (serialized under the per-workspace Home Authority gate).
    /// </summary>
    public async Task<FederationLockSnapshot> PublishLockSnapshotAsync(
        string workspaceId,
        CancellationToken cancellationToken = default)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        EnsureEnabledAllowedHomeAuthority(ws);

        var gate = GetWorkspaceGate(ws);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PublishLockSnapshotCoreAsync(ws, mutationEpoch: null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Publishes an authoritative retained <c>reviews</c> snapshot for <paramref name="workspaceId"/>
    /// (serialized under the per-workspace Home Authority gate).
    /// </summary>
    public async Task<FederationReviewSnapshot> PublishReviewSnapshotAsync(
        string workspaceId,
        CancellationToken cancellationToken = default)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        EnsureEnabledAllowedHomeAuthority(ws);

        var gate = GetWorkspaceGate(ws);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await PublishReviewSnapshotCoreAsync(ws, mutationEpoch: null, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal void FailAllPending(string errorCode, string errorMessage)
    {
        foreach (var kv in _pendingRpcs)
        {
            if (_pendingRpcs.TryRemove(kv.Key, out var entry))
            {
                entry.Completion.TrySetResult(
                    FailClosedResponse(entry.ExpectedOperation, entry.ExpectedWorkspaceId, errorCode, errorMessage));
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        FailAllPending("bridge_disposed", "Federation coordinator disposed (fail-closed).");
    }

    private Task<FederationAuthorityResponse> SendReviewRpcAsync(
        string operation,
        ReviewClaimRequest request,
        long? expectedLeaseEpoch,
        string? modelFamily,
        string? canonicalModelId,
        CancellationToken cancellationToken)
    {
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var rpc = new FederationAuthorityRequest(
            Operation: operation,
            WorkspaceId: workspaceId,
            Agent: request.Agent ?? string.Empty,
            PrNumber: request.PrNumber,
            TtlMinutes: request.TtlMinutes,
            HeadSha: request.HeadSha,
            Role: request.Role,
            ExpectedLeaseEpoch: expectedLeaseEpoch,
            ModelFamily: modelFamily,
            CanonicalModelId: canonicalModelId);
        return SendAuthorityRequestAsync(rpc, cancellationToken);
    }

    private async Task<FederationAuthorityResponse> SendAuthorityRequestAsync(
        FederationAuthorityRequest rpc,
        CancellationToken cancellationToken)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(rpc.WorkspaceId);
        if (Volatile.Read(ref _disposed) != 0)
        {
            return FailClosedResponse(rpc.Operation, ws, "bridge_disposed", "Federation coordinator disposed (fail-closed).");
        }

        if (!_options.Enabled)
        {
            return FailClosedResponse(rpc.Operation, ws, "federation_disabled", "MQTT federation is disabled (fail-closed).");
        }

        if (!_accessPolicy.IsWorkspaceAllowed(ws))
        {
            return FailClosedResponse(rpc.Operation, ws, "workspace_denied", $"Workspace '{ws}' is not allowlisted for federation.");
        }

        if (!_transport.IsConnected)
        {
            return FailClosedResponse(rpc.Operation, ws, "federation_disconnected", "MQTT federation transport is disconnected (fail-closed).");
        }

        if (!_options.TryGetConfiguredHomeAuthority(ws, out _) && !_options.IsHomeAuthorityFor(ws))
        {
            return FailClosedResponse(rpc.Operation, ws, "no_home_authority", $"No Home Authority configured for workspace '{ws}'.");
        }

        if (_options.IsHomeAuthorityFor(ws))
        {
            return await ExecuteLocalAuthorityRpcAsync(ws, rpc, cancellationToken).ConfigureAwait(false);
        }

        var payloadJson = FederationJson.SerializePayload(rpc);
        var payloadGuard = FederationPayloadRedactor.ValidateAndGuard(payloadJson, _options.MaxPayloadBytes);
        if (!payloadGuard.IsValid)
        {
            return FailClosedResponse(rpc.Operation, ws, "payload_rejected", payloadGuard.ErrorReason ?? "Payload failed redaction guard.");
        }

        var correlationId = Guid.NewGuid().ToString("N");
        var responseTopic = FederationAccessPolicy.BuildTopic(_options.TeamId, ws, FederationKinds.AuthorityResponse, _options.NodeId);
        var requestTopic = FederationAccessPolicy.BuildTopic(_options.TeamId, ws, FederationKinds.AuthorityRequest);
        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.Add(_options.AuthorityRpcTimeout);
        var expirySeconds = (uint)Math.Max(1, Math.Ceiling(_options.AuthorityRpcTimeout.TotalSeconds));

        var tcs = new TaskCompletionSource<FederationAuthorityResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRpcs[correlationId] = new PendingRpcEntry(ws, rpc.Operation, tcs);
        if (Volatile.Read(ref _disposed) != 0)
        {
            _pendingRpcs.TryRemove(correlationId, out _);
            return FailClosedResponse(rpc.Operation, ws, "bridge_disposed", "Federation coordinator disposed (fail-closed).");
        }

        // Measured on the injected clock, like the ExpiresAtUtc deadline the Home Authority compares against.
        using var rpcTimer = new CancellationTokenSource(_options.AuthorityRpcTimeout, _timeProvider);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, rpcTimer.Token);

        try
        {
            var envelope = _signer.SignOutbound(new FederationEnvelope
            {
                TeamId = _options.TeamId,
                WorkspaceId = ws,
                Kind = FederationKinds.AuthorityRequest,
                SenderNodeId = _options.NodeId,
                SenderIdentity = _options.SenderIdentity,
                CorrelationId = correlationId,
                ResponseTopic = responseTopic,
                TimestampUtc = now,
                ExpiresAtUtc = expiresAt,
                UntrustedAdvisory = true,
                A2aContextId = $"{ws}/authority",
                A2aTaskId = correlationId,
                ModelFamily = rpc.ModelFamily ?? _options.ModelFamily,
                CanonicalModelId = rpc.CanonicalModelId ?? _options.CanonicalModelId,
                PayloadJson = payloadGuard.NormalizedPayloadJson!,
            });

            await _transport.PublishAsync(
                new MqttFederationMessage(
                    Topic: requestTopic,
                    PayloadJson: FederationJson.SerializeEnvelope(envelope),
                    QualityOfService: 1,
                    Retain: false,
                    ResponseTopic: responseTopic,
                    CorrelationData: correlationId,
                    MessageExpirySeconds: expirySeconds),
                timeoutCts.Token).ConfigureAwait(false);

            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FailClosedResponse(
                rpc.Operation,
                ws,
                "authority_timeout",
                $"Home Authority did not respond within {_options.AuthorityRpcTimeout.TotalSeconds:0.##}s (fail-closed).");
        }
        catch (InvalidOperationException)
        {
            return FailClosedResponse(
                rpc.Operation,
                ws,
                "publish_failed",
                "MQTT broker rejected authority RPC publish (fail-closed).");
        }
        finally
        {
            _pendingRpcs.TryRemove(correlationId, out _);
        }
    }

    private void EnsureEnabledAllowedHomeAuthority(string workspaceId)
    {
        if (!_options.Enabled)
        {
            throw new InvalidOperationException("MQTT federation is disabled.");
        }

        if (!_accessPolicy.IsWorkspaceAllowed(workspaceId))
        {
            throw new InvalidOperationException($"Workspace '{workspaceId}' is not allowlisted for federation.");
        }

        if (!_options.IsHomeAuthorityFor(workspaceId))
        {
            throw new InvalidOperationException(
                $"Node '{_options.NodeId}' is not the configured Home Authority for workspace '{workspaceId}'.");
        }
    }

    private SemaphoreSlim GetWorkspaceGate(string workspaceId) =>
        _workspaceGates.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));

    private long NextEpoch(string workspaceId)
    {
        var floorMs = Math.Max(1L, _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        var minimumFloor = Math.Max(floorMs, ComputeStoreTimestampFloorMs(workspaceId));
        return _epochStore.AllocateNextEpoch(workspaceId, minimumFloor);
    }

    private long ComputeStoreTimestampFloorMs(string workspaceId)
    {
        long maxMs = 0;
        foreach (var l in _store.ListLocks(workspaceId))
        {
            maxMs = Math.Max(maxMs, l.ClaimedAtUtc.ToUnixTimeMilliseconds());
        }

        var reviews = _store.ReviewClaim(new ReviewClaimRequest(Action: "list", WorkspaceId: workspaceId));
        if (reviews.Claims is not null)
        {
            foreach (var c in reviews.Claims)
            {
                maxMs = Math.Max(maxMs, c.ClaimedAtUtc.ToUnixTimeMilliseconds());
            }
        }

        return maxMs > 0 ? maxMs + 1L : 1L;
    }

    private long CurrentEpoch(string workspaceId) =>
        _epochStore.GetCurrentEpoch(workspaceId);

    private FederationAuthorityResponse FailClosedResponse(string operation, string workspaceId, string code, string message) =>
        new(
            Ok: false,
            Operation: operation,
            WorkspaceId: workspaceId,
            LeaseEpoch: CurrentEpoch(workspaceId),
            AuthorityNodeId: _options.NodeId,
            ErrorCode: code,
            ErrorMessage: message);
}

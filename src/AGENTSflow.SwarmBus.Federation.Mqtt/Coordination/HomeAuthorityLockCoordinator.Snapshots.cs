using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Coordination;

public sealed partial class HomeAuthorityLockCoordinator
{
    internal bool TryApplyMirroredLockSnapshot(FederationEnvelope envelope, string topicWorkspaceId)
    {
        if (!FederationJson.TryDeserializePayload<FederationLockSnapshot>(envelope.PayloadJson, out var snapshot) ||
            snapshot is null)
        {
            return false;
        }

        var ws = PathPatternMatcher.NormalizeWorkspaceId(snapshot.WorkspaceId);
        if (!string.Equals(ws, topicWorkspaceId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(snapshot.AuthorityNodeId.Trim(), envelope.SenderNodeId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var updated = _mirroredLocks.AddOrUpdate(
            ws,
            snapshot,
            (_, existing) => IsNewerSnapshot(snapshot.LeaseEpoch, snapshot.MirroredAtUtc, existing.LeaseEpoch, existing.MirroredAtUtc)
                ? snapshot
                : existing);

        return ReferenceEquals(updated, snapshot);
    }

    internal bool TryApplyMirroredReviewSnapshot(FederationEnvelope envelope, string topicWorkspaceId)
    {
        if (!FederationJson.TryDeserializePayload<FederationReviewSnapshot>(envelope.PayloadJson, out var snapshot) ||
            snapshot is null)
        {
            return false;
        }

        var ws = PathPatternMatcher.NormalizeWorkspaceId(snapshot.WorkspaceId);
        if (!string.Equals(ws, topicWorkspaceId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(snapshot.AuthorityNodeId.Trim(), envelope.SenderNodeId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var updated = _mirroredReviews.AddOrUpdate(
            ws,
            snapshot,
            (_, existing) => IsNewerSnapshot(snapshot.LeaseEpoch, snapshot.MirroredAtUtc, existing.LeaseEpoch, existing.MirroredAtUtc)
                ? snapshot
                : existing);

        return ReferenceEquals(updated, snapshot);
    }

    private static bool IsNewerSnapshot(long newEpoch, DateTimeOffset newTimestamp, long existingEpoch, DateTimeOffset existingTimestamp) =>
        newEpoch > existingEpoch || (newEpoch == existingEpoch && newTimestamp >= existingTimestamp);

    private async Task<FederationLockSnapshot> PublishLockSnapshotCoreAsync(
        string workspaceId,
        long? mutationEpoch,
        CancellationToken cancellationToken)
    {
        var leases = await _store.ListLocksAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var epoch = mutationEpoch ?? NextEpoch(workspaceId);
        var snapshot = new FederationLockSnapshot(
            WorkspaceId: workspaceId,
            AuthorityNodeId: _options.NodeId,
            LeaseEpoch: epoch,
            MirroredAtUtc: _timeProvider.GetUtcNow(),
            Locks: leases.Select(static l => new FederationLockEntry(
                l.Agent,
                l.PathPattern,
                l.PrNumber,
                l.ClaimedAtUtc,
                l.ExpiresAtUtc,
                l.WorkspaceId)).ToList());

        _mirroredLocks[workspaceId] = snapshot;
        await PublishSnapshotEnvelopeAsync(workspaceId, FederationKinds.Locks, snapshot, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    private async Task<FederationReviewSnapshot> PublishReviewSnapshotCoreAsync(
        string workspaceId,
        long? mutationEpoch,
        CancellationToken cancellationToken)
    {
        var result = await _store.ReviewClaimAsync(
            new ReviewClaimRequest(Action: "list", WorkspaceId: workspaceId),
            cancellationToken).ConfigureAwait(false);
        var epoch = mutationEpoch ?? NextEpoch(workspaceId);
        var snapshot = new FederationReviewSnapshot(
            WorkspaceId: workspaceId,
            AuthorityNodeId: _options.NodeId,
            LeaseEpoch: epoch,
            MirroredAtUtc: _timeProvider.GetUtcNow(),
            Claims: (result.Claims ?? []).Select(c =>
            {
                var prov = _reviewProvenance.GetValueOrDefault(ReviewProvenanceKey(workspaceId, c.PrNumber, c.HeadSha, c.Role));
                return new FederationReviewEntry(
                    c.PrNumber,
                    c.HeadSha,
                    c.Role,
                    c.Agent,
                    c.Status,
                    c.ClaimedAtUtc,
                    c.ExpiresAtUtc,
                    c.CompletedAtUtc,
                    c.WorkspaceId,
                    prov.ModelFamily,
                    prov.CanonicalModelId);
            }).ToList());

        _mirroredReviews[workspaceId] = snapshot;
        await PublishSnapshotEnvelopeAsync(workspaceId, FederationKinds.Reviews, snapshot, cancellationToken).ConfigureAwait(false);
        return snapshot;
    }

    private async Task PublishSnapshotEnvelopeAsync<TSnapshot>(
        string workspaceId,
        string kind,
        TSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        var payloadJson = FederationJson.SerializePayload(snapshot);
        var guard = FederationPayloadRedactor.ValidateAndGuard(payloadJson, _options.MaxPayloadBytes);
        if (!guard.IsValid)
        {
            throw new InvalidOperationException($"Snapshot payload rejected fail-closed: {guard.ErrorReason}");
        }

        var envelope = _signer.SignOutbound(new FederationEnvelope
        {
            TeamId = _options.TeamId,
            WorkspaceId = workspaceId,
            Kind = kind,
            SenderNodeId = _options.NodeId,
            SenderIdentity = _options.SenderIdentity,
            TimestampUtc = _timeProvider.GetUtcNow(),
            UntrustedAdvisory = true,
            A2aContextId = $"{workspaceId}/{kind}",
            PayloadJson = guard.NormalizedPayloadJson!,
        });

        var topic = FederationAccessPolicy.BuildTopic(_options.TeamId, workspaceId, kind);
        await _transport.PublishAsync(
            new MqttFederationMessage(
                Topic: topic,
                PayloadJson: FederationJson.SerializeEnvelope(envelope),
                QualityOfService: 1,
                Retain: true),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task SendReplyAsync(
        FederationEnvelope requestEnvelope,
        FederationAuthorityResponse response,
        CancellationToken cancellationToken)
    {
        var payloadJson = FederationJson.SerializePayload(response);
        var guard = FederationPayloadRedactor.ValidateAndGuard(payloadJson, _options.MaxPayloadBytes);
        if (!guard.IsValid)
        {
            var safeFallback = FailClosedResponse(response.Operation, response.WorkspaceId, "reply_redacted", "Authority reply redacted fail-closed.");
            guard = FederationPayloadRedactor.ValidateAndGuard(FederationJson.SerializePayload(safeFallback), _options.MaxPayloadBytes);
        }

        var targetTopic = !string.IsNullOrWhiteSpace(requestEnvelope.ResponseTopic)
            ? requestEnvelope.ResponseTopic!
            : FederationAccessPolicy.BuildTopic(
                _options.TeamId,
                requestEnvelope.WorkspaceId,
                FederationKinds.AuthorityResponse,
                requestEnvelope.SenderNodeId);

        var replyEnvelope = _signer.SignOutbound(new FederationEnvelope
        {
            TeamId = _options.TeamId,
            WorkspaceId = PathPatternMatcher.NormalizeWorkspaceId(requestEnvelope.WorkspaceId),
            Kind = FederationKinds.AuthorityResponse,
            SenderNodeId = _options.NodeId,
            SenderIdentity = _options.SenderIdentity,
            CorrelationId = requestEnvelope.CorrelationId,
            TimestampUtc = _timeProvider.GetUtcNow(),
            UntrustedAdvisory = true,
            A2aContextId = requestEnvelope.A2aContextId,
            A2aTaskId = requestEnvelope.A2aTaskId,
            PayloadJson = guard.NormalizedPayloadJson!,
        });

        await _transport.PublishAsync(
            new MqttFederationMessage(
                Topic: targetTopic,
                PayloadJson: FederationJson.SerializeEnvelope(replyEnvelope),
                QualityOfService: 1,
                Retain: false,
                CorrelationData: requestEnvelope.CorrelationId),
            cancellationToken).ConfigureAwait(false);
    }

    private static bool IsCallerAuthorizedForAgent(string authenticatedSenderIdentity, string requestedAgent)
    {
        if (string.IsNullOrWhiteSpace(requestedAgent) || string.IsNullOrWhiteSpace(authenticatedSenderIdentity))
        {
            return false;
        }

        var sender = authenticatedSenderIdentity.Trim();
        var agent = requestedAgent.Trim();
        return string.Equals(agent, sender, StringComparison.OrdinalIgnoreCase) ||
               agent.StartsWith(sender + ":", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasValidModelProvenance(string? modelFamily, string? canonicalModelId) =>
        !string.IsNullOrWhiteSpace(modelFamily) &&
        !string.IsNullOrWhiteSpace(canonicalModelId) &&
        !ForbiddenOpaqueModelAliases.Contains(modelFamily.Trim()) &&
        !ForbiddenOpaqueModelAliases.Contains(canonicalModelId.Trim());

    private static string ReviewProvenanceKey(string workspaceId, int prNumber, string headSha, string role) =>
        $"{workspaceId}|{prNumber}|{headSha.ToLowerInvariant()}|{role.ToLowerInvariant()}";

    private async Task<(FederationAuthorityResponse, string?)> ExecuteLockReleaseAsync(
        string workspaceId,
        FederationAuthorityRequest rpc,
        CancellationToken cancellationToken)
    {
        var res = await _store.ReleaseLocksAsync(
            new LockReleaseRequest(
                Agent: rpc.Agent.Trim(),
                Paths: rpc.Paths,
                PrNumber: rpc.PrNumber,
                WorkspaceId: workspaceId),
            cancellationToken).ConfigureAwait(false);

        var epoch = NextEpoch(workspaceId);
        var response = new FederationAuthorityResponse(
            Ok: res.Ok,
            Operation: rpc.Operation,
            WorkspaceId: workspaceId,
            LeaseEpoch: epoch,
            AuthorityNodeId: _options.NodeId,
            RemovedCount: res.RemovedCount);

        return (response, FederationKinds.Locks);
    }

    private async Task RollbackNewLockPathsAsync(
        string workspaceId,
        string agent,
        IReadOnlyList<string> claimedPaths,
        int? prNumber,
        Dictionary<string, PathLockLease> priorOwned)
    {
        _ = prNumber;
        var newlyClaimedOnly = claimedPaths
            .Where(p => !priorOwned.ContainsKey(PathPatternMatcher.NormalizePath(p)))
            .ToList();
        if (newlyClaimedOnly.Count > 0)
        {
            await _store.ReleaseLocksAsync(
                new LockReleaseRequest(
                    Agent: agent,
                    Paths: newlyClaimedOnly,
                    PrNumber: null,
                    WorkspaceId: workspaceId),
                CancellationToken.None).ConfigureAwait(false);
        }

        var normalizedClaimed = claimedPaths
            .Select(PathPatternMatcher.NormalizePath)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var (normalizedPath, prior) in priorOwned)
        {
            if (!normalizedClaimed.Contains(normalizedPath))
            {
                continue;
            }

            var currentNow = _timeProvider.GetUtcNow();
            if (prior.ExpiresAtUtc <= currentNow)
            {
                // Filter without PrNumber because the failed claim may have updated pr_number before rollback.
                await _store.ReleaseLocksAsync(
                    new LockReleaseRequest(
                        Agent: prior.Agent,
                        Paths: [prior.PathPattern],
                        PrNumber: null,
                        WorkspaceId: workspaceId),
                    CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            var remainingMinutes = (int)Math.Floor((prior.ExpiresAtUtc - currentNow).TotalMinutes);
            if (remainingMinutes < SwarmBusConstants.MinLockTtlMinutes)
            {
                // Cannot represent < MinLockTtlMinutes without extending past original expiry; release cleanly.
                await _store.ReleaseLocksAsync(
                    new LockReleaseRequest(
                        Agent: prior.Agent,
                        Paths: [prior.PathPattern],
                        PrNumber: null,
                        WorkspaceId: workspaceId),
                    CancellationToken.None).ConfigureAwait(false);
                continue;
            }

            await _store.ClaimLocksAsync(
                new LockClaimRequest(
                    Agent: prior.Agent,
                    Paths: [prior.PathPattern],
                    PrNumber: prior.PrNumber,
                    TtlMinutes: remainingMinutes,
                    WorkspaceId: workspaceId),
                CancellationToken.None).ConfigureAwait(false);

            if (_timeProvider.GetUtcNow() >= prior.ExpiresAtUtc)
            {
                await _store.ReleaseLocksAsync(
                    new LockReleaseRequest(
                        Agent: prior.Agent,
                        Paths: [prior.PathPattern],
                        PrNumber: null,
                        WorkspaceId: workspaceId),
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}

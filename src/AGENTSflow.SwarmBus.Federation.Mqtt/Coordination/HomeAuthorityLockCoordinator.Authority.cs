using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Coordination;

public sealed partial class HomeAuthorityLockCoordinator
{
    private static readonly HashSet<string> ForbiddenOpaqueModelAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "auto",
        "fusion",
        "copilot-fusion",
        "default",
    };

    internal async Task HandleAuthorityRequestAsync(
        FederationEnvelope requestEnvelope,
        CancellationToken cancellationToken = default)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(requestEnvelope.WorkspaceId);
        if (!_options.Enabled || !_accessPolicy.IsWorkspaceAllowed(ws) || !_options.IsHomeAuthorityFor(ws))
        {
            return;
        }

        if (!requestEnvelope.ExpiresAtUtc.HasValue || _timeProvider.GetUtcNow() > requestEnvelope.ExpiresAtUtc.Value)
        {
            await SendReplyAsync(
                requestEnvelope,
                FailClosedResponse("expired", ws, "rpc_expired", "Authority RPC missing or expired deadline."),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!FederationJson.TryDeserializePayload<FederationAuthorityRequest>(requestEnvelope.PayloadJson, out var rpc) ||
            rpc is null)
        {
            await SendReplyAsync(
                requestEnvelope,
                FailClosedResponse("unknown", ws, "invalid_request", "Malformed authority RPC payload."),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var remaining = requestEnvelope.ExpiresAtUtc.Value - _timeProvider.GetUtcNow();
        if (remaining <= TimeSpan.Zero)
        {
            await SendReplyAsync(
                requestEnvelope,
                FailClosedResponse(rpc.Operation, ws, "rpc_expired", "Authority RPC expired before execution."),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var gate = GetWorkspaceGate(ws);
        using var deadlineTimer = new CancellationTokenSource(remaining, _timeProvider);
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadlineTimer.Token);

        try
        {
            await gate.WaitAsync(deadlineCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            await SendReplyAsync(
                requestEnvelope,
                FailClosedResponse(rpc.Operation, ws, "rpc_expired", "Authority RPC expired while waiting for workspace gate."),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            if (_timeProvider.GetUtcNow() > requestEnvelope.ExpiresAtUtc.Value)
            {
                await SendReplyAsync(
                    requestEnvelope,
                    FailClosedResponse(rpc.Operation, ws, "rpc_expired", "Authority RPC expired before SQLite mutation."),
                    cancellationToken).ConfigureAwait(false);
                return;
            }

            var (response, snapshotKind) = await ExecuteAuthorityOperationAsync(
                ws,
                rpc,
                requestEnvelope.SenderIdentity,
                requestEnvelope.ModelFamily,
                requestEnvelope.CanonicalModelId,
                requestEnvelope.ExpiresAtUtc.Value,
                deadlineCts.Token).ConfigureAwait(false);

            // Publish updated retained snapshot BEFORE replying so mirrors stay consistent even if reply delivery fails.
            if (snapshotKind == FederationKinds.Locks)
            {
                await PublishLockSnapshotCoreAsync(ws, response.LeaseEpoch, cancellationToken).ConfigureAwait(false);
            }
            else if (snapshotKind == FederationKinds.Reviews)
            {
                await PublishReviewSnapshotCoreAsync(ws, response.LeaseEpoch, cancellationToken).ConfigureAwait(false);
            }

            await SendReplyAsync(requestEnvelope, response, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal void HandleAuthorityResponse(FederationEnvelope responseEnvelope, string? mqttCorrelationData)
    {
        if (string.IsNullOrWhiteSpace(responseEnvelope.CorrelationId))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(mqttCorrelationData) &&
            !string.Equals(mqttCorrelationData, responseEnvelope.CorrelationId, StringComparison.Ordinal))
        {
            return;
        }

        if (!FederationJson.TryDeserializePayload<FederationAuthorityResponse>(responseEnvelope.PayloadJson, out var resp) ||
            resp is null)
        {
            return;
        }

        if (_pendingRpcs.TryGetValue(responseEnvelope.CorrelationId, out var pending))
        {
            var responseWs = PathPatternMatcher.NormalizeWorkspaceId(resp.WorkspaceId);
            var envelopeWs = PathPatternMatcher.NormalizeWorkspaceId(responseEnvelope.WorkspaceId);
            if (!string.Equals(responseWs, pending.ExpectedWorkspaceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(envelopeWs, pending.ExpectedWorkspaceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(resp.Operation, pending.ExpectedOperation, StringComparison.Ordinal))
            {
                return;
            }

            if (_pendingRpcs.TryRemove(responseEnvelope.CorrelationId, out var removed))
            {
                removed.Completion.TrySetResult(resp);
            }
        }
    }

    private async Task<FederationAuthorityResponse> ExecuteLocalAuthorityRpcAsync(
        string workspaceId,
        FederationAuthorityRequest rpc,
        CancellationToken cancellationToken)
    {
        var gate = GetWorkspaceGate(workspaceId);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (resp, snapshotKind) = await ExecuteAuthorityOperationAsync(
                workspaceId,
                rpc,
                _options.SenderIdentity,
                rpc.ModelFamily ?? _options.ModelFamily,
                rpc.CanonicalModelId ?? _options.CanonicalModelId,
                expiresAtUtc: null,
                cancellationToken).ConfigureAwait(false);

            if (snapshotKind == FederationKinds.Locks)
            {
                await PublishLockSnapshotCoreAsync(workspaceId, resp.LeaseEpoch, cancellationToken).ConfigureAwait(false);
            }
            else if (snapshotKind == FederationKinds.Reviews)
            {
                await PublishReviewSnapshotCoreAsync(workspaceId, resp.LeaseEpoch, cancellationToken).ConfigureAwait(false);
            }

            return resp;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(FederationAuthorityResponse Response, string? SnapshotKind)> ExecuteAuthorityOperationAsync(
        string workspaceId,
        FederationAuthorityRequest rpc,
        string authenticatedSenderIdentity,
        string? envelopeModelFamily,
        string? envelopeCanonicalModelId,
        DateTimeOffset? expiresAtUtc,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(PathPatternMatcher.NormalizeWorkspaceId(rpc.WorkspaceId), workspaceId, StringComparison.OrdinalIgnoreCase))
        {
            return (FailClosedResponse(rpc.Operation, workspaceId, "workspace_mismatch", "RPC workspace does not match envelope."), null);
        }

        if (!IsCallerAuthorizedForAgent(authenticatedSenderIdentity, rpc.Agent))
        {
            return (FailClosedResponse(rpc.Operation, workspaceId, "owner_mismatch", "Authenticated sender cannot act for requested agent."), null);
        }

        var isFencedMutation = rpc.Operation is
            FederationAuthorityOperations.LockRelease or
            FederationAuthorityOperations.ReviewComplete or
            FederationAuthorityOperations.ReviewRelease;
        var currentEpoch = CurrentEpoch(workspaceId);
        if (isFencedMutation &&
            (currentEpoch <= 0 || !rpc.ExpectedLeaseEpoch.HasValue || rpc.ExpectedLeaseEpoch.Value != currentEpoch))
        {
            return (FailClosedResponse(rpc.Operation, workspaceId, "stale_lease_epoch", "Missing, unissued, or mismatched lease epoch (fenced)."), null);
        }

        if (expiresAtUtc.HasValue && _timeProvider.GetUtcNow() > expiresAtUtc.Value)
        {
            return (FailClosedResponse(rpc.Operation, workspaceId, "rpc_expired", "Authority RPC expired before store execution."), null);
        }

        try
        {
            return rpc.Operation switch
            {
                FederationAuthorityOperations.LockClaim => await ExecuteLockClaimAsync(workspaceId, rpc, expiresAtUtc, cancellationToken).ConfigureAwait(false),
                FederationAuthorityOperations.LockRelease => await ExecuteLockReleaseAsync(workspaceId, rpc, cancellationToken).ConfigureAwait(false),
                FederationAuthorityOperations.ReviewClaim
                    or FederationAuthorityOperations.ReviewComplete
                    or FederationAuthorityOperations.ReviewRelease => await ExecuteReviewOperationAsync(
                        workspaceId,
                        rpc,
                        envelopeModelFamily,
                        envelopeCanonicalModelId,
                        expiresAtUtc,
                        cancellationToken).ConfigureAwait(false),
                _ => (FailClosedResponse(rpc.Operation, workspaceId, "unsupported_operation", "Unsupported authority operation."), null),
            };
        }
        catch (OperationCanceledException) when (expiresAtUtc.HasValue && _timeProvider.GetUtcNow() > expiresAtUtc.Value)
        {
            return (FailClosedResponse(rpc.Operation, workspaceId, "rpc_expired", "Authority RPC deadline elapsed during store lock wait."), null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return (FailClosedResponse(rpc.Operation, workspaceId, "authority_rejected", "Authority store rejected the operation."), null);
        }
    }

    private async Task<(FederationAuthorityResponse, string?)> ExecuteLockClaimAsync(
        string workspaceId,
        FederationAuthorityRequest rpc,
        DateTimeOffset? expiresAtUtc,
        CancellationToken cancellationToken)
    {
        var agent = rpc.Agent.Trim();
        var priorLocks = await _store.ListLocksAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var priorOwned = new Dictionary<string, PathLockLease>(StringComparer.Ordinal);
        foreach (var lease in priorLocks)
        {
            if (!string.Equals(lease.Agent, agent, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var normalizedKey = PathPatternMatcher.NormalizePath(lease.PathPattern);
            if (!priorOwned.TryGetValue(normalizedKey, out var existing) || lease.ExpiresAtUtc > existing.ExpiresAtUtc)
            {
                priorOwned[normalizedKey] = lease;
            }
        }

        var res = await _store.ClaimLocksAsync(
            new LockClaimRequest(
                Agent: agent,
                Paths: rpc.Paths ?? [],
                PrNumber: rpc.PrNumber,
                TtlMinutes: rpc.TtlMinutes ?? SwarmBusConstants.DefaultLockTtlMinutes,
                WorkspaceId: workspaceId),
            cancellationToken).ConfigureAwait(false);

        long epoch;
        try
        {
            epoch = res.Ok ? NextEpoch(workspaceId) : CurrentEpoch(workspaceId);
        }
        catch
        {
            if (res.Ok)
            {
                await RollbackNewLockPathsAsync(workspaceId, agent, res.ClaimedPaths, rpc.PrNumber, priorOwned).ConfigureAwait(false);
            }

            throw;
        }

        if (res.Ok && expiresAtUtc.HasValue && _timeProvider.GetUtcNow() > expiresAtUtc.Value)
        {
            await RollbackNewLockPathsAsync(workspaceId, agent, res.ClaimedPaths, rpc.PrNumber, priorOwned).ConfigureAwait(false);
            return (
                FailClosedResponse(rpc.Operation, workspaceId, "rpc_expired", "Authority RPC expired before completion; new claim paths rolled back."),
                FederationKinds.Locks);
        }

        var conflicts = res.Conflicts.Select(static c => new FederationLockConflictEntry(
            c.RequestedPath,
            c.ConflictingAgent,
            c.ConflictingPath,
            c.ConflictingPr,
            c.ExpiresAtUtc)).ToList();

        var response = new FederationAuthorityResponse(
            Ok: res.Ok,
            Operation: rpc.Operation,
            WorkspaceId: workspaceId,
            LeaseEpoch: epoch,
            AuthorityNodeId: _options.NodeId,
            ErrorCode: res.Ok ? null : "lock_conflict",
            ErrorMessage: res.Ok ? null : "Requested path lock overlaps an active foreign lease.",
            ClaimedPaths: res.ClaimedPaths,
            Conflicts: conflicts);

        return (response, res.Ok ? FederationKinds.Locks : null);
    }

    private async Task<(FederationAuthorityResponse, string?)> ExecuteReviewOperationAsync(
        string workspaceId,
        FederationAuthorityRequest rpc,
        string? envelopeModelFamily,
        string? envelopeCanonicalModelId,
        DateTimeOffset? expiresAtUtc,
        CancellationToken cancellationToken)
    {
        var action = rpc.Operation switch
        {
            FederationAuthorityOperations.ReviewComplete => "complete",
            FederationAuthorityOperations.ReviewRelease => "release",
            _ => "claim",
        };

        var family = rpc.ModelFamily ?? envelopeModelFamily;
        var canonicalModel = rpc.CanonicalModelId ?? envelopeCanonicalModelId;

        if (action == "claim" && _options.RequireModelProvenanceForReviews &&
            !HasValidModelProvenance(family, canonicalModel))
        {
            return (FailClosedResponse(
                rpc.Operation,
                workspaceId,
                "missing_model_provenance",
                "Federated review claims require explicit ModelFamily and non-opaque CanonicalModelId."), null);
        }

        var res = await _store.ReviewClaimAsync(
            new ReviewClaimRequest(
                Action: action,
                Agent: rpc.Agent.Trim(),
                PrNumber: rpc.PrNumber,
                HeadSha: rpc.HeadSha,
                Role: rpc.Role,
                TtlMinutes: rpc.TtlMinutes,
                WorkspaceId: workspaceId),
            cancellationToken).ConfigureAwait(false);

        var succeeded = res.Ok && (action != "claim" || res.Claimed == true);
        long epoch;
        try
        {
            epoch = succeeded ? NextEpoch(workspaceId) : CurrentEpoch(workspaceId);
        }
        catch
        {
            if (succeeded && action == "claim")
            {
                await _store.ReviewClaimAsync(
                    new ReviewClaimRequest(
                        Action: "release",
                        Agent: rpc.Agent.Trim(),
                        PrNumber: rpc.PrNumber,
                        HeadSha: rpc.HeadSha,
                        Role: rpc.Role,
                        WorkspaceId: workspaceId),
                    CancellationToken.None).ConfigureAwait(false);
            }

            throw;
        }

        if (succeeded && action == "claim" && expiresAtUtc.HasValue && _timeProvider.GetUtcNow() > expiresAtUtc.Value)
        {
            await _store.ReviewClaimAsync(
                new ReviewClaimRequest(
                    Action: "release",
                    Agent: rpc.Agent.Trim(),
                    PrNumber: rpc.PrNumber,
                    HeadSha: rpc.HeadSha,
                    Role: rpc.Role,
                    WorkspaceId: workspaceId),
                CancellationToken.None).ConfigureAwait(false);

            return (
                FailClosedResponse(rpc.Operation, workspaceId, "rpc_expired", "Authority RPC expired before completion; review claim rolled back."),
                FederationKinds.Reviews);
        }

        if (succeeded && action == "claim" && res.Claim is { } claimed)
        {
            var key = ReviewProvenanceKey(workspaceId, claimed.PrNumber, claimed.HeadSha, claimed.Role);
            _reviewProvenance[key] = (family?.Trim(), canonicalModel?.Trim());
        }

        var response = new FederationAuthorityResponse(
            Ok: succeeded,
            Operation: rpc.Operation,
            WorkspaceId: workspaceId,
            LeaseEpoch: epoch,
            AuthorityNodeId: _options.NodeId,
            ErrorCode: succeeded ? null : res.Reason ?? "review_claim_rejected",
            ReviewClaimed: res.Claimed,
            ReviewReleased: res.Released,
            ReviewStatus: res.Status,
            ReviewHolder: res.Holder,
            ReviewReason: res.Reason);

        return (response, succeeded ? FederationKinds.Reviews : null);
    }
}

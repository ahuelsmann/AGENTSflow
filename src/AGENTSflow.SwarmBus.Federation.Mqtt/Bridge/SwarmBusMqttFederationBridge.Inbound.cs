using System.Text;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;
using AGENTSflow.SwarmBus.Federation.Mqtt.Transport;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Bridge;

public sealed partial class SwarmBusMqttFederationBridge
{
    internal async Task HandleInboundMessageAsync(MqttFederationMessage message)
    {
        var rawBytes = Encoding.UTF8.GetByteCount(message.PayloadJson);
        if (rawBytes > _options.MaxEnvelopeBytes)
        {
            RecordRejection($"Raw envelope exceeded MaxEnvelopeBytes ({rawBytes} > {_options.MaxEnvelopeBytes}).");
            return;
        }

        if (!FederationJson.TryDeserializeInboundEnvelope(message.PayloadJson, out var rawEnvelope, out var parseError) ||
            rawEnvelope is null)
        {
            RecordRejection(parseError ?? "Invalid envelope JSON.");
            return;
        }

        // Never trust wire UntrustedAdvisory=false; always enforce UntrustedAdvisory=true on inbound data.
        var envelope = rawEnvelope.AsUntrustedAdvisory();
        if (!FederationAccessPolicy.TryParseTopic(message.Topic, out var parsedTopic, out var topicError) ||
            parsedTopic is null)
        {
            RecordRejection(topicError ?? "Invalid topic.");
            return;
        }

        var acl = _accessPolicy.AuthorizeInbound(message.Topic, envelope, rawBytes);
        if (!acl.Allowed)
        {
            RecordRejection(acl.Reason ?? "ACL denied inbound message.");
            return;
        }

        var sigCheck = _signer.VerifyInbound(envelope, FederationAccessPolicy.IsRetainedSnapshotKind(parsedTopic.Kind));
        if (!sigCheck.Allowed)
        {
            RecordRejection(sigCheck.Reason ?? "Cryptographic envelope verification failed.");
            return;
        }

        var payloadCheck = FederationPayloadRedactor.ValidateAndGuard(envelope.PayloadJson, _options.MaxPayloadBytes);
        if (!payloadCheck.IsValid)
        {
            RecordRejection(payloadCheck.ErrorReason ?? "Payload failed fail-closed redaction.");
            return;
        }

        envelope = envelope with { PayloadJson = payloadCheck.NormalizedPayloadJson! };

        // Ignore own echo on broadcast topics, except authority RPC targeted to self.
        if (string.Equals(envelope.SenderNodeId, _options.NodeId, StringComparison.OrdinalIgnoreCase) &&
            envelope.Kind is not FederationKinds.AuthorityRequest and not FederationKinds.AuthorityResponse)
        {
            return;
        }

        var ws = parsedTopic.WorkspaceId;
        switch (envelope.Kind)
        {
            case FederationKinds.AuthorityRequest:
                await LockCoordinator.HandleAuthorityRequestAsync(envelope).ConfigureAwait(false);
                break;

            case FederationKinds.AuthorityResponse:
                if (!string.Equals(parsedTopic.TargetNodeId, _options.NodeId, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                LockCoordinator.HandleAuthorityResponse(envelope, message.CorrelationData);
                break;

            case FederationKinds.Locks:
                if (!LockCoordinator.TryApplyMirroredLockSnapshot(envelope, ws))
                {
                    RecordRejection("Lock snapshot failed workspace/authority binding or lease epoch fencing.");
                    return;
                }

                break;

            case FederationKinds.Reviews:
                if (!LockCoordinator.TryApplyMirroredReviewSnapshot(envelope, ws))
                {
                    RecordRejection("Review snapshot failed workspace/authority binding or lease epoch fencing.");
                    return;
                }

                break;

            case FederationKinds.State:
                if (!TryApplyMirroredState(envelope, ws))
                {
                    RecordRejection("State projection failed workspace/authority binding.");
                    return;
                }

                break;

            case FederationKinds.Presence:
                if (!TryApplyPeerPresence(envelope, parsedTopic))
                {
                    RecordRejection("Presence payload failed nodeId binding.");
                    return;
                }

                break;

            case FederationKinds.Events:
                if (!await IngestUntrustedEventAsync(ws, envelope).ConfigureAwait(false))
                {
                    return;
                }

                break;
        }

        Interlocked.Increment(ref _acceptedInboundCount);
    }

    private bool TryApplyMirroredState(FederationEnvelope envelope, string topicWorkspaceId)
    {
        if (!FederationJson.TryDeserializePayload<FederationProjectStateProjection>(envelope.PayloadJson, out var proj) ||
            proj is null)
        {
            return false;
        }

        if (!string.Equals(PathPatternMatcher.NormalizeWorkspaceId(proj.WorkspaceId), topicWorkspaceId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(proj.AuthorityNodeId.Trim(), envelope.SenderNodeId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var incoming = (Projection: proj, envelope.TimestampUtc);
        var stored = _mirroredStates.AddOrUpdate(
            topicWorkspaceId,
            incoming,
            (_, existing) => envelope.TimestampUtc >= existing.TimestampUtc ? incoming : existing);
        return ReferenceEquals(stored.Projection, proj);
    }

    private bool TryApplyPeerPresence(FederationEnvelope envelope, ParsedFederationTopic parsedTopic)
    {
        if (!FederationJson.TryDeserializePayload<FederationPresencePayload>(envelope.PayloadJson, out var presence) ||
            presence is null)
        {
            return false;
        }

        if (!string.Equals(presence.NodeId.Trim(), parsedTopic.TargetNodeId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(presence.SenderIdentity.Trim(), envelope.SenderIdentity.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var key = $"{parsedTopic.WorkspaceId}:{presence.NodeId.ToLowerInvariant()}";
        var stored = _peerPresence.AddOrUpdate(
            key,
            presence,
            (_, existing) => presence.TimestampUtc >= existing.TimestampUtc ? presence : existing);
        return ReferenceEquals(stored, presence);
    }

    private async Task<bool> IngestUntrustedEventAsync(string workspaceId, FederationEnvelope envelope)
    {
        if (!FederationJson.TryDeserializePayload<FederationCoordinationEvent>(envelope.PayloadJson, out var evt) ||
            evt is null)
        {
            RecordRejection("Malformed coordination event payload.");
            return false;
        }

        if (!string.Equals(PathPatternMatcher.NormalizeWorkspaceId(evt.WorkspaceId), workspaceId, StringComparison.OrdinalIgnoreCase))
        {
            RecordRejection("Event payload workspace does not match topic workspace.");
            return false;
        }

        var wrappedBody = new FederationUntrustedInboundBody(
            Origin: "federated-peer",
            Authoritative: false,
            UntrustedAdvisory: true,
            TeamId: envelope.TeamId,
            WorkspaceId: workspaceId,
            SenderNodeId: envelope.SenderNodeId,
            SenderIdentity: envelope.SenderIdentity,
            MessageId: envelope.MessageId,
            IssuedAtUtc: envelope.TimestampUtc,
            ModelFamily: envelope.ModelFamily,
            CanonicalModelId: envelope.CanonicalModelId,
            Event: evt);

        // Foreign events never wake local agents (Wake: false) and never target headless auto-exec recipients.
        var recipient = string.IsNullOrWhiteSpace(evt.Recipient) ||
                        SwarmBusConstants.HeadlessRecipients.Contains(evt.Recipient.Trim())
            ? "all"
            : evt.Recipient.Trim();

        await _store.SendMessageAsync(
            new SwarmSendRequest(
                From: $"federated:{envelope.SenderIdentity}@{envelope.SenderNodeId}",
                To: recipient,
                Topic: string.IsNullOrWhiteSpace(evt.Topic) ? "federated-advisory" : $"federated/{evt.Topic.Trim()}",
                Body: FederationJson.SerializePayload(wrappedBody),
                PrNumber: evt.PrNumber,
                IssueNumber: evt.IssueNumber,
                Priority: "normal",
                State: $"fed:{envelope.MessageId}",
                Wake: false,
                WorkspaceId: workspaceId)).ConfigureAwait(false);
        return true;
    }

    private async Task PublishGuardedEnvelopeAsync(
        string workspaceId,
        string kind,
        string payloadJson,
        bool retain,
        string? contextId,
        string? taskId,
        CancellationToken cancellationToken,
        string? explicitMessageId = null)
    {
        var guard = FederationPayloadRedactor.ValidateAndGuard(payloadJson, _options.MaxPayloadBytes);
        if (!guard.IsValid)
        {
            throw new InvalidOperationException($"Outbound federation payload rejected fail-closed: {guard.ErrorReason}");
        }

        var envelope = _signer.SignOutbound(new FederationEnvelope
        {
            MessageId = string.IsNullOrWhiteSpace(explicitMessageId) ? Guid.NewGuid().ToString("D") : explicitMessageId,
            TeamId = _options.TeamId,
            WorkspaceId = workspaceId,
            Kind = kind,
            SenderNodeId = _options.NodeId,
            SenderIdentity = _options.SenderIdentity,
            TimestampUtc = _timeProvider.GetUtcNow(),
            UntrustedAdvisory = true,
            A2aContextId = contextId,
            A2aTaskId = taskId,
            ModelFamily = _options.ModelFamily,
            CanonicalModelId = _options.CanonicalModelId,
            PayloadJson = guard.NormalizedPayloadJson!,
        });

        var topic = FederationAccessPolicy.BuildTopic(_options.TeamId, workspaceId, kind);
        await _transport.PublishAsync(
            new MqttFederationMessage(
                Topic: topic,
                PayloadJson: FederationJson.SerializeEnvelope(envelope),
                QualityOfService: 1,
                Retain: retain),
            cancellationToken).ConfigureAwait(false);
    }

    private MqttFederationMessage BuildPresenceMessage(string workspaceId, string status, DateTimeOffset? explicitTimestamp = null)
    {
        var ts = explicitTimestamp ?? _timeProvider.GetUtcNow();
        var payload = new FederationPresencePayload(
            NodeId: _options.NodeId,
            SenderIdentity: _options.SenderIdentity,
            Status: status,
            TimestampUtc: ts,
            IsHomeAuthority: _options.IsHomeAuthorityFor(workspaceId));

        var payloadJson = FederationJson.SerializePayload(payload);
        var guard = FederationPayloadRedactor.ValidateAndGuard(payloadJson, _options.MaxPayloadBytes);
        if (!guard.IsValid)
        {
            throw new InvalidOperationException($"Presence payload rejected fail-closed: {guard.ErrorReason}");
        }

        var envelope = _signer.SignOutbound(new FederationEnvelope
        {
            TeamId = _options.TeamId,
            WorkspaceId = workspaceId,
            Kind = FederationKinds.Presence,
            SenderNodeId = _options.NodeId,
            SenderIdentity = _options.SenderIdentity,
            TimestampUtc = ts,
            UntrustedAdvisory = true,
            PayloadJson = guard.NormalizedPayloadJson!,
        });

        return new MqttFederationMessage(
            Topic: FederationAccessPolicy.BuildTopic(_options.TeamId, workspaceId, FederationKinds.Presence, _options.NodeId),
            PayloadJson: FederationJson.SerializeEnvelope(envelope),
            QualityOfService: 1,
            Retain: true);
    }

    private List<string> BuildSubscriptionFilters(IReadOnlyList<string> workspaces)
    {
        var team = _options.TeamId.Trim().ToLowerInvariant();
        var filters = new List<string>(workspaces.Count * 6);
        foreach (var ws in workspaces)
        {
            filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.State}");
            filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.Locks}");
            filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.Reviews}");
            filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.Events}");
            filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.Presence}/+");
            filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.AuthorityResponse}/{_options.NodeId.ToLowerInvariant()}");
            if (_options.IsHomeAuthorityFor(ws))
            {
                filters.Add($"{FederationAccessPolicy.TopicRoot}/{team}/{ws}/{FederationKinds.AuthorityRequest}");
            }
        }

        return filters;
    }

    private void EnsureEnabledAndAllowedWorkspace(string workspaceId)
    {
        if (!_options.Enabled || !_transport.IsConnected)
        {
            throw new InvalidOperationException("MQTT federation bridge is disabled or disconnected.");
        }

        if (!_accessPolicy.IsWorkspaceAllowed(workspaceId))
        {
            throw new InvalidOperationException($"Workspace '{workspaceId}' is not allowlisted for federation.");
        }
    }

    private void RecordRejection(string reason)
    {
        Interlocked.Increment(ref _rejectedInboundCount);
        Volatile.Write(ref _lastRejectedReason, reason);
    }
}

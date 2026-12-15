using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;
using AGENTSflow.SwarmBus.Federation.Mqtt.Options;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Security;

/// <summary>
/// Parsed and validated MQTT federation topic segments.
/// </summary>
public sealed record ParsedFederationTopic(
    string TeamId,
    string WorkspaceId,
    string Kind,
    string? TargetNodeId = null);

/// <summary>
/// Result of a fail-closed topic or envelope ACL check.
/// </summary>
public sealed record FederationAclDecision(bool Allowed, string? Reason = null)
{
    public static FederationAclDecision Permit() => new(true, null);
    public static FederationAclDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// Deny-by-default topic and sender ACL guard for MQTT 5 federation.
/// Validates <c>agentsflow/{team}/{workspace}/{kind}</c> (plus <c>presence/{nodeId}</c>,
/// <c>authority/req</c>, and <c>authority/resp/{nodeId}</c>), rejecting wildcards,
/// path traversal, oversized payloads, unknown teams/workspaces/senders, and unauthorized snapshot publishers.
/// </summary>
public sealed partial class FederationAccessPolicy
{
    public const string TopicRoot = "agentsflow";

    private readonly MqttFederationOptions _options;

    public FederationAccessPolicy(MqttFederationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    /// <summary>
    /// Validates and parses a concrete MQTT topic (wildcards <c>+</c>/<c>#</c> and traversal are rejected fail-closed).
    /// </summary>
    public static bool TryParseConcreteTopic(string? topic, out ParsedFederationTopic? parsed, out string? error)
    {
        parsed = null;
        error = null;

        if (string.IsNullOrWhiteSpace(topic))
        {
            error = "Topic must not be empty.";
            return false;
        }

        if (topic.Contains('+', StringComparison.Ordinal) ||
            topic.Contains('#', StringComparison.Ordinal) ||
            topic.Contains('\\', StringComparison.Ordinal) ||
            topic.Contains("..", StringComparison.Ordinal) ||
            topic.Contains('\0', StringComparison.Ordinal))
        {
            error = $"Topic '{topic}' contains forbidden wildcard, backslash, traversal, or null character.";
            return false;
        }

        var segments = topic.Split('/');
        if (segments.Length is < 4 or > 5)
        {
            error = $"Topic '{topic}' does not match 'agentsflow/{{team}}/{{workspace}}/{{kind}}'.";
            return false;
        }

        if (!string.Equals(segments[0], TopicRoot, StringComparison.Ordinal))
        {
            error = $"Topic '{topic}' must begin with '{TopicRoot}/'.";
            return false;
        }

        if (!IsValidIdentifier(segments[1]) || !IsValidIdentifier(segments[2]))
        {
            error = $"Topic '{topic}' has invalid team or workspace segment.";
            return false;
        }

        var team = segments[1].ToLowerInvariant();
        var workspace = PathPatternMatcher.NormalizeWorkspaceId(segments[2]);

        if (segments.Length == 4)
        {
            var kind = segments[3];
            if (kind is FederationKinds.State or FederationKinds.Locks or FederationKinds.Reviews or FederationKinds.Events)
            {
                parsed = new ParsedFederationTopic(team, workspace, kind);
                return true;
            }

            error = $"Topic '{topic}' has unsupported 4-segment kind '{kind}'.";
            return false;
        }

        var seg3 = segments[3];
        var seg4 = segments[4];

        if (string.Equals(seg3, FederationKinds.Presence, StringComparison.Ordinal) && IsValidIdentifier(seg4))
        {
            parsed = new ParsedFederationTopic(team, workspace, FederationKinds.Presence, seg4.ToLowerInvariant());
            return true;
        }

        if (string.Equals(seg3, "authority", StringComparison.Ordinal) && string.Equals(seg4, "req", StringComparison.Ordinal))
        {
            parsed = new ParsedFederationTopic(team, workspace, FederationKinds.AuthorityRequest);
            return true;
        }

        error = $"Topic '{topic}' does not match an allowlisted 5-segment federation pattern.";
        return false;
    }

    /// <summary>
    /// Parses concrete topics including 6-segment <c>agentsflow/{team}/{workspace}/authority/resp/{nodeId}</c>.
    /// </summary>
    public static bool TryParseTopic(string? topic, out ParsedFederationTopic? parsed, out string? error)
    {
        if (string.IsNullOrWhiteSpace(topic))
        {
            parsed = null;
            error = "Topic must not be empty.";
            return false;
        }

        if (!topic.Contains('+', StringComparison.Ordinal) &&
            !topic.Contains('#', StringComparison.Ordinal) &&
            !topic.Contains('\\', StringComparison.Ordinal) &&
            !topic.Contains("..", StringComparison.Ordinal) &&
            !topic.Contains('\0', StringComparison.Ordinal))
        {
            var segments = topic.Split('/');
            if (segments.Length == 6 &&
                string.Equals(segments[0], TopicRoot, StringComparison.Ordinal) &&
                IsValidIdentifier(segments[1]) &&
                IsValidIdentifier(segments[2]) &&
                string.Equals(segments[3], "authority", StringComparison.Ordinal) &&
                string.Equals(segments[4], "resp", StringComparison.Ordinal) &&
                IsValidIdentifier(segments[5]))
            {
                parsed = new ParsedFederationTopic(
                    segments[1].ToLowerInvariant(),
                    PathPatternMatcher.NormalizeWorkspaceId(segments[2]),
                    FederationKinds.AuthorityResponse,
                    segments[5].ToLowerInvariant());
                error = null;
                return true;
            }
        }

        return TryParseConcreteTopic(topic, out parsed, out error);
    }

    public static string BuildTopic(string teamId, string workspaceId, string kind, string? nodeId = null)
    {
        var team = teamId.Trim().ToLowerInvariant();
        var workspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return kind switch
        {
            FederationKinds.Presence => $"{TopicRoot}/{team}/{workspace}/presence/{RequireNodeId(nodeId)}",
            FederationKinds.AuthorityResponse => $"{TopicRoot}/{team}/{workspace}/authority/resp/{RequireNodeId(nodeId)}",
            _ => $"{TopicRoot}/{team}/{workspace}/{kind}",
        };
    }

    /// <summary>
    /// Authorizes an inbound MQTT message and envelope against deny-by-default allowlists and topic bindings.
    /// </summary>
    public FederationAclDecision AuthorizeInbound(string topic, FederationEnvelope envelope, int rawByteCount)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        if (rawByteCount <= 0 || rawByteCount > _options.MaxEnvelopeBytes)
        {
            return FederationAclDecision.Deny(
                $"Envelope byte size ({rawByteCount}) is outside allowed bounds (1..{_options.MaxEnvelopeBytes}).");
        }

        if (!TryParseTopic(topic, out var parsedTopic, out var parseError) || parsedTopic is null)
        {
            return FederationAclDecision.Deny(parseError ?? "Invalid topic.");
        }

        if (!IsTeamAllowed(parsedTopic.TeamId))
        {
            return FederationAclDecision.Deny($"Team '{parsedTopic.TeamId}' is not in AllowedTeams.");
        }

        if (!IsWorkspaceAllowed(parsedTopic.WorkspaceId))
        {
            return FederationAclDecision.Deny($"Workspace '{parsedTopic.WorkspaceId}' is not in AllowedWorkspaces.");
        }

        if (!IsValidIdentifier(envelope.SenderIdentity) || !IsSenderAllowed(envelope.SenderIdentity))
        {
            return FederationAclDecision.Deny($"Sender '{envelope.SenderIdentity}' is invalid or not in AllowedSenders.");
        }

        if (!IsValidIdentifier(envelope.SenderNodeId))
        {
            return FederationAclDecision.Deny($"Invalid SenderNodeId '{envelope.SenderNodeId}'.");
        }

        if (!string.Equals(envelope.TeamId.Trim(), parsedTopic.TeamId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(PathPatternMatcher.NormalizeWorkspaceId(envelope.WorkspaceId), parsedTopic.WorkspaceId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(envelope.Kind.Trim(), parsedTopic.Kind, StringComparison.Ordinal))
        {
            return FederationAclDecision.Deny("Envelope team/workspace/kind does not match MQTT topic.");
        }

        if (parsedTopic.Kind == FederationKinds.Presence &&
            !string.Equals(envelope.SenderNodeId.Trim(), parsedTopic.TargetNodeId, StringComparison.OrdinalIgnoreCase))
        {
            return FederationAclDecision.Deny("Presence topic nodeId does not match envelope SenderNodeId.");
        }

        if (IsHomeAuthorityOnlyKind(parsedTopic.Kind) &&
            !IsAuthorizedHomeAuthorityForWorkspace(parsedTopic.WorkspaceId, envelope.SenderNodeId, envelope.SenderIdentity))
        {
            return FederationAclDecision.Deny(
                $"Sender '{envelope.SenderIdentity}' ({envelope.SenderNodeId}) is not the designated Home Authority for '{parsedTopic.WorkspaceId}'.");
        }

        if (!string.IsNullOrWhiteSpace(envelope.ResponseTopic) &&
            (!TryParseTopic(envelope.ResponseTopic, out var respTopic, out _) ||
             respTopic is null ||
             respTopic.Kind != FederationKinds.AuthorityResponse ||
             !string.Equals(respTopic.TeamId, parsedTopic.TeamId, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(respTopic.WorkspaceId, parsedTopic.WorkspaceId, StringComparison.OrdinalIgnoreCase) ||
             !string.Equals(respTopic.TargetNodeId, envelope.SenderNodeId.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return FederationAclDecision.Deny("ResponseTopic is invalid or does not match sender node authority response path.");
        }

        return FederationAclDecision.Permit();
    }

    public bool IsTeamAllowed(string teamId) =>
        _options.AllowedTeams.Count > 0 &&
        _options.AllowedTeams.Contains(teamId.Trim());

    public bool IsWorkspaceAllowed(string workspaceId)
    {
        if (_options.AllowedWorkspaces.Count == 0)
        {
            return false;
        }

        var normalized = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return _options.GetNormalizedAllowedWorkspaces().Contains(normalized, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsSenderAllowed(string senderIdentity) =>
        !string.IsNullOrWhiteSpace(senderIdentity) &&
        _options.AllowedSenders.Count > 0 &&
        _options.AllowedSenders.Contains(senderIdentity.Trim());

    public bool IsAuthorizedHomeAuthorityForWorkspace(string workspaceId, string senderNodeId, string senderIdentity)
    {
        var ws = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        var trimmedNode = senderNodeId.Trim();
        var trimmedIdentity = senderIdentity.Trim();

        string expectedNodeId;
        if (_options.TryGetConfiguredHomeAuthority(ws, out var configuredNodeId))
        {
            expectedNodeId = configuredNodeId.Trim();
        }
        else if (_options.IsHomeAuthorityFor(ws))
        {
            expectedNodeId = _options.NodeId.Trim();
        }
        else
        {
            return false;
        }

        if (!string.Equals(trimmedNode, expectedNodeId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_options.TrustedPeers.TryGetValue(expectedNodeId, out var peer))
        {
            return string.Equals(trimmedIdentity, peer.SenderIdentity.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(expectedNodeId, _options.NodeId.Trim(), StringComparison.OrdinalIgnoreCase) &&
               string.Equals(trimmedIdentity, _options.SenderIdentity.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsValidIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && IdentifierRegex().IsMatch(value.Trim());

    public static bool IsRetainedSnapshotKind(string kind) =>
        kind is FederationKinds.State or FederationKinds.Locks or FederationKinds.Reviews or FederationKinds.Presence;

    private static bool IsHomeAuthorityOnlyKind(string kind) =>
        kind is FederationKinds.Locks or FederationKinds.Reviews or FederationKinds.State or FederationKinds.AuthorityResponse;

    private static string RequireNodeId(string? nodeId)
    {
        if (!IsValidIdentifier(nodeId))
        {
            throw new ArgumentException("A valid nodeId identifier is required for this topic kind.", nameof(nodeId));
        }

        return nodeId!.Trim().ToLowerInvariant();
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierRegex();
}

using System.Net;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Federation.Mqtt.Security;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Options;

/// <summary>
/// Trusted collaborator node record binding <see cref="NodeId"/>, <see cref="SenderIdentity"/>,
/// and ECDSA P-256 public key (<see cref="KeyId"/>, <see cref="PublicKeyBase64"/>).
/// </summary>
public sealed record TrustedPeerConfig(
    string NodeId,
    string SenderIdentity,
    string KeyId,
    string PublicKeyBase64);

/// <summary>
/// Opt-in configuration for <c>AGENTSflow.SwarmBus.Federation.Mqtt</c>.
/// Federation is disabled by default, requires TLS 1.3 (<see cref="UseTls"/> = <c>true</c>)
/// for any non-loopback MQTT broker, and requires signed envelopes (<see cref="RequireSignedEnvelopes"/> = <c>true</c>).
/// </summary>
public sealed class MqttFederationOptions
{
    public bool Enabled { get; init; }
    public string BrokerHost { get; init; } = "127.0.0.1";
    public int BrokerPort { get; init; } = 8883;
    public bool UseTls { get; init; } = true;
    public string TeamId { get; init; } = string.Empty;
    public string NodeId { get; init; } = string.Empty;
    public string SenderIdentity { get; init; } = string.Empty;
    public string? ModelFamily { get; init; }
    public string? CanonicalModelId { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public string? SigningKeyId { get; init; }
    public string? SigningPrivateKeyBase64 { get; init; }
    public string? EpochDatabasePath { get; init; }
    public bool RequireSignedEnvelopes { get; init; } = true;
    public bool RequireModelProvenanceForReviews { get; init; } = true;
    public uint SessionExpirySeconds { get; init; } = 3600;
    public TimeSpan AuthorityRpcTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan MaxMessageAge { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan MaxFutureClockSkew { get; init; } = TimeSpan.FromMinutes(1);
    public int MaxPayloadBytes { get; init; } = FederationPayloadRedactor.DefaultMaxPayloadBytes;
    public int MaxEnvelopeBytes { get; init; } = 32 * 1024;

    public IReadOnlySet<string> AllowedTeams { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> AllowedWorkspaces { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public IReadOnlySet<string> AllowedSenders { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Trusted peer public keys indexed by <c>NodeId</c>.
    /// </summary>
    public IReadOnlyDictionary<string, TrustedPeerConfig> TrustedPeers { get; init; } =
        new Dictionary<string, TrustedPeerConfig>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Normalized workspace IDs for which THIS node acts as the single authoritative Home Authority.
    /// </summary>
    public IReadOnlySet<string> HomeAuthorityWorkspaces { get; init; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Maps normalized workspace IDs to the designated Home Authority <c>NodeId</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string> WorkspaceHomeAuthorities { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns <c>true</c> if <paramref name="host"/> resolves strictly to a loopback address
    /// (<c>localhost</c>, <c>127.x.x.x</c>, or <c>::1</c>). Wildcards like <c>0.0.0.0</c> return <c>false</c>.
    /// </summary>
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim();
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(trimmed, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6)
            {
                ip = ip.MapToIPv4();
            }

            return IPAddress.IsLoopback(ip);
        }

        return false;
    }

    /// <summary>
    /// Validates security and identity invariants, failing closed if any required setting is missing or insecure.
    /// </summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(BrokerHost))
        {
            throw new InvalidOperationException("MqttFederationOptions.BrokerHost must not be empty.");
        }

        if (BrokerPort is < 1 or > 65535)
        {
            throw new InvalidOperationException($"MqttFederationOptions.BrokerPort '{BrokerPort}' is out of range (1..65535).");
        }

        if (!UseTls && !IsLoopbackHost(BrokerHost))
        {
            throw new InvalidOperationException(
                $"Plaintext MQTT (UseTls=false) is forbidden for non-loopback broker host '{BrokerHost}'. TLS 1.3 is required.");
        }

        if (MaxPayloadBytes <= 0 || MaxEnvelopeBytes < MaxPayloadBytes)
        {
            throw new InvalidOperationException("MqttFederationOptions payload and envelope limits are invalid.");
        }

        if (AuthorityRpcTimeout <= TimeSpan.Zero || MaxMessageAge <= TimeSpan.Zero || MaxFutureClockSkew < TimeSpan.Zero)
        {
            throw new InvalidOperationException("MqttFederationOptions timeouts and clock skew bounds are invalid.");
        }

        if (!Enabled)
        {
            return;
        }

        if (!FederationAccessPolicy.IsValidIdentifier(TeamId))
        {
            throw new InvalidOperationException("MqttFederationOptions.TeamId must be a valid identifier when federation is enabled.");
        }

        if (!FederationAccessPolicy.IsValidIdentifier(NodeId))
        {
            throw new InvalidOperationException("MqttFederationOptions.NodeId must be a valid identifier when federation is enabled.");
        }

        if (!FederationAccessPolicy.IsValidIdentifier(SenderIdentity))
        {
            throw new InvalidOperationException("MqttFederationOptions.SenderIdentity must be a valid identifier (no ':' or whitespace) when federation is enabled.");
        }

        if (!RequireSignedEnvelopes && !IsLoopbackHost(BrokerHost))
        {
            throw new InvalidOperationException("Unsigned envelopes (RequireSignedEnvelopes=false) are forbidden for non-loopback brokers.");
        }

        if (GetNormalizedAllowedWorkspaces().Count != 1)
        {
            throw new InvalidOperationException(
                "MqttFederationOptions.AllowedWorkspaces must contain exactly one workspace per MQTT connection so Last Will covers 100% of active workspaces.");
        }

        if (AllowedTeams.Count == 0 || !AllowedTeams.Contains(TeamId.Trim()))
        {
            throw new InvalidOperationException("MqttFederationOptions.AllowedTeams must allow the configured TeamId.");
        }

        if (AllowedSenders.Count == 0 || !AllowedSenders.Contains(SenderIdentity.Trim()))
        {
            throw new InvalidOperationException("MqttFederationOptions.AllowedSenders must allow the configured SenderIdentity.");
        }

        if (RequireSignedEnvelopes)
        {
            if (string.IsNullOrWhiteSpace(SigningKeyId) || string.IsNullOrWhiteSpace(SigningPrivateKeyBase64))
            {
                throw new InvalidOperationException(
                    "MqttFederationOptions requires SigningKeyId and SigningPrivateKeyBase64 when RequireSignedEnvelopes is true.");
            }

            if (TrustedPeers.Count == 0)
            {
                throw new InvalidOperationException(
                    "MqttFederationOptions.TrustedPeers must not be empty when RequireSignedEnvelopes is true.");
            }

            foreach (var peer in TrustedPeers.Values)
            {
                if (!FederationAccessPolicy.IsValidIdentifier(peer.NodeId) ||
                    !FederationAccessPolicy.IsValidIdentifier(peer.SenderIdentity))
                {
                    throw new InvalidOperationException(
                        $"TrustedPeer '{peer.NodeId}' has invalid NodeId or SenderIdentity.");
                }
            }
        }

        var normalizedMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in WorkspaceHomeAuthorities)
        {
            var normalizedWs = PathPatternMatcher.NormalizeWorkspaceId(kv.Key);
            if (!FederationAccessPolicy.IsValidIdentifier(kv.Value))
            {
                throw new InvalidOperationException(
                    $"WorkspaceHomeAuthorities entry for '{normalizedWs}' has invalid NodeId '{kv.Value}'.");
            }

            var mappedNode = kv.Value.Trim();
            if (normalizedMappings.TryGetValue(normalizedWs, out var priorNode) &&
                !string.Equals(priorNode, mappedNode, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Conflicting WorkspaceHomeAuthorities aliases for '{normalizedWs}': '{priorNode}' vs '{mappedNode}'.");
            }

            normalizedMappings[normalizedWs] = mappedNode;
        }

        foreach (var ws in HomeAuthorityWorkspaces)
        {
            var normalizedWs = PathPatternMatcher.NormalizeWorkspaceId(ws);
            if (normalizedMappings.TryGetValue(normalizedWs, out var mappedNode) &&
                !string.Equals(mappedNode, NodeId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Conflicting Home Authority configuration for workspace '{normalizedWs}': HomeAuthorityWorkspaces includes this node, but WorkspaceHomeAuthorities designates '{mappedNode}'.");
            }
        }

        var actsAsHomeAuthority = GetNormalizedAllowedWorkspaces().Any(IsHomeAuthorityFor);
        if (actsAsHomeAuthority && string.IsNullOrWhiteSpace(EpochDatabasePath))
        {
            throw new InvalidOperationException(
                "MqttFederationOptions.EpochDatabasePath is required for an enabled Home Authority so LeaseEpoch fencing survives restarts.");
        }
    }

    /// <summary>
    /// Returns normalized allowed workspaces using canonical <see cref="PathPatternMatcher.NormalizeWorkspaceId"/>.
    /// </summary>
    public IReadOnlyList<string> GetNormalizedAllowedWorkspaces() =>
        AllowedWorkspaces
            .Select(PathPatternMatcher.NormalizeWorkspaceId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Returns <c>true</c> if this node is configured as Home Authority for <paramref name="workspaceId"/>.
    /// </summary>
    public bool IsHomeAuthorityFor(string workspaceId)
    {
        var normalized = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        if (TryGetConfiguredHomeAuthority(normalized, out var configured))
        {
            return string.Equals(configured.Trim(), NodeId.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return HomeAuthorityWorkspaces.Any(w =>
            string.Equals(PathPatternMatcher.NormalizeWorkspaceId(w), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public bool TryGetConfiguredHomeAuthority(string workspaceId, out string authorityNodeId)
    {
        var normalized = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        string? matched = null;
        foreach (var kv in WorkspaceHomeAuthorities)
        {
            if (string.Equals(PathPatternMatcher.NormalizeWorkspaceId(kv.Key), normalized, StringComparison.OrdinalIgnoreCase))
            {
                var candidate = kv.Value.Trim();
                if (matched is not null && !string.Equals(matched, candidate, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Conflicting WorkspaceHomeAuthorities aliases for '{normalized}': '{matched}' vs '{candidate}'.");
                }

                matched = candidate;
            }
        }

        if (matched is not null)
        {
            authorityNodeId = matched;
            return true;
        }

        authorityNodeId = string.Empty;
        return false;
    }
}

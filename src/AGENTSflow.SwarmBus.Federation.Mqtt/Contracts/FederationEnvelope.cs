using System.Text.Json;
using System.Text.Json.Serialization;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Contracts;

/// <summary>
/// Canonical MQTT 5 federation topic kinds under <c>agentsflow/{team}/{workspace}/{kind}</c>.
/// </summary>
public static class FederationKinds
{
    public const string State = "state";
    public const string Locks = "locks";
    public const string Reviews = "reviews";
    public const string Events = "events";
    public const string Presence = "presence";
    public const string AuthorityRequest = "authority/req";
    public const string AuthorityResponse = "authority/resp";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        State,
        Locks,
        Reviews,
        Events,
        Presence,
        AuthorityRequest,
        AuthorityResponse,
    };
}

/// <summary>
/// A2A-v1.0-forward-compatible federation envelope transmitted over MQTT 5.
/// All inbound envelopes are treated as untrusted advisory coordination metadata (<see cref="UntrustedAdvisory"/>).
/// </summary>
public sealed record FederationEnvelope
{
    public const string CurrentProtocolVersion = "agentsflow.fed.v1";
    public const string CurrentA2aCompatVersion = "1.0";

    public string ProtocolVersion { get; init; } = CurrentProtocolVersion;
    public string A2aCompatVersion { get; init; } = CurrentA2aCompatVersion;
    public string MessageId { get; init; } = Guid.NewGuid().ToString("D");
    public string TeamId { get; init; } = string.Empty;
    public string WorkspaceId { get; init; } = string.Empty;
    public string Kind { get; init; } = FederationKinds.Events;
    public string SenderNodeId { get; init; } = string.Empty;
    public string SenderIdentity { get; init; } = string.Empty;
    public string? KeyId { get; init; }
    public string? Nonce { get; init; }
    public string? Signature { get; init; }
    public string? CorrelationId { get; init; }
    public string? ResponseTopic { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAtUtc { get; init; }

    /// <summary>
    /// Marks foreign coordination data as untrusted advisory metadata.
    /// Inbound deserialization always normalizes this flag to <c>true</c>.
    /// </summary>
    public bool UntrustedAdvisory { get; init; } = true;

    public string? A2aContextId { get; init; }
    public string? A2aTaskId { get; init; }
    public string? ModelFamily { get; init; }
    public string? CanonicalModelId { get; init; }
    public string PayloadJson { get; init; } = "{}";

    /// <summary>
    /// Returns a copy with <see cref="UntrustedAdvisory"/> forced to <c>true</c> so remote peers can never self-assert trust.
    /// </summary>
    public FederationEnvelope AsUntrustedAdvisory() =>
        UntrustedAdvisory ? this : this with { UntrustedAdvisory = true };
}

/// <summary>
/// Shared JSON serialization helpers for federation envelopes and coordination payloads.
/// </summary>
public static class FederationJson
{
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        MaxDepth = 16,
    };

    public static string SerializeEnvelope(FederationEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return JsonSerializer.Serialize(envelope, SerializerOptions);
    }

    public static bool TryDeserializeInboundEnvelope(string json, out FederationEnvelope? envelope, out string? error)
    {
        envelope = null;
        error = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Envelope JSON is empty.";
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<FederationEnvelope>(json, SerializerOptions);
            if (parsed is null)
            {
                error = "Envelope JSON deserialized to null.";
                return false;
            }

            envelope = parsed.AsUntrustedAdvisory();
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Malformed federation envelope JSON: {ex.Message}";
            return false;
        }
    }

    public static string SerializePayload<T>(T payload) =>
        JsonSerializer.Serialize(payload, SerializerOptions);

    public static bool TryDeserializePayload<T>(string payloadJson, out T? value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return false;
        }

        try
        {
            value = JsonSerializer.Deserialize<T>(payloadJson, SerializerOptions);
            return value is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

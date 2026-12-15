using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AGENTSflow.SwarmBus.Federation.Mqtt.Security;

/// <summary>
/// Outcome of fail-closed payload validation and secret/prompt inspection.
/// </summary>
public sealed record FederationPayloadValidationResult(
    bool IsValid,
    string? ErrorReason = null,
    string? NormalizedPayloadJson = null)
{
    public static FederationPayloadValidationResult Valid(string normalizedJson) =>
        new(true, null, normalizedJson);

    public static FederationPayloadValidationResult Invalid(string reason) =>
        new(false, reason, null);
}

/// <summary>
/// Fail-closed guard ensuring MQTT federation payloads contain strictly allowlisted, bounded coordination metadata
/// and never carry unknown properties, multiline prompt prose, Markdown code fences, URLs, credentials, or home paths.
/// </summary>
public static partial class FederationPayloadRedactor
{
    public const int DefaultMaxPayloadBytes = 16 * 1024;
    public const int MaxJsonDepth = 8;
    public const int MaxStringValueLength = 256;

    private static readonly HashSet<string> AllowedPropertyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        // Project state projection
        "workspaceId",
        "activeGoal",
        "currentSlice",
        "lifecyclePhase",
        "roundNumber",
        "solRoundStatus",
        "opusRoundStatus",
        "geminiRoundStatus",
        "lastAuditSha",
        "updatedAtUtc",
        "updatedBy",
        "authorityNodeId",
        // Lock & review snapshots
        "leaseEpoch",
        "mirroredAtUtc",
        "locks",
        "claims",
        "agent",
        "pathPattern",
        "prNumber",
        "claimedAtUtc",
        "expiresAtUtc",
        "completedAtUtc",
        "headSha",
        "role",
        "status",
        "modelFamily",
        "canonicalModelId",
        // Coordination event
        "eventType",
        "topic",
        "issueNumber",
        "verdict",
        "recipient",
        // Presence
        "nodeId",
        "senderIdentity",
        "timestampUtc",
        "isHomeAuthority",
        // Authority RPC request & response
        "operation",
        "paths",
        "ttlMinutes",
        "expectedLeaseEpoch",
        "ok",
        "errorCode",
        "errorMessage",
        "claimedPaths",
        "conflicts",
        "removedCount",
        "reviewClaimed",
        "reviewReleased",
        "reviewStatus",
        "reviewHolder",
        "reviewReason",
        "requestedPath",
        "conflictingAgent",
        "conflictingPath",
        "conflictingPr",
    };

    private static readonly (string RuleName, Func<Regex> Pattern)[] SecretPatterns =
    [
        ("GitHubToken", GitHubTokenRegex),
        ("GitHubFineGrainedPat", GitHubFineGrainedPatRegex),
        ("AnthropicApiKey", AnthropicApiKeyRegex),
        ("OpenAiStyleSecretKey", OpenAiSecretKeyRegex),
        ("GoogleApiKey", GoogleApiKeyRegex),
        ("AwsAccessKeyId", AwsAccessKeyIdRegex),
        ("PrivateKeyPemHeader", PrivateKeyHeaderRegex),
        ("SlackToken", SlackTokenRegex),
        ("BearerToken", BearerTokenRegex),
        ("WindowsHomePath", WindowsHomePathRegex),
        ("PosixHomePath", PosixHomePathRegex),
    ];

    /// <summary>
    /// Validates <paramref name="payloadJson"/> fail-closed against size limits, JSON structure,
    /// strict property allowlist, single-line metadata bounds, and secret/path literal patterns.
    /// </summary>
    public static FederationPayloadValidationResult ValidateAndGuard(
        string? payloadJson,
        int maxPayloadBytes = DefaultMaxPayloadBytes)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return FederationPayloadValidationResult.Invalid("PayloadJson is empty.");
        }

        if (maxPayloadBytes <= 0)
        {
            return FederationPayloadValidationResult.Invalid("MaxPayloadBytes must be positive.");
        }

        var byteCount = Encoding.UTF8.GetByteCount(payloadJson);
        if (byteCount > maxPayloadBytes)
        {
            return FederationPayloadValidationResult.Invalid(
                $"PayloadJson exceeds maximum allowed size ({byteCount} > {maxPayloadBytes} bytes).");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(payloadJson, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = MaxJsonDepth,
            });
        }
        catch (JsonException ex)
        {
            return FederationPayloadValidationResult.Invalid($"PayloadJson is invalid JSON: {ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return FederationPayloadValidationResult.Invalid("PayloadJson root must be a JSON object.");
            }

            if (!TryInspectElement(doc.RootElement, depth: 0, out var error))
            {
                return FederationPayloadValidationResult.Invalid(error!);
            }

            return FederationPayloadValidationResult.Valid(doc.RootElement.GetRawText());
        }
    }

    /// <summary>
    /// Sanitizes an optional metadata label (e.g., goal/slice/topic) to a bounded single-line string
    /// free of secrets, URLs, Markdown fences, or control characters; returns <c>null</c> if unsafe.
    /// </summary>
    public static string? SanitizeMetadataLabel(string? raw, int maxLength = 120)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var singleLine = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        // Inspect the full string BEFORE truncation so a secret crossing maxLength cannot evade detection.
        if (HasDisallowedProseMarkers(singleLine) || MatchesAnySecretPattern(singleLine, out _))
        {
            return null;
        }

        return singleLine.Length > maxLength ? singleLine[..maxLength] : singleLine;
    }

    private static bool TryInspectElement(JsonElement element, int depth, out string? error)
    {
        if (depth > MaxJsonDepth)
        {
            error = $"PayloadJson exceeded max nesting depth ({MaxJsonDepth}).";
            return false;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    if (!AllowedPropertyKeys.Contains(prop.Name))
                    {
                        error = $"Unknown or forbidden metadata field '{prop.Name}' rejected by fail-closed allowlist guard.";
                        return false;
                    }

                    if (!TryInspectElement(prop.Value, depth + 1, out error))
                    {
                        return false;
                    }
                }

                error = null;
                return true;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (!TryInspectElement(item, depth + 1, out error))
                    {
                        return false;
                    }
                }

                error = null;
                return true;

            case JsonValueKind.String:
                var val = element.GetString() ?? string.Empty;
                if (val.Length > MaxStringValueLength)
                {
                    error = $"String field length ({val.Length}) exceeds max allowed ({MaxStringValueLength}).";
                    return false;
                }

                if (val.Contains('\n', StringComparison.Ordinal) ||
                    val.Contains('\r', StringComparison.Ordinal) ||
                    HasDisallowedProseMarkers(val))
                {
                    error = "Multiline text, Markdown code fences, or URLs are forbidden in coordination metadata.";
                    return false;
                }

                if (MatchesAnySecretPattern(val, out var ruleName))
                {
                    error = $"Sensitive literal matched '{ruleName}' and was rejected fail-closed.";
                    return false;
                }

                error = null;
                return true;

            default:
                error = null;
                return true;
        }
    }

    private static bool HasDisallowedProseMarkers(string value) =>
        value.Contains("```", StringComparison.Ordinal) ||
        value.Contains("http://", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("https://", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesAnySecretPattern(string value, out string? matchedRule)
    {
        foreach (var (ruleName, getRegex) in SecretPatterns)
        {
            if (getRegex().IsMatch(value))
            {
                matchedRule = ruleName;
                return true;
            }
        }

        matchedRule = null;
        return false;
    }

    [GeneratedRegex(@"\bgh[pousr]_[A-Za-z0-9]{20,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"\bgithub_pat_[A-Za-z0-9_]{20,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubFineGrainedPatRegex();

    [GeneratedRegex(@"\bsk-ant-[A-Za-z0-9_-]{20,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AnthropicApiKeyRegex();

    [GeneratedRegex(@"\bsk-(?:proj-|svcacct-|admin-)?[A-Za-z0-9_-]{20,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex OpenAiSecretKeyRegex();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_-]{30,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.CultureInvariant)]
    private static partial Regex AwsAccessKeyIdRegex();

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKeyHeaderRegex();

    [GeneratedRegex(@"\bxox[bpar]-[A-Za-z0-9-]{10,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex SlackTokenRegex();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)[A-Z]:[/\\]Users[/\\][^/\\\s""']+", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsHomePathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_:/])(?:/home|/Users)/[A-Za-z0-9._-]+(?:/|$)", RegexOptions.CultureInvariant)]
    private static partial Regex PosixHomePathRegex();
}

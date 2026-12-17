using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.Dashboard.Api.Configuration;

public static partial class SwarmWorkspaceConfigLoader
{
    private static readonly string[] RequiredProhibitedFableModels =
    [
        "Claude Fable 5.2",
        "claude-fable-5-2"
    ];

    private static readonly HashSet<string> AllowedFamilies = new(StringComparer.Ordinal)
    {
        "claude",
        "openai",
        "gemini"
    };

    private static readonly HashSet<string> AllowedWakeAdapterKinds = new(StringComparer.Ordinal)
    {
        "none",
        "codex-queue",
        "claude-ephemeral",
        "antigravity-http"
    };

    private static string RequireNonEmptyLiteral(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new SwarmConfigValidationException($"Field '{fieldName}' is required and must not be empty.");
        }

        return raw.Trim();
    }

    private static string RequireSlug(string? raw, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new SwarmConfigValidationException($"Field '{fieldName}' is required and must not be empty.");
        }

        var trimmed = raw.Trim();
        if (!SlugRegex().IsMatch(trimmed))
        {
            throw new SwarmConfigValidationException(
                $"Field '{fieldName}' value '{trimmed}' must match lowercase slug pattern ^[a-z0-9-]+$.");
        }

        return trimmed;
    }

    private static IReadOnlyDictionary<string, CapabilityProfileDefinition> ParseCapabilityProfiles(
        CapabilityProfilesDto? dto,
        string? rawJson = null)
    {
        if (dto is null)
        {
            throw new SwarmConfigValidationException("Section 'capabilityProfiles' is required.");
        }

        if (!string.IsNullOrWhiteSpace(rawJson))
        {
            EnsureNoConcurrentAliasKeysInRawJson(rawJson);
        }

        return new Dictionary<string, CapabilityProfileDefinition>(StringComparer.Ordinal)
        {
            [SwarmRoleCatalog.Architect] = ParseCanonicalOrLegacyProfile(dto.Architect, dto.P1, SwarmRoleCatalog.Architect, "P1"),
            [SwarmRoleCatalog.Systems] = ParseCanonicalOrLegacyProfile(dto.Systems, dto.P2, SwarmRoleCatalog.Systems, "P2"),
            [SwarmRoleCatalog.Creative] = ParseCanonicalOrLegacyProfile(dto.Creative, dto.P3, SwarmRoleCatalog.Creative, "P3"),
            [SwarmRoleCatalog.Builder] = ParseCanonicalOrLegacyProfile(dto.Builder, dto.P4, SwarmRoleCatalog.Builder, "P4")
        };
    }

    private static void EnsureNoConcurrentAliasKeysInRawJson(string rawJson)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(rawJson);
        if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty("capabilityProfiles", out var capEl) ||
            capEl.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return;
        }

        ReadOnlySpan<(string Canonical, string Legacy)> pairs =
        [
            (SwarmRoleCatalog.Architect, "P1"),
            (SwarmRoleCatalog.Systems, "P2"),
            (SwarmRoleCatalog.Creative, "P3"),
            (SwarmRoleCatalog.Builder, "P4")
        ];

        foreach (var (canonical, legacy) in pairs)
        {
            if (capEl.TryGetProperty(canonical, out _) && capEl.TryGetProperty(legacy, out _))
            {
                throw new SwarmConfigValidationException(
                    $"Section 'capabilityProfiles' must not define both '{canonical}' and legacy alias '{legacy}'.");
            }
        }
    }

    private static CapabilityProfileDefinition ParseCanonicalOrLegacyProfile(
        CapabilityProfileDto? canonicalDto,
        CapabilityProfileDto? legacyDto,
        string canonicalKey,
        string legacyKey)
    {
        if (canonicalDto is not null && legacyDto is not null)
        {
            throw new SwarmConfigValidationException(
                $"Section 'capabilityProfiles' must not define both '{canonicalKey}' and legacy alias '{legacyKey}'.");
        }

        var selected = canonicalDto ?? legacyDto;
        var pathPrefix = canonicalDto is not null
            ? $"capabilityProfiles.{canonicalKey}"
            : $"capabilityProfiles.{legacyKey}";
        var enforceFrontierTierFloor = canonicalDto is not null &&
                                       !string.Equals(canonicalKey, SwarmRoleCatalog.Builder, StringComparison.Ordinal);
        return ParseProfile(selected, pathPrefix, enforceFrontierTierFloor);
    }

    private static CapabilityProfileDefinition ParseProfile(
        CapabilityProfileDto? dto,
        string pathPrefix,
        bool enforceFrontierTierFloor)
    {
        if (dto is null)
        {
            throw new SwarmConfigValidationException($"Capability profile '{pathPrefix}' is required.");
        }

        var description = RequireNonEmptyLiteral(dto.Description, $"{pathPrefix}.description");
        var allowedModels = ParseLiteralStringArray(dto.AllowedModels, $"{pathPrefix}.allowedModels", allowMissing: false);
        if (allowedModels.Count == 0)
        {
            throw new SwarmConfigValidationException($"Field '{pathPrefix}.allowedModels' must contain at least one model.");
        }

        var prohibitedModels = ParseLiteralStringArray(dto.ProhibitedModels, $"{pathPrefix}.prohibitedModels", allowMissing: false);

        var forbiddenAllowed = allowedModels.FirstOrDefault(
            allowed => allowed.Contains("fable", StringComparison.OrdinalIgnoreCase));
        if (forbiddenAllowed is not null)
        {
            throw new SwarmConfigValidationException(
                $"Field '{pathPrefix}.allowedModels' must not permit prohibited model '{forbiddenAllowed}'.");
        }

        if (enforceFrontierTierFloor)
        {
            var nonFrontierModel = allowedModels.FirstOrDefault(
                allowed => !SwarmRoleCatalog.CanModelSignOffClassMH(allowed));
            if (nonFrontierModel is not null)
            {
                throw new SwarmConfigValidationException(
                    $"Field '{pathPrefix}.allowedModels' violates the Frontier minimum tier floor: model '{nonFrontierModel}' is not an approved Frontier model.");
            }
        }

        var prohibitedSet = new HashSet<string>(prohibitedModels, StringComparer.OrdinalIgnoreCase);
        var missingBan = RequiredProhibitedFableModels.FirstOrDefault(
            requiredBan => !prohibitedSet.Contains(requiredBan));
        if (missingBan is not null)
        {
            throw new SwarmConfigValidationException(
                $"Field '{pathPrefix}.prohibitedModels' must explicitly prohibit '{missingBan}'.");
        }

        var overlappingModel = allowedModels.FirstOrDefault(prohibitedSet.Contains);
        if (overlappingModel is not null)
        {
            throw new SwarmConfigValidationException(
                $"Model '{overlappingModel}' in '{pathPrefix}' cannot appear in both 'allowedModels' and 'prohibitedModels'.");
        }

        return new CapabilityProfileDefinition(description, allowedModels, prohibitedModels);
    }

    private static IReadOnlyList<StandingAgentDefinition> ParseStandingAgents(
        IReadOnlyList<StandingAgentDto?>? dtos,
        IReadOnlyDictionary<string, CapabilityProfileDefinition> capabilityProfiles,
        Func<string, string?> envLookup)
    {
        if (dtos is null || dtos.Count == 0)
        {
            throw new SwarmConfigValidationException("At least one standing agent must be configured in 'standingAgents'.");
        }

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<StandingAgentDefinition>(dtos.Count);
        for (var i = 0; i < dtos.Count; i++)
        {
            result.Add(ParseStandingAgent(dtos[i], i, capabilityProfiles, seenIds, envLookup));
        }

        return result;
    }

    private static StandingAgentDefinition ParseStandingAgent(
        StandingAgentDto? rawDto,
        int index,
        IReadOnlyDictionary<string, CapabilityProfileDefinition> capabilityProfiles,
        HashSet<string> seenIds,
        Func<string, string?> envLookup)
    {
        var dto = rawDto ?? throw new SwarmConfigValidationException($"standingAgents[{index}] must not be null.");
        var id = RequireSlug(dto.Id, $"standingAgents[{index}].id");
        if (!seenIds.Add(id))
        {
            throw new SwarmConfigValidationException($"Duplicate standing agent id '{id}' in 'standingAgents'.");
        }

        var displayName = RequireNonEmptyLiteral(dto.DisplayName, $"standingAgents[{index}].displayName");
        var family = RequireNonEmptyLiteral(dto.Family, $"standingAgents[{index}].family");
        if (!AllowedFamilies.Contains(family))
        {
            throw new SwarmConfigValidationException(
                $"Field 'standingAgents[{index}].family' value '{family}' must be one of: claude, openai, gemini.");
        }

        var rawProfile = RequireNonEmptyLiteral(dto.Profile, $"standingAgents[{index}].profile");
        if (!SwarmRoleCatalog.TryNormalizeRole(rawProfile, out var profile) ||
            !capabilityProfiles.ContainsKey(profile))
        {
            throw new SwarmConfigValidationException(
                $"Field 'standingAgents[{index}].profile' value '{rawProfile}' must be one of: Architect, Systems, Creative, Builder (or legacy P1-P4).");
        }

        var role = RequireNonEmptyLiteral(dto.Role, $"standingAgents[{index}].role");
        var wakeAdapter = ParseWakeAdapter(dto.WakeAdapter, index, envLookup);
        return new StandingAgentDefinition(id, displayName, family, profile, role, wakeAdapter);
    }

    private static WakeAdapterConfig ParseWakeAdapter(
        WakeAdapterDto? dto,
        int agentIndex,
        Func<string, string?> envLookup)
    {
        if (dto is null)
        {
            throw new SwarmConfigValidationException($"Field 'standingAgents[{agentIndex}].wakeAdapter' is required.");
        }

        var adapterKind = RequireNonEmptyLiteral(dto.Kind, $"standingAgents[{agentIndex}].wakeAdapter.kind");
        if (!AllowedWakeAdapterKinds.Contains(adapterKind))
        {
            throw new SwarmConfigValidationException(
                $"Field 'standingAgents[{agentIndex}].wakeAdapter.kind' value '{adapterKind}' is invalid.");
        }

        var threadIdOrEnv = ExpandOptionalString(dto.ThreadIdOrEnv, envLookup);
        var executableOrEnv = ExpandOptionalString(dto.ExecutableOrEnv, envLookup);
        var endpointOrEnv = ExpandOptionalString(dto.EndpointOrEnv, envLookup);

        if (string.Equals(adapterKind, "codex-queue", StringComparison.Ordinal) &&
            string.IsNullOrWhiteSpace(threadIdOrEnv))
        {
            throw new SwarmConfigValidationException(
                $"Field 'standingAgents[{agentIndex}].wakeAdapter.threadIdOrEnv' is required for 'codex-queue' adapters.");
        }

        if (string.Equals(adapterKind, "antigravity-http", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(endpointOrEnv) &&
            !ContainsUnexpandedPlaceholder(endpointOrEnv))
        {
            endpointOrEnv = EnsureAdapterLoopbackEndpoint(endpointOrEnv, agentIndex);
        }

        return new WakeAdapterConfig(adapterKind, threadIdOrEnv, executableOrEnv, endpointOrEnv);
    }

    private static string EnsureAdapterLoopbackEndpoint(string endpoint, int agentIndex)
    {
        try
        {
            return LoopbackBindingGuard.EnsureLoopbackUrl(endpoint);
        }
        catch (InvalidOperationException ex)
        {
            throw new SwarmConfigValidationException(
                $"Field 'standingAgents[{agentIndex}].wakeAdapter.endpointOrEnv' must be a loopback URL: {ex.Message}",
                ex);
        }
    }

    private static IReadOnlyList<string> ParseLiteralStringArray(
        IReadOnlyList<string?>? rawItems,
        string fieldName,
        bool allowMissing)
    {
        if (rawItems is null)
        {
            if (allowMissing)
            {
                return [];
            }

            throw new SwarmConfigValidationException($"Field '{fieldName}' is required.");
        }

        var items = new List<string>(rawItems.Count);
        for (var i = 0; i < rawItems.Count; i++)
        {
            items.Add(RequireNonEmptyLiteral(rawItems[i], $"{fieldName}[{i}]"));
        }

        return items;
    }

    [GeneratedRegex(@"^[a-z0-9-]+$")]
    private static partial Regex SlugRegex();

    [GeneratedRegex(@"^[^/\s]+/[^/\s]+$")]
    private static partial Regex GitHubRepoRegex();
}

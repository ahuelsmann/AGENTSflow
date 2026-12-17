using System.Text.RegularExpressions;
using AGENTSflow.SwarmBus.Core.FlowDeck;

namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Result of validating a cross-family final review against writer-independence and tier-floor invariants.
/// </summary>
public sealed record FinalReviewValidationResult(bool Allowed, string? Reason = null);

/// <summary>
/// Canonical SwarmBus role names (<c>Architect</c>, <c>Systems</c>, <c>Creative</c>, <c>Builder</c>),
/// model-family normalization ("affinity, not lock-in"), legacy <c>P1</c>–<c>P4</c> alias reading,
/// and non-bypassable writer-independence / minimum-tier-floor review invariants (AGENTSflow #96).
/// </summary>
public static partial class SwarmRoleCatalog
{
    public const string Architect = "Architect";
    public const string Systems = "Systems";
    public const string Creative = "Creative";
    public const string Builder = "Builder";

    public const string FamilyAnthropic = "Anthropic";
    public const string FamilyOpenAi = "OpenAI";
    public const string FamilyGoogle = "Google";
    public const string FamilyUnknown = "Unknown";

    public const string CanonicalCreativeVerificationClaimRole = "creative-verification";
    public const string LegacyCreativeVerificationClaimRole = "p3-verification";

    /// <summary>All 4 canonical Swarm role names (in display order).</summary>
    public static IReadOnlyList<string> CanonicalRoles { get; } =
    [
        Architect,
        Systems,
        Creative,
        Builder
    ];

    /// <summary>All 3 supported Frontier model families.</summary>
    public static IReadOnlyList<string> CanonicalFamilies { get; } =
    [
        FamilyAnthropic,
        FamilyOpenAi,
        FamilyGoogle
    ];

    private static readonly Dictionary<string, string> RoleAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        [Architect] = Architect,
        ["P1"] = Architect,
        [Systems] = Systems,
        ["P2"] = Systems,
        [Creative] = Creative,
        ["P3"] = Creative,
        [Builder] = Builder,
        ["P4"] = Builder
    };

    /// <summary>
    /// Resolves a canonical role name or legacy <c>P1</c>–<c>P4</c> alias to its canonical role name.
    /// </summary>
    public static bool TryNormalizeRole(string? rawRole, out string canonicalRole)
    {
        if (string.IsNullOrWhiteSpace(rawRole))
        {
            canonicalRole = string.Empty;
            return false;
        }

        if (RoleAliases.TryGetValue(rawRole.Trim(), out var resolved))
        {
            canonicalRole = resolved;
            return true;
        }

        canonicalRole = string.Empty;
        return false;
    }

    /// <summary>
    /// Maps a canonical role or legacy <c>P1</c>–<c>P4</c> alias to its canonical role name, or returns
    /// <paramref name="fallbackRole"/> when unrecognized.
    /// </summary>
    public static string NormalizeRole(string? rawRole, string fallbackRole = Creative) =>
        TryNormalizeRole(rawRole, out var canonical) ? canonical : fallbackRole;

    /// <summary>
    /// Maps a canonical role or legacy <c>P1</c>–<c>P4</c> alias to its canonical role name, or returns
    /// the trimmed input unchanged when unrecognized.
    /// </summary>
    public static string NormalizeRoleOrSelf(string? rawRole) =>
        TryNormalizeRole(rawRole, out var canonical)
            ? canonical
            : (rawRole ?? string.Empty).Trim();

    /// <summary>
    /// Maps legacy <c>p3-verification</c> review-claim role values to canonical <c>creative-verification</c> on read/write.
    /// </summary>
    public static string NormalizeReviewClaimRole(string? rawReviewRole)
    {
        var trimmed = (rawReviewRole ?? string.Empty).Trim().ToLowerInvariant();
        return string.Equals(trimmed, LegacyCreativeVerificationClaimRole, StringComparison.Ordinal)
            ? CanonicalCreativeVerificationClaimRole
            : trimmed;
    }

    /// <summary>
    /// Resolves a model identifier, tool name, or family string to <c>Anthropic</c>, <c>OpenAI</c>,
    /// <c>Google</c>, or <c>Unknown</c>. Never treats placeholders or unrecognized tokens as an independent family.
    /// </summary>
    public static string NormalizeFamily(string? rawFamilyOrModel)
    {
        if (string.IsNullOrWhiteSpace(rawFamilyOrModel))
        {
            return FamilyUnknown;
        }

        var trimmed = rawFamilyOrModel.Trim();
        if (string.Equals(trimmed, "unknown", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "unknown model", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "not detected", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "<synthetic>", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "synthetic", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "codex-auto-review", StringComparison.OrdinalIgnoreCase))
        {
            return FamilyUnknown;
        }

        if (FlowDeckModelAllowlist.TryResolveApprovedModel(trimmed, out var approved))
        {
            return approved.Family switch
            {
                "claude" => FamilyAnthropic,
                "openai" => FamilyOpenAi,
                "gemini" => FamilyGoogle,
                _ => FamilyUnknown
            };
        }

        var lower = trimmed.ToLowerInvariant();
        var isAnthropic = lower.Contains("fable", StringComparison.Ordinal) ||
                          lower.Contains("opus", StringComparison.Ordinal) ||
                          lower.Contains("sonnet", StringComparison.Ordinal) ||
                          lower.Contains("haiku", StringComparison.Ordinal) ||
                          lower.Contains("claude", StringComparison.Ordinal) ||
                          lower.Contains("anthropic", StringComparison.Ordinal);
        var isOpenAi = lower.Contains("gpt-oss", StringComparison.Ordinal) ||
                       lower.Contains("120b", StringComparison.Ordinal) ||
                       lower.Contains("astra", StringComparison.Ordinal) ||
                       lower.Contains("gpt", StringComparison.Ordinal) ||
                       lower.Contains("codex", StringComparison.Ordinal) ||
                       lower.Contains("chatgpt", StringComparison.Ordinal) ||
                       lower.Contains("openai", StringComparison.Ordinal) ||
                       SolTokenRegex().IsMatch(lower);
        var hasExplicitGoogleModelOrFamily = lower.Contains("hydrogen", StringComparison.Ordinal) ||
                                             lower.Contains("carbon", StringComparison.Ordinal) ||
                                             lower.Contains("argon", StringComparison.Ordinal) ||
                                             lower.Contains("neon", StringComparison.Ordinal) ||
                                             lower.Contains("gemini", StringComparison.Ordinal) ||
                                             lower.Contains("google", StringComparison.Ordinal);

        var conflictCount = (isAnthropic ? 1 : 0) + (isOpenAi ? 1 : 0) + (hasExplicitGoogleModelOrFamily ? 1 : 0);
        if (conflictCount > 1)
        {
            // Conflicting multi-family tokens (e.g. "GPT-6.2 Sol (Claude)") fail closed as Unknown.
            return FamilyUnknown;
        }

        if (isAnthropic)
        {
            return FamilyAnthropic;
        }

        if (isOpenAi)
        {
            return FamilyOpenAi;
        }

        if (hasExplicitGoogleModelOrFamily || lower.Contains("antigravity", StringComparison.Ordinal))
        {
            return FamilyGoogle;
        }

        return FamilyUnknown;
    }

    /// <summary>
    /// Verifies that any of the 3 model families may staff any of the 4 canonical roles (12 valid combinations).
    /// </summary>
    public static bool IsValidRoleFamilyCombination(string? familyOrModel, string? role)
    {
        var family = NormalizeFamily(familyOrModel);
        return !string.Equals(family, FamilyUnknown, StringComparison.Ordinal) &&
               TryNormalizeRole(role, out _);
    }

    /// <summary>
    /// Returns <c>true</c> for fast routine <c>Builder</c>-tier (or read-only explore / prohibited) models
    /// that must NEVER give final sign-off on Class M/H gates.
    /// </summary>
    public static bool IsRoutineOrRestrictedModel(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return false;
        }

        var lower = rawModel.Trim().ToLowerInvariant();
        return lower.Contains("hydrogen", StringComparison.Ordinal) ||
               lower.Contains("sonnet", StringComparison.Ordinal) ||
               lower.Contains("astra", StringComparison.Ordinal) ||
               lower.Contains("haiku", StringComparison.Ordinal) ||
               lower.Contains("fable", StringComparison.Ordinal);
    }

    /// <summary>
    /// Hard Invariant #2 (Minimum Tier Floor): ONLY verified approved Frontier models may sign off
    /// on Class M/H gates; bare family names (<c>Google</c>), unverified models, <c>Gemini 4 Hydrogen</c>,
    /// and routine <c>Builder</c>-tier models return <c>false</c>.
    /// </summary>
    public static bool CanModelSignOffClassMH(string? rawModel)
    {
        if (!FlowDeckModelAllowlist.TryResolveApprovedModel(rawModel, out var spec))
        {
            return false;
        }

        return string.Equals(spec.Tier, "Frontier", StringComparison.Ordinal) &&
               !spec.ExploreReadOnlyOnly &&
               !IsRoutineOrRestrictedModel(rawModel);
    }

    /// <summary>
    /// Verifies the minimum model tier floor for a given canonical role (or legacy <c>P1</c>–<c>P4</c> alias).
    /// </summary>
    public static bool MeetsRoleTierFloor(string? rawModel, string? role)
    {
        if (!TryNormalizeRole(role, out var canonicalRole) ||
            !FlowDeckModelAllowlist.TryResolveApprovedModel(rawModel, out var spec))
        {
            return false;
        }

        if (string.Equals(canonicalRole, Builder, StringComparison.Ordinal))
        {
            // Claude Haiku 4.5 is strictly read-only Explore, not a Builder/code-edit model.
            return !spec.ExploreReadOnlyOnly;
        }

        return CanModelSignOffClassMH(rawModel);
    }

    /// <summary>
    /// Hard Invariant #1 (Writer-based independence) + Hard Invariant #2 (Minimum Tier Floor):
    /// The model family that wrote ANY part of the change NEVER gives its final verdict;
    /// fallbacks cannot bypass this, <c>Unknown</c> is never treated as an independent family,
    /// unrecognized risk classes fail closed, and Class M/H gates require a verified approved Frontier model.
    /// </summary>
    public static FinalReviewValidationResult ValidateFinalReview(
        IEnumerable<string?>? writerFamiliesOrModels,
        string? reviewerFamilyOrModel,
        string? reviewerModel = null,
        string riskClass = "M")
    {
        var normalizedRisk = (riskClass ?? string.Empty).Trim().ToUpperInvariant();
        if (normalizedRisk is not ("H" or "M" or "L"))
        {
            return new FinalReviewValidationResult(
                false,
                $"Risk class '{riskClass}' is invalid. Expected 'H', 'M', or 'L'.");
        }

        if ((!string.IsNullOrWhiteSpace(reviewerModel) && reviewerModel.Contains("fable", StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(reviewerFamilyOrModel) && reviewerFamilyOrModel.Contains("fable", StringComparison.OrdinalIgnoreCase)))
        {
            return new FinalReviewValidationResult(false, "Prohibited model 'Claude Fable 5.2' is banned everywhere.");
        }

        if (normalizedRisk is "H" or "M")
        {
            if (IsRoutineOrRestrictedModel(reviewerFamilyOrModel))
            {
                return new FinalReviewValidationResult(
                    false,
                    $"Model '{reviewerFamilyOrModel!.Trim()}' is below the minimum frontier tier floor for Class {normalizedRisk} final sign-off.");
            }

            if (string.IsNullOrWhiteSpace(reviewerModel))
            {
                return new FinalReviewValidationResult(
                    false,
                    $"Verified allowlisted frontier reviewerModel is required for Class {normalizedRisk} final sign-off.");
            }

            if (!CanModelSignOffClassMH(reviewerModel))
            {
                return new FinalReviewValidationResult(
                    false,
                    $"Model '{reviewerModel.Trim()}' is unverified or below the minimum frontier tier floor for Class {normalizedRisk} final sign-off.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(reviewerModel) &&
                 (!FlowDeckModelAllowlist.TryResolveApprovedModel(reviewerModel, out var classLSpec) || classLSpec.ExploreReadOnlyOnly))
        {
            return new FinalReviewValidationResult(
                false,
                $"Model '{reviewerModel.Trim()}' is unverified or read-only explore and cannot sign off.");
        }

        var modelFamily = string.IsNullOrWhiteSpace(reviewerModel)
            ? FamilyUnknown
            : NormalizeFamily(reviewerModel);
        var declaredFamily = string.IsNullOrWhiteSpace(reviewerFamilyOrModel)
            ? FamilyUnknown
            : NormalizeFamily(reviewerFamilyOrModel);

        if (!string.IsNullOrWhiteSpace(reviewerModel) &&
            !string.Equals(modelFamily, FamilyUnknown, StringComparison.Ordinal) &&
            !string.Equals(declaredFamily, FamilyUnknown, StringComparison.Ordinal) &&
            !string.Equals(modelFamily, declaredFamily, StringComparison.Ordinal))
        {
            return new FinalReviewValidationResult(
                false,
                $"Reviewer model family '{modelFamily}' conflicts with declared family '{declaredFamily}'.");
        }

        var effectiveReviewerFamily = !string.Equals(modelFamily, FamilyUnknown, StringComparison.Ordinal)
            ? modelFamily
            : declaredFamily;
        if (string.Equals(effectiveReviewerFamily, FamilyUnknown, StringComparison.Ordinal))
        {
            return new FinalReviewValidationResult(
                false,
                "Reviewer family is Unknown; an Unknown family is never treated as independent.");
        }

        var writerSet = new HashSet<string>(StringComparer.Ordinal);
        if (writerFamiliesOrModels is not null)
        {
            foreach (var rawWriter in writerFamiliesOrModels)
            {
                var resolved = NormalizeFamily(rawWriter);
                if (string.Equals(resolved, FamilyUnknown, StringComparison.Ordinal))
                {
                    return new FinalReviewValidationResult(
                        false,
                        "One or more writer entries resolved to Unknown family; cannot verify cross-family independence.");
                }

                writerSet.Add(resolved);
            }
        }

        if (writerSet.Count == 0)
        {
            return new FinalReviewValidationResult(
                false,
                "At least one writer model family is required to verify cross-family independence.");
        }

        if (writerSet.Contains(effectiveReviewerFamily))
        {
            return new FinalReviewValidationResult(
                false,
                $"Model family '{effectiveReviewerFamily}' wrote part of the change and may never give its final verdict.");
        }

        return new FinalReviewValidationResult(true);
    }

    [GeneratedRegex(@"(?:^|[\s\-_/])sol(?:$|[\s\-_/]|\d+(?:$|[\s\-_/]))", RegexOptions.CultureInvariant)]
    private static partial Regex SolTokenRegex();
}

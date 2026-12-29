using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.FlowDeck;
using Xunit;

namespace AGENTSflow.SwarmBus.Tests;

public sealed class SwarmRoleCatalogTests
{
    [Theory]
    [InlineData("Anthropic", "Architect")]
    [InlineData("Anthropic", "Systems")]
    [InlineData("Anthropic", "Creative")]
    [InlineData("Anthropic", "Builder")]
    [InlineData("OpenAI", "Architect")]
    [InlineData("OpenAI", "Systems")]
    [InlineData("OpenAI", "Creative")]
    [InlineData("OpenAI", "Builder")]
    [InlineData("Google", "Architect")]
    [InlineData("Google", "Systems")]
    [InlineData("Google", "Creative")]
    [InlineData("Google", "Builder")]
    public void IsValidRoleFamilyCombination_AllTwelveCombinationsAreValid(string family, string role)
    {
        Assert.True(SwarmRoleCatalog.IsValidRoleFamilyCombination(family, role));
    }

    [Theory]
    [InlineData("Unknown", "Architect")]
    [InlineData("Unknown", "Builder")]
    [InlineData("Anthropic", "Unknown")]
    [InlineData("", "Architect")]
    [InlineData("Anthropic", "")]
    public void IsValidRoleFamilyCombination_RejectsUnknownFamilyOrRole(string family, string role)
    {
        Assert.False(SwarmRoleCatalog.IsValidRoleFamilyCombination(family, role));
    }

    [Theory]
    [InlineData("P1", "Architect")]
    [InlineData("p1", "Architect")]
    [InlineData("Architect", "Architect")]
    [InlineData("P2", "Systems")]
    [InlineData("p2", "Systems")]
    [InlineData("Systems", "Systems")]
    [InlineData("P3", "Creative")]
    [InlineData("p3", "Creative")]
    [InlineData("Creative", "Creative")]
    [InlineData("P4", "Builder")]
    [InlineData("p4", "Builder")]
    [InlineData("Builder", "Builder")]
    public void NormalizeRole_MapsLegacyAliasesAndCanonicalNamesToCanonical(string raw, string expected)
    {
        Assert.Equal(expected, SwarmRoleCatalog.NormalizeRole(raw));
    }

    [Theory]
    [InlineData("p3-verification", "creative-verification")]
    [InlineData("P3-VERIFICATION", "creative-verification")]
    [InlineData("creative-verification", "creative-verification")]
    [InlineData("final-review", "final-review")]
    [InlineData("companion", "companion")]
    public void NormalizeReviewClaimRole_MapsLegacyP3VerificationToCanonicalCreativeVerification(string raw, string expected)
    {
        Assert.Equal(expected, SwarmRoleCatalog.NormalizeReviewClaimRole(raw));
    }

    [Theory]
    [InlineData("Antigravity Opus 5.5", SwarmRoleCatalog.FamilyAnthropic)]
    [InlineData("Claude Opus 5.5 (Fallback)", SwarmRoleCatalog.FamilyAnthropic)]
    [InlineData("claude-sonnet-5-5", SwarmRoleCatalog.FamilyAnthropic)]
    [InlineData("GPT-OSS 120B (Antigravity)", SwarmRoleCatalog.FamilyOpenAi)]
    [InlineData("gpt-6.2-sol", SwarmRoleCatalog.FamilyOpenAi)]
    [InlineData("ChatGPT Codex", SwarmRoleCatalog.FamilyOpenAi)]
    [InlineData("Gemini 4 Neon", SwarmRoleCatalog.FamilyGoogle)]
    [InlineData("gemini-4-hydrogen-xhigh", SwarmRoleCatalog.FamilyGoogle)]
    [InlineData("unknown-custom-model", SwarmRoleCatalog.FamilyUnknown)]
    [InlineData("", SwarmRoleCatalog.FamilyUnknown)]
    public void NormalizeFamily_IdentifiesModelFamilyBeforeHostPrefixAndNeverGuessesUnknown(string raw, string expected)
    {
        Assert.Equal(expected, SwarmRoleCatalog.NormalizeFamily(raw));
    }

    [Fact]
    public void ValidateFinalReview_RejectsSameFamilyWriterEvenAcrossFallbacksAndRoles()
    {
        // Writer was Architect (Anthropic); Antigravity Opus 5.5 fallback (also Anthropic) MUST be rejected.
        var fallbackBypass = SwarmRoleCatalog.ValidateFinalReview(
            ["Claude Opus 5.5"],
            reviewerFamilyOrModel: "Antigravity Opus 5.5",
            reviewerModel: "claude-opus-5-5",
            riskClass: "H");
        Assert.False(fallbackBypass.Allowed);
        Assert.Contains("wrote part of the change", fallbackBypass.Reason, StringComparison.Ordinal);

        // Writer was Creative (Google) + Systems (OpenAI): only Anthropic can give the final verdict.
        var googleRejected = SwarmRoleCatalog.ValidateFinalReview(
            ["Gemini 4 Carbon", "GPT-6.2 Sol"],
            reviewerFamilyOrModel: "Google",
            reviewerModel: "Gemini 4 Neon",
            riskClass: "M");
        Assert.False(googleRejected.Allowed);
        Assert.Contains("wrote part of the change", googleRejected.Reason, StringComparison.Ordinal);

        var openAiRejected = SwarmRoleCatalog.ValidateFinalReview(
            ["Google", "OpenAI"],
            reviewerFamilyOrModel: "GPT-OSS 120B (Antigravity)",
            reviewerModel: "gpt-oss-120b",
            riskClass: "M");
        Assert.False(openAiRejected.Allowed);
        Assert.Contains("wrote part of the change", openAiRejected.Reason, StringComparison.Ordinal);

        var anthropicAllowed = SwarmRoleCatalog.ValidateFinalReview(
            ["Google", "OpenAI"],
            reviewerFamilyOrModel: "Antigravity Opus 5.5",
            reviewerModel: "Claude Opus 5.5",
            riskClass: "H");
        Assert.True(anthropicAllowed.Allowed);
        Assert.Null(anthropicAllowed.Reason);
    }

    [Fact]
    public void ValidateFinalReview_RejectsUnknownWriterOrUnknownReviewerAsNonIndependent()
    {
        var unknownReviewer = SwarmRoleCatalog.ValidateFinalReview(
            ["Google"],
            reviewerFamilyOrModel: "Unknown",
            reviewerModel: null,
            riskClass: "M");
        Assert.False(unknownReviewer.Allowed);

        var unverifiedModel = SwarmRoleCatalog.ValidateFinalReview(
            ["Google"],
            reviewerFamilyOrModel: "Unknown",
            reviewerModel: "mystery-model",
            riskClass: "M");
        Assert.False(unverifiedModel.Allowed);
        Assert.Contains("unverified", unverifiedModel.Reason, StringComparison.Ordinal);

        var unknownWriter = SwarmRoleCatalog.ValidateFinalReview(
            ["Anthropic", "Unknown"],
            reviewerFamilyOrModel: "OpenAI",
            reviewerModel: "GPT-6.2 Sol",
            riskClass: "M");
        Assert.False(unknownWriter.Allowed);
        Assert.Contains("Unknown", unknownWriter.Reason, StringComparison.Ordinal);

        var noWriters = SwarmRoleCatalog.ValidateFinalReview(
            [],
            reviewerFamilyOrModel: "OpenAI",
            reviewerModel: "GPT-6.2 Sol",
            riskClass: "M");
        Assert.False(noWriters.Allowed);
        Assert.Contains("writer model family", noWriters.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Gemini 4 Hydrogen")]
    [InlineData("gemini-4-hydrogen-xhigh")]
    [InlineData("Claude Sonnet 5.5")]
    [InlineData("Claude Haiku 4.5")]
    public void ValidateFinalReview_EnforcesMinimumTierFloorForClassMHSignOff(string builderTierModel)
    {
        var writerFamily = SwarmRoleCatalog.NormalizeFamily(builderTierModel) == SwarmRoleCatalog.FamilyOpenAi
            ? SwarmRoleCatalog.FamilyGoogle
            : SwarmRoleCatalog.FamilyOpenAi;

        var result = SwarmRoleCatalog.ValidateFinalReview(
            [writerFamily],
            reviewerFamilyOrModel: SwarmRoleCatalog.NormalizeFamily(builderTierModel),
            reviewerModel: builderTierModel,
            riskClass: "M");

        Assert.False(result.Allowed);
        Assert.False(SwarmRoleCatalog.CanModelSignOffClassMH(builderTierModel));
        Assert.False(SwarmRoleCatalog.MeetsRoleTierFloor(builderTierModel, SwarmRoleCatalog.Systems));
        Assert.False(SwarmRoleCatalog.MeetsRoleTierFloor(builderTierModel, SwarmRoleCatalog.Architect));
        Assert.False(SwarmRoleCatalog.MeetsRoleTierFloor(builderTierModel, SwarmRoleCatalog.Creative));
    }

    [Fact]
    public void ValidateFinalReview_RejectsOmittedOrBareFamilyReviewerModelAndInvalidRiskClassOnClassMH()
    {
        // P1 #2 regression: Hydrogen in reviewerFamilyOrModel with null reviewerModel MUST fail.
        var omittedWithHydrogen = SwarmRoleCatalog.ValidateFinalReview(
            ["Anthropic"],
            reviewerFamilyOrModel: "Gemini 4 Hydrogen",
            reviewerModel: null,
            riskClass: "M");
        Assert.False(omittedWithHydrogen.Allowed);

        // Bare family name without verified model MUST fail for Class M/H.
        var bareFamily = SwarmRoleCatalog.ValidateFinalReview(
            ["Anthropic"],
            reviewerFamilyOrModel: "Google",
            reviewerModel: null,
            riskClass: "M");
        Assert.False(bareFamily.Allowed);

        // Bare family name or unknown string in reviewerModel MUST fail CanModelSignOffClassMH.
        Assert.False(SwarmRoleCatalog.CanModelSignOffClassMH("Google"));
        Assert.False(SwarmRoleCatalog.CanModelSignOffClassMH("Unknown"));
        Assert.False(SwarmRoleCatalog.CanModelSignOffClassMH("custom-unapproved-model"));

        // Invalid risk class fails closed instead of skipping tier check.
        var invalidRisk = SwarmRoleCatalog.ValidateFinalReview(
            ["Anthropic"],
            reviewerFamilyOrModel: "Google",
            reviewerModel: "Gemini 4 Hydrogen",
            riskClass: "X");
        Assert.False(invalidRisk.Allowed);

        // Haiku is read-only Explore, not permitted for Builder edits or review sign-off.
        Assert.False(SwarmRoleCatalog.MeetsRoleTierFloor("Claude Haiku 4.5", SwarmRoleCatalog.Builder));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor("GPT-6.3 Astra", SwarmRoleCatalog.Builder));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor("Claude Sonnet 5.5", SwarmRoleCatalog.Builder));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor("Gemini 4 Hydrogen", SwarmRoleCatalog.Builder));
    }

    [Theory]
    [InlineData("gpt-6.3-astra")]
    [InlineData("GPT-6.3 Astra")]
    [InlineData("GPT-6.3-astra")]
    public void Gpt63Astra_ResolvesAsOpenAiFrontierWithDistinctDisplayName_WhileGpt62SolRemainsDefault(string astraInput)
    {
        var spec = FlowDeckModelAllowlist.EnsureAllowed(astraInput);
        Assert.Equal("gpt-6.3-astra", spec.CanonicalId);
        Assert.Equal("GPT-6.3 Astra", spec.DisplayName);
        Assert.Equal("openai", spec.Family);
        Assert.Equal("Frontier", spec.Tier);
        Assert.NotEqual("GPT-6.2 Sol", spec.DisplayName);

        Assert.Equal(SwarmRoleCatalog.FamilyOpenAi, SwarmRoleCatalog.NormalizeFamily(astraInput));
        Assert.False(SwarmRoleCatalog.IsRoutineOrRestrictedModel(astraInput));
        Assert.True(SwarmRoleCatalog.CanModelSignOffClassMH(astraInput));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor(astraInput, SwarmRoleCatalog.Systems));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor(astraInput, SwarmRoleCatalog.Architect));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor(astraInput, SwarmRoleCatalog.Creative));
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor(astraInput, SwarmRoleCatalog.Builder));

        var independentReview = SwarmRoleCatalog.ValidateFinalReview(
            ["Anthropic"],
            reviewerFamilyOrModel: "OpenAI",
            reviewerModel: astraInput,
            riskClass: "M");
        Assert.True(independentReview.Allowed);

        var sameFamilyRejected = SwarmRoleCatalog.ValidateFinalReview(
            ["GPT-6.2 Sol"],
            reviewerFamilyOrModel: "OpenAI",
            reviewerModel: astraInput,
            riskClass: "M");
        Assert.False(sameFamilyRejected.Allowed);

        // GPT-6.2 Sol remains the default OpenAI Systems model.
        var defaultCodex = FlowDeckModelAllowlist.ResolveOrDefault(null, "codex");
        Assert.Equal("gpt-6.2-sol", defaultCodex.CanonicalId);
        Assert.Equal("GPT-6.2 Sol", defaultCodex.DisplayName);
        Assert.Equal("gpt-6.2-sol", FlowDeckModelAllowlist.EnsureAllowedForCodexCli(null).CanonicalId);
    }

    [Theory]
    [InlineData("Claude Opus 5.5", "Architect")]
    [InlineData("GPT-6.2 Sol", "Architect")]
    [InlineData("Gemini 4 Neon", "Architect")]
    [InlineData("Claude Opus 5.5", "Systems")]
    [InlineData("GPT-6.2 Sol", "Systems")]
    [InlineData("Gemini 4 Carbon", "Systems")]
    [InlineData("Claude Opus 5.5", "Creative")]
    [InlineData("GPT-6.2 Sol", "Creative")]
    [InlineData("Gemini 4 Carbon", "Creative")]
    public void MeetsRoleTierFloor_AllowsAnyFrontierFamilyAcrossArchitectSystemsAndCreative(string frontierModel, string role)
    {
        Assert.True(SwarmRoleCatalog.MeetsRoleTierFloor(frontierModel, role));
        Assert.True(SwarmRoleCatalog.CanModelSignOffClassMH(frontierModel));
    }

    [Theory]
    [InlineData("GPT-6.2 Sol (Claude)", "OpenAI")]
    [InlineData("GPT-6.2 Sol (Anthropic)", "OpenAI")]
    [InlineData("Claude Opus 5.5 (OpenAI)", "Anthropic")]
    [InlineData("Claude Opus 5.5 (Codex)", "Anthropic")]
    [InlineData("Gemini 4 Carbon (Claude)", "Google")]
    public void ValidateFinalReview_RejectsCrossFamilySpoofedParentheticalModels(string spoofedModel, string writerFamily)
    {
        Assert.False(FlowDeckModelAllowlist.TryResolveApprovedModel(spoofedModel, out _));
        Assert.Equal(SwarmRoleCatalog.FamilyUnknown, SwarmRoleCatalog.NormalizeFamily(spoofedModel));
        Assert.False(SwarmRoleCatalog.CanModelSignOffClassMH(spoofedModel));

        var rejected = SwarmRoleCatalog.ValidateFinalReview(
            [writerFamily],
            reviewerFamilyOrModel: null,
            reviewerModel: spoofedModel,
            riskClass: "M");
        Assert.False(rejected.Allowed);

        var classLRejected = SwarmRoleCatalog.ValidateFinalReview(
            [writerFamily],
            reviewerFamilyOrModel: null,
            reviewerModel: spoofedModel,
            riskClass: "L");
        Assert.False(classLRejected.Allowed);
    }
}

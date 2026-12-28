using System.Text.Json.Serialization;

namespace AGENTSflow.SwarmBus.Core.Evidence;

/// <summary>
/// Canonical constants for the universal verification evidence manifest contract.
/// </summary>
public static class EvidenceManifestConstants
{
    public const string CurrentSchemaVersion = "1.0";
    public const int MinRubricScore = 1;
    public const int MaxRubricScore = 5;
    public const int MinPassingRubricScore = 4;

    public const string VerdictPass = "PASS";
    public const string VerdictFail = "FAIL";
    public const string VerdictPending = "PENDING";

    public const string ForbiddenConceptArtKind = "ai_concept_art";

    public static readonly IReadOnlySet<string> AllowedDomains =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "desktop",
            "fintech",
            "backend",
            "gamedev",
            "general",
        };

    public static readonly IReadOnlySet<string> AllowedArtifactKinds =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "in_engine_render",
            "ui_capture",
            "replay_log",
            "benchmark_report",
        };

    public static readonly IReadOnlySet<string> AllowedVerdicts =
        new HashSet<string>(StringComparer.Ordinal)
        {
            VerdictPass,
            VerdictFail,
            VerdictPending,
        };
}

/// <summary>
/// Commit-linked, domain-agnostic verification evidence and performance telemetry manifest.
/// </summary>
public sealed record VerificationEvidenceManifest(
    string SchemaVersion,
    string CommitSha,
    int? IssueNumber,
    string WorkspaceId,
    string Domain,
    IReadOnlyDictionary<string, int> RubricScores,
    EvidenceTelemetry? Telemetry,
    IReadOnlyList<EvidenceArtifact> Artifacts,
    string Verdict,
    string ReviewerFamily,
    DateTimeOffset CreatedAtUtc)
{
    /// <summary>
    /// Lowest rubric score across all named axes, or 0 when no rubric scores are present.
    /// </summary>
    [JsonPropertyName("minScore")]
    public int MinScore =>
        RubricScores is { Count: > 0 }
            ? RubricScores.Values.Min()
            : 0;

    /// <summary>
    /// True when at least one rubric axis is scored and every axis is within 4..5.
    /// </summary>
    [JsonPropertyName("passesRubric")]
    public bool PassesRubric =>
        RubricScores is { Count: > 0 } &&
        RubricScores.Values.All(static score =>
            score is >= EvidenceManifestConstants.MinPassingRubricScore and <= EvidenceManifestConstants.MaxRubricScore);
}

/// <summary>
/// Performance and runtime telemetry captured during verification.
/// </summary>
public sealed record EvidenceTelemetry(
    double P95Ms,
    double MedianMs,
    double MemoryMb,
    int? DrawCalls,
    string HardwareProfile,
    int RunsCount,
    bool DisturbedRun);

/// <summary>
/// Concrete runtime proof artifact attached to a verification evidence manifest.
/// </summary>
public sealed record EvidenceArtifact(
    string Kind,
    string Path,
    string Label);

/// <summary>
/// Optional hardware and performance budgets evaluated by <see cref="EvidenceManifestValidator"/>.
/// </summary>
public sealed record EvidenceHardwareBudget(
    double? MaxP95Ms = null,
    double? MaxMemoryMb = null,
    int? MaxDrawCalls = null);

/// <summary>
/// Individual validation diagnostic emitted by <see cref="EvidenceManifestValidator"/>.
/// </summary>
public sealed record EvidenceValidationDiagnostic(
    string Code,
    string Severity,
    string Field,
    string Message);

/// <summary>
/// Deterministic validation outcome for a <see cref="VerificationEvidenceManifest"/>.
/// </summary>
public sealed record EvidenceValidationResult(
    bool IsValid,
    string EffectiveVerdict,
    IReadOnlyList<EvidenceValidationDiagnostic> Diagnostics);

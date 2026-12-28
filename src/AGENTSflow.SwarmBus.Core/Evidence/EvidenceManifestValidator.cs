using System.Globalization;
using System.Text.RegularExpressions;

namespace AGENTSflow.SwarmBus.Core.Evidence;

/// <summary>
/// Pure, deterministic validator for <see cref="VerificationEvidenceManifest"/> instances.
/// Enforces commit linkage, rubric thresholds, clean telemetry runs, concrete runtime artifacts
/// (explicitly rejecting <c>ai_concept_art</c>), and optional hardware performance budgets.
/// </summary>
public static partial class EvidenceManifestValidator
{
    private const string ErrorSeverity = "error";

    public static EvidenceValidationResult Validate(
        VerificationEvidenceManifest? manifest,
        EvidenceHardwareBudget? budget = null)
    {
        var diagnostics = new List<EvidenceValidationDiagnostic>();
        if (manifest is null)
        {
            diagnostics.Add(Error("MANIFEST_NULL", "$", "Evidence manifest must not be null."));
            return new EvidenceValidationResult(false, EvidenceManifestConstants.VerdictFail, diagnostics);
        }

        ValidateMetadata(manifest, diagnostics);

        var isPassVerdict = string.Equals(manifest.Verdict, EvidenceManifestConstants.VerdictPass, StringComparison.Ordinal);

        ValidateRubricScores(manifest.RubricScores, isPassVerdict, diagnostics);
        ValidateArtifacts(manifest.Artifacts, isPassVerdict, diagnostics);
        ValidateTelemetry(manifest.Telemetry, isPassVerdict, budget, diagnostics);

        var isValid = diagnostics.Count == 0;
        var effectiveVerdict = isValid
            ? manifest.Verdict
            : EvidenceManifestConstants.VerdictFail;

        return new EvidenceValidationResult(isValid, effectiveVerdict, diagnostics);
    }

    private static void ValidateMetadata(
        VerificationEvidenceManifest manifest,
        List<EvidenceValidationDiagnostic> diagnostics)
    {
        if (!string.Equals(manifest.SchemaVersion, EvidenceManifestConstants.CurrentSchemaVersion, StringComparison.Ordinal))
        {
            diagnostics.Add(Error(
                "INVALID_SCHEMA_VERSION",
                "schemaVersion",
                $"schemaVersion must be '{EvidenceManifestConstants.CurrentSchemaVersion}'."));
        }

        if (string.IsNullOrWhiteSpace(manifest.CommitSha) || !CommitShaRegex().IsMatch(manifest.CommitSha.Trim()))
        {
            diagnostics.Add(Error(
                "INVALID_COMMIT_SHA",
                "commitSha",
                "commitSha must be a non-empty 7 to 40 character hexadecimal Git commit SHA."));
        }

        if (manifest.IssueNumber is <= 0)
        {
            diagnostics.Add(Error(
                "INVALID_ISSUE_NUMBER",
                "issueNumber",
                "issueNumber must be a positive integer when specified."));
        }

        if (string.IsNullOrWhiteSpace(manifest.WorkspaceId))
        {
            diagnostics.Add(Error(
                "MISSING_WORKSPACE_ID",
                "workspaceId",
                "workspaceId must not be empty."));
        }

        if (string.IsNullOrWhiteSpace(manifest.Domain) ||
            !EvidenceManifestConstants.AllowedDomains.Contains(manifest.Domain))
        {
            diagnostics.Add(Error(
                "INVALID_DOMAIN",
                "domain",
                "domain must be one of: desktop, fintech, backend, gamedev, general."));
        }

        if (string.IsNullOrWhiteSpace(manifest.Verdict) ||
            !EvidenceManifestConstants.AllowedVerdicts.Contains(manifest.Verdict))
        {
            diagnostics.Add(Error(
                "INVALID_VERDICT",
                "verdict",
                "verdict must be one of: PASS, FAIL, PENDING."));
        }

        if (string.IsNullOrWhiteSpace(manifest.ReviewerFamily))
        {
            diagnostics.Add(Error(
                "MISSING_REVIEWER_FAMILY",
                "reviewerFamily",
                "reviewerFamily must not be empty."));
        }

        if (manifest.CreatedAtUtc == default)
        {
            diagnostics.Add(Error(
                "MISSING_CREATED_AT",
                "createdAtUtc",
                "createdAtUtc must be a valid non-default UTC timestamp."));
        }
    }

    private static void ValidateRubricScores(
        IReadOnlyDictionary<string, int>? rubricScores,
        bool isPassVerdict,
        List<EvidenceValidationDiagnostic> diagnostics)
    {
        if (rubricScores is null || rubricScores.Count == 0)
        {
            if (isPassVerdict)
            {
                diagnostics.Add(Error(
                    "RUBRIC_SCORES_REQUIRED",
                    "rubricScores",
                    "At least one rubric score >= 4 is required for a PASS verdict."));
            }

            return;
        }

        foreach (var (axis, score) in rubricScores.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(axis))
            {
                diagnostics.Add(Error(
                    "INVALID_RUBRIC_AXIS",
                    "rubricScores",
                    "Rubric axis name must not be empty."));
                continue;
            }

            var field = $"rubricScores.{axis}";
            if (score is < EvidenceManifestConstants.MinRubricScore or > EvidenceManifestConstants.MaxRubricScore)
            {
                diagnostics.Add(Error(
                    "RUBRIC_SCORE_OUT_OF_RANGE",
                    field,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Rubric score '{axis}' ({score}) must be between {EvidenceManifestConstants.MinRubricScore} and {EvidenceManifestConstants.MaxRubricScore}.")));
                continue;
            }

            if (isPassVerdict && score < EvidenceManifestConstants.MinPassingRubricScore)
            {
                diagnostics.Add(Error(
                    "RUBRIC_SCORE_BELOW_THRESHOLD",
                    field,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Rubric score '{axis}' ({score}) is below the PASS threshold of {EvidenceManifestConstants.MinPassingRubricScore}.")));
            }
        }
    }

    private static void ValidateArtifacts(
        IReadOnlyList<EvidenceArtifact>? artifacts,
        bool isPassVerdict,
        List<EvidenceValidationDiagnostic> diagnostics)
    {
        if (artifacts is null || artifacts.Count == 0)
        {
            if (isPassVerdict)
            {
                diagnostics.Add(Error(
                    "ARTIFACTS_REQUIRED_FOR_PASS",
                    "artifacts",
                    "At least one concrete runtime artifact is required for a PASS verdict."));
            }

            return;
        }

        for (var i = 0; i < artifacts.Count; i++)
        {
            var artifact = artifacts[i];
            var prefix = string.Create(CultureInfo.InvariantCulture, $"artifacts[{i}]");

            if (artifact is null)
            {
                diagnostics.Add(Error("INVALID_ARTIFACT", prefix, "Artifact entry must not be null."));
                continue;
            }

            if (string.Equals(artifact.Kind?.Trim(), EvidenceManifestConstants.ForbiddenConceptArtKind, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(Error(
                    "FORBIDDEN_ARTIFACT_KIND",
                    $"{prefix}.kind",
                    "Artifact kind 'ai_concept_art' is explicitly rejected as acceptance proof."));
            }
            else if (string.IsNullOrWhiteSpace(artifact.Kind) ||
                     !EvidenceManifestConstants.AllowedArtifactKinds.Contains(artifact.Kind))
            {
                diagnostics.Add(Error(
                    "INVALID_ARTIFACT_KIND",
                    $"{prefix}.kind",
                    "Artifact kind must be one of: in_engine_render, ui_capture, replay_log, benchmark_report."));
            }

            if (string.IsNullOrWhiteSpace(artifact.Path))
            {
                diagnostics.Add(Error("MISSING_ARTIFACT_PATH", $"{prefix}.path", "Artifact path must not be empty."));
            }

            if (string.IsNullOrWhiteSpace(artifact.Label))
            {
                diagnostics.Add(Error("MISSING_ARTIFACT_LABEL", $"{prefix}.label", "Artifact label must not be empty."));
            }
        }
    }

    private static void ValidateTelemetry(
        EvidenceTelemetry? telemetry,
        bool isPassVerdict,
        EvidenceHardwareBudget? budget,
        List<EvidenceValidationDiagnostic> diagnostics)
    {
        if (telemetry is null)
        {
            if (isPassVerdict)
            {
                diagnostics.Add(Error(
                    "TELEMETRY_REQUIRED_FOR_PASS",
                    "telemetry",
                    "Telemetry data is required for a PASS verdict."));
            }

            return;
        }

        if (!IsFiniteNonNegative(telemetry.P95Ms))
        {
            diagnostics.Add(Error("INVALID_TELEMETRY_VALUE", "telemetry.p95Ms", "telemetry.p95Ms must be a finite non-negative number."));
        }

        if (!IsFiniteNonNegative(telemetry.MedianMs))
        {
            diagnostics.Add(Error("INVALID_TELEMETRY_VALUE", "telemetry.medianMs", "telemetry.medianMs must be a finite non-negative number."));
        }

        if (!IsFiniteNonNegative(telemetry.MemoryMb))
        {
            diagnostics.Add(Error("INVALID_TELEMETRY_VALUE", "telemetry.memoryMb", "telemetry.memoryMb must be a finite non-negative number."));
        }

        if (telemetry.DrawCalls is < 0)
        {
            diagnostics.Add(Error("INVALID_TELEMETRY_VALUE", "telemetry.drawCalls", "telemetry.drawCalls must be non-negative when specified."));
        }

        if (telemetry.RunsCount <= 0)
        {
            diagnostics.Add(Error("INVALID_TELEMETRY_RUNS_COUNT", "telemetry.runsCount", "telemetry.runsCount must be at least 1."));
        }

        if (string.IsNullOrWhiteSpace(telemetry.HardwareProfile))
        {
            diagnostics.Add(Error("MISSING_HARDWARE_PROFILE", "telemetry.hardwareProfile", "telemetry.hardwareProfile must not be empty."));
        }

        if (isPassVerdict && telemetry.DisturbedRun)
        {
            diagnostics.Add(Error(
                "DISTURBED_RUN_FORBIDS_PASS",
                "telemetry.disturbedRun",
                "telemetry.disturbedRun must be false for a PASS verdict."));
        }

        ValidateHardwareBudget(telemetry, budget, diagnostics);
    }

    private static void ValidateHardwareBudget(
        EvidenceTelemetry telemetry,
        EvidenceHardwareBudget? budget,
        List<EvidenceValidationDiagnostic> diagnostics)
    {
        if (budget is null)
        {
            return;
        }

        if (budget.MaxP95Ms is { } maxP95 && IsFiniteNonNegative(telemetry.P95Ms) && telemetry.P95Ms > maxP95)
        {
            diagnostics.Add(Error(
                "BUDGET_EXCEEDED_P95_MS",
                "telemetry.p95Ms",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"telemetry.p95Ms ({telemetry.P95Ms:F2} ms) exceeds budget ({maxP95:F2} ms).")));
        }

        if (budget.MaxMemoryMb is { } maxMemory && IsFiniteNonNegative(telemetry.MemoryMb) && telemetry.MemoryMb > maxMemory)
        {
            diagnostics.Add(Error(
                "BUDGET_EXCEEDED_MEMORY_MB",
                "telemetry.memoryMb",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"telemetry.memoryMb ({telemetry.MemoryMb:F2} MB) exceeds budget ({maxMemory:F2} MB).")));
        }

        if (budget.MaxDrawCalls is { } maxDrawCalls && telemetry.DrawCalls is { } drawCalls && drawCalls > maxDrawCalls)
        {
            diagnostics.Add(Error(
                "BUDGET_EXCEEDED_DRAW_CALLS",
                "telemetry.drawCalls",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"telemetry.drawCalls ({drawCalls}) exceeds budget ({maxDrawCalls}).")));
        }
    }

    private static bool IsFiniteNonNegative(double value) =>
        !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0;

    private static EvidenceValidationDiagnostic Error(string code, string field, string message) =>
        new(code, ErrorSeverity, field, message);

    [GeneratedRegex("^[0-9a-fA-F]{7,40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitShaRegex();
}

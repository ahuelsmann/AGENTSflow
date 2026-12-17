using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private static void ValidateProjectRoundVerdictsInTx(
        ProjectStateRecord? existing,
        string? requestedPhase,
        string? solStatus,
        string? opusStatus,
        string? geminiStatus,
        string? lastAuditSha,
        IReadOnlyList<string>? writerFamilies,
        string? reviewerFamily,
        string? reviewerModel,
        string? riskClass,
        string? solModel,
        string? opusModel,
        string? geminiModel)
    {
        var solPass = string.Equals(solStatus?.Trim(), "pass", StringComparison.OrdinalIgnoreCase);
        var opusPass = string.Equals(opusStatus?.Trim(), "pass", StringComparison.OrdinalIgnoreCase);
        var geminiPass = string.Equals(geminiStatus?.Trim(), "pass", StringComparison.OrdinalIgnoreCase);
        var normalizedAuditSha = NormalizeOptionalCommitSha(lastAuditSha);
        var hasAuditStamp = normalizedAuditSha is not null;
        if (!solPass && !opusPass && !geminiPass && !hasAuditStamp)
        {
            return;
        }

        var normalizedPhase = NormalizeOptionalEnum(requestedPhase, ValidLifecyclePhases, "lifecycle_phase");
        var existingPhase = existing?.LifecyclePhase;
        var effectivePhase = normalizedPhase ?? existingPhase ?? "plan";
        var isAuditSignOff = string.Equals(effectivePhase, "auditing", StringComparison.Ordinal) ||
                             (string.Equals(effectivePhase, "done", StringComparison.Ordinal) &&
                              string.Equals(existingPhase, "auditing", StringComparison.OrdinalIgnoreCase));
        var effectiveRisk = string.IsNullOrWhiteSpace(riskClass) ? "M" : riskClass.Trim().ToUpperInvariant();

        if (hasAuditStamp)
        {
            if (!isAuditSignOff)
            {
                throw new InvalidOperationException(
                    $"Audit checkpoint 'last_audit_sha' requires active 'auditing' phase or completion from 'auditing' to 'done' (got '{existingPhase ?? "none"}' -> '{effectivePhase}').");
            }

            if (!solPass && !opusPass && !geminiPass)
            {
                throw new InvalidOperationException(
                    "Audit checkpoint 'last_audit_sha' requires at least one newly verified Frontier PASS verdict.");
            }

            if (!string.Equals(normalizedAuditSha, existing?.LastAuditSha, StringComparison.OrdinalIgnoreCase) &&
                (!solPass || !opusPass || !geminiPass))
            {
                throw new InvalidOperationException(
                    "Stamping a new audit SHA requires fresh Frontier PASS verdicts from all three families (Sol, Opus, Gemini) in this update.");
            }

            var enterAudit = string.Equals(normalizedPhase, "auditing", StringComparison.Ordinal) &&
                             !string.Equals(existingPhase, "auditing", StringComparison.OrdinalIgnoreCase);
            var finalSol = NormalizeOptionalEnum(solStatus, ValidRoundStatuses, "sol_status") ??
                           (enterAudit ? "pending" : existing?.SolRoundStatus ?? "pending");
            var finalOpus = NormalizeOptionalEnum(opusStatus, ValidRoundStatuses, "opus_status") ??
                            (enterAudit ? "pending" : existing?.OpusRoundStatus ?? "pending");
            var finalGemini = NormalizeOptionalEnum(geminiStatus, ValidRoundStatuses, "gemini_status") ??
                              (enterAudit ? "pending" : existing?.GeminiRoundStatus ?? "pending");
            if (finalSol != "pass" || finalOpus != "pass" || finalGemini != "pass")
            {
                throw new InvalidOperationException(
                    "Audit checkpoint 'last_audit_sha' requires all three Frontier families (Sol, Opus, Gemini) to be PASS.");
            }
        }

        if (isAuditSignOff)
        {
            ValidateAuditSeatFloor(solPass, SwarmRoleCatalog.FamilyOpenAi, solModel ?? reviewerModel, "Sol (OpenAI)", writerFamilies, effectiveRisk);
            ValidateAuditSeatFloor(opusPass, SwarmRoleCatalog.FamilyAnthropic, opusModel ?? reviewerModel, "Opus (Anthropic)", writerFamilies, effectiveRisk);
            ValidateAuditSeatFloor(geminiPass, SwarmRoleCatalog.FamilyGoogle, geminiModel ?? reviewerModel, "Gemini (Google)", writerFamilies, effectiveRisk);
            return;
        }

        ValidateSeatPassAgainstReviewInvariants(solPass, SwarmRoleCatalog.FamilyOpenAi, solModel ?? reviewerModel, writerFamilies, effectiveRisk, reviewerFamily);
        ValidateSeatPassAgainstReviewInvariants(opusPass, SwarmRoleCatalog.FamilyAnthropic, opusModel ?? reviewerModel, writerFamilies, effectiveRisk, reviewerFamily);
        ValidateSeatPassAgainstReviewInvariants(geminiPass, SwarmRoleCatalog.FamilyGoogle, geminiModel ?? reviewerModel, writerFamilies, effectiveRisk, reviewerFamily);
    }

    private static void ValidateAuditSeatFloor(
        bool isPass, string seatFamily, string? model, string seatLabel, IReadOnlyList<string>? writerFamilies, string riskClass)
    {
        if (!isPass)
        {
            return;
        }

        if (!SwarmRoleCatalog.CanModelSignOffClassMH(model) ||
            !string.Equals(SwarmRoleCatalog.NormalizeFamily(model), seatFamily, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Audit PASS for {seatLabel} requires a verified approved {seatFamily} Frontier model (got '{model ?? "<missing>"}').");
        }

        if (writerFamilies is not null)
        {
            var check = SwarmRoleCatalog.ValidateFinalReview(writerFamilies, seatFamily, model, riskClass);
            if (!check.Allowed)
            {
                throw new InvalidOperationException(check.Reason ?? $"Audit PASS for {seatLabel} violated writer-independence invariants.");
            }
        }
    }

    private static void ValidateSeatPassAgainstReviewInvariants(
        bool isPass,
        string seatFamily,
        string? seatModel,
        IReadOnlyList<string>? writerFamilies,
        string riskClass,
        string? declaredReviewerFamily)
    {
        if (!isPass)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(declaredReviewerFamily))
        {
            var normalizedDeclared = SwarmRoleCatalog.NormalizeFamily(declaredReviewerFamily);
            if (!string.Equals(normalizedDeclared, seatFamily, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Declared reviewer family '{declaredReviewerFamily}' does not match '{seatFamily}' PASS seat.");
            }
        }

        var check = SwarmRoleCatalog.ValidateFinalReview(writerFamilies, seatFamily, seatModel, riskClass);
        if (!check.Allowed)
        {
            throw new InvalidOperationException(check.Reason ?? $"PASS verdict for '{seatFamily}' violated cross-family governance invariants.");
        }
    }
}

using AGENTSflow.SwarmBus.Core.Evidence;

namespace AGENTSflow.Dashboard.Api.Contracts;

/// <summary>
/// Single verification evidence manifest discovered in a workspace alongside its validation diagnostics.
/// </summary>
public sealed record EvidenceManifestEntry(
    string FileName,
    string WorkspaceId,
    VerificationEvidenceManifest? Manifest,
    EvidenceValidationResult Validation);

/// <summary>
/// Read-only response returned by <c>GET /api/evidence</c>.
/// </summary>
public sealed record EvidenceResponse(
    DateTimeOffset GeneratedAtUtc,
    int TotalCount,
    int PassedCount,
    int FailedCount,
    int PendingCount,
    IReadOnlyList<EvidenceManifestEntry> Manifests,
    SourceHealth Source);

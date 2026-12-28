using System.Text;
using System.Text.Json;
using AGENTSflow.Dashboard.Api.Configuration;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Evidence;

namespace AGENTSflow.Dashboard.Api.Providers;

/// <summary>
/// Read-only scanner that discovers and validates commit-linked verification evidence manifests
/// stored under <c>.agentsflow/evidence/*.json</c> across configured workspaces.
/// </summary>
public sealed class EvidenceProvider(
    IResolvedPathsProvider resolvedPathsProvider,
    TimeProvider? timeProvider = null)
{
    private const string EvidenceDirectorySegment = ".agentsflow";
    private const string EvidenceSubDirectorySegment = "evidence";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IResolvedPathsProvider _resolvedPathsProvider =
        resolvedPathsProvider ?? throw new ArgumentNullException(nameof(resolvedPathsProvider));

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<EvidenceResponse> GetEvidenceAsync(
        string? workspace = null,
        string? domain = null,
        CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        var resolvedPaths = _resolvedPathsProvider.GetResolvedPaths();
        var targets = ResolveTargetWorkspaces(resolvedPaths, workspace);
        var normalizedDomain = string.IsNullOrWhiteSpace(domain) ? null : domain.Trim();

        var entries = new List<EvidenceManifestEntry>();

        foreach (var (workspaceId, repoPath) in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(repoPath) || !Directory.Exists(repoPath))
            {
                continue;
            }

            var evidenceDir = Path.Combine(repoPath, EvidenceDirectorySegment, EvidenceSubDirectorySegment);
            if (!Directory.Exists(evidenceDir) ||
                !PathWhitelistGuard.IsAllowedContainedDirectoryPath(evidenceDir, repoPath))
            {
                continue;
            }

            var files = Directory
                .EnumerateFiles(evidenceDir, "*.json", SearchOption.TopDirectoryOnly)
                .OrderBy(static f => Path.GetFileName(f), StringComparer.Ordinal);

            foreach (var filePath in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!PathWhitelistGuard.IsAllowedContainedFilePath(filePath, evidenceDir))
                {
                    continue;
                }

                var fileName = Path.GetFileName(filePath);
                var entry = await ReadAndValidateManifestAsync(filePath, fileName, workspaceId, ct).ConfigureAwait(false);

                if (normalizedDomain is not null &&
                    (entry.Manifest is null ||
                     !string.Equals(entry.Manifest.Domain, normalizedDomain, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                entries.Add(entry);
            }
        }

        var ordered = entries
            .OrderByDescending(static e => e.Manifest?.CreatedAtUtc ?? DateTimeOffset.MinValue)
            .ThenBy(static e => e.WorkspaceId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static e => e.FileName, StringComparer.Ordinal)
            .ToList();

        var passedCount = ordered.Count(static e =>
            e.Validation.IsValid &&
            string.Equals(e.Validation.EffectiveVerdict, EvidenceManifestConstants.VerdictPass, StringComparison.Ordinal));
        var pendingCount = ordered.Count(static e =>
            e.Validation.IsValid &&
            string.Equals(e.Validation.EffectiveVerdict, EvidenceManifestConstants.VerdictPending, StringComparison.Ordinal));
        var failedCount = ordered.Count - passedCount - pendingCount;

        var notice = ordered.Count == 0
            ? "No .agentsflow/evidence manifests found."
            : null;

        return new EvidenceResponse(
            GeneratedAtUtc: now,
            TotalCount: ordered.Count,
            PassedCount: passedCount,
            FailedCount: failedCount,
            PendingCount: pendingCount,
            Manifests: ordered,
            Source: new SourceHealth("ok", now, notice));
    }

    private static List<(string WorkspaceId, string RepoPath)> ResolveTargetWorkspaces(
        ResolvedDashboardPaths resolvedPaths,
        string? workspace)
    {
        var candidates = new List<(string WorkspaceId, string RepoPath)>();
        var seenPaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        if (resolvedPaths.Workspaces is { Count: > 0 } configuredWorkspaces)
        {
            foreach (var ws in configuredWorkspaces)
            {
                AddCandidate(candidates, seenPaths, ws.WorkspaceId, ws.RepoPath);
            }
        }
        else
        {
            AddCandidate(candidates, seenPaths, "default", resolvedPaths.MobaFlowRepoPath);
        }

        AddCandidate(candidates, seenPaths, WorkspaceIdAliases.AgentsFlow, resolvedPaths.AgentsFlowRepoPath);

        if (string.IsNullOrWhiteSpace(workspace) ||
            string.Equals(workspace.Trim(), "all", StringComparison.OrdinalIgnoreCase))
        {
            return candidates;
        }

        var normalizedFilter = WorkspaceIdAliases.Normalize(workspace.Trim());
        var filtered = candidates
            .Where(c => WorkspaceIdAliases.AreEquivalent(c.WorkspaceId, normalizedFilter))
            .ToList();

        if (filtered.Count == 0)
        {
            throw new ArgumentException($"Unknown workspace '{workspace}'.", nameof(workspace));
        }

        return filtered;
    }

    private static void AddCandidate(
        List<(string WorkspaceId, string RepoPath)> candidates,
        HashSet<string> seenPaths,
        string workspaceId,
        string? repoPath)
    {
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoPath.Trim()));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        if (seenPaths.Add(fullPath))
        {
            candidates.Add((WorkspaceIdAliases.Normalize(workspaceId), fullPath));
        }
    }

    private static async Task<EvidenceManifestEntry> ReadAndValidateManifestAsync(
        string filePath,
        string fileName,
        string workspaceId,
        CancellationToken ct)
    {
        try
        {
            var rawJson = await File.ReadAllTextAsync(filePath, Encoding.UTF8, ct).ConfigureAwait(false);
            var manifest = JsonSerializer.Deserialize<VerificationEvidenceManifest>(rawJson, SerializerOptions);
            var validation = EvidenceManifestValidator.Validate(manifest);
            return new EvidenceManifestEntry(fileName, workspaceId, manifest, validation);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            var diagnostic = new EvidenceValidationDiagnostic(
                "INVALID_MANIFEST_FILE",
                "error",
                "$",
                $"Failed to load evidence manifest '{fileName}': {ex.Message}");
            var validation = new EvidenceValidationResult(
                IsValid: false,
                EffectiveVerdict: EvidenceManifestConstants.VerdictFail,
                Diagnostics: [diagnostic]);
            return new EvidenceManifestEntry(fileName, workspaceId, Manifest: null, validation);
        }
    }
}

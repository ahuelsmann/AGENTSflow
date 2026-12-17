using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    public const string ReviewFindingsLedgerFileName = "review-findings.jsonl";
    private const int MaxLedgerSummaryLength = 240;
    private const int CompactTriggerLineCount = 1200;
    private const long CompactTriggerByteCount = 512 * 1024;
    private const int CompactRetainedRecordLimit = 800;
    private readonly Lock _reviewLedgerGate = new();

    private static readonly JsonSerializerOptions ReviewLedgerJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    /// <summary>
    /// Resolves the JSONL review-findings ledger sibling path next to <paramref name="databasePath"/>.
    /// </summary>
    public static string ResolveReviewFindingsLedgerPath(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        return Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir, ReviewFindingsLedgerFileName);
    }

    public ReviewFindingResult ReviewFinding(ReviewFindingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var action = string.IsNullOrWhiteSpace(request.Action)
            ? "record"
            : request.Action.Trim().ToLowerInvariant();
        if ((action is "record" or "mark-fixed") &&
            string.Equals(request.WorkspaceId?.Trim(), AllWildcard, StringComparison.Ordinal))
        {
            throw new ArgumentException($"bus_review_finding {action} cannot target wildcard workspace '*'.", nameof(request));
        }

        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);

        return action switch
        {
            "record" => RecordReviewFinding(request, workspaceId),
            "mark-fixed" => MarkReviewFindingFixed(request, workspaceId),
            "list" => ListReviewFindings(request, workspaceId),
            _ => throw new ArgumentException(
                $"Unsupported bus_review_finding action '{action}'. Use: record, mark-fixed, list.",
                nameof(request))
        };
    }

    public Task<ReviewFindingResult> ReviewFindingAsync(
        ReviewFindingRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReviewFinding(request));
    }

    private ReviewFindingResult RecordReviewFinding(ReviewFindingRequest request, string workspaceId)
    {
        var repo = RequireNonEmpty(request.Repo, "bus_review_finding record requires non-empty \"repo\".", nameof(request));
        if (!request.IssueNumber.HasValue || request.IssueNumber.Value <= 0)
        {
            throw new ArgumentException("bus_review_finding record requires positive \"issue_number\".", nameof(request));
        }

        var modelFamily = RequireNonEmpty(request.ModelFamily, "bus_review_finding record requires non-empty \"model_family\".", nameof(request));
        var summary = RequireNonEmpty(request.Summary, "bus_review_finding record requires non-empty \"summary\".", nameof(request));
        var role = NormalizeReviewFindingRole(request.Role);
        var severity = ValidateLedgerSeverity(request.Severity);
        var category = string.IsNullOrWhiteSpace(request.Category) ? "General" : TruncateField(request.Category.Trim(), 60);
        var status = ValidateLedgerStatus(request.Status, defaultWhenOmitted: "open");
        var round = Math.Clamp(request.Round ?? 1, 1, 99);
        var now = _timeProvider.GetUtcNow();
        var cleanSummary = TruncateField(summary, MaxLedgerSummaryLength);
        var cleanRepo = TruncateField(repo.Trim(), 120);
        var cleanModel = TruncateField(modelFamily.Trim(), 80);

        var id = string.IsNullOrWhiteSpace(request.Id)
            ? BuildFindingId(cleanRepo, request.IssueNumber.Value, cleanModel, round, cleanSummary)
            : TruncateField(request.Id.Trim(), 64);

        var record = new ReviewFindingRecord(
            Id: id,
            Repo: cleanRepo,
            IssueNumber: request.IssueNumber.Value,
            ModelFamily: cleanModel,
            Role: role,
            Severity: severity,
            Category: category,
            Summary: cleanSummary,
            Status: status,
            Round: round,
            TimestampUtc: now,
            WorkspaceId: workspaceId);

        ExecuteUnderCrossProcessLedgerLock(path =>
        {
            AppendLine(path, record);
            CompactIfNeeded(path);
        });

        return new ReviewFindingResult(Ok: true, Action: "record", WorkspaceId: workspaceId, Finding: record);
    }

    private ReviewFindingResult MarkReviewFindingFixed(ReviewFindingRequest request, string workspaceId)
    {
        var id = RequireNonEmpty(request.Id, "bus_review_finding mark-fixed requires non-empty \"id\".", nameof(request));
        ReviewFindingRecord? updated = null;

        ExecuteUnderCrossProcessLedgerLock(path =>
        {
            var records = ReadAllRecordsUnlocked(path);
            var existing = records.LastOrDefault(r =>
                WorkspaceIdAliases.AreEquivalent(r.WorkspaceId, workspaceId) &&
                string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                return;
            }

            updated = existing with
            {
                Status = "fixed",
                TimestampUtc = _timeProvider.GetUtcNow()
            };
            AppendLine(path, updated);
            CompactIfNeeded(path);
        });

        if (updated is null)
        {
            return new ReviewFindingResult(
                Ok: false,
                Action: "mark-fixed",
                WorkspaceId: workspaceId,
                Reason: $"Finding '{id}' not found in workspace '{workspaceId}'.");
        }

        return new ReviewFindingResult(Ok: true, Action: "mark-fixed", WorkspaceId: workspaceId, Finding: updated);
    }

    private ReviewFindingResult ListReviewFindings(ReviewFindingRequest request, string workspaceId)
    {
        var ledgerPath = ResolveReviewFindingsLedgerPath(_dbPath);
        if (!File.Exists(ledgerPath))
        {
            return new ReviewFindingResult(Ok: true, Action: "list", WorkspaceId: workspaceId, Findings: []);
        }

        List<ReviewFindingRecord> all = [];
        ExecuteUnderCrossProcessLedgerLock(path => { all = ReadAllRecordsUnlocked(path); });

        var byWorkspaceAndId = new Dictionary<string, ReviewFindingRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in all)
        {
            var itemWs = WorkspaceIdAliases.Normalize(item.WorkspaceId);
            byWorkspaceAndId[$"{itemWs}|{item.Id}"] = item;
        }

        IEnumerable<ReviewFindingRecord> filtered = byWorkspaceAndId.Values;
        if (!string.Equals(request.WorkspaceId, "*", StringComparison.Ordinal))
        {
            filtered = filtered.Where(r => WorkspaceIdAliases.AreEquivalent(r.WorkspaceId, workspaceId));
        }

        if (!string.IsNullOrWhiteSpace(request.Repo))
        {
            filtered = filtered.Where(r => string.Equals(r.Repo, request.Repo.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        if (request.IssueNumber.HasValue && request.IssueNumber.Value > 0)
        {
            filtered = filtered.Where(r => r.IssueNumber == request.IssueNumber.Value);
        }

        var list = filtered
            .OrderByDescending(static r => r.TimestampUtc)
            .Take(200)
            .ToList();

        return new ReviewFindingResult(Ok: true, Action: "list", WorkspaceId: workspaceId, Findings: list);
    }

    private void ExecuteUnderCrossProcessLedgerLock(Action<string> action)
    {
        var path = ResolveReviewFindingsLedgerPath(_dbPath);
        LedgerHandleGuard.EnsurePathNotReparsePoint(path);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            LedgerHandleGuard.EnsurePathNotReparsePoint(path);
        }

        var pathHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))[..8]);
        var mutexName = OperatingSystem.IsWindows()
            ? $@"Local\AGENTSflow-ReviewLedger-{pathHash}"
            : $"AGENTSflow-ReviewLedger-{pathHash}";

        lock (_reviewLedgerGate)
        {
            using var mutex = new Mutex(false, mutexName);
            var acquired = false;
            try
            {
                try
                {
                    acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    throw new TimeoutException("Timed out waiting for cross-process review-findings ledger lock.");
                }

                action(path);
            }
            finally
            {
                if (acquired)
                {
                    mutex.ReleaseMutex();
                }
            }
        }
    }

    private static void AppendLine(string path, ReviewFindingRecord record)
    {
        var rawDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        var verifiedCanonicalDir = LedgerHandleGuard.CaptureVerifiedParentDirectory(path);
        var jsonLine = JsonSerializer.Serialize(record, ReviewLedgerJsonOptions) + "\n";
        var bytes = Encoding.UTF8.GetBytes(jsonLine);

        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
        LedgerHandleGuard.EnsureOpenedHandleContained(stream.SafeFileHandle, rawDir, verifiedCanonicalDir);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(bytes);
        stream.Flush();
    }

    private static List<ReviewFindingRecord> ReadAllRecordsUnlocked(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var rawDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        var verifiedCanonicalDir = LedgerHandleGuard.CaptureVerifiedParentDirectory(path);
        var results = new List<ReviewFindingRecord>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        LedgerHandleGuard.EnsureOpenedHandleContained(stream.SafeFileHandle, rawDir, verifiedCanonicalDir);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var item = JsonSerializer.Deserialize<ReviewFindingRecord>(line, ReviewLedgerJsonOptions);
                if (item is not null &&
                    !string.IsNullOrWhiteSpace(item.Id) &&
                    !string.IsNullOrWhiteSpace(item.Repo) &&
                    !string.IsNullOrWhiteSpace(item.ModelFamily) &&
                    !string.IsNullOrWhiteSpace(item.Summary) &&
                    item.IssueNumber > 0)
                {
                    results.Add(item with { Role = NormalizeReviewFindingRole(item.Role) });
                }
            }
            catch (JsonException)
            {
                // Skip malformed lines fail-closed without crashing reads.
            }
        }

        return results;
    }

    private static void CompactIfNeeded(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        var rawDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        var verifiedCanonicalDir = LedgerHandleGuard.CaptureVerifiedParentDirectory(path);
        var info = new FileInfo(path);
        var lineCount = 0;
        var needsCompact = info.Length > CompactTriggerByteCount;
        if (!needsCompact)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            LedgerHandleGuard.EnsureOpenedHandleContained(stream.SafeFileHandle, rawDir, verifiedCanonicalDir);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is not null)
            {
                lineCount++;
                if (lineCount > CompactTriggerLineCount)
                {
                    needsCompact = true;
                    break;
                }
            }
        }

        if (!needsCompact)
        {
            return;
        }

        var all = ReadAllRecordsUnlocked(path);
        var deduped = new Dictionary<string, (ReviewFindingRecord Record, int Index)>(StringComparer.OrdinalIgnoreCase);
        for (var idx = 0; idx < all.Count; idx++)
        {
            var item = all[idx];
            var key = $"{WorkspaceIdAliases.Normalize(item.WorkspaceId)}|{item.Id}";
            deduped[key] = (item, idx);
        }

        // Compact fairly per workspace (up to 200 newest per workspace) so busy workspaces never evict quiet ones.
        var retained = deduped.Values
            .GroupBy(static entry => WorkspaceIdAliases.Normalize(entry.Record.WorkspaceId), StringComparer.OrdinalIgnoreCase)
            .SelectMany(static g => g
                .OrderByDescending(static x => x.Record.TimestampUtc)
                .ThenByDescending(static x => x.Index)
                .Take(200))
            .OrderByDescending(static x => x.Record.TimestampUtc)
            .ThenByDescending(static x => x.Index)
            .Take(CompactRetainedRecordLimit)
            .OrderBy(static x => x.Record.TimestampUtc)
            .ThenBy(static x => x.Index)
            .Select(static x => x.Record)
            .ToList();

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var tmp = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                LedgerHandleGuard.EnsureOpenedHandleContained(tmp.SafeFileHandle, rawDir, verifiedCanonicalDir);
                using var writer = new StreamWriter(tmp, new UTF8Encoding(false));
                foreach (var rec in retained)
                {
                    writer.WriteLine(JsonSerializer.Serialize(rec, ReviewLedgerJsonOptions));
                }

                writer.Flush();
            }

            LedgerHandleGuard.EnsurePathNotReparsePoint(path);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch (IOException) { }
            }
        }
    }

    private static string ValidateLedgerSeverity(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "medium";
        }

        var value = raw.Trim().ToLowerInvariant();
        return value switch
        {
            "high" or "blocker" or "critical" or "major" => "high",
            "medium" or "med" => "medium",
            "low" or "minor" => "low",
            "nit" or "info" or "style" => "nit",
            _ => throw new ArgumentException(
                $"Unsupported review finding severity '{raw}'. Expected: high, medium, low, or nit.",
                nameof(raw))
        };
    }

    private static string ValidateLedgerStatus(string? raw, string defaultWhenOmitted)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return defaultWhenOmitted;
        }

        var value = raw.Trim().ToLowerInvariant();
        return value switch
        {
            "fixed" or "resolved" or "closed" => "fixed",
            "open" or "pending" => "open",
            _ => throw new ArgumentException(
                $"Unsupported review finding status '{raw}'. Expected: open or fixed.",
                nameof(raw))
        };
    }

    private static string NormalizeReviewFindingRole(string? rawRole)
    {
        if (string.IsNullOrWhiteSpace(rawRole)) return "Cross-Family Reviewer";
        var trimmed = rawRole.Trim();
        if (SwarmRoleCatalog.TryNormalizeRole(trimmed, out var canonicalRole)) return canonicalRole;
        if (string.Equals(trimmed, SwarmRoleCatalog.LegacyCreativeVerificationClaimRole, StringComparison.OrdinalIgnoreCase))
            return SwarmRoleCatalog.CanonicalCreativeVerificationClaimRole;
        return TruncateField(trimmed, 80);
    }

    private static string TruncateField(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";

    private static string BuildFindingId(string repo, int issueNumber, string modelFamily, int round, string summary)
    {
        var input = string.Create(CultureInfo.InvariantCulture, $"{repo.ToLowerInvariant()}|{issueNumber}|{modelFamily.ToLowerInvariant()}|{round}|{summary}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return "rf-" + Convert.ToHexString(hash[..6]).ToLowerInvariant();
    }
}

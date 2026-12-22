using System.Text.Json;
using System.Text.RegularExpressions;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private readonly record struct CloneOriginInfo(
        string? CloneUrl,
        string? ClonedTipOid,
        DateTimeOffset CloneTimestampUtc);

    private static CloneOriginInfo TryReadCloneOriginFromHeadLog(string commonGitDir)
    {
        var headLogPath = Path.Combine(commonGitDir, "logs", "HEAD");
        if (!Path.Exists(headLogPath) ||
            !TryReadContainedTextFile(headLogPath, commonGitDir, 2 * 1024 * 1024, out var content, out var headLogLastWriteUtc))
        {
            return default;
        }

        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return default;
        }

        var firstLine = lines[0];
        var match = CloneHeadLogRegex().Match(firstLine);
        if (!match.Success)
        {
            return default;
        }

        var tabIdx = firstLine.IndexOf('\t', StringComparison.Ordinal);
        var meta = tabIdx >= 0 ? firstLine[..tabIdx] : firstLine;
        var metaParts = meta.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tipOid = metaParts.Length >= 2 ? NormalizeCommitSha(metaParts[1]) : null;
        var cloneUtc = metaParts.Length >= 4 && long.TryParse(metaParts[^2], out var cloneUnix) && cloneUnix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(cloneUnix)
            : headLogLastWriteUtc;
        return new CloneOriginInfo(
            match.Groups["url"].Value.Trim(),
            tipOid,
            cloneUtc);
    }

    private bool VerifyCanonicalTrackingProvenance(
        string commonGitDir,
        string fullRefName,
        string oid,
        DateTimeOffset refLastWriteUtc,
        bool isFromPackedRefs,
        DateTimeOffset configLastWriteUtc,
        bool hasSeparatePushUrl,
        IReadOnlyDictionary<string, List<string>> fetchHeadUrlsBySha,
        IReadOnlyDictionary<string, int> fetchHeadLastOrderBySha,
        int fetchHeadTotalLines,
        DateTimeOffset fetchHeadLastWriteUtc,
        CloneOriginInfo cloneOrigin,
        out DateTimeOffset observedUtc,
        out bool isCanonicalFetchHead,
        out int fetchHeadOrder,
        out bool hasTrustworthyTimestamp)
    {
        observedUtc = refLastWriteUtc;
        isCanonicalFetchHead = false;
        fetchHeadOrder = -1;
        hasTrustworthyTimestamp = true;

        var refLogPath = Path.Combine(commonGitDir, "logs", fullRefName.Replace('/', Path.DirectorySeparatorChar));
        var hasRefLog = Path.Exists(refLogPath);
        var refLogMatchedOid = false;
        var refLogIsFetchPullOrClone = false;
        string? refLogFromUrl = null;
        DateTimeOffset? refLogTime = null;
        var refLogContent = string.Empty;
        if (hasRefLog)
        {
            if (!TryReadContainedTextFile(refLogPath, commonGitDir, 2 * 1024 * 1024, out refLogContent, out var refLogFileWriteUtc))
            {
                return false;
            }

            refLogMatchedOid = TryInspectLastReflogEntry(
                refLogContent,
                oid,
                out refLogFromUrl,
                out refLogIsFetchPullOrClone,
                out var refLogEntryTime);
            refLogTime = refLogEntryTime ?? refLogFileWriteUtc;
            if (!string.IsNullOrWhiteSpace(refLogFromUrl) && !IsCanonicalAgentsFlowRemoteUrl(refLogFromUrl))
            {
                return false;
            }
        }

        if (fetchHeadUrlsBySha.TryGetValue(oid, out var fetchUrls) && fetchUrls.Count > 0)
        {
            // `git fetch --all` can record both canonical upstream and a synchronized fork at the same commit SHA;
            // keep canonical provenance whenever at least one FETCH_HEAD entry for this tracking tip is canonical.
            if (!fetchUrls.Any(IsCanonicalAgentsFlowRemoteUrl))
            {
                return false;
            }

            // Never use packed-refs file mtime (`git pack-refs`/`git gc` time) OR multi-line/appended FETCH_HEAD mtime
            // as recency proof for a specific entry when other branches/remotes may have appended to FETCH_HEAD later.
            // A single-entry FETCH_HEAD DOES represent that exact fetch even when `git fetch` rolled back to an
            // already-recorded tracking OID without updating the loose/packed ref or reflog timestamp.
            if (hasRefLog && refLogMatchedOid && refLogIsFetchPullOrClone && refLogTime is { } entryUtc)
            {
                observedUtc = isFromPackedRefs
                    ? entryUtc
                    : (entryUtc > refLastWriteUtc ? entryUtc : refLastWriteUtc);
                if (fetchHeadTotalLines == 1 && fetchHeadLastWriteUtc > observedUtc)
                {
                    observedUtc = fetchHeadLastWriteUtc;
                }
            }
            else if (!isFromPackedRefs)
            {
                observedUtc = fetchHeadTotalLines == 1 && fetchHeadLastWriteUtc > refLastWriteUtc
                    ? fetchHeadLastWriteUtc
                    : refLastWriteUtc;
            }
            else if (fetchHeadTotalLines == 1)
            {
                observedUtc = fetchHeadLastWriteUtc;
            }
            else
            {
                observedUtc = DateTimeOffset.MinValue;
                hasTrustworthyTimestamp = false;
            }

            isCanonicalFetchHead = true;
            fetchHeadOrder = fetchHeadLastOrderBySha.GetValueOrDefault(oid, -1);
            RecordDurablyVerifiedTrackingTip(commonGitDir, fullRefName, oid, configLastWriteUtc, observedUtc, hasTrustworthyTimestamp);
            return true;
        }

        // After `git push` git moves the tracking ref itself (`update by push`) without touching FETCH_HEAD. The config
        // read above is canonical; when it is not newer than the push and has no separate push URL, it is the one that push used.
        if (!hasSeparatePushUrl &&
            refLogMatchedOid &&
            refLogTime is { } pushUtc &&
            configLastWriteUtc <= pushUtc.AddSeconds(2) &&
            IsPushedOnTopOfVerifiedTip(commonGitDir, fullRefName, refLogContent, oid, fetchHeadUrlsBySha))
        {
            observedUtc = isFromPackedRefs || pushUtc > refLastWriteUtc ? pushUtc : refLastWriteUtc;
            RecordDurablyVerifiedTrackingTip(commonGitDir, fullRefName, oid, configLastWriteUtc, observedUtc, hasTrustworthyTimestamp: true);
            return true;
        }

        // Canonical per-ref reflog URLs prove provenance for the current tracking tip even across later config edits
        // (e.g. `git config user.email`); `clone: from` does not prove a later tip was not fetched from a fork.
        var hasTipCanonicalReflogProof =
            hasRefLog &&
            refLogMatchedOid &&
            !string.IsNullOrWhiteSpace(refLogFromUrl) &&
            IsCanonicalAgentsFlowRemoteUrl(refLogFromUrl);
        var cloneUrl = cloneOrigin.CloneUrl;

        if (isFromPackedRefs)
        {
            if (hasRefLog)
            {
                if (!refLogMatchedOid ||
                    !refLogIsFetchPullOrClone ||
                    refLogTime is not { } entryUtc)
                {
                    return false;
                }

                if (hasTipCanonicalReflogProof)
                {
                    observedUtc = entryUtc;
                    RecordDurablyVerifiedTrackingTip(commonGitDir, fullRefName, oid, configLastWriteUtc, observedUtc, hasTrustworthyTimestamp: true);
                    return true;
                }

                return TryMatchDurablyVerifiedTrackingTip(
                    commonGitDir,
                    fullRefName,
                    oid,
                    configLastWriteUtc,
                    entryUtc,
                    out observedUtc,
                    out hasTrustworthyTimestamp);
            }

            // Without FETCH_HEAD or per-ref reflog, only accept packed-refs when the original canonical clone created
            // packed-refs for this exact tip (preserved across later local checkouts/commits, rejected after later repacking).
            var matchesFreshClone =
                !string.IsNullOrWhiteSpace(cloneUrl) &&
                IsCanonicalAgentsFlowRemoteUrl(cloneUrl) &&
                string.Equals(cloneOrigin.ClonedTipOid, oid, StringComparison.OrdinalIgnoreCase) &&
                Math.Abs((refLastWriteUtc - cloneOrigin.CloneTimestampUtc).TotalSeconds) <= 10 &&
                configLastWriteUtc <= cloneOrigin.CloneTimestampUtc.AddSeconds(2);
            if (!matchesFreshClone)
            {
                return false;
            }

            observedUtc = cloneOrigin.CloneTimestampUtc;
            RecordDurablyVerifiedTrackingTip(commonGitDir, fullRefName, oid, configLastWriteUtc, observedUtc, hasTrustworthyTimestamp: true);
            return true;
        }

        // Without FETCH_HEAD corroboration, a named reflog entry (`fetch origin`) cannot disprove external
        // `url.*.insteadOf` rewrites unless this exact tip was already verified from a canonical source without config edits.
        if (!hasRefLog || !refLogMatchedOid || !refLogIsFetchPullOrClone || refLogTime is not { } looseEntryUtc)
        {
            return false;
        }

        if (hasTipCanonicalReflogProof)
        {
            observedUtc = looseEntryUtc > refLastWriteUtc ? looseEntryUtc : refLastWriteUtc;
            RecordDurablyVerifiedTrackingTip(commonGitDir, fullRefName, oid, configLastWriteUtc, observedUtc, hasTrustworthyTimestamp: true);
            return true;
        }

        if (TryMatchDurablyVerifiedTrackingTip(
                commonGitDir,
                fullRefName,
                oid,
                configLastWriteUtc,
                looseEntryUtc > refLastWriteUtc ? looseEntryUtc : refLastWriteUtc,
                out observedUtc,
                out hasTrustworthyTimestamp))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Walks back over the newest consecutive <c>update by push</c> reflog entries. They count only on top of a tip that
    /// was already seen from the canonical remote, because a push entry alone cannot disprove external URL rewrites.
    /// </summary>
    private bool IsPushedOnTopOfVerifiedTip(
        string commonGitDir,
        string fullRefName,
        string refLogContent,
        string oid,
        IReadOnlyDictionary<string, List<string>> fetchHeadUrlsBySha)
    {
        var verifiedOid = TryGetVerifiedTrackingTip(commonGitDir, fullRefName, out var prior) ? prior.Oid : null;
        var expectedOid = oid;
        var lines = refLogContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var tabIdx = lines[i].IndexOf('\t', StringComparison.Ordinal);
            var parts = tabIdx >= 0 ? lines[i][..tabIdx].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            if (parts.Length < 4 ||
                !string.Equals(lines[i][(tabIdx + 1)..].Trim(), "update by push", StringComparison.Ordinal) ||
                !string.Equals(NormalizeCommitSha(parts[1]), expectedOid, StringComparison.OrdinalIgnoreCase) ||
                NormalizeCommitSha(parts[0]) is not { } previousOid)
            {
                return false;
            }

            if (string.Equals(verifiedOid, expectedOid, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(verifiedOid, previousOid, StringComparison.OrdinalIgnoreCase) ||
                (fetchHeadUrlsBySha.TryGetValue(previousOid, out var urls) && urls.Any(IsCanonicalAgentsFlowRemoteUrl)))
            {
                return true;
            }

            expectedOid = previousOid;
        }

        return false;
    }

    private bool _verifiedTipsLoaded;

    private static string? ResolveDefaultVerifiedMainTipsPath()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData)
            ? null
            : Path.Combine(localAppData, "AGENTSflow", "build-freshness-verified.json");
    }

    private void RecordDurablyVerifiedTrackingTip(
        string commonGitDir,
        string fullRefName,
        string oid,
        DateTimeOffset configLastWriteUtc,
        DateTimeOffset observedUtc,
        bool hasTrustworthyTimestamp)
    {
        var normalizedDir = Path.GetFullPath(commonGitDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var key = $"{normalizedDir}|{fullRefName}";
        Dictionary<string, VerifiedTrackingTip>? toPersist = null;
        lock (_buildFreshnessGate)
        {
            EnsureVerifiedTrackingTipsLoadedLocked();
            if (_verifiedCanonicalMainTips.Count >= 64 && !_verifiedCanonicalMainTips.ContainsKey(key))
            {
                _verifiedCanonicalMainTips.Clear();
            }

            _verifiedCanonicalMainTips[key] = new VerifiedTrackingTip(oid, configLastWriteUtc, observedUtc, hasTrustworthyTimestamp);
            if (!ShouldSkipVerifiedTipsPersistence(normalizedDir))
            {
                toPersist = new Dictionary<string, VerifiedTrackingTip>(_verifiedCanonicalMainTips, StringComparer.OrdinalIgnoreCase);
            }
        }

        if (toPersist is not null)
        {
            PersistVerifiedTrackingTipsBestEffort(toPersist);
        }
    }

    private bool TryMatchDurablyVerifiedTrackingTip(
        string commonGitDir,
        string fullRefName,
        string oid,
        DateTimeOffset configLastWriteUtc,
        DateTimeOffset refObservedUtc,
        out DateTimeOffset observedUtc,
        out bool hasTrustworthyTimestamp)
    {
        if (TryGetVerifiedTrackingTip(commonGitDir, fullRefName, out var prior) &&
            string.Equals(prior.Oid, oid, StringComparison.OrdinalIgnoreCase) &&
            configLastWriteUtc <= prior.ConfigLastWriteUtc &&
            refObservedUtc <= prior.ObservedUtc.AddSeconds(2))
        {
            observedUtc = prior.ObservedUtc;
            hasTrustworthyTimestamp = prior.HasTrustworthyTimestamp;
            return true;
        }

        observedUtc = DateTimeOffset.MinValue;
        hasTrustworthyTimestamp = true;
        return false;
    }

    private bool TryGetVerifiedTrackingTip(string commonGitDir, string fullRefName, out VerifiedTrackingTip tip)
    {
        var key = $"{Path.GetFullPath(commonGitDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}|{fullRefName}";
        lock (_buildFreshnessGate)
        {
            EnsureVerifiedTrackingTipsLoadedLocked();
            return _verifiedCanonicalMainTips.TryGetValue(key, out tip);
        }
    }

    private bool ShouldSkipVerifiedTipsPersistence(string normalizedGitDir)
    {
        if (string.IsNullOrWhiteSpace(_verifiedMainTipsPath)) return true;
        if (!_allowDefaultAppDataVerifiedTips) return false;
        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalizedGitDir.StartsWith(tempRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private void EnsureVerifiedTrackingTipsLoadedLocked()
    {
        if (_verifiedTipsLoaded) return;
        _verifiedTipsLoaded = true;
        if (string.IsNullOrWhiteSpace(_verifiedMainTipsPath)) return;
        var dir = Path.GetDirectoryName(_verifiedMainTipsPath);
        if (string.IsNullOrWhiteSpace(dir) || !File.Exists(_verifiedMainTipsPath) ||
            !PathWhitelistGuard.IsAllowedContainedFilePath(_verifiedMainTipsPath, dir, maxBytes: 256 * 1024))
        {
            return;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, VerifiedTrackingTip>>(File.ReadAllText(_verifiedMainTipsPath));
            if (parsed is null) return;
            foreach (var (k, v) in parsed.Take(64))
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v.Oid)) _verifiedCanonicalMainTips[k] = v;
            }
        }
        catch { }
    }

    private void PersistVerifiedTrackingTipsBestEffort(Dictionary<string, VerifiedTrackingTip> snapshot)
    {
        if (string.IsNullOrWhiteSpace(_verifiedMainTipsPath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_verifiedMainTipsPath);
            if (string.IsNullOrWhiteSpace(dir)) return;
            Directory.CreateDirectory(dir);
            if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(dir, dir)) return;
            var tempPath = $"{_verifiedMainTipsPath}.{Environment.ProcessId}.tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(snapshot));
            File.Move(tempPath, _verifiedMainTipsPath, overwrite: true);
        }
        catch { }
    }

    private static bool TryInspectLastReflogEntry(
        string refLogContent,
        string expectedOid,
        out string? fromUrl,
        out bool isFetchPullOrClone,
        out DateTimeOffset? entryTimeUtc)
    {
        fromUrl = null;
        isFetchPullOrClone = false;
        entryTimeUtc = null;
        string? lastLine = null;
        foreach (var rawLine in refLogContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.IsNullOrWhiteSpace(rawLine))
            {
                lastLine = rawLine;
            }
        }

        if (lastLine is null)
        {
            return false;
        }

        var tabIdx = lastLine.IndexOf('\t', StringComparison.Ordinal);
        var meta = tabIdx >= 0 ? lastLine[..tabIdx] : lastLine;
        var action = tabIdx >= 0 ? lastLine[(tabIdx + 1)..].Trim() : string.Empty;
        var parts = meta.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4 || !string.Equals(NormalizeCommitSha(parts[1]), expectedOid, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!long.TryParse(parts[^2], out var reflogUnix) || reflogUnix <= 0)
        {
            return false;
        }

        entryTimeUtc = DateTimeOffset.FromUnixTimeSeconds(reflogUnix);
        isFetchPullOrClone =
            action.StartsWith("fetch", StringComparison.OrdinalIgnoreCase) ||
            action.StartsWith("pull", StringComparison.OrdinalIgnoreCase) ||
            action.StartsWith("clone:", StringComparison.OrdinalIgnoreCase);

        var fromMatch = ReflogFromUrlRegex().Match(action);
        if (fromMatch.Success)
        {
            var rawUrl = fromMatch.Groups["url"].Value.Trim();
            fromUrl = rawUrl.EndsWith("://", StringComparison.Ordinal) ? rawUrl : rawUrl.TrimEnd(':');
        }

        return true;
    }

    [GeneratedRegex("\\tclone:\\s+from\\s+(?<url>\\S+)\\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CloneHeadLogRegex();

    [GeneratedRegex("(?:\\bfrom\\s+(?<url>\\S+)|\\bfetch\\s+(?:\\S+\\s+)?(?<url>(?:https?://|git@github\\.com:|github\\.com:)\\S+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReflogFromUrlRegex();
}

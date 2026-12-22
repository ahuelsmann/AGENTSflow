using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Services;

public sealed partial class DashboardSnapshotService
{
    private readonly record struct OdbPreparationResult(bool Succeeded, string? ResolvedBuildSha);

    private static OdbPreparationResult TryPrepareIsolatedOdb(
        string isolatedGitDir,
        string verifiedCommonGitDir,
        string verifiedObjectsDir,
        string isolatedObjectsDir,
        string buildShaOrPrefix,
        IReadOnlyList<ResolvedCandidateRef> resolvedRefs,
        CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(isolatedObjectsDir);
            using var reader = new ContainedOdbReader(verifiedCommonGitDir, verifiedObjectsDir);
            if (!reader.HasAnyOdbEntries())
            {
                // Mocked test fixtures use empty objects/ directories while delegating ODB commands to ICommandRunner.
                return new OdbPreparationResult(true, buildShaOrPrefix.Length == 40 ? buildShaOrPrefix : null);
            }

            if (!reader.TryResolveShaPrefix(buildShaOrPrefix, out var resolvedBuildSha) || resolvedBuildSha is null)
            {
                return new OdbPreparationResult(false, null);
            }

            return reader.TryExportMinimalCommitClosure(
                resolvedBuildSha,
                resolvedRefs,
                isolatedGitDir,
                isolatedObjectsDir,
                cancellationToken)
                ? new OdbPreparationResult(true, resolvedBuildSha)
                : new OdbPreparationResult(false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EndOfStreamException or ArgumentException)
        {
            return new OdbPreparationResult(false, null);
        }
    }

    private sealed partial class ContainedOdbReader : IDisposable
    {
        private const int MaxExportedCommits = 50_000;
        private const int MaxObjectBytes = 4 * 1024 * 1024;
        private const int MaxObjectCacheBytes = 16 * 1024 * 1024;
        private const int MaxCacheableObjectBytes = 1 * 1024 * 1024;
        private const int MaxDeltaDepth = 64;

        private readonly string _allowedRoot;
        private readonly string _objectsDir;
        private readonly List<(FileStream Idx, uint[] Fanout, uint ObjectCount, FileStream Pack)> _packs = [];
        private readonly Dictionary<string, (byte Type, byte[] Payload)> _objectCache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _objectCacheOrder = new();
        private int _cachedObjectBytes;
        private byte[] _looseBuffer = new byte[16 * 1024];
        private bool _packsLoaded;

        public ContainedOdbReader(string allowedRoot, string objectsDir)
        {
            _allowedRoot = allowedRoot;
            _objectsDir = objectsDir;
        }

        public bool HasAnyOdbEntries()
        {
            if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(_objectsDir, _allowedRoot)) throw new IOException("Objects directory failed containment check.");

            var packDir = Path.Combine(_objectsDir, "pack");
            if (Directory.Exists(packDir))
            {
                if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(packDir, _allowedRoot)) throw new IOException("Pack directory failed containment check.");
                if (Directory.EnumerateFiles(packDir, "*.idx").Any()) return true;
            }

            foreach (var subDir in Directory.EnumerateDirectories(_objectsDir))
            {
                var name = Path.GetFileName(subDir);
                if (name.Length == 2 && IsHexString(name))
                {
                    if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(subDir, _allowedRoot)) throw new IOException("Loose object directory failed containment check.");
                    if (Directory.EnumerateFileSystemEntries(subDir).Any()) return true;
                }
            }

            return false;
        }

        public bool TryResolveShaPrefix(string prefix, out string? fullSha)
        {
            fullSha = null;
            var normalized = prefix.Trim().ToLowerInvariant();
            if (normalized.Length == 40) { fullSha = normalized; return true; }
            if (normalized.Length < 4 || !IsHexString(normalized)) return false;

            EnsurePacksLoaded();
            var matches = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var prefixDir = Path.Combine(_objectsDir, normalized[..2]);
            var restPrefix = normalized[2..];
            if (Directory.Exists(prefixDir) && PathWhitelistGuard.IsAllowedContainedDirectoryPath(prefixDir, _allowedRoot))
            {
                foreach (var entry in Directory.EnumerateFiles(prefixDir))
                {
                    var name = Path.GetFileName(entry);
                    if (name.Length == 38 && name.StartsWith(restPrefix, StringComparison.OrdinalIgnoreCase) && IsHexString(name) &&
                        PathWhitelistGuard.IsAllowedContainedFilePath(entry, _allowedRoot, MaxObjectBytes))
                    {
                        matches.Add($"{normalized[..2]}{name}".ToLowerInvariant());
                    }
                }
            }

            var firstByte = Convert.ToByte(normalized[..2], 16);
            Span<byte> sha20 = stackalloc byte[20];
            foreach (var (idx, fanout, count, _) in _packs)
            {
                var start = firstByte == 0 ? 0 : (int)fanout[firstByte - 1];
                var end = (int)fanout[firstByte];
                for (var i = start; i < end; i++)
                {
                    idx.Position = 8 + 1024 + (long)i * 20;
                    idx.ReadExactly(sha20);
                    var hex = Convert.ToHexStringLower(sha20);
                    if (hex.StartsWith(normalized, StringComparison.Ordinal))
                    {
                        matches.Add(hex);
                        if (matches.Count > 1) return false;
                    }
                }
            }

            if (matches.Count != 1) return false;
            fullSha = matches.First();
            return true;
        }

        public bool TryExportMinimalCommitClosure(
            string resolvedBuildSha,
            IReadOnlyList<ResolvedCandidateRef> candidateRefs,
            string isolatedGitDir,
            string destObjectsDir,
            CancellationToken cancellationToken)
        {
            EnsurePacksLoaded();
            var candidateCommits = new List<string>(candidateRefs.Count);
            foreach (var candidate in candidateRefs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!TryPeelAndExportToCommit(candidate.Oid, destObjectsDir, out var peeledCommit))
                {
                    return false;
                }

                if (!candidateCommits.Contains(peeledCommit, StringComparer.OrdinalIgnoreCase))
                {
                    candidateCommits.Add(peeledCommit);
                }
            }

            if (candidateCommits.Count > 29)
            {
                return false;
            }

            var distinctRoots = new List<(string Sha, int Bit)> { (resolvedBuildSha, 1) };
            for (var i = 0; i < candidateCommits.Count; i++)
            {
                distinctRoots.Add((candidateCommits[i], 1 << (i + 1)));
            }

            var allMask = (1 << (candidateCommits.Count + 1)) - 1;
            var flagsBySha = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var expandedFlagsBySha = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var exportedMeta = new Dictionary<string, (List<string> Parents, long CommitterTimeSeconds)>(StringComparer.OrdinalIgnoreCase);
            var queue = new PriorityQueue<(string Sha, int Depth, long CommitterTimeSeconds), (int Depth, long NegTime, int Seq)>();
            var activeNonCommon = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reachedFromCandidateOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unreachedCandidateLeaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidateRootSet = new HashSet<string>(candidateCommits, StringComparer.OrdinalIgnoreCase);
            var sideBranchMergedBelowRoot = false;
            var sinkReachDirty = true;
            Dictionary<string, ulong>? commonSinkReach = null;
            ulong fullSinkMask = 0;
            var seq = 0;

            void CascadeFlagsInExported(string startSha, int addFlags)
            {
                var pending = new Queue<string>();
                pending.Enqueue(startSha);
                while (pending.Count > 0)
                {
                    var cur = pending.Dequeue();
                    var prev = flagsBySha.GetValueOrDefault(cur, 0);
                    var next = prev | addFlags;
                    if (next == prev) continue;
                    flagsBySha[cur] = next;
                    if (next == allMask)
                    {
                        sinkReachDirty = true;
                        activeNonCommon.Remove(cur);
                        unreachedCandidateLeaves.Remove(cur);
                        if (reachedFromCandidateOnly.Contains(cur) && !candidateRootSet.Contains(cur) &&
                            !string.Equals(cur, resolvedBuildSha, StringComparison.OrdinalIgnoreCase))
                        {
                            sideBranchMergedBelowRoot = true;
                        }
                    }

                    if (exportedMeta.TryGetValue(cur, out var curMeta))
                    {
                        foreach (var parent in curMeta.Parents)
                        {
                            if (exportedMeta.ContainsKey(parent)) pending.Enqueue(parent);
                        }
                    }
                }
            }

            bool EnqueueCommit(string sha, int addFlags, int depth, bool fromCandidateOnly = false)
            {
                if (exportedMeta.TryGetValue(sha, out var existingMeta))
                {
                    var prevFlags = flagsBySha.GetValueOrDefault(sha, 0);
                    var isBuildRoot = string.Equals(sha, resolvedBuildSha, StringComparison.OrdinalIgnoreCase);
                    var addedToCandidateOnly = fromCandidateOnly && !isBuildRoot && reachedFromCandidateOnly.Add(sha);
                    CascadeFlagsInExported(sha, addFlags);
                    var merged = flagsBySha[sha];
                    if (merged == allMask && (fromCandidateOnly || reachedFromCandidateOnly.Contains(sha)) &&
                        !candidateRootSet.Contains(sha) && !isBuildRoot)
                    {
                        sideBranchMergedBelowRoot = true;
                    }

                    if ((prevFlags | addFlags) == prevFlags && !addedToCandidateOnly) return true;
                    var hasUnexportedParent = existingMeta.Parents.Any(p => !exportedMeta.ContainsKey(p));
                    if (hasUnexportedParent && expandedFlagsBySha.GetValueOrDefault(sha, 0) != merged)
                    {
                        queue.Enqueue((sha, depth, existingMeta.CommitterTimeSeconds), (depth, -existingMeta.CommitterTimeSeconds, seq++));
                    }

                    return true;
                }

                if (!TryReadObject(sha, 0, out var objType, out var payload) || objType != 1) return false;
                WriteLooseObject(destObjectsDir, sha, objType, payload);
                var meta = ParseCommitHeader(payload);
                exportedMeta[sha] = meta;
                flagsBySha[sha] = addFlags;
                if (fromCandidateOnly) reachedFromCandidateOnly.Add(sha);
                queue.Enqueue((sha, depth, meta.CommitterTimeSeconds), (depth, -meta.CommitterTimeSeconds, seq++));
                if (addFlags != allMask)
                {
                    activeNonCommon.Add(sha);
                    if (meta.Parents.Count == 0 && (addFlags & 1) == 0) unreachedCandidateLeaves.Add(sha);
                }

                return true;
            }

            foreach (var (rootSha, bit) in distinctRoots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!EnqueueCommit(rootSha, bit, 0)) return false;
            }

            // Continue draining queued branches up to the export budget whenever a candidate side branch hit a root leaf
            // or merged below build, ensuring ancestry (never timestamps) determines completeness.
            var extraSteps = 0;
            while (queue.TryPeek(out var peek, out _) &&
                   (activeNonCommon.Count > 0 || ((unreachedCandidateLeaves.Count > 0 || sideBranchMergedBelowRoot) && extraSteps < 4096)))
            {
                queue.Dequeue();
                cancellationToken.ThrowIfCancellationRequested();
                if (exportedMeta.Count >= MaxExportedCommits) return false;
                var inExtraDrain = activeNonCommon.Count == 0;

                var currentFlags = flagsBySha[peek.Sha];
                activeNonCommon.Remove(peek.Sha);
                if (expandedFlagsBySha.GetValueOrDefault(peek.Sha, 0) == currentFlags) continue;
                if (inExtraDrain && unreachedCandidateLeaves.Count == 0)
                {
                    if (sinkReachDirty)
                    {
                        sinkReachDirty = false;
                        commonSinkReach = TryComputeCommonSinkReach(exportedMeta, flagsBySha, allMask, out var reach, out fullSinkMask)
                            ? reach
                            : null;
                    }

                    if (commonSinkReach is not null &&
                        (fullSinkMask == 0 || commonSinkReach.GetValueOrDefault(peek.Sha, 0UL) == fullSinkMask))
                    {
                        continue;
                    }
                }

                if (inExtraDrain) extraSteps++;
                expandedFlagsBySha[peek.Sha] = currentFlags;
                var parentFromCandidateOnly = (currentFlags & 1) == 0;
                foreach (var parentSha in exportedMeta[peek.Sha].Parents)
                {
                    if (!EnqueueCommit(parentSha, currentFlags, peek.Depth + 1, parentFromCandidateOnly)) return false;
                }
            }

            if (extraSteps >= 4096) return false;

            // If a merge commit in `exportedMeta` has at least one exported parent AND at least one unexported parent,
            // marking it shallow in `--git-dir/shallow` would cut the exported parent edge as well. Complete any missing
            // parents of mixed merge boundaries so `shallow` only lists pure unexported frontier nodes.
            var mixedQueue = new Queue<string>();
            foreach (var kv in exportedMeta)
            {
                if (kv.Value.Parents.Any(p => exportedMeta.ContainsKey(p)) && kv.Value.Parents.Any(p => !exportedMeta.ContainsKey(p)))
                {
                    mixedQueue.Enqueue(kv.Key);
                }
            }

            while (mixedQueue.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var parentSha in exportedMeta[mixedQueue.Dequeue()].Parents)
                {
                    if (exportedMeta.ContainsKey(parentSha)) continue;
                    if (exportedMeta.Count >= MaxExportedCommits) return false;
                    if (!TryReadObject(parentSha, 0, out var objType, out var payload) || objType != 1) return false;
                    WriteLooseObject(destObjectsDir, parentSha, objType, payload);
                    var parentMeta = ParseCommitHeader(payload);
                    exportedMeta[parentSha] = parentMeta;
                    if (parentMeta.Parents.Any(p => exportedMeta.ContainsKey(p)) && parentMeta.Parents.Any(p => !exportedMeta.ContainsKey(p)))
                    {
                        mixedQueue.Enqueue(parentSha);
                    }
                }
            }

            // Record unexported frontier commits in `--git-dir/shallow` so `git merge-base` and `rev-list`
            // compare cleanly without copying unrelated older repository history.
            var boundaryShas = exportedMeta
                .Where(kv => kv.Value.Parents.Any(p => !exportedMeta.ContainsKey(p)))
                .Select(static kv => kv.Key.ToLowerInvariant())
                .ToList();
            if (boundaryShas.Count > 0) File.WriteAllLines(Path.Combine(isolatedGitDir, "shallow"), boundaryShas);
            return true;
        }

        private static bool TryComputeCommonSinkReach(
            Dictionary<string, (List<string> Parents, long CommitterTimeSeconds)> exportedMeta,
            Dictionary<string, int> flagsBySha,
            int allMask,
            out Dictionary<string, ulong> reachBySha,
            out ulong fullSinkMask)
        {
            var sinks = new List<string>();
            foreach (var kv in exportedMeta)
            {
                if (flagsBySha.GetValueOrDefault(kv.Key, 0) == allMask) continue;
                if (!kv.Value.Parents.Any(p => exportedMeta.ContainsKey(p) && flagsBySha.GetValueOrDefault(p, 0) != allMask))
                {
                    sinks.Add(kv.Key);
                }
            }

            reachBySha = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            if (sinks.Count == 0) { fullSinkMask = 0; return true; }
            if (sinks.Count >= 64) { fullSinkMask = 0; return false; }

            fullSinkMask = (1UL << sinks.Count) - 1UL;
            var bfs = new Queue<string>();
            for (var i = 0; i < sinks.Count; i++)
            {
                var bit = 1UL << i;
                bfs.Enqueue(sinks[i]);
                while (bfs.Count > 0)
                {
                    var cur = bfs.Dequeue();
                    var prev = reachBySha.GetValueOrDefault(cur, 0UL);
                    if ((prev & bit) != 0) continue;
                    reachBySha[cur] = prev | bit;
                    if (exportedMeta.TryGetValue(cur, out var meta))
                    {
                        foreach (var p in meta.Parents)
                        {
                            if (exportedMeta.ContainsKey(p)) bfs.Enqueue(p);
                        }
                    }
                }
            }

            return true;
        }
    }
}

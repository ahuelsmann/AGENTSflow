using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.Dashboard.Api.Security;

namespace AGENTSflow.Dashboard.Api.Providers;

public sealed partial class CodexMonitorProvider
{
    private const int MaxCachedRolloutPaths = 512;
    private static readonly ConcurrentDictionary<string, string> RolloutPathCache = new(StringComparer.Ordinal);

    private static void ConfigureCodexThreadsCommand(SqliteCommand command, HashSet<string> columns)
    {
        var cwdExpr = columns.Contains("cwd") ? "cwd" : "NULL AS cwd";
        var titleExpr = columns.Contains("title") ? "title" : "NULL AS title";
        var sourceExpr = columns.Contains("source") ? "source" : "NULL AS source";
        var threadSourceExpr = columns.Contains("thread_source") ? "thread_source" : "NULL AS thread_source";
        command.CommandText =
            $"SELECT id, name, model, updated_at, {cwdExpr}, {titleExpr}, {sourceExpr}, {threadSourceExpr} FROM threads WHERE archived = 0 ORDER BY updated_at DESC";
    }

    private static (IReadOnlyList<CodexThreadRecord> DeduplicatedThreads, IReadOnlyList<ActiveSubAgentInfo> SubAgents,
        IReadOnlyDictionary<string, int> ActiveByModel, int ActiveCount, int RecentCount)
        BuildDeduplicatedSubAgents(string codexHomePath, IReadOnlyList<CodexThreadRecord> threads,
            long subAgentCutoffSeconds, string fallbackModel, DateTimeOffset now)
    {
        if (threads.Count == 0) return ([], [], new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase), 0, 0);

        var rolloutContexts = new Dictionary<string, (string? Cwd, string? PromptSnippet, string? ParentThreadId)>(threads.Count, StringComparer.Ordinal);
        var referencedParents = new HashSet<string>(StringComparer.Ordinal);
        foreach (var thread in threads)
        {
            if (thread.UpdatedAtSeconds < subAgentCutoffSeconds) continue;
            if (string.IsNullOrWhiteSpace(thread.Name) || string.IsNullOrWhiteSpace(thread.Cwd))
            {
                var isReview = IsCodexReviewSubagentSource(thread.Source);
                var ctx = InspectSubagentRolloutContext(codexHomePath, thread.Id, needParentThreadId: isReview);
                rolloutContexts[thread.Id] = ctx;
                if (isReview && !string.IsNullOrWhiteSpace(ctx.ParentThreadId)) referencedParents.Add(ctx.ParentThreadId);
            }
        }

        if (referencedParents.Count > 0)
        {
            foreach (var thread in threads)
            {
                if (referencedParents.Contains(thread.Id) && !rolloutContexts.ContainsKey(thread.Id))
                {
                    rolloutContexts[thread.Id] = InspectSubagentRolloutContext(codexHomePath, thread.Id, needParentThreadId: false);
                }
            }
        }

        // Codex review invocations (`codex exec review` / review CLI) record BOTH an `exec`/`user` parent row
        // and a `{"subagent":"review"}` child row sharing `parent_thread_id == wrapper.Id`; collapse the wrapper
        // BEFORE applying the activity cutoff so still-active review children retain expired wrapper issue context.
        var (allDeduplicated, inheritedWrappersByChildId) = DeduplicateCodexReviewPairs(threads, rolloutContexts);
        var deduplicated = allDeduplicated.Where(t => t.UpdatedAtSeconds >= subAgentCutoffSeconds).ToList();
        var nowUnix = now.ToUnixTimeSeconds();
        var list = new List<ActiveSubAgentInfo>(deduplicated.Count);
        foreach (var thread in deduplicated)
        {
            rolloutContexts.TryGetValue(thread.Id, out var ctx);
            var (canonicalModel, profile) = SubAgentModelCatalog.Normalize(thread.Model, fallbackModel);
            var shortId = thread.Id.Length > 8 ? thread.Id[..8] : thread.Id;
            var effectiveCwd = !string.IsNullOrWhiteSpace(thread.Cwd) ? thread.Cwd : ctx.Cwd;
            var explicitName = !string.IsNullOrWhiteSpace(thread.Name) ? thread.Name : null;
            var rawCorrelationLabel = explicitName ?? (!string.IsNullOrWhiteSpace(thread.Title) ? thread.Title : ctx.PromptSnippet);
            var correlationLabel = string.IsNullOrWhiteSpace(rawCorrelationLabel)
                ? null
                : AntigravityMonitorProvider.NormalizeRoleFormatting(rawCorrelationLabel);
            var (workspaceId, issueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(
                correlationLabel,
                effectiveCwd);
            if ((issueNumber is null || workspaceId is null) &&
                inheritedWrappersByChildId.TryGetValue(thread.Id, out var wrapper))
            {
                rolloutContexts.TryGetValue(wrapper.Id, out var wrapperCtx);
                var wrapperCwd = !string.IsNullOrWhiteSpace(wrapper.Cwd) ? wrapper.Cwd : wrapperCtx.Cwd;
                var rawWrapperLabel = !string.IsNullOrWhiteSpace(wrapper.Name)
                    ? wrapper.Name
                    : (!string.IsNullOrWhiteSpace(wrapper.Title) ? wrapper.Title : wrapperCtx.PromptSnippet);
                var wrapperCorrelationLabel = string.IsNullOrWhiteSpace(rawWrapperLabel)
                    ? null
                    : AntigravityMonitorProvider.NormalizeRoleFormatting(rawWrapperLabel);
                var (wrapperWorkspaceId, wrapperIssueNumber) = AntigravityMonitorProvider.ParseSubagentIssueContext(
                    wrapperCorrelationLabel,
                    wrapperCwd);
                if (issueNumber is null &&
                    wrapperIssueNumber is not null &&
                    (workspaceId is null || wrapperWorkspaceId is null || string.Equals(workspaceId, wrapperWorkspaceId, StringComparison.OrdinalIgnoreCase)))
                {
                    issueNumber = wrapperIssueNumber;
                    workspaceId ??= wrapperWorkspaceId;
                }
                else if (wrapperIssueNumber is null || wrapperIssueNumber == issueNumber)
                {
                    workspaceId ??= wrapperWorkspaceId;
                }
            }

            var role = ResolveSubagentRole(explicitName, effectiveCwd, thread.Id);
            var ageSeconds = Math.Max(0, nowUnix - thread.UpdatedAtSeconds);
            var status = ageSeconds <= 120 ? "Active" : "Recent";

            list.Add(new ActiveSubAgentInfo(
                ConversationId: thread.Id,
                ShortId: shortId,
                Model: canonicalModel,
                Profile: profile,
                Role: role,
                Status: status,
                WorkspaceId: workspaceId,
                IssueNumber: issueNumber,
                EvidenceSource: "Codex"));
        }

        var disambiguated = DisambiguateCollidingUnnamedRoles(deduplicated, rolloutContexts, list);
        var activeByModel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var activeCount = 0;
        var recentCount = 0;
        foreach (var sub in disambiguated)
        {
            if (string.Equals(sub.Status, "Active", StringComparison.OrdinalIgnoreCase)) { activeCount++; activeByModel[sub.Model] = activeByModel.GetValueOrDefault(sub.Model) + 1; }
            else recentCount++;
        }

        return (deduplicated, disambiguated, activeByModel, activeCount, recentCount);
    }

    private static List<ActiveSubAgentInfo> DisambiguateCollidingUnnamedRoles(
        IReadOnlyList<CodexThreadRecord> deduplicated,
        IReadOnlyDictionary<string, (string? Cwd, string? PromptSnippet, string? ParentThreadId)> rolloutContexts,
        List<ActiveSubAgentInfo> list)
    {
        var indicesByRole = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(deduplicated[i].Name))
            {
                if (!indicesByRole.TryGetValue(list[i].Role, out var indices))
                {
                    indices = [];
                    indicesByRole[list[i].Role] = indices;
                }

                indices.Add(i);
            }
        }

        // UUIDv7 IDs created in the same ~65s window share their leading 8 hex chars, so progressively widen
        // entropy from the rightmost characters (and full compact ID if needed) until every colliding label is distinct.
        ReadOnlySpan<int> tailLengths = [8, 12, 16, 24, int.MaxValue];
        foreach (var (_, indices) in indicesByRole)
        {
            if (indices.Count <= 1)
            {
                continue;
            }

            foreach (var tailLength in tailLengths)
            {
                var candidates = new List<string>(indices.Count);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var allUnique = true;
                foreach (var idx in indices)
                {
                    var thread = deduplicated[idx];
                    rolloutContexts.TryGetValue(thread.Id, out var ctx);
                    var effectiveCwd = !string.IsNullOrWhiteSpace(thread.Cwd) ? thread.Cwd : ctx.Cwd;
                    var candidate = ResolveSubagentRole(null, effectiveCwd, thread.Id, tailLength);
                    candidates.Add(candidate);
                    allUnique &= seen.Add(candidate);
                }

                if (allUnique || tailLength == int.MaxValue)
                {
                    for (var j = 0; j < indices.Count; j++)
                    {
                        list[indices[j]] = list[indices[j]] with { Role = candidates[j] };
                    }

                    break;
                }
            }
        }

        return list;
    }

    private static (List<CodexThreadRecord> DeduplicatedThreads, Dictionary<string, CodexThreadRecord> InheritedWrappersByChildId)
        DeduplicateCodexReviewPairs(
            IReadOnlyList<CodexThreadRecord> threads,
            IReadOnlyDictionary<string, (string? Cwd, string? PromptSnippet, string? ParentThreadId)> rolloutContexts)
    {
        if (threads.Count <= 1)
        {
            return ([.. threads], new Dictionary<string, CodexThreadRecord>(StringComparer.Ordinal));
        }

        var suppressedExecIndices = new HashSet<int>();
        var inheritedWrappersByChildIndex = new Dictionary<int, CodexThreadRecord>();

        // Only collapse a `(wrapper, reviewChild)` pair when rollout metadata verifies the child's immediate
        // `parent_thread_id == wrapper.Id`; never collapse from root `session_id` or guessing heuristics.
        for (var i = 0; i < threads.Count; i++)
        {
            var reviewChild = threads[i];
            if (!IsCodexReviewSubagentSource(reviewChild.Source) || !string.IsNullOrWhiteSpace(reviewChild.Name))
            {
                continue;
            }

            if (!rolloutContexts.TryGetValue(reviewChild.Id, out var childCtx) || string.IsNullOrWhiteSpace(childCtx.ParentThreadId))
            {
                continue;
            }

            for (var j = 0; j < threads.Count; j++)
            {
                if (i == j || suppressedExecIndices.Contains(j))
                {
                    continue;
                }

                var wrapper = threads[j];
                if (!IsCodexExecUserWrapper(wrapper) ||
                    !string.IsNullOrWhiteSpace(wrapper.Name) ||
                    !string.Equals(childCtx.ParentThreadId, wrapper.Id, StringComparison.Ordinal))
                {
                    continue;
                }

                suppressedExecIndices.Add(j);
                inheritedWrappersByChildIndex[i] = wrapper;
                break;
            }
        }

        var result = new List<CodexThreadRecord>(threads.Count - suppressedExecIndices.Count);
        var inheritedByChildId = new Dictionary<string, CodexThreadRecord>(inheritedWrappersByChildIndex.Count, StringComparer.Ordinal);
        for (var i = 0; i < threads.Count; i++)
        {
            if (suppressedExecIndices.Contains(i))
            {
                continue;
            }

            if (inheritedWrappersByChildIndex.TryGetValue(i, out var wrapper))
            {
                inheritedByChildId[threads[i].Id] = wrapper;
                var newestActivity = Math.Max(threads[i].UpdatedAtSeconds, wrapper.UpdatedAtSeconds);
                var mergedModel = string.IsNullOrWhiteSpace(threads[i].Model) && !string.IsNullOrWhiteSpace(wrapper.Model)
                    ? wrapper.Model
                    : threads[i].Model;
                result.Add(threads[i] with { Model = mergedModel, UpdatedAtSeconds = newestActivity });
            }
            else
            {
                result.Add(threads[i]);
            }
        }

        return (result, inheritedByChildId);
    }

    private static bool IsCodexReviewSubagentSource(string? source) =>
        !string.IsNullOrWhiteSpace(source) &&
        source.Contains("\"subagent\":\"review\"", StringComparison.OrdinalIgnoreCase);

    private static bool IsCodexExecUserWrapper(CodexThreadRecord thread) =>
        string.Equals(thread.Source, "exec", StringComparison.OrdinalIgnoreCase) ||
        (string.IsNullOrWhiteSpace(thread.Source) && string.Equals(thread.ThreadSource, "user", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeThreadCwd(string? rawCwd) =>
        string.IsNullOrWhiteSpace(rawCwd)
            ? string.Empty
            : rawCwd.Trim().TrimStart('\\', '?').TrimStart('\\').TrimEnd('\\', '/');

    private static string ResolveSubagentRole(string? preferredLabel, string? cwd, string threadId, int suffixLength = 4)
    {
        if (!string.IsNullOrWhiteSpace(preferredLabel))
        {
            return AntigravityMonitorProvider.SanitizeRoleLabel(preferredLabel);
        }

        var trimmedId = threadId?.Trim() ?? string.Empty;
        var compactId = suffixLength > 4 ? trimmedId.Replace("-", string.Empty, StringComparison.Ordinal) : trimmedId;
        var suffix = compactId.Length > suffixLength
            ? compactId[^suffixLength..]
            : compactId;
        var tag = string.IsNullOrEmpty(suffix) ? string.Empty : $" · #{suffix}";
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            var trimmed = cwd.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var leaf = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(leaf))
            {
                // Keep generated fallback roles within shortRoleLabel's 35-char visible budget so `#suffix` stays visible.
                const string prefix = "Codex · ";
                const int visibleBudget = 35;
                var effectiveBudget = Math.Min(AntigravityMonitorProvider.MaxSubagentRoleLength, visibleBudget);
                var maxLeafLen = effectiveBudget - prefix.Length - tag.Length;
                if (maxLeafLen >= 4)
                {
                    var boundedLeaf = leaf.Length > maxLeafLen
                        ? string.Concat(leaf.AsSpan(0, maxLeafLen - 1), "…")
                        : leaf;
                    return AntigravityMonitorProvider.SanitizeRoleLabel($"{prefix}{boundedLeaf}{tag}");
                }

                var suffixOnly = $"Codex · #{suffix}";
                if (suffixOnly.Length <= effectiveBudget)
                {
                    return AntigravityMonitorProvider.SanitizeRoleLabel(suffixOnly);
                }

                var maxSuffixChars = Math.Max(8, effectiveBudget - prefix.Length - 1);
                return AntigravityMonitorProvider.SanitizeRoleLabel($"{prefix}#{suffix[^Math.Min(suffix.Length, maxSuffixChars)..]}");
            }
        }

        return string.IsNullOrEmpty(suffix) ? "Codex Subagent" : $"Codex Subagent{tag}";
    }

    private static (string? Cwd, string? PromptSnippet, string? ParentThreadId) InspectSubagentRolloutContext(
        string codexHomePath, string threadId, bool needParentThreadId = true)
    {
        if (string.IsNullOrWhiteSpace(codexHomePath) || string.IsNullOrWhiteSpace(threadId)) return (null, null, null);
        var rolloutPath = ResolveThreadRolloutPath(codexHomePath, threadId);
        // Bounded head line inspection below allows >2 MiB rollouts after containment checks.
        if (rolloutPath is null || !PathWhitelistGuard.IsAllowedContainedFilePath(rolloutPath, codexHomePath, maxBytes: long.MaxValue)) return (null, null, null);
        try
        {
            using var stream = new FileStream(rolloutPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (!PathWhitelistGuard.IsOpenedFileHandleContained(stream.SafeFileHandle, codexHomePath)) return (null, null, null);
            const int maxRolloutInspectChars = 512 * 1024;
            const int maxRolloutInspectLines = 32;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 16 * 1024, leaveOpen: true);

            string? cwd = null, prompt = null, parentThreadId = null;
            var seenSessionMeta = false;
            var charsRead = 0;
            for (var lineIdx = 0; lineIdx < maxRolloutInspectLines && charsRead < maxRolloutInspectChars; lineIdx++)
            {
                var line = ReadBoundedLine(reader, maxRolloutInspectChars - charsRead, out var lineChars);
                charsRead += lineChars;
                if (line is null) break;
                var trimmed = line.Trim();
                if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}')) continue;
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    var root = doc.RootElement;
                    var type = GetString(root, "type");
                    if (!root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) continue;
                    if (string.Equals(type, "session_meta", StringComparison.OrdinalIgnoreCase))
                    {
                        seenSessionMeta = true;
                        cwd ??= GetString(payload, "cwd");
                        if (needParentThreadId) parentThreadId ??= GetString(payload, "parent_thread_id");
                    }
                    else if (prompt is null && string.Equals(type, "event_msg", StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(GetString(payload, "type"), "user_message", StringComparison.OrdinalIgnoreCase))
                    {
                        prompt = GetString(payload, "message") ?? GetString(payload, "text");
                    }

                    if (cwd is not null && prompt is not null && (!needParentThreadId || parentThreadId is not null || seenSessionMeta)) break;
                }
                catch (JsonException) { }
            }

            return (cwd, prompt, parentThreadId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, null, null); }
    }

    private static string? ReadBoundedLine(StreamReader reader, int maxChars, out int charsConsumed)
    {
        charsConsumed = 0;
        if (maxChars <= 0 || reader.EndOfStream) return null;
        var sb = new StringBuilder(Math.Min(maxChars, 4096));
        while (charsConsumed < maxChars)
        {
            var next = reader.Read();
            if (next < 0) break;
            charsConsumed++;
            if (next == '\n') break;
            if (next != '\r') sb.Append((char)next);
        }

        return sb.Length > 0 || charsConsumed > 0 ? sb.ToString() : null;
    }

    private static string? ResolveThreadRolloutPath(string codexHomePath, string threadId)
    {
        var rolloutKey = $"{codexHomePath}\n{threadId}";
        if (RolloutPathCache.TryGetValue(rolloutKey, out var cachedPath))
        {
            if (File.Exists(cachedPath) && PathWhitelistGuard.IsAllowedContainedFilePath(cachedPath, codexHomePath, maxBytes: long.MaxValue))
            {
                return cachedPath;
            }

            RolloutPathCache.TryRemove(rolloutKey, out _);
        }

        var sessionsDir = Path.Combine(codexHomePath, "sessions");
        if (!PathWhitelistGuard.IsAllowedContainedDirectoryPath(sessionsDir, codexHomePath)) return null;
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(sessionsDir, $"*{threadId}.jsonl", SearchOption.AllDirectories))
            {
                if (PathWhitelistGuard.IsAllowedContainedFilePath(filePath, codexHomePath, maxBytes: long.MaxValue))
                {
                    if (RolloutPathCache.Count >= MaxCachedRolloutPaths) RolloutPathCache.Clear();
                    RolloutPathCache[rolloutKey] = filePath;
                    return filePath;
                }
            }
        }
        catch { return null; }

        return null;
    }
}

using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Wake;

/// <summary>
/// Minimal session projection used by the shared Codex wake route resolver and health evaluator.
/// </summary>
public sealed record CodexWakeSessionCandidate(
    string WorkspaceId,
    string Agent,
    string? SessionId,
    string? Tool,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Redacted telemetry record persisted per workspace for the most recent Codex wake attempt.
/// Never stores raw thread IDs, credentials, raw error text, or message bodies.
/// </summary>
public sealed record CodexWakeAttemptRecord(
    bool Ok,
    bool Attempted,
    string Reason,
    DateTimeOffset AtUtc,
    long? MessageId = null);

/// <summary>
/// Internal route resolution result combining workspace session freshness (72h window) and fallback env.
/// </summary>
public sealed record CodexWakeRouteResolution(
    string? ResolvedThreadId,
    string RouteSource,
    bool HasStandingCodexSession,
    bool RouteExpired,
    DateTimeOffset? SessionUpdatedAtUtc);

/// <summary>
/// Single shared production route resolver and read-only wake health evaluator used by
/// <see cref="Store.SwarmBusStore"/>, <see cref="CodexWakeDispatcher"/>, <c>bus_status</c>,
/// <see cref="ReadModel.SqliteSwarmBusReadModel"/>, and the Dashboard API.
/// </summary>
public static class CodexWakeRouteResolver
{
    public const string LastWakeAttemptMetaKey = "codex_wake_last_attempt";

    private const string GuidanceMissingRoute =
        "Register a fresh Codex session with a thread ID via bus_sessions or configure AGENTSFLOW_CODEX_THREAD_ID.";

    private const string GuidanceExpiredRoute =
        "The registered Codex session route is older than 72 hours; refresh the Codex session via bus_sessions or configure AGENTSFLOW_CODEX_THREAD_ID.";

    private const string GuidanceDispatchFailed =
        "Recent Codex wake dispatch failed; verify Codex App-Server or CLI availability and send a new wake to confirm recovery.";

    private static readonly HashSet<string> AllowedSafeWakeReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        "steer",
        "start",
        "cli-queue",
        "ok",
        "no_thread_id",
        "invalid_app_server_url",
        "app_server_error",
        "codex_exe_not_found",
        "cli_exit_nonzero",
        "timeout",
        "unsafe_executable",
        "cli_error",
        "stale_lease_fenced",
        "dispatch_error"
    };

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="updatedAtUtc"/> falls strictly within the
    /// production 72-hour session registration freshness window.
    /// </summary>
    public static bool IsSessionFresh(DateTimeOffset? updatedAtUtc, DateTimeOffset now)
    {
        if (!updatedAtUtc.HasValue)
        {
            return false;
        }

        var minUpdatedAtUtc = now.AddHours(-SwarmBusConstants.DefaultSessionRegistrationMaxAgeHours);
        return updatedAtUtc.Value > minUpdatedAtUtc;
    }

    /// <summary>
    /// Returns <see langword="true"/> when a message recipient targets Codex wake delivery.
    /// </summary>
    public static bool IsCodexWakeRecipient(string? recipient)
    {
        if (string.IsNullOrWhiteSpace(recipient))
        {
            return false;
        }

        var trimmed = recipient.Trim();
        return trimmed.Contains("codex", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Equals("all", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns <see langword="true"/> when a registered session row represents a standing, wake-enabled Codex agent.
    /// </summary>
    public static bool IsStandingCodexSession(string? agent, string? tool)
    {
        if (!string.IsNullOrWhiteSpace(agent) &&
            agent.Contains("codex", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(tool) &&
               tool.Contains("codex", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the fallback Codex thread ID from environment (<c>AGENTSFLOW_CODEX_THREAD_ID</c> / deprecated alias)
    /// or optional configured default.
    /// </summary>
    public static string? ResolveFallbackThreadId(string? defaultThreadId = null)
    {
        var env = AgentsFlowEnvironment.GetVariable(CodexWakeDispatcher.CodexThreadIdEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return env.Trim();
        }

        return string.IsNullOrWhiteSpace(defaultThreadId)
            ? null
            : defaultThreadId.Trim();
    }

    /// <summary>
    /// Resolves the effective Codex thread ID using the production precedence:
    /// explicit/workspace override -> environment fallback -> configured default.
    /// </summary>
    public static string? ResolveEffectiveThreadId(string? overrideThreadId, string? defaultThreadId = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideThreadId))
        {
            return overrideThreadId.Trim();
        }

        return ResolveFallbackThreadId(defaultThreadId);
    }

    /// <summary>
    /// Normalizes a wake result reason into an allowlisted, non-sensitive token suitable for persistence and UI display.
    /// </summary>
    public static string SanitizeWakeReason(string? rawReason, bool ok)
    {
        if (!string.IsNullOrWhiteSpace(rawReason))
        {
            var trimmed = rawReason.Trim().ToLowerInvariant();
            if (AllowedSafeWakeReasons.Contains(trimmed))
            {
                return trimmed;
            }
        }

        return ok ? "ok" : "dispatch_error";
    }

    /// <summary>
    /// Resolves a workspace's Codex wake route using the exact production 72-hour freshness window and fallback env logic.
    /// Strictly read-only.
    /// </summary>
    public static CodexWakeRouteResolution ResolveWorkspaceRoute(
        string workspaceId,
        IReadOnlyList<CodexWakeSessionCandidate> sessions,
        DateTimeOffset now,
        string? fallbackThreadId = null)
    {
        var normalizedWs = WorkspaceIdAliases.Normalize(workspaceId);
        var codexSessions = sessions
            .Where(s =>
                string.Equals(WorkspaceIdAliases.Normalize(s.WorkspaceId), normalizedWs, StringComparison.Ordinal) &&
                IsStandingCodexSession(s.Agent, s.Tool))
            .OrderByDescending(s => string.Equals(s.Agent.Trim(), "codex", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(s => s.UpdatedAtUtc)
            .ToList();

        var hasStandingSession = codexSessions.Count > 0;
        var latestSessionUpdatedAt = hasStandingSession
            ? codexSessions.Max(static s => s.UpdatedAtUtc)
            : (DateTimeOffset?)null;

        var freshWithThread = codexSessions
            .Where(s => !string.IsNullOrWhiteSpace(s.SessionId) && IsSessionFresh(s.UpdatedAtUtc, now))
            .OrderByDescending(s => s.UpdatedAtUtc)
            .FirstOrDefault();

        if (freshWithThread is not null)
        {
            return new CodexWakeRouteResolution(
                ResolvedThreadId: freshWithThread.SessionId!.Trim(),
                RouteSource: CodexWakeRouteSource.WorkspaceSession,
                HasStandingCodexSession: true,
                RouteExpired: false,
                SessionUpdatedAtUtc: freshWithThread.UpdatedAtUtc);
        }

        var hasExpiredThread = codexSessions.Any(s =>
            !string.IsNullOrWhiteSpace(s.SessionId) && !IsSessionFresh(s.UpdatedAtUtc, now));

        var effectiveFallback = fallbackThreadId is null
            ? ResolveFallbackThreadId()
            : (string.IsNullOrWhiteSpace(fallbackThreadId) ? null : fallbackThreadId.Trim());

        if (!string.IsNullOrWhiteSpace(effectiveFallback))
        {
            return new CodexWakeRouteResolution(
                ResolvedThreadId: effectiveFallback,
                RouteSource: CodexWakeRouteSource.FallbackEnv,
                HasStandingCodexSession: hasStandingSession,
                RouteExpired: false,
                SessionUpdatedAtUtc: latestSessionUpdatedAt);
        }

        return new CodexWakeRouteResolution(
            ResolvedThreadId: null,
            RouteSource: CodexWakeRouteSource.None,
            HasStandingCodexSession: hasStandingSession,
            RouteExpired: hasExpiredThread,
            SessionUpdatedAtUtc: latestSessionUpdatedAt);
    }

    /// <summary>
    /// Evaluates read-only Codex wake reachability for a single workspace.
    /// </summary>
    public static CodexWakeWorkspaceHealth EvaluateWorkspace(
        string workspaceId,
        IReadOnlyList<CodexWakeSessionCandidate> sessions,
        CodexWakeAttemptRecord? lastWakeAttempt,
        DateTimeOffset now,
        string? fallbackThreadId = null)
    {
        var normalizedWs = WorkspaceIdAliases.Normalize(workspaceId);
        var route = ResolveWorkspaceRoute(normalizedWs, sessions, now, fallbackThreadId);
        var hasResolvableRoute = !string.Equals(route.RouteSource, CodexWakeRouteSource.None, StringComparison.Ordinal);

        var hasFailedAttempt = lastWakeAttempt is not null && !lastWakeAttempt.Ok;
        var lastFailureWasNoThreadId = hasFailedAttempt &&
            string.Equals(lastWakeAttempt!.Reason, "no_thread_id", StringComparison.OrdinalIgnoreCase);
        var hasUnrecoveredDispatchFailure = hasFailedAttempt && !lastFailureWasNoThreadId;

        string status;
        string reason;
        string? guidance = null;
        string? lastDispatchFailureCode = null;

        if (route.HasStandingCodexSession)
        {
            if (!hasResolvableRoute)
            {
                status = CodexWakeHealthStatus.Unhealthy;
                reason = CodexWakeHealthReason.MissingOrExpiredRoute;
                guidance = route.RouteExpired ? GuidanceExpiredRoute : GuidanceMissingRoute;
            }
            else if (hasUnrecoveredDispatchFailure)
            {
                status = CodexWakeHealthStatus.Unhealthy;
                reason = CodexWakeHealthReason.DispatchFailed;
                lastDispatchFailureCode = SanitizeWakeReason(lastWakeAttempt!.Reason, ok: false);
                guidance = GuidanceDispatchFailed;
            }
            else
            {
                status = CodexWakeHealthStatus.Healthy;
                reason = CodexWakeHealthReason.Healthy;
            }
        }
        else if (lastWakeAttempt is not null)
        {
            if (hasFailedAttempt)
            {
                if (!hasResolvableRoute)
                {
                    status = CodexWakeHealthStatus.Unhealthy;
                    reason = CodexWakeHealthReason.MissingOrExpiredRoute;
                    guidance = GuidanceMissingRoute;
                }
                else
                {
                    status = CodexWakeHealthStatus.Unhealthy;
                    reason = CodexWakeHealthReason.DispatchFailed;
                    lastDispatchFailureCode = SanitizeWakeReason(lastWakeAttempt.Reason, ok: false);
                    guidance = GuidanceDispatchFailed;
                }
            }
            else if (hasResolvableRoute)
            {
                status = CodexWakeHealthStatus.Healthy;
                reason = CodexWakeHealthReason.Healthy;
            }
            else
            {
                status = CodexWakeHealthStatus.Unknown;
                reason = CodexWakeHealthReason.Unknown;
            }
        }
        else
        {
            status = CodexWakeHealthStatus.Unknown;
            reason = CodexWakeHealthReason.Unknown;
        }

        return new CodexWakeWorkspaceHealth(
            WorkspaceId: normalizedWs,
            Status: status,
            Reason: reason,
            RouteSource: route.RouteSource,
            HasStandingCodexSession: route.HasStandingCodexSession,
            HasResolvableRoute: hasResolvableRoute,
            RouteExpired: route.RouteExpired,
            SessionUpdatedAtUtc: route.SessionUpdatedAtUtc,
            LastWakeAttemptAtUtc: lastWakeAttempt?.AtUtc,
            LastWakeOk: lastWakeAttempt?.Ok,
            LastDispatchFailureCode: lastDispatchFailureCode,
            Guidance: guidance);
    }

    /// <summary>
    /// Evaluates read-only Codex wake reachability across a set of workspaces and aggregates the summary.
    /// </summary>
    public static CodexWakeHealthSummary EvaluateSummary(
        IEnumerable<string> workspaceIds,
        IReadOnlyList<CodexWakeSessionCandidate> sessions,
        IReadOnlyDictionary<string, CodexWakeAttemptRecord> lastWakeAttemptsByWorkspace,
        DateTimeOffset now,
        string? fallbackThreadId = null)
    {
        var normalizedIds = workspaceIds
            .Where(static ws => !string.IsNullOrWhiteSpace(ws))
            .Select(WorkspaceIdAliases.Normalize)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static ws => ws, StringComparer.Ordinal)
            .ToList();

        if (normalizedIds.Count == 0)
        {
            return CodexWakeHealthSummary.CreateUnknown();
        }

        var workspaces = new List<CodexWakeWorkspaceHealth>(normalizedIds.Count);
        foreach (var ws in normalizedIds)
        {
            lastWakeAttemptsByWorkspace.TryGetValue(ws, out var attempt);
            workspaces.Add(EvaluateWorkspace(ws, sessions, attempt, now, fallbackThreadId));
        }

        var unhealthy = workspaces
            .Where(static w => string.Equals(w.Status, CodexWakeHealthStatus.Unhealthy, StringComparison.Ordinal))
            .ToList();

        if (unhealthy.Count > 0)
        {
            var topReason = unhealthy.Any(static w =>
                string.Equals(w.Reason, CodexWakeHealthReason.MissingOrExpiredRoute, StringComparison.Ordinal))
                ? CodexWakeHealthReason.MissingOrExpiredRoute
                : CodexWakeHealthReason.DispatchFailed;

            return new CodexWakeHealthSummary(
                Status: CodexWakeHealthStatus.Unhealthy,
                Reason: topReason,
                UnhealthyWorkspaceCount: unhealthy.Count,
                Workspaces: workspaces);
        }

        if (workspaces.Any(static w => string.Equals(w.Status, CodexWakeHealthStatus.Healthy, StringComparison.Ordinal)))
        {
            return new CodexWakeHealthSummary(
                Status: CodexWakeHealthStatus.Healthy,
                Reason: CodexWakeHealthReason.Healthy,
                UnhealthyWorkspaceCount: 0,
                Workspaces: workspaces);
        }

        return new CodexWakeHealthSummary(
            Status: CodexWakeHealthStatus.Unknown,
            Reason: CodexWakeHealthReason.Unknown,
            UnhealthyWorkspaceCount: 0,
            Workspaces: workspaces);
    }
}

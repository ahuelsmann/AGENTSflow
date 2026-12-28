namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Canonical status values for workspace-scoped Codex wake reachability.
/// </summary>
public static class CodexWakeHealthStatus
{
    public const string Healthy = "healthy";
    public const string Unhealthy = "unhealthy";
    public const string Unknown = "unknown";
}

/// <summary>
/// Canonical reason codes shared between <c>bus_status</c> and the Dashboard snapshot/UI.
/// </summary>
public static class CodexWakeHealthReason
{
    public const string Healthy = "healthy";
    public const string MissingOrExpiredRoute = "missing_or_expired_route";
    public const string DispatchFailed = "dispatch_failed";
    public const string Unknown = "unknown";
}

/// <summary>
/// Safe route source classification for Codex wake reachability (never contains raw thread IDs).
/// </summary>
public static class CodexWakeRouteSource
{
    public const string WorkspaceSession = "workspace_session";
    public const string FallbackEnv = "fallback_env";
    public const string None = "none";
}

/// <summary>
/// Workspace-scoped read-only Codex wake reachability status.
/// Strictly redacted: never exposes raw thread IDs, credentials, or message bodies.
/// </summary>
public sealed record CodexWakeWorkspaceHealth(
    string WorkspaceId,
    string Status,
    string Reason,
    string RouteSource,
    bool HasStandingCodexSession,
    bool HasResolvableRoute,
    bool RouteExpired,
    DateTimeOffset? SessionUpdatedAtUtc = null,
    DateTimeOffset? LastWakeAttemptAtUtc = null,
    bool? LastWakeOk = null,
    string? LastDispatchFailureCode = null,
    string? Guidance = null);

/// <summary>
/// Aggregated Codex wake reachability summary shared by <c>bus_status</c> and Dashboard snapshots.
/// </summary>
public sealed record CodexWakeHealthSummary(
    string Status,
    string Reason,
    int UnhealthyWorkspaceCount,
    IReadOnlyList<CodexWakeWorkspaceHealth> Workspaces)
{
    public static CodexWakeHealthSummary CreateUnknown() =>
        new(
            Status: CodexWakeHealthStatus.Unknown,
            Reason: CodexWakeHealthReason.Unknown,
            UnhealthyWorkspaceCount: 0,
            Workspaces: []);
}

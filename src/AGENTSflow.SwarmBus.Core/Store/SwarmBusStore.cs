using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

/// <summary>
/// Configuration options for <see cref="SwarmBusStore"/>.
/// </summary>
public sealed class SwarmBusStoreOptions
{
    /// <summary>
    /// Optional time provider for deterministic testing of TTL expirations and wake leases.
    /// </summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Optional wake dispatcher invoked outside the SQLite write transaction when a wake target matches.
    /// Implementations should honor the supplied <see cref="CancellationToken"/> and be idempotent under retry/timeout;
    /// if an implementation ignores cancellation, <see cref="SwarmBusStore"/> stops awaiting after
    /// <see cref="WakeDispatchTimeout"/> and marks the wake attempt failed.
    /// When omitted, wake attempts remain in <c>pending</c> state for the 120s lease window until resolved.
    /// </summary>
    public Func<SwarmWakeContext, CancellationToken, Task<SwarmWakeResult>>? WakeDispatcher { get; init; }

    /// <summary>
    /// Maximum retry attempts when SQLite returns <c>SQLITE_BUSY</c> (5) or <c>SQLITE_LOCKED</c> (6), clamped to <c>1..10</c>.
    /// </summary>
    public int MaxBusyRetries { get; init; } = 5;

    /// <summary>
    /// Timeout applied to each wake dispatch attempt. Defaults to 15 seconds.
    /// </summary>
    public TimeSpan WakeDispatchTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Optional UTF-8 payload byte budget for retained acknowledged <c>messages</c>.
    /// Overrides <c>AGENTSFLOW_SWARMBUS__MESSAGES_MAX_BYTES</c> (defaults to 32 MB).
    /// </summary>
    public long? MessagesMaxBytes { get; init; }

    /// <summary>
    /// Optional UTF-8 payload byte budget for retained terminal <c>flowdeck_turns</c> and <c>flowdeck_events</c>.
    /// Overrides <c>AGENTSFLOW_SWARMBUS__FLOWDECK_MAX_BYTES</c> (defaults to 64 MB).
    /// </summary>
    public long? FlowDeckHistoryMaxBytes { get; init; }

    /// <summary>
    /// When true (default), runs <c>PRAGMA incremental_vacuum</c> after retention pruning deletes rows.
    /// </summary>
    public bool EnableIncrementalVacuum { get; init; } = true;
}

/// <summary>
/// WAL-mode SQLite persistence store for MOBAi Swarm Bus messages, hierarchical path locks,
/// review claims, work queue items, and workspace metadata.
/// </summary>
public sealed partial class SwarmBusStore
{
    private const int SqliteBusyErrorCode = 5;
    private const int SqliteLockedErrorCode = 6;
    private const string IsoFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    private const string V2DbEnvVar = "AGENTSFLOW_SWARM_BUS_V2_DB";
    private const string LegacyDbEnvVar = "AGENTSFLOW_SWARM_BUS_DB";
    private const int MaxCanonicalLinkHops = 16;

    private const string AllWildcard = "*";
    private const string AllRecipient = "all";
    private const string NormalPriority = "normal";
    private const string CodeWipMetaKey = "code_wip";
    private const string ColWorkspaceId = "workspace_id";
    private const string ColStatus = "status";

    private const string StatusUnread = "unread";
    private const string StatusAcked = "acked";
    private const string StatusClaimed = "claimed";
    private const string StatusCompleted = "completed";
    private const string StatusReleased = "released";
    private const string StatusQueued = "queued";
    private const string StatusDone = "done";
    private const string StatusRemoved = "removed";

    private const string WakeStatePending = "pending";
    private const string WakeStateOk = "ok";
    private const string WakeStateFailed = "failed";

    private const string ActionClaim = "claim";
    private const string ActionComplete = "complete";
    private const string ActionRelease = "release";
    private const string ActionList = "list";
    private const string ActionUpsert = "upsert";

    private const string TableMessages = "messages";
    private const string TableLocks = "locks";
    private const string TableReviewClaims = "review_claims";
    private const string TableWorkQueue = "work_queue";
    private const string TableMeta = "meta";
    private const string TableAgentSessions = "agent_sessions";
    private const string TableProjectState = "project_state";
    private const string TableProjectIdeas = "project_ideas";
    private const string TableFlowDeckThreads = "flowdeck_threads";
    private const string TableFlowDeckTurns = "flowdeck_turns";
    private const string TableFlowDeckEvents = "flowdeck_events";
    private const string TableFlowDeckApprovals = "flowdeck_approvals";
    private const string TableFlowDeckCommands = "flowdeck_commands";
    private const string TableSchemaMigrations = "schema_migrations";

    private const string ParamWorkspaceId = "@workspaceId";
    private const string ParamWorkspaceIdAlias1 = "@workspaceIdAlias1";
    private const string ParamWorkspaceIdAlias2 = "@workspaceIdAlias2";
    private const string ParamAllWorkspaces = "@allWorkspaces";
    private const string ParamAllRecipients = "@allRecipients";
    private const string ParamUnreadOnly = "@unreadOnly";
    private const string ParamAgent = "@agent";
    private const string ParamPrNumber = "@prNumber";
    private const string ParamIssueNumber = "@issueNumber";
    private const string ParamClaimedAt = "@claimedAt";
    private const string ParamAckedAt = "@ackedAt";
    private const string ParamExpiresAt = "@expiresAt";
    private const string ParamUpdatedAt = "@updatedAt";
    private const string ParamCompletedAt = "@completedAt";
    private const string ParamHeadSha = "@headSha";
    private const string ParamRole = "@role";
    private const string ParamStatus = "@status";
    private const string ParamId = "@id";
    private const string ParamLimit = "@limit";
    private const string ParamKey = "@key";
    private const string ParamValue = "@value";
    private const string ParamSender = "@sender";
    private const string ParamRecipient = "@recipient";
    private const string ParamTopic = "@topic";
    private const string ParamBody = "@body";
    private const string ParamPriority = "@priority";
    private const string ParamReplyToId = "@replyToId";
    private const string ParamAckedBy = "@ackedBy";
    private const string ParamState = "@state";
    private const string ParamWakeOk = "@wakeOk";
    private const string ParamWakeState = "@wakeState";
    private const string ParamWakeExpires = "@wakeExpires";
    private const string ParamTitle = "@title";
    private const string ParamRiskClass = "@riskClass";
    private const string ParamClaimedBy = "@claimedBy";
    private const string ParamLeaseExpires = "@leaseExpires";
    private const string ParamCreatedAt = "@createdAt";
    private const string ParamPathPattern = "@pathPattern";

    private const string DeleteLockByIdSql = "DELETE FROM locks WHERE id = @id";

    private readonly string _dbPath;
    private readonly TimeProvider _timeProvider;
    private readonly Func<SwarmWakeContext, CancellationToken, Task<SwarmWakeResult>>? _wakeDispatcher;
    private readonly int _maxBusyRetries;
    private readonly TimeSpan _wakeDispatchTimeout;
    private readonly long _messagesMaxBytes;
    private readonly long _flowDeckHistoryMaxBytes;
    private readonly bool _enableIncrementalVacuum;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private volatile bool _initialized;

    [GeneratedRegex("^[0-9a-fA-F]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadShaRegex();

    public SwarmBusStore(string? dbPath = null, SwarmBusStoreOptions? options = null)
    {
        var resolvedPath = string.IsNullOrWhiteSpace(dbPath) ? ResolveDefaultDbPath() : NormalizePathForComparison(dbPath);
        ThrowIfProtectedLegacyPath(resolvedPath);

        _dbPath = resolvedPath;
        var resolved = options ?? new SwarmBusStoreOptions();
        _timeProvider = resolved.TimeProvider;
        _wakeDispatcher = resolved.WakeDispatcher;
        _maxBusyRetries = Math.Clamp(resolved.MaxBusyRetries, 1, 10);
        _wakeDispatchTimeout = resolved.WakeDispatchTimeout < TimeSpan.FromMilliseconds(50)
            ? TimeSpan.FromMilliseconds(50)
            : resolved.WakeDispatchTimeout;
        _messagesMaxBytes = ResolveByteBudget(
            resolved.MessagesMaxBytes,
            SwarmBusConstants.MessagesMaxBytesEnvVar,
            SwarmBusConstants.DefaultMessagesMaxBytes,
            nameof(options));
        _flowDeckHistoryMaxBytes = ResolveByteBudget(
            resolved.FlowDeckHistoryMaxBytes,
            SwarmBusConstants.FlowDeckMaxBytesEnvVar,
            SwarmBusConstants.DefaultFlowDeckHistoryMaxBytes,
            nameof(options));
        _enableIncrementalVacuum = resolved.EnableIncrementalVacuum;
    }

    public string DatabasePath => _dbPath;

    public long MessagesMaxBytes => _messagesMaxBytes;

    public long FlowDeckHistoryMaxBytes => _flowDeckHistoryMaxBytes;

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1721:Property names should not match get methods",
        Justification = "Both SchemaVersion property and GetSchemaVersion() method are exposed for SwarmBusStore diagnostics (#77).")]
    public int SchemaVersion => GetSchemaVersion();

    /// <summary>
    /// Resolves the default v2 Swarm Bus database path (<c>AGENTSFLOW_SWARM_BUS_V2_DB</c>, deprecated
    /// <c>MOBADEV_SWARM_BUS_V2_DB</c>, or <c>%LOCALAPPDATA%\AGENTSflow\swarm-bus-v2.db</c> with fallback to an existing
    /// <c>%LOCALAPPDATA%\MOBAdev\swarm-bus-v2.db</c>), keeping the live Node MCP <c>swarm-bus.db</c> and
    /// <c>AGENTSFLOW_SWARM_BUS_DB</c> untouched.
    /// </summary>
    public static string ResolveDefaultDbPath()
    {
        var overridePath = AgentsFlowEnvironment.GetVariable(V2DbEnvVar);
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return NormalizePathForComparison(overridePath);
        }

        return AgentsFlowEnvironment.ResolveAppDataFilePath(ResolveLocalAppDataDir(), SwarmBusConstants.DefaultDbFileName);
    }

    /// <summary>
    /// Resolves the legacy single-repo Swarm Bus database path (<c>%LOCALAPPDATA%\AGENTSflow\swarm-bus.db</c>,
    /// or an existing <c>%LOCALAPPDATA%\MOBAdev\swarm-bus.db</c>).
    /// </summary>
    public static string ResolveLegacyDefaultDbPath() =>
        AgentsFlowEnvironment.ResolveAppDataFilePath(ResolveLocalAppDataDir(), SwarmBusConstants.LegacyDbFileName);

    private static (bool AllWorkspaces, string NormalizedWorkspace) ResolveWorkspaceFilter(string? workspaceId)
    {
        var allWorkspaces = string.Equals(workspaceId?.Trim(), AllWildcard, StringComparison.Ordinal);
        var normalized = allWorkspaces ? AllWildcard : PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return (allWorkspaces, normalized);
    }

    private static (int PrNumber, string HeadSha, string Role) ValidateReviewClaimTarget(ReviewClaimRequest request)
    {
        if (!request.PrNumber.HasValue || request.PrNumber.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_review_claim requires positive integer \"pr_number\".");
        }

        var headSha = NormalizeHeadSha(request.HeadSha, required: true, nameof(request))!;
        var rawRole = (request.Role ?? string.Empty).Trim().ToLowerInvariant();
        if (!SwarmBusConstants.ValidReviewRoles.Contains(rawRole))
        {
            throw new ArgumentException(
                $"bus_review_claim requires \"role\" to be one of: {string.Join(", ", SwarmBusConstants.ValidReviewRoles)}.",
                nameof(request));
        }

        var role = SwarmRoleCatalog.NormalizeReviewClaimRole(rawRole);
        return (request.PrNumber.Value, headSha, role);
    }

    private static string? NormalizeOptionalReviewRole(string? rawRole, string paramName)
    {
        if (string.IsNullOrWhiteSpace(rawRole))
        {
            return null;
        }

        var trimmedRole = rawRole.Trim().ToLowerInvariant();
        if (!SwarmBusConstants.ValidReviewRoles.Contains(trimmedRole))
        {
            throw new ArgumentException(
                $"bus_review_claim list \"role\" must be one of: {string.Join(", ", SwarmBusConstants.ValidReviewRoles)}.",
                paramName);
        }

        return SwarmRoleCatalog.NormalizeReviewClaimRole(trimmedRole);
    }

    private static string? NormalizeHeadSha(string? rawSha, bool required, string paramName)
    {
        var trimmed = (rawSha ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            if (required)
            {
                throw new ArgumentException("bus_review_claim requires a 40-character hexadecimal \"head_sha\".", paramName);
            }

            return null;
        }

        if (!HeadShaRegex().IsMatch(trimmed))
        {
            throw new ArgumentException("bus_review_claim \"head_sha\" must be a 40-character hexadecimal SHA.", paramName);
        }

        return trimmed.ToLowerInvariant();
    }

    private static string NormalizePriority(string? rawPriority)
    {
        var candidate = (rawPriority ?? NormalPriority).Trim().ToLowerInvariant();
        return SwarmBusConstants.ValidPriorities.Contains(candidate) ? candidate : NormalPriority;
    }

    /// <summary>
    /// Binds <c>@workspaceId</c> plus the alias parameters used by <c>workspace_id IN (...)</c> filters so that rows
    /// written under a legacy workspace alias (e.g. <c>mobadev</c>) stay visible to the canonical ID (<c>agentsflow</c>).
    /// Writes bind <c>@workspaceId</c> to the value as given (already canonical via <see cref="PathPatternMatcher.NormalizeWorkspaceId"/>).
    /// Unused alias slots repeat the value, so non-aliased workspaces keep exact-match semantics.
    /// </summary>
    private static void AddWorkspaceIdParameters(SqliteCommand command, string workspaceId)
    {
        command.Parameters.AddWithValue(ParamWorkspaceId, workspaceId);
        var aliases = WorkspaceIdAliases.GetAliasGroup(workspaceId)
            .Where(alias => !string.Equals(alias, workspaceId, StringComparison.Ordinal))
            .ToArray();
        command.Parameters.AddWithValue(ParamWorkspaceIdAlias1, aliases.Length > 0 ? aliases[0] : workspaceId);
        command.Parameters.AddWithValue(ParamWorkspaceIdAlias2, aliases.Length > 1 ? aliases[1] : workspaceId);
    }

    private static string RequireNonEmpty(string? value, string errorMessage, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(errorMessage, paramName);
        }

        return value.Trim();
    }

    private static string GetStringOrDefault(SqliteDataReader reader, int ordinal, string fallback) =>
        reader.IsDBNull(ordinal) ? fallback : reader.GetString(ordinal);

    private static string? GetNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static int? GetNullableInt32(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    private static long? GetNullableInt64(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);

    private static bool? GetNullableBool(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal) != 0;

    private static DateTimeOffset? GetNullableUtc(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : ParseUtcNullable(reader.GetString(ordinal));

    private static string FormatUtc(DateTimeOffset utc) =>
        utc.ToUniversalTime().ToString(IsoFormat, CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseUtcNullable(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static DateTimeOffset ParseUtcOrMin(string? raw) =>
        ParseUtcNullable(raw) ?? DateTimeOffset.MinValue;

    private static long ResolveByteBudget(long? optionValue, string envVarName, long defaultValue, string paramName)
    {
        if (optionValue.HasValue)
        {
            if (optionValue.Value < 0)
            {
                throw new ArgumentOutOfRangeException(paramName, "Retention byte budget cannot be negative.");
            }

            return optionValue.Value;
        }

        var rawEnv = AgentsFlowEnvironment.GetVariable(envVarName);
        if (!string.IsNullOrWhiteSpace(rawEnv) &&
            long.TryParse(rawEnv, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= 0)
        {
            return parsed;
        }

        return defaultValue;
    }
}

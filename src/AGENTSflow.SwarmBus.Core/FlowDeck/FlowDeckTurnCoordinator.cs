using System.Collections.Concurrent;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

public sealed class FlowDeckTurnCoordinatorOptions
{
    public int MaxGlobalConcurrentTurns { get; init; } = 3;

    public int MaxConcurrentTurnsPerFamily { get; init; } = 1;

    public TimeSpan EventFlushInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public int EventFlushByteThreshold { get; init; } = 4 * 1024;

    public Func<string, string, string, string?, CancellationToken, ValueTask>? OnTurnNotificationAsync { get; init; }
}

public sealed record FlowDeckTurnDispatchCommand(
    string CommandId,
    string TargetAgentId,
    string Mode,
    string PromptMarkdown,
    string WorkingDirectory,
    string? WorkspaceId = null,
    string? ThreadId = null,
    string? ThreadTitle = null,
    int? IssueNumber = null,
    string? Model = null,
    string? WorktreeSlug = null,
    string? RepositoryRootPath = null,
    bool RequireIsolatedWorktree = false,
    string Origin = "flowdeck-http");

public sealed record FlowDeckTurnDispatchResult(
    bool Ok,
    bool Deduplicated,
    FlowDeckThreadRecord Thread,
    FlowDeckTurnRecord HumanTurn,
    FlowDeckTurnRecord AgentTurn,
    long? BusMessageId,
    IReadOnlyList<FlowDeckTurnRecord>? BroadcastTurns = null);

public sealed record FlowDeckTurnCancelResult(
    bool Found,
    bool AlreadyTerminal,
    FlowDeckTurnRecord? Turn);

/// <summary>
/// Orchestrates sessionless FlowDeck turns across Claude, Codex, and Antigravity adapters while enforcing
/// <c>Code WIP &lt;= 3</c> global concurrency (<see cref="SemaphoreSlim"/>(3, 3)) + <c>1</c> per adapter family,
/// the 8-model allowlist, <c>~250ms</c> / <c>4 KiB</c> event flush coalescing, and <see cref="AggregateException"/>-safe
/// <c>finally</c> turn finalization in <see cref="SwarmBusStore"/>.
/// </summary>
public sealed partial class FlowDeckTurnCoordinator : IAsyncDisposable, IDisposable
{
    private sealed class InFlightTurnEntry(
        string turnId,
        string threadId,
        string workspaceId,
        CancellationTokenSource cts)
    {
        public string TurnId { get; } = turnId;
        public string ThreadId { get; } = threadId;
        public string WorkspaceId { get; } = workspaceId;
        public CancellationTokenSource Cts { get; } = cts;
        public TaskCompletionSource<FlowDeckTurnRecord?> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Func<SwarmBusStore> _storeFactory;
    private readonly Func<string, IAgentTurnAdapter?> _adapterResolver;
    private readonly FlowDeckTurnCoordinatorOptions _options;
    private readonly SemaphoreSlim _globalGate;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _familyGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, InFlightTurnEntry> _activeTurns = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _shutdownCts = new();
    private volatile bool _disposed;

    public FlowDeckTurnCoordinator(
        SwarmBusStore store,
        IReadOnlyDictionary<string, IAgentTurnAdapter> adaptersByTargetOrFamily,
        FlowDeckTurnCoordinatorOptions? options = null)
        : this(
            () => store,
            CreateDictionaryResolver(adaptersByTargetOrFamily),
            options)
    {
        ArgumentNullException.ThrowIfNull(store);
    }

    public FlowDeckTurnCoordinator(
        Func<SwarmBusStore> storeFactory,
        Func<string, IAgentTurnAdapter?> adapterResolver,
        FlowDeckTurnCoordinatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(storeFactory);
        ArgumentNullException.ThrowIfNull(adapterResolver);

        _storeFactory = storeFactory;
        _adapterResolver = adapterResolver;
        _options = options ?? new FlowDeckTurnCoordinatorOptions();

        var maxGlobal = Math.Clamp(_options.MaxGlobalConcurrentTurns, 1, 3);
        _globalGate = new SemaphoreSlim(maxGlobal, maxGlobal);
    }

    public int ActiveTurnCount => _activeTurns.Count;

    public int GlobalAvailableSlots => _globalGate.CurrentCount;

    public async Task<FlowDeckTurnDispatchResult> DispatchTurnAsync(
        FlowDeckTurnDispatchCommand command,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(command);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(command.CommandId) || command.CommandId.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("DispatchTurnAsync requires a non-empty commandId.", nameof(command));
        }

        if (string.IsNullOrWhiteSpace(command.PromptMarkdown) || command.PromptMarkdown.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("DispatchTurnAsync requires non-empty promptMarkdown.", nameof(command));
        }

        if (string.IsNullOrWhiteSpace(command.TargetAgentId) || command.TargetAgentId.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("DispatchTurnAsync requires non-empty targetAgentId.", nameof(command));
        }

        var cleanCommandId = command.CommandId.Trim();
        var cleanTargetAgent = command.TargetAgentId.Trim();
        var normalizedMode = FlowDeckModelAllowlist.NormalizeSlice5Mode(command.Mode);

        if (string.Equals(cleanTargetAgent, BroadcastTargetId, StringComparison.OrdinalIgnoreCase))
        {
            return await DispatchTriFamilyBroadcastAsync(command, cleanCommandId, normalizedMode, cancellationToken)
                .ConfigureAwait(false);
        }

        var modelSpec = FlowDeckModelAllowlist.ResolveOrDefault(command.Model, cleanTargetAgent);

        var adapter = _adapterResolver(cleanTargetAgent)
            ?? throw new ArgumentException($"No FlowDeck turn adapter registered for target agent '{cleanTargetAgent}'.", nameof(command));

        // Enforce CLI family-specific model guardrails up front before mutating SQLite.
        if (adapter is ClaudeStreamJsonTurnAdapter)
        {
            modelSpec = FlowDeckModelAllowlist.EnsureAllowedForClaudeCli(command.Model);
        }
        else if (adapter is CodexExecTurnAdapter)
        {
            modelSpec = FlowDeckModelAllowlist.EnsureAllowedForCodexCli(command.Model);
        }

        string safeWorkingDir;
        string? effectiveWorktreeSlug = command.WorktreeSlug;
        if (command.RequireIsolatedWorktree || !string.IsNullOrWhiteSpace(command.WorktreeSlug))
        {
            var (wtPath, wtSlug) = FlowDeckWorktreeBoundaryGuard.EnsureIsolatedWorktree(
                command.WorkingDirectory,
                command.RepositoryRootPath);
            safeWorkingDir = wtPath;
            effectiveWorktreeSlug = wtSlug;
        }
        else if (!string.IsNullOrWhiteSpace(command.WorkingDirectory) || adapter.Capabilities.Streaming)
        {
            safeWorkingDir = FlowDeckWorktreeBoundaryGuard.EnsureSafeWorkingDirectory(
                command.WorkingDirectory,
                command.RepositoryRootPath);
        }
        else
        {
            safeWorkingDir = string.Empty;
        }

        var store = _storeFactory();
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(command.WorkspaceId);
        var effectiveThreadId = string.IsNullOrWhiteSpace(command.ThreadId)
            ? $"fd-thr-{SwarmBusStore.ComputeSha256Hex(cleanCommandId)[..16]}"
            : command.ThreadId.Trim();
        var effectiveTitle = !string.IsNullOrWhiteSpace(command.ThreadTitle)
            ? command.ThreadTitle.Trim()
            : BuildDefaultThreadTitle(normalizedMode, cleanTargetAgent, command.IssueNumber, command.PromptMarkdown);

        var ensuredThread = await store.CreateOrEnsureFlowDeckThreadAsync(
            new FlowDeckThreadEnsureRequest(
                Title: effectiveTitle,
                WorkspaceId: string.IsNullOrWhiteSpace(command.WorkspaceId) ? null : normalizedWorkspace,
                ThreadId: effectiveThreadId,
                IssueNumber: command.IssueNumber),
            cancellationToken).ConfigureAwait(false);

        var payloadHash = SwarmBusStore.ComputeSha256Hex(
            $"{ensuredThread.Thread.Id}|{cleanTargetAgent}|{normalizedMode}|{command.PromptMarkdown.Trim()}");

        var humanTurnResult = await store.StartFlowDeckTurnAsync(
            new FlowDeckTurnStartRequest(
                ThreadId: ensuredThread.Thread.Id,
                AgentId: "flowdeck-human",
                Role: "human",
                WorkspaceId: ensuredThread.Thread.WorkspaceId,
                CommandId: $"{cleanCommandId}:human",
                Adapter: normalizedMode,
                Status: "completed",
                SummaryMd: command.PromptMarkdown.Trim(),
                Origin: command.Origin,
                PayloadHash: payloadHash),
            cancellationToken).ConfigureAwait(false);

        if (humanTurnResult.Deduplicated)
        {
            var dedupAgent = await store.StartFlowDeckTurnAsync(
                new FlowDeckTurnStartRequest(
                    ThreadId: ensuredThread.Thread.Id,
                    AgentId: cleanTargetAgent,
                    Role: "agent",
                    WorkspaceId: ensuredThread.Thread.WorkspaceId,
                    CommandId: cleanCommandId,
                    Family: adapter.Family,
                    Model: modelSpec.CanonicalId,
                    Adapter: normalizedMode,
                    Status: "queued",
                    Origin: command.Origin,
                    PayloadHash: payloadHash),
                cancellationToken).ConfigureAwait(false);

            var latestAgent = dedupAgent.Turn is not null
                ? await store.GetFlowDeckTurnAsync(dedupAgent.Turn.Id, cancellationToken).ConfigureAwait(false) ?? dedupAgent.Turn
                : throw new InvalidOperationException("Failed to load deduplicated FlowDeck agent turn.");

            return new FlowDeckTurnDispatchResult(
                Ok: true,
                Deduplicated: true,
                Thread: ensuredThread.Thread,
                HumanTurn: humanTurnResult.Turn!,
                AgentTurn: latestAgent,
                BusMessageId: latestAgent.BusMessageId);
        }

        var busMsg = await store.SendMessageAsync(
            new SwarmSendRequest(
                From: "flowdeck-human",
                To: cleanTargetAgent,
                Topic: $"flowdeck-{normalizedMode}",
                Body: command.PromptMarkdown.Trim(),
                WorkspaceId: ensuredThread.Thread.WorkspaceId,
                IssueNumber: command.IssueNumber,
                State: $"flowdeck-cmd:{cleanCommandId}"),
            cancellationToken).ConfigureAwait(false);

        var agentTurnResult = await store.StartFlowDeckTurnAsync(
            new FlowDeckTurnStartRequest(
                ThreadId: ensuredThread.Thread.Id,
                AgentId: cleanTargetAgent,
                Role: "agent",
                WorkspaceId: ensuredThread.Thread.WorkspaceId,
                CommandId: cleanCommandId,
                Family: adapter.Family,
                Model: modelSpec.CanonicalId,
                Adapter: normalizedMode,
                Status: "running",
                WorktreeSlug: effectiveWorktreeSlug,
                BusMessageId: busMsg.Id,
                Origin: command.Origin,
                PayloadHash: payloadHash),
            cancellationToken).ConfigureAwait(false);

        var agentTurn = agentTurnResult.Turn!;
        var adapterRequest = new AgentTurnRequest(
            TurnId: agentTurn.Id,
            ThreadId: ensuredThread.Thread.Id,
            WorkspaceId: ensuredThread.Thread.WorkspaceId,
            TargetAgentId: cleanTargetAgent,
            Mode: normalizedMode,
            PromptMarkdown: command.PromptMarkdown,
            WorkingDirectory: safeWorkingDir,
            RepositoryRootPath: command.RepositoryRootPath,
            Model: modelSpec.CanonicalId,
            WorktreeSlug: effectiveWorktreeSlug,
            IssueNumber: command.IssueNumber,
            TriggerBusMessageId: busMsg.Id,
            RequireIsolatedWorktree: command.RequireIsolatedWorktree);

        StartBackgroundExecution(store, adapter, adapterRequest);
        await NotifySafeAsync("turn-started", ensuredThread.Thread.WorkspaceId, ensuredThread.Thread.Id, agentTurn.Id).ConfigureAwait(false);

        return new FlowDeckTurnDispatchResult(
            Ok: true,
            Deduplicated: false,
            Thread: ensuredThread.Thread,
            HumanTurn: humanTurnResult.Turn!,
            AgentTurn: agentTurn,
            BusMessageId: busMsg.Id);
    }

    private static string BuildDefaultThreadTitle(string mode, string targetAgent, int? issueNumber, string prompt)
    {
        var firstLine = prompt.Trim()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim() ?? string.Empty;
        if (firstLine.Length > 72)
        {
            firstLine = firstLine[..72] + "…";
        }

        var issuePrefix = issueNumber.HasValue ? $"#{issueNumber.Value} " : string.Empty;
        return firstLine.Length > 0
            ? $"{issuePrefix}[{mode}] {firstLine}"
            : $"{issuePrefix}{mode} with {targetAgent}";
    }

    private static Func<string, IAgentTurnAdapter?> CreateDictionaryResolver(
        IReadOnlyDictionary<string, IAgentTurnAdapter> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return target => map.TryGetValue(target, out var direct) ? direct : null;
    }
}

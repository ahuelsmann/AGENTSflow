using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

/// <summary>
/// Coarse non-streaming turn adapter for <c>Antigravity</c> (<see cref="AgentTurnCapabilities.Streaming"/> = <see langword="false"/>).
/// Dispatches the prompt over <see cref="SwarmBusStore"/> and emits coarse turn status events without launching a CLI child process.
/// </summary>
public sealed class AntigravityStatusTurnAdapter : IAgentTurnAdapter
{
    public const string DefaultAdapterId = "antigravity-status";

    private static readonly AgentTurnCapabilities StaticCapabilities = new(
        Streaming: false,
        SupportsCancellation: true,
        SupportsIsolatedWorktree: false,
        SupportedModes: FlowDeckModelAllowlist.AllowedSlice5Modes);

    private readonly Func<SwarmBusStore> _storeFactory;
    private readonly string _family;

    public AntigravityStatusTurnAdapter(SwarmBusStore store, string family = "gemini")
        : this(() => store, family)
    {
        ArgumentNullException.ThrowIfNull(store);
    }

    public AntigravityStatusTurnAdapter(Func<SwarmBusStore> storeFactory, string family = "gemini")
    {
        ArgumentNullException.ThrowIfNull(storeFactory);
        _storeFactory = storeFactory;
        _family = string.IsNullOrWhiteSpace(family) ? "gemini" : family.Trim().ToLowerInvariant();
    }

    public string AdapterId => DefaultAdapterId;

    public string Family => _family;

    public AgentTurnCapabilities Capabilities => StaticCapabilities;

    public async Task<AgentTurnResult> ExecuteTurnAsync(
        AgentTurnRequest request,
        Func<AgentTurnEvent, CancellationToken, ValueTask> onEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onEvent);
        cancellationToken.ThrowIfCancellationRequested();

        var normalizedMode = FlowDeckModelAllowlist.NormalizeSlice5Mode(request.Mode);
        var modelSpec = FlowDeckModelAllowlist.ResolveOrDefault(request.Model, request.TargetAgentId);

        if (!string.IsNullOrWhiteSpace(request.WorkingDirectory))
        {
            _ = request.RequireIsolatedWorktree
                ? FlowDeckWorktreeBoundaryGuard.EnsureIsolatedWorktree(request.WorkingDirectory, request.RepositoryRootPath).WorktreePath
                : FlowDeckWorktreeBoundaryGuard.EnsureSafeWorkingDirectory(request.WorkingDirectory, request.RepositoryRootPath);
        }

        var busMessageId = request.TriggerBusMessageId;
        if (!busMessageId.HasValue)
        {
            var store = _storeFactory();
            var sendResult = await store.SendMessageAsync(
                new SwarmSendRequest(
                    From: "flowdeck-human",
                    To: string.IsNullOrWhiteSpace(request.TargetAgentId) ? "antigravity-gemini" : request.TargetAgentId.Trim(),
                    Topic: $"flowdeck-{normalizedMode}",
                    Body: request.PromptMarkdown,
                    WorkspaceId: request.WorkspaceId,
                    IssueNumber: request.IssueNumber,
                    State: $"flowdeck-agy:{request.TurnId}"),
                cancellationToken).ConfigureAwait(false);
            busMessageId = sendResult.Id;
        }

        var summary =
            $"Dispatched {normalizedMode} request to `{request.TargetAgentId}` ({modelSpec.DisplayName}) via SwarmBus message #{busMessageId.Value}.";

        var statusPayload = JsonSerializer.Serialize(new
        {
            status = "dispatched",
            adapter = AdapterId,
            streaming = false,
            targetAgentId = request.TargetAgentId,
            model = modelSpec.CanonicalId,
            busMessageId = busMessageId.Value,
            summary,
        });

        await onEvent(new AgentTurnEvent("status", statusPayload), cancellationToken).ConfigureAwait(false);

        return new AgentTurnResult(
            Status: "completed",
            ExitCode: 0,
            SummaryMarkdown: summary,
            BusMessageId: busMessageId);
    }
}

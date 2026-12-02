using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using AGENTSflow.SwarmBus.Core.Store;

namespace AGENTSflow.SwarmBus.Core.FlowDeck;

public sealed partial class FlowDeckTurnCoordinator
{
    public const string BroadcastTargetId = "all";

    public static readonly IReadOnlyList<string> TriFamilyBroadcastTargets =
    [
        "claude-opus",
        "codex",
        "antigravity-gemini",
    ];

    private sealed record ResolvedBroadcastMember(
        string TargetAgentId,
        IAgentTurnAdapter Adapter,
        FlowDeckApprovedModelSpec ModelSpec);

    private async Task<FlowDeckTurnDispatchResult> DispatchTriFamilyBroadcastAsync(
        FlowDeckTurnDispatchCommand command,
        string cleanCommandId,
        string normalizedMode,
        CancellationToken cancellationToken)
    {
        FlowDeckApprovedModelSpec? explicitModelSpec = null;
        if (!string.IsNullOrWhiteSpace(command.Model))
        {
            explicitModelSpec = FlowDeckModelAllowlist.EnsureAllowed(command.Model);
        }

        var members = new List<ResolvedBroadcastMember>(TriFamilyBroadcastTargets.Count);
        foreach (var targetId in TriFamilyBroadcastTargets)
        {
            var adapter = _adapterResolver(targetId)
                ?? throw new ArgumentException(
                    $"Tri-Family broadcast requires a registered FlowDeck turn adapter for '{targetId}'.",
                    nameof(command));

            var rawForTarget = explicitModelSpec is not null &&
                               string.Equals(explicitModelSpec.Family, adapter.Family, StringComparison.OrdinalIgnoreCase)
                ? explicitModelSpec.CanonicalId
                : null;

            var modelSpec = adapter switch
            {
                ClaudeStreamJsonTurnAdapter => FlowDeckModelAllowlist.EnsureAllowedForClaudeCli(rawForTarget),
                CodexExecTurnAdapter => FlowDeckModelAllowlist.EnsureAllowedForCodexCli(rawForTarget),
                _ => FlowDeckModelAllowlist.ResolveOrDefault(rawForTarget, targetId),
            };

            members.Add(new ResolvedBroadcastMember(targetId, adapter, modelSpec));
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
        else if (!string.IsNullOrWhiteSpace(command.WorkingDirectory) ||
                 members.Any(static m => m.Adapter.Capabilities.Streaming))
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
            : BuildDefaultThreadTitle(normalizedMode, BroadcastTargetId, command.IssueNumber, command.PromptMarkdown);

        var ensuredThread = await store.CreateOrEnsureFlowDeckThreadAsync(
            new FlowDeckThreadEnsureRequest(
                Title: effectiveTitle,
                WorkspaceId: string.IsNullOrWhiteSpace(command.WorkspaceId) ? null : normalizedWorkspace,
                ThreadId: effectiveThreadId,
                IssueNumber: command.IssueNumber),
            cancellationToken).ConfigureAwait(false);

        var payloadHash = SwarmBusStore.ComputeSha256Hex(
            $"{ensuredThread.Thread.Id}|all|{normalizedMode}|{command.PromptMarkdown.Trim()}");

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
            var existingTurns = new List<FlowDeckTurnRecord>(members.Count);
            foreach (var member in members)
            {
                var dedupTurn = await store.StartFlowDeckTurnAsync(
                    new FlowDeckTurnStartRequest(
                        ThreadId: ensuredThread.Thread.Id,
                        AgentId: member.TargetAgentId,
                        Role: "agent",
                        WorkspaceId: ensuredThread.Thread.WorkspaceId,
                        CommandId: $"{cleanCommandId}:{member.TargetAgentId}",
                        Family: member.Adapter.Family,
                        Model: member.ModelSpec.CanonicalId,
                        Adapter: normalizedMode,
                        Status: "queued",
                        Origin: command.Origin,
                        PayloadHash: payloadHash),
                    cancellationToken).ConfigureAwait(false);

                var turnRecord = dedupTurn.Turn
                    ?? throw new InvalidOperationException(
                        $"Failed to load deduplicated FlowDeck broadcast turn for '{member.TargetAgentId}'.");
                var latest = await store.GetFlowDeckTurnAsync(turnRecord.Id, cancellationToken).ConfigureAwait(false)
                             ?? turnRecord;
                existingTurns.Add(latest);
            }

            var primaryExisting = existingTurns[0];
            return new FlowDeckTurnDispatchResult(
                Ok: true,
                Deduplicated: true,
                Thread: ensuredThread.Thread,
                HumanTurn: humanTurnResult.Turn!,
                AgentTurn: primaryExisting,
                BusMessageId: primaryExisting.BusMessageId,
                BroadcastTurns: existingTurns);
        }

        var busMsg = await store.SendMessageAsync(
            new SwarmSendRequest(
                From: "flowdeck-human",
                To: BroadcastTargetId,
                Topic: $"flowdeck-{normalizedMode}",
                Body: command.PromptMarkdown.Trim(),
                WorkspaceId: ensuredThread.Thread.WorkspaceId,
                IssueNumber: command.IssueNumber,
                State: $"flowdeck-cmd:{cleanCommandId}"),
            cancellationToken).ConfigureAwait(false);

        var createdTurns = new List<FlowDeckTurnRecord>(members.Count);
        foreach (var member in members)
        {
            var memberTurnResult = await store.StartFlowDeckTurnAsync(
                new FlowDeckTurnStartRequest(
                    ThreadId: ensuredThread.Thread.Id,
                    AgentId: member.TargetAgentId,
                    Role: "agent",
                    WorkspaceId: ensuredThread.Thread.WorkspaceId,
                    CommandId: $"{cleanCommandId}:{member.TargetAgentId}",
                    Family: member.Adapter.Family,
                    Model: member.ModelSpec.CanonicalId,
                    Adapter: normalizedMode,
                    Status: "running",
                    WorktreeSlug: effectiveWorktreeSlug,
                    BusMessageId: busMsg.Id,
                    Origin: command.Origin,
                    PayloadHash: payloadHash),
                cancellationToken).ConfigureAwait(false);

            var memberTurn = memberTurnResult.Turn!;
            createdTurns.Add(memberTurn);

            var adapterRequest = new AgentTurnRequest(
                TurnId: memberTurn.Id,
                ThreadId: ensuredThread.Thread.Id,
                WorkspaceId: ensuredThread.Thread.WorkspaceId,
                TargetAgentId: member.TargetAgentId,
                Mode: normalizedMode,
                PromptMarkdown: command.PromptMarkdown,
                WorkingDirectory: safeWorkingDir,
                RepositoryRootPath: command.RepositoryRootPath,
                Model: member.ModelSpec.CanonicalId,
                WorktreeSlug: effectiveWorktreeSlug,
                IssueNumber: command.IssueNumber,
                TriggerBusMessageId: busMsg.Id,
                RequireIsolatedWorktree: command.RequireIsolatedWorktree);

            StartBackgroundExecution(store, member.Adapter, adapterRequest);
            await NotifySafeAsync("turn-started", ensuredThread.Thread.WorkspaceId, ensuredThread.Thread.Id, memberTurn.Id)
                .ConfigureAwait(false);
        }

        var primaryTurn = createdTurns[0];
        return new FlowDeckTurnDispatchResult(
            Ok: true,
            Deduplicated: false,
            Thread: ensuredThread.Thread,
            HumanTurn: humanTurnResult.Turn!,
            AgentTurn: primaryTurn,
            BusMessageId: busMsg.Id,
            BroadcastTurns: createdTurns);
    }
}

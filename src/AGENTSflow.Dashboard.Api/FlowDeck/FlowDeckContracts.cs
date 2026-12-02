using AGENTSflow.Dashboard.Api.Contracts;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.ReadModel;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

public sealed record FlowDeckSessionResponse(
    bool ActionsEnabled,
    string? Token,
    bool CanResolveApprovals = false,
    bool CanDispatchTurns = false);

public sealed record PingCommandRequest(
    string? ClientCommandId);

public sealed record PingCommandResponse(
    bool Ok,
    string? EchoedCommandId,
    DateTimeOffset ServerTimeUtc);

public sealed record FlowDeckLogSourceItem(
    string SourceId,
    string Tool,
    string DisplayName,
    DateTimeOffset LastModifiedUtc,
    long SizeBytes);

public sealed record FlowDeckLogCatalogResponse(
    DateTimeOffset GeneratedAtUtc,
    IReadOnlyList<FlowDeckLogSourceItem> Sources,
    SourceHealth Source);

public sealed record FlowDeckLogTailResponse(
    string SourceId,
    string Tool,
    string DisplayName,
    IReadOnlyList<string> Lines,
    bool Truncated);

public sealed record FlowDeckOverviewThreadDto(
    string ThreadId,
    string WorkspaceId,
    string Title,
    int? IssueNumber,
    string Status,
    int PendingApprovalCount,
    DateTimeOffset UpdatedAtUtc);

public sealed record FlowDeckOverviewTurnDto(
    string TurnId,
    string ThreadId,
    string WorkspaceId,
    string Sender,
    string Role,
    string? Mode,
    string ContentMarkdown,
    string Status,
    DateTimeOffset CreatedAtUtc);

public sealed record FlowDeckOverviewApprovalDto(
    string ApprovalId,
    string? ThreadId,
    string WorkspaceId,
    string Kind,
    string Title,
    string SummaryMarkdown,
    string RequestedBy,
    string SubjectRef,
    int Version,
    string Status,
    string? ResolvedBy,
    string? DecisionNote,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ResolvedAtUtc);

public sealed record FlowDeckOverviewResponse(
    IReadOnlyList<FlowDeckOverviewThreadDto> Threads,
    IReadOnlyList<FlowDeckOverviewTurnDto> Turns,
    IReadOnlyList<FlowDeckOverviewApprovalDto> Approvals);

public sealed record FlowDeckThreadEventDto(
    long Seq,
    string ThreadId,
    string TurnId,
    string EventType,
    string Title,
    string DetailMarkdown,
    bool Truncated,
    DateTimeOffset CreatedAtUtc);

public sealed record FlowDeckThreadEventsResponse(
    IReadOnlyList<FlowDeckThreadEventDto> Events,
    long LastSeq,
    bool HasMore);

public sealed record ResolveApprovalCommandRequest(
    string? CommandId,
    int? ExpectedVersion,
    string? ExpectedSubjectRef,
    string? Decision,
    string? Note);

public sealed record ResolveApprovalCommandResponse(
    bool Ok,
    bool Deduplicated,
    FlowDeckOverviewApprovalDto Approval);

public sealed record DispatchTurnCommandRequest(
    string? CommandId,
    string? WorkspaceId,
    string? ThreadId,
    string? TargetAgentId,
    string? Mode,
    int? IssueNumber,
    string? PromptMarkdown,
    string? Model = null,
    string? WorktreeSlug = null);

public sealed record DispatchTurnCommandResponse(
    bool Ok,
    bool Deduplicated,
    FlowDeckOverviewTurnDto Turn);

public sealed record CancelTurnCommandRequest(
    string? CommandId = null);

public sealed record CancelTurnCommandResponse(
    bool Ok,
    FlowDeckOverviewTurnDto Turn);

internal static class FlowDeckDtoMapper
{
    public static FlowDeckOverviewResponse MapOverview(FlowDeckReadSnapshot snapshot)
    {
        var pendingByThread = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var appr in snapshot.Approvals)
        {
            if (!string.IsNullOrWhiteSpace(appr.ThreadId) &&
                string.Equals(appr.EffectiveStatus, "pending", StringComparison.OrdinalIgnoreCase))
            {
                pendingByThread.TryGetValue(appr.ThreadId, out var current);
                pendingByThread[appr.ThreadId] = current + 1;
            }
        }

        var threads = snapshot.Threads
            .Select(t => new FlowDeckOverviewThreadDto(
                ThreadId: t.Id,
                WorkspaceId: t.WorkspaceId,
                Title: t.Title,
                IssueNumber: t.IssueNumber,
                Status: t.Status,
                PendingApprovalCount: pendingByThread.TryGetValue(t.Id, out var count) ? count : 0,
                UpdatedAtUtc: t.UpdatedAtUtc))
            .ToList();

        var turns = snapshot.RecentTurns
            .Select(MapTurnSnapshot)
            .ToList();

        var approvals = snapshot.Approvals
            .Select(MapApprovalSnapshot)
            .ToList();

        return new FlowDeckOverviewResponse(threads, turns, approvals);
    }

    public static FlowDeckThreadEventsResponse MapThreadEvents(FlowDeckThreadEventsSnapshot snapshot)
    {
        var events = snapshot.Events
            .Select(static e => new FlowDeckThreadEventDto(
                Seq: e.Seq,
                ThreadId: e.ThreadId,
                TurnId: e.TurnId,
                EventType: e.Kind,
                Title: e.Kind,
                DetailMarkdown: e.PayloadJson,
                Truncated: e.Truncated,
                CreatedAtUtc: e.CreatedAtUtc))
            .ToList();

        return new FlowDeckThreadEventsResponse(events, snapshot.LastSeq, snapshot.HasMore);
    }

    public static FlowDeckOverviewTurnDto MapTurnSnapshot(FlowDeckTurnSnapshot t) =>
        new(
            TurnId: t.Id,
            ThreadId: t.ThreadId,
            WorkspaceId: WorkspaceIdAliases.Normalize(t.WorkspaceId),
            Sender: t.AgentId,
            Role: t.Role,
            Mode: t.Adapter,
            ContentMarkdown: t.SummaryMd,
            Status: t.Status,
            CreatedAtUtc: t.CreatedAtUtc);

    public static FlowDeckOverviewTurnDto MapTurnRecord(FlowDeckTurnRecord t) =>
        new(
            TurnId: t.Id,
            ThreadId: t.ThreadId,
            WorkspaceId: WorkspaceIdAliases.Normalize(t.WorkspaceId),
            Sender: t.AgentId,
            Role: t.Role,
            Mode: t.Adapter,
            ContentMarkdown: t.SummaryMd,
            Status: t.Status,
            CreatedAtUtc: t.CreatedAtUtc);

    public static FlowDeckOverviewApprovalDto MapApprovalSnapshot(FlowDeckApprovalSnapshot a) =>
        new(
            ApprovalId: a.Id,
            ThreadId: a.ThreadId,
            WorkspaceId: WorkspaceIdAliases.Normalize(a.WorkspaceId),
            Kind: a.Kind,
            Title: a.Title,
            SummaryMarkdown: a.SummaryMd,
            RequestedBy: a.RequestedBy,
            SubjectRef: a.SubjectRef,
            Version: a.Version,
            Status: a.EffectiveStatus,
            ResolvedBy: a.ResolvedBy,
            DecisionNote: a.ResolutionNote,
            CreatedAtUtc: a.CreatedAtUtc,
            ResolvedAtUtc: a.ResolvedAtUtc);

    public static FlowDeckOverviewApprovalDto MapApprovalRecord(FlowDeckApprovalRecord a) =>
        new(
            ApprovalId: a.Id,
            ThreadId: a.ThreadId,
            WorkspaceId: WorkspaceIdAliases.Normalize(a.WorkspaceId),
            Kind: a.Kind,
            Title: a.Title,
            SummaryMarkdown: a.SummaryMd,
            RequestedBy: a.RequestedBy,
            SubjectRef: a.SubjectRef,
            Version: a.Version,
            Status: a.EffectiveStatus,
            ResolvedBy: a.ResolvedBy,
            DecisionNote: a.ResolutionNote,
            CreatedAtUtc: a.CreatedAtUtc,
            ResolvedAtUtc: a.ResolvedAtUtc);
}

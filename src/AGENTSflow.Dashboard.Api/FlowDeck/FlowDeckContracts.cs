using AGENTSflow.Dashboard.Api.Contracts;

namespace AGENTSflow.Dashboard.Api.FlowDeck;

public sealed record FlowDeckSessionResponse(
    bool ActionsEnabled,
    string? Token);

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

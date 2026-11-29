namespace AGENTSflow.SwarmBus.Core.Contracts;

/// <summary>
/// Issue sub-task decomposed for parallel or sequential execution across the three Frontier families.
/// </summary>
public sealed record ProjectSubTaskItem(
    long Id,
    string WorkspaceId,
    int? IssueNumber,
    string Title,
    string ExecutionMode,
    string Status,
    string AssignedFamily,
    string? AssignedModel,
    string? Role,
    string? OwnerAgent,
    string RiskClass,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Request payload to add (no <see cref="Id"/>) or upsert (existing <see cref="Id"/>) a sub-task.
/// Null optional fields keep the existing value on update and use defaults on add.
/// </summary>
public sealed record ProjectSubTaskUpsertRequest(
    string WorkspaceId,
    string? Title = null,
    long? Id = null,
    int? IssueNumber = null,
    string? ExecutionMode = null,
    string? Status = null,
    string? AssignedFamily = null,
    string? AssignedModel = null,
    string? Role = null,
    string? OwnerAgent = null,
    string? RiskClass = null);

/// <summary>
/// Result returned by sub-task mutations.
/// </summary>
public sealed record ProjectSubTaskMutationResult(
    bool Ok,
    string Action,
    string WorkspaceId,
    bool Changed,
    ProjectSubTaskItem? SubTask,
    string? Reason = null,
    int Removed = 0);

/// <summary>
/// Result returned by <c>ListSubTasks</c>.
/// </summary>
public sealed record ProjectSubTaskListResult(
    bool Ok,
    string WorkspaceId,
    IReadOnlyList<ProjectSubTaskItem> SubTasks);

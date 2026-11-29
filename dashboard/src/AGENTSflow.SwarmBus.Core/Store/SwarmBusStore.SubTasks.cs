using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private const string SubTaskColumns =
        "id, workspace_id, issue_number, title, execution_mode, status, assigned_family, assigned_model, role, owner_agent, risk_class, created_at_utc, updated_at_utc";

    /// <summary>
    /// Adds a new sub-task, or updates an existing one when <see cref="ProjectSubTaskUpsertRequest.Id"/> is supplied.
    /// </summary>
    public ProjectSubTaskMutationResult UpsertOrAddSubTask(ProjectSubTaskUpsertRequest request)
    {
        var validated = ValidateSubTaskUpsert(request);
        return ExecuteInImmediateTransaction(connection => UpsertSubTaskInTx(connection, validated));
    }

    /// <summary>
    /// Asynchronously adds or updates a sub-task.
    /// </summary>
    public Task<ProjectSubTaskMutationResult> UpsertOrAddSubTaskAsync(
        ProjectSubTaskUpsertRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = ValidateSubTaskUpsert(request);
        return ExecuteInImmediateTransactionAsync(
            connection => UpsertSubTaskInTx(connection, validated),
            cancellationToken);
    }

    /// <summary>
    /// Updates only the status (and optionally the owner agent) of a sub-task.
    /// </summary>
    public ProjectSubTaskMutationResult UpdateSubTaskStatus(
        long id,
        string status,
        string? workspaceId = null,
        string? ownerAgent = null)
    {
        var request = new ProjectSubTaskUpsertRequest(
            WorkspaceId: workspaceId ?? string.Empty,
            Id: id,
            Status: status,
            OwnerAgent: ownerAgent);
        var validated = ValidateSubTaskUpsert(request, requireIdOnly: true);
        return ExecuteInImmediateTransaction(connection => UpsertSubTaskInTx(connection, validated));
    }

    /// <summary>
    /// Lists sub-tasks for a workspace (or <c>"*"</c>) with optional status filtering.
    /// </summary>
    public ProjectSubTaskListResult ListSubTasks(string? workspaceId = null, string? status = null)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var statusFilter = NormalizeSubTaskEnum(status, SubTaskStatuses, "status");
        var items = ExecuteReadTransaction(connection =>
            ReadSubTasksInTx(connection, allWorkspaces, normalizedWorkspace, statusFilter));
        return new ProjectSubTaskListResult(true, normalizedWorkspace, items);
    }

    /// <summary>
    /// Asynchronously lists sub-tasks.
    /// </summary>
    public async Task<ProjectSubTaskListResult> ListSubTasksAsync(
        string? workspaceId = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var statusFilter = NormalizeSubTaskEnum(status, SubTaskStatuses, "status");
        var items = await ExecuteReadTransactionAsync(
            connection => ReadSubTasksInTx(connection, allWorkspaces, normalizedWorkspace, statusFilter),
            cancellationToken).ConfigureAwait(false);
        return new ProjectSubTaskListResult(true, normalizedWorkspace, items);
    }

    /// <summary>
    /// Removes all <c>done</c> sub-tasks of a workspace.
    /// </summary>
    public ProjectSubTaskMutationResult ClearCompletedSubTasks(string? workspaceId = null)
    {
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return ExecuteInImmediateTransaction(connection => ClearDoneInTx(connection, normalizedWorkspace));
    }

    /// <summary>
    /// Asynchronously removes all <c>done</c> sub-tasks of a workspace.
    /// </summary>
    public Task<ProjectSubTaskMutationResult> ClearCompletedSubTasksAsync(
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var normalizedWorkspace = PathPatternMatcher.NormalizeWorkspaceId(workspaceId);
        return ExecuteInImmediateTransactionAsync(
            connection => ClearDoneInTx(connection, normalizedWorkspace),
            cancellationToken);
    }

    private static readonly string[] SubTaskModes = ["parallel", "sequential"];
    private static readonly string[] SubTaskStatuses = ["pending", "in_progress", "reviewing", "done"];
    private static readonly string[] SubTaskFamilies = ["openai", "claude", "gemini"];
    private static readonly string[] SubTaskRiskClasses = ["H", "M", "L"];

    private static void EnsureSubTaskSchema(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS project_subtasks (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              workspace_id TEXT NOT NULL,
              issue_number INTEGER NULL,
              title TEXT NOT NULL,
              execution_mode TEXT NOT NULL DEFAULT 'parallel',
              status TEXT NOT NULL DEFAULT 'pending',
              assigned_family TEXT NOT NULL DEFAULT 'claude',
              assigned_model TEXT NULL,
              role TEXT NULL,
              owner_agent TEXT NULL,
              risk_class TEXT NOT NULL DEFAULT 'M',
              created_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS IX_project_subtasks_workspace_status
              ON project_subtasks(workspace_id, status, updated_at_utc DESC);
            """);
    }

    private sealed record ValidatedSubTask(
        string WorkspaceId,
        long? Id,
        string? Title,
        int? IssueNumber,
        string? ExecutionMode,
        string? Status,
        string? AssignedFamily,
        string? AssignedModel,
        bool HasModel,
        string? Role,
        bool HasRole,
        string? OwnerAgent,
        bool HasOwner,
        string? RiskClass,
        bool WorkspaceSpecified);

    private static string? NormalizeSubTaskEnum(string? raw, string[] allowed, string name)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var match = allowed.FirstOrDefault(a => string.Equals(a, raw.Trim(), StringComparison.OrdinalIgnoreCase));
        return match ?? throw new ArgumentException(
            $"Invalid sub-task {name} '{raw}'. Expected one of: {string.Join(", ", allowed)}.",
            name);
    }

    private static ValidatedSubTask ValidateSubTaskUpsert(ProjectSubTaskUpsertRequest request, bool requireIdOnly = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        var specified = !string.IsNullOrWhiteSpace(request.WorkspaceId);
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);

        if (request.Id is { } id && id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_subtasks requires positive \"id\".");
        }

        if (requireIdOnly && request.Id is null)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_subtasks update requires positive \"id\".");
        }

        var title = NormalizeOptionalText(request.Title);
        if (request.Id is null && title is null)
        {
            throw new ArgumentException("bus_subtasks add requires non-empty \"title\".", nameof(request));
        }

        return new ValidatedSubTask(
            workspaceId,
            request.Id,
            title,
            request.IssueNumber,
            NormalizeSubTaskEnum(request.ExecutionMode, SubTaskModes, "execution_mode"),
            NormalizeSubTaskEnum(request.Status, SubTaskStatuses, "status"),
            NormalizeSubTaskEnum(request.AssignedFamily, SubTaskFamilies, "assigned_family"),
            NormalizeOptionalText(request.AssignedModel),
            request.AssignedModel is not null,
            NormalizeOptionalText(request.Role),
            request.Role is not null,
            NormalizeOptionalText(request.OwnerAgent),
            request.OwnerAgent is not null,
            NormalizeSubTaskEnum(request.RiskClass, SubTaskRiskClasses, "risk_class"),
            specified);
    }

    private ProjectSubTaskMutationResult UpsertSubTaskInTx(SqliteConnection connection, ValidatedSubTask v)
    {
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());

        if (v.Id is null)
        {
            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO project_subtasks (
                    workspace_id, issue_number, title, execution_mode, status, assigned_family,
                    assigned_model, role, owner_agent, risk_class, created_at_utc, updated_at_utc)
                VALUES (
                    @workspaceId, @issueNumber, @title, @mode, @status, @family,
                    @model, @role, @owner, @risk, @createdAt, @updatedAt);
                SELECT last_insert_rowid();
                """;
            AddWorkspaceIdParameters(insert, v.WorkspaceId);
            insert.Parameters.AddWithValue(ParamIssueNumber, (object?)v.IssueNumber ?? DBNull.Value);
            insert.Parameters.AddWithValue(ParamTitle, v.Title!);
            insert.Parameters.AddWithValue("@mode", v.ExecutionMode ?? "parallel");
            insert.Parameters.AddWithValue(ParamStatus, v.Status ?? "pending");
            insert.Parameters.AddWithValue("@family", v.AssignedFamily ?? "claude");
            insert.Parameters.AddWithValue("@model", (object?)v.AssignedModel ?? DBNull.Value);
            insert.Parameters.AddWithValue("@role", (object?)v.Role ?? DBNull.Value);
            insert.Parameters.AddWithValue("@owner", (object?)v.OwnerAgent ?? DBNull.Value);
            insert.Parameters.AddWithValue("@risk", v.RiskClass ?? "M");
            insert.Parameters.AddWithValue(ParamCreatedAt, nowIso);
            insert.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
            var newId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            return new ProjectSubTaskMutationResult(
                true, "add", v.WorkspaceId, true, ReadSubTaskByIdInTx(connection, newId));
        }

        var existing = ReadSubTaskByIdInTx(connection, v.Id.Value);
        if (existing is null)
        {
            return new ProjectSubTaskMutationResult(false, "update", v.WorkspaceId, false, null, "not_found");
        }

        if (v.WorkspaceSpecified && !WorkspaceIdAliases.AreEquivalent(existing.WorkspaceId, v.WorkspaceId))
        {
            return new ProjectSubTaskMutationResult(false, "update", v.WorkspaceId, false, null, "workspace_mismatch");
        }

        using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE project_subtasks
            SET issue_number = @issueNumber, title = @title, execution_mode = @mode, status = @status,
                assigned_family = @family, assigned_model = @model, role = @role, owner_agent = @owner,
                risk_class = @risk, updated_at_utc = @updatedAt
            WHERE id = @id
            """;
        update.Parameters.AddWithValue(ParamIssueNumber, (object?)(v.IssueNumber ?? existing.IssueNumber) ?? DBNull.Value);
        update.Parameters.AddWithValue(ParamTitle, v.Title ?? existing.Title);
        update.Parameters.AddWithValue("@mode", v.ExecutionMode ?? existing.ExecutionMode);
        update.Parameters.AddWithValue(ParamStatus, v.Status ?? existing.Status);
        update.Parameters.AddWithValue("@family", v.AssignedFamily ?? existing.AssignedFamily);
        update.Parameters.AddWithValue("@model", (object?)(v.HasModel ? v.AssignedModel : existing.AssignedModel) ?? DBNull.Value);
        update.Parameters.AddWithValue("@role", (object?)(v.HasRole ? v.Role : existing.Role) ?? DBNull.Value);
        update.Parameters.AddWithValue("@owner", (object?)(v.HasOwner ? v.OwnerAgent : existing.OwnerAgent) ?? DBNull.Value);
        update.Parameters.AddWithValue("@risk", v.RiskClass ?? existing.RiskClass);
        update.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        update.Parameters.AddWithValue(ParamId, v.Id.Value);
        update.ExecuteNonQuery();

        return new ProjectSubTaskMutationResult(
            true, "update", existing.WorkspaceId, true, ReadSubTaskByIdInTx(connection, v.Id.Value));
    }

    private static ProjectSubTaskMutationResult ClearDoneInTx(SqliteConnection connection, string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM project_subtasks WHERE workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2) AND status = 'done'";
        AddWorkspaceIdParameters(cmd, workspaceId);
        var removed = cmd.ExecuteNonQuery();
        return new ProjectSubTaskMutationResult(true, "clear_done", workspaceId, removed > 0, null, null, removed);
    }

    private static ProjectSubTaskItem? ReadSubTaskByIdInTx(SqliteConnection connection, long id)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {SubTaskColumns} FROM project_subtasks WHERE id = @id LIMIT 1";
        cmd.Parameters.AddWithValue(ParamId, id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapSubTask(reader) : null;
    }

    private static List<ProjectSubTaskItem> ReadSubTasksInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        string? statusFilter)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT {SubTaskColumns}
            FROM project_subtasks
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND (@status IS NULL OR status = @status)
            ORDER BY updated_at_utc DESC, id DESC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamStatus, (object?)statusFilter ?? DBNull.Value);

        var items = new List<ProjectSubTaskItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(MapSubTask(reader));
        }

        return items;
    }

    private static ProjectSubTaskItem MapSubTask(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            WorkspaceId: reader.GetString(1),
            IssueNumber: GetNullableInt32(reader, 2),
            Title: reader.GetString(3),
            ExecutionMode: reader.GetString(4),
            Status: reader.GetString(5),
            AssignedFamily: reader.GetString(6),
            AssignedModel: GetNullableString(reader, 7),
            Role: GetNullableString(reader, 8),
            OwnerAgent: GetNullableString(reader, 9),
            RiskClass: reader.GetString(10),
            CreatedAtUtc: ParseUtcOrMin(reader.GetString(11)),
            UpdatedAtUtc: ParseUtcOrMin(reader.GetString(12)));
}

using System.Globalization;
using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private const string IdeaStatusQueued = "queued";

    /// <summary>
    /// Appends a new quick-capture idea to a workspace idea queue.
    /// </summary>
    public ProjectIdeaMutationResult AddIdea(ProjectIdeaAddRequest request)
    {
        var (workspaceId, title, createdBy, details, priority, issueNumber) = ValidateIdeaAddRequest(request);
        return ExecuteInImmediateTransaction(connection =>
            AddIdeaInTx(connection, workspaceId, title, createdBy, details, priority, issueNumber));
    }

    /// <summary>
    /// Asynchronously appends a new quick-capture idea to a workspace idea queue.
    /// </summary>
    public Task<ProjectIdeaMutationResult> AddIdeaAsync(
        ProjectIdeaAddRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (workspaceId, title, createdBy, details, priority, issueNumber) = ValidateIdeaAddRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => AddIdeaInTx(connection, workspaceId, title, createdBy, details, priority, issueNumber),
            cancellationToken);
    }

    /// <summary>
    /// Updates or promotes an existing quick-capture idea, enforcing workspace isolation when <see cref="ProjectIdeaUpdateRequest.WorkspaceId"/> is specified.
    /// </summary>
    public ProjectIdeaMutationResult UpdateIdea(ProjectIdeaUpdateRequest request)
    {
        var (id, expectedWorkspaceId, title, details, hasDetails, priority, status, issueNumber) = ValidateIdeaUpdateRequest(request);
        return ExecuteInImmediateTransaction(connection =>
            UpdateIdeaInTx(connection, id, expectedWorkspaceId, title, details, hasDetails, priority, status, issueNumber));
    }

    /// <summary>
    /// Asynchronously updates or promotes an existing quick-capture idea.
    /// </summary>
    public Task<ProjectIdeaMutationResult> UpdateIdeaAsync(
        ProjectIdeaUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (id, expectedWorkspaceId, title, details, hasDetails, priority, status, issueNumber) = ValidateIdeaUpdateRequest(request);
        return ExecuteInImmediateTransactionAsync(
            connection => UpdateIdeaInTx(connection, id, expectedWorkspaceId, title, details, hasDetails, priority, status, issueNumber),
            cancellationToken);
    }

    /// <summary>
    /// Lists quick-capture ideas for a workspace (or <c>"*"</c> for all workspaces) with optional status filtering.
    /// </summary>
    public ProjectIdeaListResult ListIdeas(string? workspaceId = null, string? status = null)
    {
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var statusFilter = NormalizeOptionalIdeaStatus(status);
        var ideas = ExecuteReadTransaction(connection =>
            ReadIdeasInTx(connection, allWorkspaces, normalizedWorkspace, statusFilter));
        return new ProjectIdeaListResult(Ok: true, WorkspaceId: normalizedWorkspace, Ideas: ideas);
    }

    /// <summary>
    /// Asynchronously lists quick-capture ideas for a workspace (or <c>"*"</c> for all workspaces) with optional status filtering.
    /// </summary>
    public async Task<ProjectIdeaListResult> ListIdeasAsync(
        string? workspaceId = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var statusFilter = NormalizeOptionalIdeaStatus(status);
        var ideas = await ExecuteReadTransactionAsync(
            connection => ReadIdeasInTx(connection, allWorkspaces, normalizedWorkspace, statusFilter),
            cancellationToken).ConfigureAwait(false);
        return new ProjectIdeaListResult(Ok: true, WorkspaceId: normalizedWorkspace, Ideas: ideas);
    }

    private static (
        string WorkspaceId,
        string Title,
        string CreatedBy,
        string? Details,
        int Priority,
        int? IssueNumber) ValidateIdeaAddRequest(ProjectIdeaAddRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var title = RequireNonEmpty(request.Title, "bus_ideas add requires non-empty \"title\".", nameof(request));
        var createdBy = RequireNonEmpty(request.CreatedBy, "bus_ideas add requires non-empty \"agent\".", nameof(request));
        var details = NormalizeOptionalText(request.Details);
        var priority = Math.Clamp(request.Priority, 0, 3);
        return (workspaceId, title, createdBy, details, priority, request.IssueNumber);
    }

    private static (
        long Id,
        string? ExpectedWorkspaceId,
        string? Title,
        string? Details,
        bool HasDetails,
        int? Priority,
        string? Status,
        int? IssueNumber) ValidateIdeaUpdateRequest(ProjectIdeaUpdateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "bus_ideas update requires positive \"id\".");
        }

        var expectedWorkspaceId = string.IsNullOrWhiteSpace(request.WorkspaceId)
            ? null
            : PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var title = NormalizeOptionalText(request.Title);
        var hasDetails = request.Details is not null;
        var details = NormalizeOptionalText(request.Details);
        int? priority = request.Priority.HasValue ? Math.Clamp(request.Priority.Value, 0, 3) : null;
        var status = NormalizeOptionalIdeaStatus(request.Status);
        return (request.Id, expectedWorkspaceId, title, details, hasDetails, priority, status, request.IssueNumber);
    }

    private ProjectIdeaMutationResult AddIdeaInTx(
        SqliteConnection connection,
        string workspaceId,
        string title,
        string createdBy,
        string? details,
        int priority,
        int? issueNumber)
    {
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO project_ideas (
                workspace_id, title, details, priority, status,
                issue_number, created_by, created_at_utc, updated_at_utc)
            VALUES (
                @workspaceId, @title, @details, @priority, 'queued',
                @issueNumber, @createdBy, @createdAt, @updatedAt);
            SELECT last_insert_rowid();
            """;
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamTitle, title);
        cmd.Parameters.AddWithValue("@details", (object?)details ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamPriority, priority);
        cmd.Parameters.AddWithValue(ParamIssueNumber, (object?)issueNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@createdBy", createdBy);
        cmd.Parameters.AddWithValue(ParamCreatedAt, nowIso);
        cmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);

        var id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        var item = ReadSingleIdeaByIdInTx(connection, id);

        return new ProjectIdeaMutationResult(
            Ok: true,
            Action: "add",
            WorkspaceId: workspaceId,
            Changed: true,
            Idea: item);
    }

    private ProjectIdeaMutationResult UpdateIdeaInTx(
        SqliteConnection connection,
        long id,
        string? expectedWorkspaceId,
        string? title,
        string? details,
        bool hasDetails,
        int? priority,
        string? status,
        int? issueNumber)
    {
        var existing = ReadSingleIdeaByIdInTx(connection, id);
        if (existing is null)
        {
            return new ProjectIdeaMutationResult(
                Ok: false,
                Action: "update",
                WorkspaceId: expectedWorkspaceId ?? SwarmBusConstants.DefaultWorkspaceId,
                Changed: false,
                Idea: null,
                Reason: "not_found");
        }

        if (expectedWorkspaceId is not null &&
            !WorkspaceIdAliases.AreEquivalent(existing.WorkspaceId, expectedWorkspaceId))
        {
            return new ProjectIdeaMutationResult(
                Ok: false,
                Action: "update",
                WorkspaceId: expectedWorkspaceId,
                Changed: false,
                Idea: null,
                Reason: "workspace_mismatch");
        }

        var nextTitle = title ?? existing.Title;
        var nextDetails = hasDetails ? details : existing.Details;
        var nextPriority = priority ?? existing.Priority;
        var nextStatus = status ?? existing.Status;
        var nextIssueNumber = issueNumber ?? existing.IssueNumber;
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE project_ideas
            SET title = @title,
                details = @details,
                priority = @priority,
                status = @status,
                issue_number = @issueNumber,
                updated_at_utc = @updatedAt
            WHERE id = @id
            """;
        cmd.Parameters.AddWithValue(ParamTitle, nextTitle);
        cmd.Parameters.AddWithValue("@details", (object?)nextDetails ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamPriority, nextPriority);
        cmd.Parameters.AddWithValue(ParamStatus, nextStatus);
        cmd.Parameters.AddWithValue(ParamIssueNumber, (object?)nextIssueNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        cmd.Parameters.AddWithValue(ParamId, id);
        cmd.ExecuteNonQuery();

        var updated = ReadSingleIdeaByIdInTx(connection, id);
        return new ProjectIdeaMutationResult(
            Ok: true,
            Action: "update",
            WorkspaceId: existing.WorkspaceId,
            Changed: true,
            Idea: updated);
    }

    private static ProjectIdeaItem? ReadSingleIdeaByIdInTx(SqliteConnection connection, long id)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, title, details, priority, status,
                   issue_number, created_by, created_at_utc, updated_at_utc
            FROM project_ideas
            WHERE id = @id
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue(ParamId, id);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapProjectIdea(reader) : null;
    }

    private static List<ProjectIdeaItem> ReadIdeasInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        string? statusFilter)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, workspace_id, title, details, priority, status,
                   issue_number, created_by, created_at_utc, updated_at_utc
            FROM project_ideas
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND (@status IS NULL OR status = @status)
            ORDER BY priority ASC, id ASC
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamStatus, (object?)statusFilter ?? DBNull.Value);

        var items = new List<ProjectIdeaItem>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            items.Add(MapProjectIdea(reader));
        }

        return items;
    }

    private static int CountQueuedIdeasInTx(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*)
            FROM project_ideas
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND status = 'queued'
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static ProjectIdeaItem MapProjectIdea(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            WorkspaceId: reader.GetString(1),
            Title: reader.GetString(2),
            Details: GetNullableString(reader, 3),
            Priority: reader.GetInt32(4),
            Status: reader.GetString(5),
            IssueNumber: GetNullableInt32(reader, 6),
            CreatedBy: reader.GetString(7),
            CreatedAtUtc: ParseUtcOrMin(reader.GetString(8)),
            UpdatedAtUtc: ParseUtcOrMin(reader.GetString(9)));

    private static string? NormalizeOptionalIdeaStatus(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus))
        {
            return null;
        }

        var normalized = rawStatus.Trim().ToLowerInvariant();
        if (!SwarmBusConstants.ValidIdeaStatuses.Contains(normalized))
        {
            throw new ArgumentException(
                $"Invalid idea status '{rawStatus}'. Expected one of: {string.Join(", ", SwarmBusConstants.ValidIdeaStatuses)}.",
                nameof(rawStatus));
        }

        return normalized;
    }
}

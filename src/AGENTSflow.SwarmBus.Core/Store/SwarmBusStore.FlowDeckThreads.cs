using AGENTSflow.SwarmBus.Core.Contracts;
using AGENTSflow.SwarmBus.Core.Locking;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    private const string FlowDeckThreadColumns =
        "id, workspace_id, title, issue_number, status, created_at_utc, updated_at_utc, last_seq";

    private const string FlowDeckTurnColumns =
        "id, thread_id, workspace_id, seq, role, agent_id, family, model, adapter, status, command_id, worktree_slug, exit_code, summary_md, bus_message_id, created_at_utc, updated_at_utc";

    public FlowDeckThreadMutationResult CreateOrEnsureFlowDeckThread(FlowDeckThreadEnsureRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validated = ValidateThreadEnsure(request);
        return ExecuteInImmediateTransaction(conn => EnsureThreadInTx(conn, validated));
    }

    public Task<FlowDeckThreadMutationResult> CreateOrEnsureFlowDeckThreadAsync(
        FlowDeckThreadEnsureRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        var validated = ValidateThreadEnsure(request);
        return ExecuteInImmediateTransactionAsync(conn => EnsureThreadInTx(conn, validated), cancellationToken);
    }

    public FlowDeckThreadRecord? GetFlowDeckThread(string threadId)
    {
        var id = RequireNonEmpty(threadId, "FlowDeck requires non-empty \"threadId\".", nameof(threadId));
        return ExecuteRead(conn => ReadThreadByIdInTx(conn, id));
    }

    public Task<FlowDeckThreadRecord?> GetFlowDeckThreadAsync(
        string threadId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireNonEmpty(threadId, "FlowDeck requires non-empty \"threadId\".", nameof(threadId));
        return ExecuteReadAsync(conn => ReadThreadByIdInTx(conn, id), cancellationToken);
    }

    public FlowDeckTurnMutationResult StartFlowDeckTurn(FlowDeckTurnStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var validated = ValidateTurnStart(request);
        return ExecuteInImmediateTransaction(conn => StartTurnInTx(conn, validated));
    }

    public Task<FlowDeckTurnMutationResult> StartFlowDeckTurnAsync(
        FlowDeckTurnStartRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        var validated = ValidateTurnStart(request);
        return ExecuteInImmediateTransactionAsync(conn => StartTurnInTx(conn, validated), cancellationToken);
    }

    public FlowDeckTurnRecord? GetFlowDeckTurn(string turnId)
    {
        var id = RequireNonEmpty(turnId, "FlowDeck requires non-empty \"turnId\".", nameof(turnId));
        return ExecuteRead(conn => ReadTurnByIdInTx(conn, id));
    }

    public Task<FlowDeckTurnRecord?> GetFlowDeckTurnAsync(
        string turnId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var id = RequireNonEmpty(turnId, "FlowDeck requires non-empty \"turnId\".", nameof(turnId));
        return ExecuteReadAsync(conn => ReadTurnByIdInTx(conn, id), cancellationToken);
    }

    public FlowDeckTurnMutationResult CompleteFlowDeckTurn(FlowDeckTurnCompleteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var turnId = RequireNonEmpty(request.TurnId, "CompleteFlowDeckTurn requires non-empty \"turnId\".", nameof(request));
        var status = NormalizeFlowDeckRequiredEnum(request.Status, FlowDeckConstants.ValidTerminalTurnStatuses, "status");
        return ExecuteInImmediateTransaction(conn => CompleteTurnInTx(conn, turnId, status, request));
    }

    public Task<FlowDeckTurnMutationResult> CompleteFlowDeckTurnAsync(
        FlowDeckTurnCompleteRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        var turnId = RequireNonEmpty(request.TurnId, "CompleteFlowDeckTurn requires non-empty \"turnId\".", nameof(request));
        var status = NormalizeFlowDeckRequiredEnum(request.Status, FlowDeckConstants.ValidTerminalTurnStatuses, "status");
        return ExecuteInImmediateTransactionAsync(conn => CompleteTurnInTx(conn, turnId, status, request), cancellationToken);
    }

    private static (string ThreadId, string WorkspaceId, bool WorkspaceExplicit, string Title, int? IssueNumber, string? Status) ValidateThreadEnsure(
        FlowDeckThreadEnsureRequest request)
    {
        var threadId = string.IsNullOrWhiteSpace(request.ThreadId)
            ? $"fd-thr-{Guid.NewGuid():N}"
            : request.ThreadId.Trim();
        var workspaceExplicit = !string.IsNullOrWhiteSpace(request.WorkspaceId);
        var workspaceId = PathPatternMatcher.NormalizeWorkspaceId(request.WorkspaceId);
        var title = RequireNonEmpty(request.Title, "FlowDeck thread requires non-empty \"title\".", nameof(request));
        var status = NormalizeFlowDeckOptionalEnum(request.Status, FlowDeckConstants.ValidThreadStatuses, "status");
        return (threadId, workspaceId, workspaceExplicit, title, request.IssueNumber, status);
    }

    private FlowDeckThreadMutationResult EnsureThreadInTx(
        SqliteConnection connection,
        (string ThreadId, string WorkspaceId, bool WorkspaceExplicit, string Title, int? IssueNumber, string? Status) v)
    {
        var existing = ReadThreadByIdInTx(connection, v.ThreadId);
        var nowIso = FormatUtc(_timeProvider.GetUtcNow());

        if (existing is not null)
        {
            if (v.WorkspaceExplicit && !WorkspaceIdAliases.AreEquivalent(existing.WorkspaceId, v.WorkspaceId))
            {
                throw new InvalidOperationException(
                    $"FlowDeck thread '{v.ThreadId}' belongs to workspace '{existing.WorkspaceId}', not '{v.WorkspaceId}'.");
            }

            if (v.Status is not null || v.IssueNumber.HasValue)
            {
                using var update = connection.CreateCommand();
                update.CommandText = """
                    UPDATE flowdeck_threads
                    SET status = @status,
                        issue_number = COALESCE(@issueNumber, issue_number),
                        updated_at_utc = @updatedAt
                    WHERE id = @id
                    """;
                update.Parameters.AddWithValue(ParamStatus, v.Status ?? existing.Status);
                update.Parameters.AddWithValue(ParamIssueNumber, (object?)v.IssueNumber ?? DBNull.Value);
                update.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
                update.Parameters.AddWithValue(ParamId, v.ThreadId);
                update.ExecuteNonQuery();
                return new FlowDeckThreadMutationResult(true, false, ReadThreadByIdInTx(connection, v.ThreadId)!);
            }

            return new FlowDeckThreadMutationResult(true, false, existing);
        }

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO flowdeck_threads (
                id, workspace_id, title, issue_number, status, created_at_utc, updated_at_utc, last_seq)
            VALUES (
                @id, @workspaceId, @title, @issueNumber, @status, @createdAt, @updatedAt, 0)
            """;
        insert.Parameters.AddWithValue(ParamId, v.ThreadId);
        insert.Parameters.AddWithValue(ParamWorkspaceId, v.WorkspaceId);
        insert.Parameters.AddWithValue(ParamTitle, v.Title);
        insert.Parameters.AddWithValue(ParamIssueNumber, (object?)v.IssueNumber ?? DBNull.Value);
        insert.Parameters.AddWithValue(ParamStatus, v.Status ?? "open");
        insert.Parameters.AddWithValue(ParamCreatedAt, nowIso);
        insert.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        insert.ExecuteNonQuery();

        return new FlowDeckThreadMutationResult(true, true, ReadThreadByIdInTx(connection, v.ThreadId)!);
    }

    private static FlowDeckTurnStartRequest ValidateTurnStart(FlowDeckTurnStartRequest request) =>
        request with
        {
            ThreadId = RequireNonEmpty(request.ThreadId, "StartFlowDeckTurn requires non-empty \"threadId\".", nameof(request)),
            AgentId = RequireNonEmpty(request.AgentId, "StartFlowDeckTurn requires non-empty \"agentId\".", nameof(request)),
            Role = NormalizeFlowDeckRequiredEnum(request.Role, FlowDeckConstants.ValidTurnRoles, "role"),
            Status = NormalizeFlowDeckRequiredEnum(request.Status, FlowDeckConstants.ValidTurnStatuses, "status"),
            TurnId = string.IsNullOrWhiteSpace(request.TurnId) ? $"fd-turn-{Guid.NewGuid():N}" : request.TurnId.Trim(),
            CommandId = string.IsNullOrWhiteSpace(request.CommandId) ? null : request.CommandId.Trim(),
            SummaryMd = request.SummaryMd?.Trim() ?? string.Empty,
        };

    private FlowDeckTurnMutationResult StartTurnInTx(SqliteConnection connection, FlowDeckTurnStartRequest v)
    {
        var workspaceExplicit = !string.IsNullOrWhiteSpace(v.WorkspaceId);
        var normalizedWs = PathPatternMatcher.NormalizeWorkspaceId(v.WorkspaceId);

        if (v.CommandId is not null)
        {
            var existingByCmd = ReadTurnByCommandIdInTx(connection, v.CommandId);
            if (existingByCmd is not null)
            {
                if (!string.Equals(existingByCmd.ThreadId, v.ThreadId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"FlowDeck command '{v.CommandId}' is already bound to thread '{existingByCmd.ThreadId}', not '{v.ThreadId}'.");
                }

                if (workspaceExplicit && !WorkspaceIdAliases.AreEquivalent(existingByCmd.WorkspaceId, normalizedWs))
                {
                    throw new InvalidOperationException(
                        $"FlowDeck command '{v.CommandId}' is already bound to workspace '{existingByCmd.WorkspaceId}', not '{normalizedWs}'.");
                }

                return new FlowDeckTurnMutationResult(true, Deduplicated: true, existingByCmd);
            }
        }

        var thread = ReadThreadByIdInTx(connection, v.ThreadId);
        if (thread is null)
        {
            var autoTitle = v.ThreadTitle?.Trim() is { Length: > 0 } t ? t : $"Thread {v.ThreadId}";
            thread = EnsureThreadInTx(connection, (v.ThreadId, normalizedWs, workspaceExplicit, autoTitle, null, "open")).Thread;
        }
        else if (workspaceExplicit && !WorkspaceIdAliases.AreEquivalent(thread.WorkspaceId, normalizedWs))
        {
            throw new InvalidOperationException(
                $"FlowDeck thread '{v.ThreadId}' belongs to workspace '{thread.WorkspaceId}', not '{normalizedWs}'.");
        }

        var nowIso = FormatUtc(_timeProvider.GetUtcNow());
        var seq = IncrementThreadSeqInTx(connection, thread.Id, nowIso);

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO flowdeck_turns (
                id, thread_id, workspace_id, seq, role, agent_id, family, model, adapter, status,
                command_id, worktree_slug, exit_code, summary_md, bus_message_id, created_at_utc, updated_at_utc)
            VALUES (
                @id, @threadId, @workspaceId, @seq, @role, @agentId, @family, @model, @adapter, @status,
                @commandId, @worktreeSlug, NULL, @summaryMd, @busMessageId, @createdAt, @updatedAt)
            """;
        insert.Parameters.AddWithValue(ParamId, v.TurnId!);
        insert.Parameters.AddWithValue("@threadId", thread.Id);
        insert.Parameters.AddWithValue(ParamWorkspaceId, thread.WorkspaceId);
        insert.Parameters.AddWithValue("@seq", seq);
        insert.Parameters.AddWithValue(ParamRole, v.Role);
        insert.Parameters.AddWithValue("@agentId", v.AgentId);
        insert.Parameters.AddWithValue("@family", (object?)NormalizeOptionalText(v.Family) ?? DBNull.Value);
        insert.Parameters.AddWithValue("@model", (object?)NormalizeOptionalText(v.Model) ?? DBNull.Value);
        insert.Parameters.AddWithValue("@adapter", (object?)NormalizeOptionalText(v.Adapter) ?? DBNull.Value);
        insert.Parameters.AddWithValue(ParamStatus, v.Status);
        insert.Parameters.AddWithValue("@commandId", (object?)v.CommandId ?? DBNull.Value);
        insert.Parameters.AddWithValue("@worktreeSlug", (object?)NormalizeOptionalText(v.WorktreeSlug) ?? DBNull.Value);
        insert.Parameters.AddWithValue("@summaryMd", v.SummaryMd ?? string.Empty);
        insert.Parameters.AddWithValue("@busMessageId", (object?)v.BusMessageId ?? DBNull.Value);
        insert.Parameters.AddWithValue(ParamCreatedAt, nowIso);
        insert.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        insert.ExecuteNonQuery();

        if (v.CommandId is not null)
        {
            var hash = string.IsNullOrWhiteSpace(v.PayloadHash)
                ? ComputeSha256Hex($"{thread.Id}|{v.AgentId}|{v.Role}|{v.SummaryMd}")
                : v.PayloadHash.Trim();
            UpsertFlowDeckCommandInTx(
                connection,
                v.CommandId,
                "start_turn",
                thread.WorkspaceId,
                v.AgentId,
                string.IsNullOrWhiteSpace(v.Origin) ? "store" : v.Origin.Trim(),
                hash,
                "created",
                nowIso);
        }

        return new FlowDeckTurnMutationResult(true, Deduplicated: false, ReadTurnByIdInTx(connection, v.TurnId!));
    }

    private FlowDeckTurnMutationResult CompleteTurnInTx(
        SqliteConnection connection,
        string turnId,
        string status,
        FlowDeckTurnCompleteRequest req)
    {
        var existing = ReadTurnByIdInTx(connection, turnId);
        if (existing is null)
        {
            return new FlowDeckTurnMutationResult(false, false, null, "not_found");
        }

        if (FlowDeckConstants.ValidTerminalTurnStatuses.Contains(existing.Status))
        {
            throw new InvalidOperationException(
                $"FlowDeck turn '{turnId}' is already finalized in terminal status '{existing.Status}' and cannot be mutated.");
        }

        var nowIso = FormatUtc(_timeProvider.GetUtcNow());
        using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE flowdeck_turns
            SET status = @status,
                exit_code = COALESCE(@exitCode, exit_code),
                summary_md = CASE WHEN @hasSummary = 1 THEN @summaryMd ELSE summary_md END,
                bus_message_id = COALESCE(@busMessageId, bus_message_id),
                worktree_slug = COALESCE(@worktreeSlug, worktree_slug),
                updated_at_utc = @updatedAt
            WHERE id = @id;
            UPDATE flowdeck_threads SET updated_at_utc = @updatedAt WHERE id = @threadId;
            """;
        update.Parameters.AddWithValue(ParamStatus, status);
        update.Parameters.AddWithValue("@exitCode", (object?)req.ExitCode ?? DBNull.Value);
        update.Parameters.AddWithValue("@hasSummary", req.SummaryMd is not null ? 1 : 0);
        update.Parameters.AddWithValue("@summaryMd", req.SummaryMd?.Trim() ?? string.Empty);
        update.Parameters.AddWithValue("@busMessageId", (object?)req.BusMessageId ?? DBNull.Value);
        update.Parameters.AddWithValue("@worktreeSlug", (object?)NormalizeOptionalText(req.WorktreeSlug) ?? DBNull.Value);
        update.Parameters.AddWithValue(ParamUpdatedAt, nowIso);
        update.Parameters.AddWithValue(ParamId, turnId);
        update.Parameters.AddWithValue("@threadId", existing.ThreadId);
        update.ExecuteNonQuery();

        return new FlowDeckTurnMutationResult(true, false, ReadTurnByIdInTx(connection, turnId));
    }

    private static FlowDeckThreadRecord? ReadThreadByIdInTx(SqliteConnection connection, string threadId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {FlowDeckThreadColumns} FROM flowdeck_threads WHERE id = @id LIMIT 1";
        cmd.Parameters.AddWithValue(ParamId, threadId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapFlowDeckThread(reader) : null;
    }

    private static FlowDeckTurnRecord? ReadTurnByIdInTx(SqliteConnection connection, string turnId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {FlowDeckTurnColumns} FROM flowdeck_turns WHERE id = @id LIMIT 1";
        cmd.Parameters.AddWithValue(ParamId, turnId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapFlowDeckTurn(reader) : null;
    }

    private static FlowDeckTurnRecord? ReadTurnByCommandIdInTx(SqliteConnection connection, string commandId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {FlowDeckTurnColumns} FROM flowdeck_turns WHERE command_id = @commandId LIMIT 1";
        cmd.Parameters.AddWithValue("@commandId", commandId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? MapFlowDeckTurn(reader) : null;
    }

    private static FlowDeckThreadRecord MapFlowDeckThread(SqliteDataReader r) =>
        new(
            Id: r.GetString(0),
            WorkspaceId: r.GetString(1),
            Title: r.GetString(2),
            IssueNumber: GetNullableInt32(r, 3),
            Status: r.GetString(4),
            CreatedAtUtc: ParseUtcOrMin(r.GetString(5)),
            UpdatedAtUtc: ParseUtcOrMin(r.GetString(6)),
            LastSeq: r.GetInt64(7));

    private static FlowDeckTurnRecord MapFlowDeckTurn(SqliteDataReader r) =>
        new(
            Id: r.GetString(0),
            ThreadId: r.GetString(1),
            WorkspaceId: r.GetString(2),
            Seq: r.GetInt64(3),
            Role: r.GetString(4),
            AgentId: r.GetString(5),
            Family: GetNullableString(r, 6),
            Model: GetNullableString(r, 7),
            Adapter: GetNullableString(r, 8),
            Status: r.GetString(9),
            CommandId: GetNullableString(r, 10),
            WorktreeSlug: GetNullableString(r, 11),
            ExitCode: GetNullableInt32(r, 12),
            SummaryMd: r.GetString(13),
            BusMessageId: GetNullableInt64(r, 14),
            CreatedAtUtc: ParseUtcOrMin(r.GetString(15)),
            UpdatedAtUtc: ParseUtcOrMin(r.GetString(16)));
}

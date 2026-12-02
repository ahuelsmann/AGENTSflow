using Microsoft.Data.Sqlite;
using AGENTSflow.SwarmBus.Core.Contracts;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    public SwarmInboxResult GetInbox(
        string agent = AllRecipient,
        bool unreadOnly = true,
        int limit = 20,
        string? workspaceId = null)
    {
        var (normalizedAgent, clampedLimit, allWorkspaces, normalizedWorkspace, includeAllRecipients) =
            NormalizeInboxQuery(agent, limit, workspaceId);

        var messages = ExecuteRead(connection =>
            ReadInboxMessages(connection, allWorkspaces, normalizedWorkspace, includeAllRecipients, normalizedAgent, unreadOnly, clampedLimit));

        return new SwarmInboxResult(
            Agent: normalizedAgent,
            WorkspaceId: normalizedWorkspace,
            UnreadOnly: unreadOnly,
            Count: messages.Count,
            Messages: messages);
    }

    public async Task<SwarmInboxResult> GetInboxAsync(
        string agent = AllRecipient,
        bool unreadOnly = true,
        int limit = 20,
        string? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (normalizedAgent, clampedLimit, allWorkspaces, normalizedWorkspace, includeAllRecipients) =
            NormalizeInboxQuery(agent, limit, workspaceId);

        var messages = await ExecuteReadAsync(
            connection => ReadInboxMessages(connection, allWorkspaces, normalizedWorkspace, includeAllRecipients, normalizedAgent, unreadOnly, clampedLimit),
            cancellationToken).ConfigureAwait(false);

        return new SwarmInboxResult(
            Agent: normalizedAgent,
            WorkspaceId: normalizedWorkspace,
            UnreadOnly: unreadOnly,
            Count: messages.Count,
            Messages: messages);
    }

    public SwarmAckResult AckMessage(long messageId, string agent, string? reply = null)
    {
        if (messageId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(messageId), "bus_ack requires positive \"message_id\".");
        }

        var normalizedAgent = RequireNonEmpty(agent, "bus_ack requires non-empty \"agent\".", nameof(agent));
        var trimmedReply = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();

        var ackInfo = ExecuteInImmediateTransaction(connection =>
            MarkMessageAckedInTx(connection, messageId, normalizedAgent));

        SwarmSendResult? replyResult = null;
        if (trimmedReply is not null)
        {
            replyResult = SendMessage(new SwarmSendRequest(
                From: normalizedAgent,
                To: ackInfo.OrigSender,
                Topic: $"re:{ackInfo.OrigTopic}",
                Body: trimmedReply,
                PrNumber: ackInfo.PrNumber,
                IssueNumber: ackInfo.IssueNumber,
                ReplyToId: messageId,
                WorkspaceId: ackInfo.WorkspaceId));
        }

        return new SwarmAckResult(
            Ok: true,
            AckedMessageId: messageId,
            AckedBy: normalizedAgent,
            AckedAtUtc: ackInfo.AckedAt,
            ReplyMessage: replyResult);
    }

    public async Task<SwarmAckResult> AckMessageAsync(
        long messageId,
        string agent,
        string? reply = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (messageId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(messageId), "bus_ack requires positive \"message_id\".");
        }

        var normalizedAgent = RequireNonEmpty(agent, "bus_ack requires non-empty \"agent\".", nameof(agent));
        var trimmedReply = string.IsNullOrWhiteSpace(reply) ? null : reply.Trim();

        var ackInfo = await ExecuteInImmediateTransactionAsync(
            connection => MarkMessageAckedInTx(connection, messageId, normalizedAgent),
            cancellationToken).ConfigureAwait(false);

        SwarmSendResult? replyResult = null;
        if (trimmedReply is not null)
        {
            replyResult = await SendMessageAsync(new SwarmSendRequest(
                From: normalizedAgent,
                To: ackInfo.OrigSender,
                Topic: $"re:{ackInfo.OrigTopic}",
                Body: trimmedReply,
                PrNumber: ackInfo.PrNumber,
                IssueNumber: ackInfo.IssueNumber,
                ReplyToId: messageId,
                WorkspaceId: ackInfo.WorkspaceId), cancellationToken).ConfigureAwait(false);
        }

        return new SwarmAckResult(
            Ok: true,
            AckedMessageId: messageId,
            AckedBy: normalizedAgent,
            AckedAtUtc: ackInfo.AckedAt,
            ReplyMessage: replyResult);
    }

    private static (string Agent, int Limit, bool AllWorkspaces, string WorkspaceId, bool AllRecipients) NormalizeInboxQuery(
        string agent,
        int limit,
        string? workspaceId)
    {
        var normalizedAgent = string.IsNullOrWhiteSpace(agent) ? AllRecipient : agent.Trim();
        var clampedLimit = Math.Clamp(limit, 1, 100);
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(workspaceId);
        var includeAllRecipients = normalizedAgent.Equals(AllRecipient, StringComparison.OrdinalIgnoreCase) ||
                                   normalizedAgent == AllWildcard;
        return (normalizedAgent, clampedLimit, allWorkspaces, normalizedWorkspace, includeAllRecipients);
    }

    private static (
        string Agent,
        long SinceId,
        int TimeoutMs,
        int Limit,
        bool AllWorkspaces,
        string WorkspaceId,
        bool AllRecipients) ValidateWaitRequest(SwarmWaitRequest request)
    {
        var normalizedAgent = RequireNonEmpty(request.Agent, "bus_wait requires non-empty \"agent\".", nameof(request));
        var sinceId = Math.Max(0, request.SinceId);
        var timeoutMs = Math.Clamp(request.TimeoutMs, SwarmBusConstants.MinWaitTimeoutMs, SwarmBusConstants.MaxWaitTimeoutMs);
        var clampedLimit = Math.Clamp(request.Limit, 1, 100);
        var (allWorkspaces, normalizedWorkspace) = ResolveWorkspaceFilter(request.WorkspaceId);
        var includeAllRecipients = !request.MentionsOnly &&
                                   (normalizedAgent.Equals(AllRecipient, StringComparison.OrdinalIgnoreCase) ||
                                    normalizedAgent == AllWildcard);

        return (normalizedAgent, sinceId, timeoutMs, clampedLimit, allWorkspaces, normalizedWorkspace, includeAllRecipients);
    }

    private static (List<SwarmMessageEnvelope> Messages, bool HasMore) ReadWaitMessagesBatch(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        bool includeAllRecipients,
        string normalizedAgent,
        int clampedLimit,
        long sinceId)
    {
        var rows = ReadInboxMessages(
            connection,
            allWorkspaces,
            workspaceId,
            includeAllRecipients,
            normalizedAgent,
            unreadOnly: true,
            limit: clampedLimit + 1,
            sinceId: sinceId,
            ascending: true);

        var hasMore = rows.Count > clampedLimit;
        if (hasMore)
        {
            rows.RemoveRange(clampedLimit, rows.Count - clampedLimit);
        }

        return (rows, hasMore);
    }

    private static List<SwarmMessageEnvelope> ReadInboxMessages(
        SqliteConnection connection,
        bool allWorkspaces,
        string workspaceId,
        bool includeAllRecipients,
        string normalizedAgent,
        bool unreadOnly,
        int limit,
        long sinceId = 0,
        bool ascending = false)
    {
        using var cmd = connection.CreateCommand();
        var orderDirection = ascending ? "ASC" : "DESC";
        cmd.CommandText = $"""
            SELECT id, workspace_id, created_at_utc, sender, recipient, topic, body,
                   pr_number, issue_number, priority, reply_to_id, status,
                   acked_by, acked_at_utc, state, wake_ok, wake_state, wake_attempt_expires_at_utc
            FROM messages
            WHERE (@allWorkspaces = 1 OR workspace_id IN (@workspaceId, @workspaceIdAlias1, @workspaceIdAlias2))
              AND (@allRecipients = 1 OR lower(recipient) = lower(@agent) OR lower(recipient) = 'all')
              AND (@unreadOnly = 0 OR status = 'unread')
              AND (@sinceId <= 0 OR id > @sinceId)
            ORDER BY id {orderDirection}
            LIMIT @limit
            """;
        cmd.Parameters.AddWithValue(ParamAllWorkspaces, allWorkspaces ? 1 : 0);
        AddWorkspaceIdParameters(cmd, workspaceId);
        cmd.Parameters.AddWithValue(ParamAllRecipients, includeAllRecipients ? 1 : 0);
        cmd.Parameters.AddWithValue(ParamAgent, normalizedAgent);
        cmd.Parameters.AddWithValue(ParamUnreadOnly, unreadOnly ? 1 : 0);
        cmd.Parameters.AddWithValue("@sinceId", sinceId);
        cmd.Parameters.AddWithValue(ParamLimit, limit);
        return ReadMessages(cmd);
    }

    private (string WorkspaceId, string OrigSender, string OrigTopic, int? PrNumber, int? IssueNumber, DateTimeOffset AckedAt) MarkMessageAckedInTx(
        SqliteConnection connection,
        long messageId,
        string normalizedAgent)
    {
        using var selectCmd = connection.CreateCommand();
        selectCmd.CommandText = """
            SELECT id, workspace_id, sender, topic, pr_number, issue_number
            FROM messages
            WHERE id = @id
            """;
        selectCmd.Parameters.AddWithValue(ParamId, messageId);

        using var reader = selectCmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException($"Message #{messageId} not found.");
        }

        var workspaceId = GetStringOrDefault(reader, 1, SwarmBusConstants.DefaultWorkspaceId);
        var origSender = reader.GetString(2);
        var origTopic = reader.GetString(3);
        var prNumber = GetNullableInt32(reader, 4);
        var issueNumber = GetNullableInt32(reader, 5);
        reader.Close();

        var ackedAt = _timeProvider.GetUtcNow();
        using var updateCmd = connection.CreateCommand();
        updateCmd.CommandText = """
            UPDATE messages
            SET status = 'acked', acked_by = @agent, acked_at_utc = @ackedAt
            WHERE id = @id
            """;
        updateCmd.Parameters.AddWithValue(ParamAgent, normalizedAgent);
        updateCmd.Parameters.AddWithValue(ParamAckedAt, FormatUtc(ackedAt));
        updateCmd.Parameters.AddWithValue(ParamId, messageId);
        updateCmd.ExecuteNonQuery();

        return (workspaceId, origSender, origTopic, prNumber, issueNumber, ackedAt);
    }

    private static List<SwarmMessageEnvelope> ReadMessages(SqliteCommand cmd)
    {
        var messages = new List<SwarmMessageEnvelope>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            messages.Add(MapMessageEnvelope(reader));
        }

        return messages;
    }

    private static SwarmMessageEnvelope MapMessageEnvelope(SqliteDataReader reader) =>
        new(
            Id: reader.GetInt64(0),
            CreatedAtUtc: ParseUtcOrMin(reader.GetString(2)),
            Sender: reader.GetString(3),
            Recipient: reader.GetString(4),
            Topic: reader.GetString(5),
            Body: reader.GetString(6),
            PrNumber: GetNullableInt32(reader, 7),
            IssueNumber: GetNullableInt32(reader, 8),
            Priority: GetStringOrDefault(reader, 9, NormalPriority),
            ReplyToId: GetNullableInt64(reader, 10),
            Status: GetStringOrDefault(reader, 11, StatusUnread),
            AckedBy: GetNullableString(reader, 12),
            AckedAtUtc: GetNullableUtc(reader, 13),
            State: GetNullableString(reader, 14),
            WakeOk: GetNullableBool(reader, 15),
            WakeState: GetNullableString(reader, 16),
            WakeAttemptExpiresAtUtc: GetNullableUtc(reader, 17),
            WorkspaceId: GetStringOrDefault(reader, 1, SwarmBusConstants.DefaultWorkspaceId));
}

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AGENTSflow.SwarmBus.Core.Contracts;
using Microsoft.Data.Sqlite;

namespace AGENTSflow.SwarmBus.Core.Store;

public sealed partial class SwarmBusStore
{
    /// <summary>
    /// Ensures the additive FlowDeck v2.3 SQLite tables and indexes exist idempotently.
    /// </summary>
    public void EnsureFlowDeckSchema() => EnsureInitialized();

    /// <summary>
    /// Asynchronously ensures the additive FlowDeck v2.3 SQLite tables and indexes exist idempotently.
    /// </summary>
    public Task EnsureFlowDeckSchemaAsync(CancellationToken cancellationToken = default) =>
        EnsureInitializedAsync(cancellationToken);

    internal static void EnsureFlowDeckSchema(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS flowdeck_threads (
              id TEXT PRIMARY KEY,
              workspace_id TEXT NOT NULL,
              title TEXT NOT NULL,
              issue_number INTEGER NULL,
              status TEXT NOT NULL CHECK (status IN ('open','archived')),
              created_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL,
              last_seq INTEGER NOT NULL DEFAULT 0
            );
            """);

        EnsureTableColumns(connection, TableFlowDeckThreads, [
            ("issue_number", "ALTER TABLE flowdeck_threads ADD COLUMN issue_number INTEGER NULL;"),
            ("last_seq", "ALTER TABLE flowdeck_threads ADD COLUMN last_seq INTEGER NOT NULL DEFAULT 0;"),
        ]);

        ExecuteNonQuery(connection, """
            CREATE INDEX IF NOT EXISTS idx_flowdeck_threads_workspace_updated
              ON flowdeck_threads (workspace_id, updated_at_utc DESC);
            """);

        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS flowdeck_turns (
              id TEXT PRIMARY KEY,
              thread_id TEXT NOT NULL,
              workspace_id TEXT NOT NULL,
              seq INTEGER NOT NULL,
              role TEXT NOT NULL CHECK (role IN ('human','orchestrator','agent','system')),
              agent_id TEXT NOT NULL,
              family TEXT NULL,
              model TEXT NULL,
              adapter TEXT NULL,
              status TEXT NOT NULL CHECK (status IN ('queued','running','completed','failed','cancelled')),
              command_id TEXT NULL UNIQUE,
              worktree_slug TEXT NULL,
              exit_code INTEGER NULL,
              summary_md TEXT NOT NULL DEFAULT '',
              bus_message_id INTEGER NULL,
              created_at_utc TEXT NOT NULL,
              updated_at_utc TEXT NOT NULL
            );
            """);

        EnsureTableColumns(connection, TableFlowDeckTurns, [
            ("family", "ALTER TABLE flowdeck_turns ADD COLUMN family TEXT NULL;"),
            ("model", "ALTER TABLE flowdeck_turns ADD COLUMN model TEXT NULL;"),
            ("adapter", "ALTER TABLE flowdeck_turns ADD COLUMN adapter TEXT NULL;"),
            ("command_id", "ALTER TABLE flowdeck_turns ADD COLUMN command_id TEXT NULL;"),
            ("worktree_slug", "ALTER TABLE flowdeck_turns ADD COLUMN worktree_slug TEXT NULL;"),
            ("exit_code", "ALTER TABLE flowdeck_turns ADD COLUMN exit_code INTEGER NULL;"),
            ("summary_md", "ALTER TABLE flowdeck_turns ADD COLUMN summary_md TEXT NOT NULL DEFAULT '';"),
            ("bus_message_id", "ALTER TABLE flowdeck_turns ADD COLUMN bus_message_id INTEGER NULL;"),
        ]);

        ExecuteNonQuery(connection, """
            CREATE UNIQUE INDEX IF NOT EXISTS idx_flowdeck_turns_command_id
              ON flowdeck_turns (command_id) WHERE command_id IS NOT NULL;
            CREATE INDEX IF NOT EXISTS idx_flowdeck_turns_thread_seq
              ON flowdeck_turns (thread_id, seq ASC);
            CREATE INDEX IF NOT EXISTS idx_flowdeck_turns_workspace_updated
              ON flowdeck_turns (workspace_id, updated_at_utc DESC);
            """);

        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS flowdeck_events (
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              thread_id TEXT NOT NULL,
              turn_id TEXT NOT NULL,
              seq INTEGER NOT NULL,
              kind TEXT NOT NULL CHECK (kind IN ('text_delta','tool_call','tool_result','diff','status','error')),
              payload_json TEXT NOT NULL,
              truncated INTEGER NOT NULL DEFAULT 0,
              created_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_flowdeck_events_thread_seq
              ON flowdeck_events (thread_id, seq ASC);
            CREATE INDEX IF NOT EXISTS idx_flowdeck_events_created_at
              ON flowdeck_events (created_at_utc ASC);
            """);

        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS flowdeck_approvals (
              id TEXT PRIMARY KEY,
              workspace_id TEXT NOT NULL,
              thread_id TEXT NULL,
              turn_id TEXT NULL,
              kind TEXT NOT NULL CHECK (kind IN ('plan_approval','escalation','permission_request','round_breaker')),
              requested_by TEXT NOT NULL,
              title TEXT NOT NULL,
              subject_ref TEXT NOT NULL,
              summary_md TEXT NOT NULL,
              payload_json TEXT NOT NULL DEFAULT '{}',
              status TEXT NOT NULL CHECK (status IN ('pending','approved','rejected','expired','superseded')),
              resolved_by TEXT NULL,
              resolved_at_utc TEXT NULL,
              resolution_note TEXT NULL,
              created_at_utc TEXT NOT NULL,
              expires_at_utc TEXT NOT NULL,
              version INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS idx_flowdeck_approvals_workspace_status
              ON flowdeck_approvals (workspace_id, status, created_at_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_flowdeck_approvals_thread_kind_status
              ON flowdeck_approvals (workspace_id, thread_id, kind, status);
            """);

        ExecuteNonQuery(connection, """
            CREATE TABLE IF NOT EXISTS flowdeck_commands (
              command_id TEXT PRIMARY KEY,
              command_kind TEXT NOT NULL,
              workspace_id TEXT NOT NULL,
              actor TEXT NOT NULL,
              origin TEXT NOT NULL,
              payload_hash TEXT NOT NULL,
              result_status TEXT NOT NULL,
              created_at_utc TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_flowdeck_commands_workspace_created
              ON flowdeck_commands (workspace_id, created_at_utc DESC);
            """);
    }

    private static string NormalizeFlowDeckRequiredEnum(string? raw, IReadOnlySet<string> allowed, string fieldName)
    {
        var trimmed = RequireNonEmpty(raw, $"FlowDeck requires non-empty \"{fieldName}\".", fieldName).ToLowerInvariant();
        if (!allowed.Contains(trimmed))
        {
            throw new ArgumentException(
                $"Invalid FlowDeck {fieldName} '{raw}'. Expected one of: {string.Join(", ", allowed)}.",
                fieldName);
        }

        return trimmed;
    }

    private static string? NormalizeFlowDeckOptionalEnum(string? raw, IReadOnlySet<string> allowed, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return NormalizeFlowDeckRequiredEnum(raw, allowed, fieldName);
    }

    internal static (string PayloadJson, bool Truncated) TruncateFlowDeckPayloadUtf8(string? rawPayloadJson)
    {
        var normalized = string.IsNullOrWhiteSpace(rawPayloadJson) ? "{}" : rawPayloadJson;
        var originalBytes = Encoding.UTF8.GetByteCount(normalized);
        if (originalBytes <= FlowDeckConstants.MaxEventPayloadUtf8Bytes)
        {
            return (normalized, false);
        }

        var low = 0;
        var high = Math.Min(normalized.Length, FlowDeckConstants.MaxEventPayloadUtf8Bytes);
        var bestJson = JsonSerializer.Serialize(new
        {
            truncated = true,
            originalBytes,
            preview = string.Empty,
        });

        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var safeLen = mid > 0 && mid < normalized.Length && char.IsHighSurrogate(normalized[mid - 1])
                ? mid - 1
                : mid;

            var candidate = JsonSerializer.Serialize(new
            {
                truncated = true,
                originalBytes,
                preview = normalized[..safeLen],
            });

            if (Encoding.UTF8.GetByteCount(candidate) <= FlowDeckConstants.MaxEventPayloadUtf8Bytes)
            {
                bestJson = candidate;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return (bestJson, true);
    }

    internal static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    private static void UpsertFlowDeckCommandInTx(
        SqliteConnection connection,
        string commandId,
        string commandKind,
        string workspaceId,
        string actor,
        string origin,
        string payloadHash,
        string resultStatus,
        string createdAtIso)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO flowdeck_commands (
                command_id, command_kind, workspace_id, actor, origin, payload_hash, result_status, created_at_utc)
            VALUES (
                @commandId, @commandKind, @workspaceId, @actor, @origin, @payloadHash, @resultStatus, @createdAt);
            """;
        cmd.Parameters.AddWithValue("@commandId", commandId);
        cmd.Parameters.AddWithValue("@commandKind", commandKind);
        cmd.Parameters.AddWithValue(ParamWorkspaceId, workspaceId);
        cmd.Parameters.AddWithValue("@actor", actor);
        cmd.Parameters.AddWithValue("@origin", origin);
        cmd.Parameters.AddWithValue("@payloadHash", payloadHash);
        cmd.Parameters.AddWithValue("@resultStatus", resultStatus);
        cmd.Parameters.AddWithValue(ParamCreatedAt, createdAtIso);
        cmd.ExecuteNonQuery();
    }

    private static FlowDeckCommandRecord? ReadFlowDeckCommandInTx(SqliteConnection connection, string commandId)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT command_id, command_kind, workspace_id, actor, origin, payload_hash, result_status, created_at_utc
            FROM flowdeck_commands
            WHERE command_id = @commandId
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("@commandId", commandId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new FlowDeckCommandRecord(
            CommandId: reader.GetString(0),
            CommandKind: reader.GetString(1),
            WorkspaceId: reader.GetString(2),
            Actor: reader.GetString(3),
            Origin: reader.GetString(4),
            PayloadHash: reader.GetString(5),
            ResultStatus: reader.GetString(6),
            CreatedAtUtc: ParseUtcOrMin(reader.GetString(7)));
    }
}

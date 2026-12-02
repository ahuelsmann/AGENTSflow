using System.Text.Json.Nodes;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class CliRunner
{
    private static bool TryMapFlowDeckSubcommand(
        string subcommand,
        Dictionary<string, List<string>> flags,
        out string toolName,
        out JsonObject args)
    {
        args = new JsonObject();

        switch (subcommand)
        {
            case "flowdeck-event-append":
            case "flowdeck_event_append":
                CopyOptionalString(flags, args, "workspace-id", "workspace_id", "workspace_id");
                CopyOptionalString(flags, args, "thread-id", "thread_id", "thread_id");
                CopyOptionalString(flags, args, "turn-id", "turn_id", "turn_id");
                CopyOptionalString(flags, args, "agent", "agent", "agent-id", "agent_id");
                CopyOptionalString(flags, args, "role", "role");
                CopyOptionalString(flags, args, "thread-title", "thread_title", "title");
                CopyOptionalString(flags, args, "issue-number", "issue_number", "issue");
                CopyOptionalString(flags, args, "family", "family");
                CopyOptionalString(flags, args, "model", "model");
                CopyOptionalString(flags, args, "adapter", "adapter");
                CopyOptionalString(flags, args, "command-id", "command_id", "command_id");
                CopyOptionalString(flags, args, "worktree-slug", "worktree_slug", "worktree_slug");
                CopyOptionalString(flags, args, "turn-status", "turn_status", "turn_status");
                CopyOptionalString(flags, args, "exit-code", "exit_code", "exit_code");
                CopyOptionalString(flags, args, "summary-md", "summary_md", "summary_md");
                CopyOptionalString(flags, args, "bus-message-id", "bus_message_id", "bus_message_id");
                CopyOptionalString(flags, args, "kind", "kind");
                CopyOptionalString(flags, args, "payload-json", "payload_json", "payload", "payload_json");
                toolName = "flowdeck_event_append";
                return true;

            case "flowdeck-approval-request":
            case "flowdeck_approval_request":
                args["action"] = GetSingle(flags, "action") ?? "request";
                CopyOptionalString(flags, args, "workspace-id", "workspace_id", "workspace_id");
                CopyOptionalString(flags, args, "approval-id", "approval_id", "id", "approval_id");
                CopyOptionalString(flags, args, "thread-id", "thread_id", "thread_id");
                CopyOptionalString(flags, args, "turn-id", "turn_id", "turn_id");
                CopyOptionalString(flags, args, "kind", "kind");
                CopyOptionalString(flags, args, "requested-by", "requested_by", "agent", "requested_by");
                CopyOptionalString(flags, args, "title", "title");
                CopyOptionalString(flags, args, "subject-ref", "subject_ref", "subject_ref");
                CopyOptionalString(flags, args, "summary-md", "summary_md", "summary_md");
                CopyOptionalString(flags, args, "payload-json", "payload_json", "payload", "payload_json");
                CopyOptionalString(flags, args, "ttl-minutes", "ttl_minutes", "ttl_minutes");
                CopyOptionalString(flags, args, "status", "status");
                CopyOptionalString(flags, args, "limit", "limit");
                toolName = "flowdeck_approval_request";
                return true;

            default:
                toolName = string.Empty;
                return false;
        }
    }
}

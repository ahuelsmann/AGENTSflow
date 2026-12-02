using System.Text.Json.Nodes;

namespace AGENTSflow.SwarmBus.Mcp;

internal static partial class SwarmBusToolCatalog
{
    private static JsonObject[] BuildFlowDeckToolDefinitions() =>
    [
        Tool(
            "flowdeck_event_append",
            "Ensure a FlowDeck thread/turn and append a structured live event (text_delta, tool_call, tool_result, diff, status, error).",
            new JsonObject
            {
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default')."),
                ["thread_id"] = StringProp("FlowDeck thread identifier."),
                ["turn_id"] = StringProp("Optional existing or caller-assigned FlowDeck turn identifier."),
                ["agent"] = StringProp("Active agent/worker identifier (alias: agent_id; required when starting a new turn)."),
                ["role"] = EnumProp(["orchestrator", "agent", "system"], "agent"),
                ["thread_title"] = StringProp("Optional thread title when creating a new thread (alias: title)."),
                ["issue_number"] = IntProp("Optional linked GitHub issue number when ensuring the thread."),
                ["family"] = StringProp("Optional model family, e.g. openai, claude, gemini."),
                ["model"] = StringProp("Optional model identifier."),
                ["adapter"] = StringProp("Optional runtime adapter identifier."),
                ["command_id"] = StringProp("Optional idempotency key when starting a new turn."),
                ["worktree_slug"] = StringProp("Optional isolated git worktree slug."),
                ["turn_status"] = EnumProp(["running", "completed", "failed", "cancelled"], null),
                ["exit_code"] = IntProp("Optional process exit code when completing a turn."),
                ["summary_md"] = StringProp("Optional Markdown turn summary."),
                ["bus_message_id"] = IntProp("Optional correlated SwarmBus message ID."),
                ["kind"] = EnumProp(["text_delta", "tool_call", "tool_result", "diff", "status", "error"], null),
                ["payload"] = new JsonObject
                {
                    ["description"] = "Structured JSON object or JSON string event payload (capped at 64 KiB UTF-8)."
                },
                ["payload_json"] = StringProp("Optional pre-serialized JSON payload string (capped at 64 KiB UTF-8).")
            },
            ["thread_id", "kind"]),

        Tool(
            "flowdeck_approval_request",
            "Submit a FlowDeck human-gate approval card (plan_approval, escalation, permission_request, round_breaker) or inspect approval status. Agents can never resolve approvals.",
            new JsonObject
            {
                ["action"] = EnumProp(["request", "status"], "request"),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for status list)."),
                ["approval_id"] = StringProp("Optional approval ID (custom ID on request, or target ID on status)."),
                ["thread_id"] = StringProp("Optional associated FlowDeck thread identifier."),
                ["turn_id"] = StringProp("Optional associated FlowDeck turn identifier."),
                ["kind"] = EnumProp(["plan_approval", "escalation", "permission_request", "round_breaker"], null),
                ["requested_by"] = StringProp("Requesting agent identifier (alias: agent; required for request)."),
                ["title"] = StringProp("Concise human-facing approval card title (required for request)."),
                ["subject_ref"] = StringProp("Exact subject digest/SHA/plan ref guarded against stale approval (required for request)."),
                ["summary_md"] = StringProp("Markdown summary presented to the human operator (required for request)."),
                ["payload"] = new JsonObject
                {
                    ["description"] = "Optional structured metadata JSON object or JSON string."
                },
                ["payload_json"] = StringProp("Optional pre-serialized metadata JSON string."),
                ["ttl_minutes"] = IntProp("Approval expiry TTL in minutes (1..10080).", 120),
                ["status"] = EnumProp(["pending", "approved", "rejected", "expired", "superseded"], null),
                ["limit"] = IntProp("Maximum approvals to return when listing status (1..200).", 50)
            },
            ["action"])
    ];
}

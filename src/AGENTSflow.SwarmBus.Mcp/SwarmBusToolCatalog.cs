using System.Text.Json.Nodes;

namespace AGENTSflow.SwarmBus.Mcp;

/// <summary>
/// MCP tool definitions and JSON schemas exposed by <c>agentsflow-swarm-bus-mcp</c>.
/// </summary>
internal static partial class SwarmBusToolCatalog
{
    public static JsonArray BuildToolDefinitions() =>
    [
        Tool(
            "bus_send",
            "Send a cross-tool message via MOBAi Swarm Bus to another standing agent or @all (Claude, Codex, Antigravity, Watchdog).",
            new JsonObject
            {
                ["from"] = StringProp("Sender identifier, e.g. claude-opus, codex, antigravity-gemini, antigravity-opus."),
                ["to"] = StringProp("Recipient identifier (claude-opus, codex, antigravity-gemini, antigravity-opus, or all)."),
                ["topic"] = StringProp("Short topic tag, e.g. design-go, review-pass, sonar-finding, lock-handoff."),
                ["body"] = StringProp("Concise message body with exact SHA/files/decision."),
                ["pr"] = IntProp("Optional PR number."),
                ["issue"] = IntProp("Optional GitHub issue number."),
                ["priority"] = new JsonObject
                {
                    ["type"] = "string",
                    ["enum"] = new JsonArray("low", "normal", "high", "urgent"),
                    ["default"] = "normal"
                },
                ["reply_to"] = IntProp("Optional parent bus message id."),
                ["state"] = StringProp("Optional deduplication state key."),
                ["wake"] = BoolProp("If true and recipient includes codex or all, triggers live steering / wake dispatch.", false),
                ["codex_thread_id"] = StringProp("Optional override Codex thread ID when wake is true."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default').")
            },
            ["from", "to", "topic", "body"]),

        Tool(
            "bus_inbox",
            "Read unread (or recent) cross-tool messages addressed to the specified agent or all.",
            new JsonObject
            {
                ["agent"] = StringProp("Recipient agent id, e.g. claude-opus, codex, antigravity-gemini."),
                ["unread_only"] = BoolProp("When true, returns only unread messages.", true),
                ["limit"] = IntProp("Maximum messages to return (1..100).", 20),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for all).")
            },
            ["agent"]),

        Tool(
            "bus_ack",
            "Acknowledge a Swarm Bus message as processed and optionally send a threaded reply to the sender.",
            new JsonObject
            {
                ["message_id"] = IntProp("ID of the message to acknowledge."),
                ["agent"] = StringProp("Agent acknowledging the message."),
                ["reply"] = StringProp("Optional reply body sent back to original sender.")
            },
            ["message_id", "agent"]),

        Tool(
            "bus_locks",
            "Claim, release, or list active cross-tool path locks to prevent overlapping edits across Claude, Codex, and Antigravity.",
            new JsonObject
            {
                ["action"] = EnumProp(["list", "claim", "release"], "list"),
                ["agent"] = StringProp("Owning agent identifier."),
                ["paths"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Repo-relative locked area paths/prefixes."
                },
                ["pr"] = IntProp("Optional associated PR number."),
                ["ttl_minutes"] = IntProp("Lease duration in minutes (5..1440).", 120),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default').")
            },
            ["action"]),

        Tool(
            "bus_review_claim",
            "Manage single-holder review leases per (workspace_id, pr_number, head_sha, role) with expiration, completion, release, and listing.",
            new JsonObject
            {
                ["action"] = EnumProp(["claim", "complete", "release", "list"], "claim"),
                ["agent"] = StringProp("Reviewing agent identifier."),
                ["pr_number"] = IntProp("Pull request number."),
                ["head_sha"] = StringProp("Exact 40-char hex PR head commit SHA."),
                ["role"] = EnumProp(["companion", "final", "creative-verification"], null),
                ["ttl_minutes"] = IntProp("Lease duration in minutes for claim (1..1440).", 60),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default')."),
                ["writer_families"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Complete list of writer model families/models that edited this change (Hard Invariant #1)."
                },
                ["reviewer_family"] = StringProp("Declaring reviewer family (Anthropic, OpenAI, or Google)."),
                ["reviewer_model"] = StringProp("Exact allowlisted Frontier reviewer model ID/display name (Hard Invariant #2)."),
                ["risk_class"] = EnumProp(["H", "M", "L"], null),
                ["verdict"] = EnumProp(["pass", "approved", "findings", "blocked"], null)
            },
            ["action"]),

        Tool(
            "bus_queue",
            "Coordinate Ready work queue claims, lease renewals/resumes, releases, guarded completions, Watchdog sync, and metadata.",
            new JsonObject
            {
                ["action"] = EnumProp(["list", "next", "resume", "release", "done", "upsert", "sync-meta"], "list"),
                ["agent"] = StringProp("Claiming, resuming, or releasing agent identifier."),
                ["owner"] = StringProp("Owning agent identifier (for resume; falls back to agent)."),
                ["issue_number"] = IntProp("GitHub issue number."),
                ["title"] = StringProp("Issue title (for upsert)."),
                ["priority"] = IntProp("Numeric priority (0=P0 .. 3=P3)."),
                ["risk_class"] = StringProp("Risk class (H, M, or L)."),
                ["status"] = EnumProp(["queued", "claimed", "done", "removed"], null),
                ["expected_status"] = EnumProp(["queued", "claimed", "done", "removed"], null),
                ["expected_owner"] = StringProp("Atomic guard for done: expected claimed_by owner."),
                ["claimed_before_utc"] = StringProp("Atomic guard for done: ISO-8601 UTC upper bound for claimed_at_utc."),
                ["meta_key"] = StringProp("Metadata key (for sync-meta), e.g. code_wip."),
                ["meta_value"] = StringProp("Metadata value (for sync-meta)."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default').")
            },
            ["action"]),

        Tool(
            "bus_status",
            "Inspect live Swarm Bus summary: unread counts, active cross-tool path locks, and recent messages.",
            new JsonObject
            {
                ["limit"] = IntProp("Maximum recent messages to include (1..50).", 15),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for all).")
            },
            []),

        Tool(
            "bus_wait",
            "Zero-token blocking wait for unread Swarm Bus messages newer than since_id using FileSystemWatcher with 250ms fallback polling.",
            new JsonObject
            {
                ["agent"] = StringProp("Recipient agent id waiting for messages."),
                ["since_id"] = IntProp("Return unread messages with id > since_id.", 0),
                ["mentions_only"] = BoolProp("When true, restricts to exact recipient + 'all' even for wildcard queries.", false),
                ["timeout_ms"] = IntProp("Maximum wait duration in milliseconds (1..120000).", 30_000),
                ["limit"] = IntProp("Maximum unread messages to return (1..100).", 20),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for all).")
            },
            ["agent"]),

        Tool(
            "bus_start_work",
            "Single-roundtrip startup: optionally claim path locks, fetch unread inbox messages, and inspect active foreign locks.",
            new JsonObject
            {
                ["agent"] = StringProp("Agent starting work."),
                ["paths"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Optional repo-relative paths/patterns to claim atomically."
                },
                ["pr"] = IntProp("Optional associated PR number."),
                ["ttl_minutes"] = IntProp("Lock lease duration in minutes (5..1440).", 120),
                ["message_limit"] = IntProp("Maximum unread inbox messages to return (1..100).", 20),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default').")
            },
            ["agent"]),

        Tool(
            "bus_finish_work",
            "Single-roundtrip completion: release agent path locks, idle or unregister agent session, and update project_state lifecycle_phase ('done' or 'review') atomically.",
            new JsonObject
            {
                ["agent"] = StringProp("Agent finishing work."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default')."),
                ["paths"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Optional repo-relative locked paths to release (defaults to all locks held by agent)."
                },
                ["pr"] = IntProp("Optional associated PR number filter for lock release."),
                ["lifecycle_phase"] = EnumProp(["done", "review"], "done"),
                ["decision"] = StringProp("Optional architectural/completion decision to append to project_state."),
                ["current_slice"] = StringProp("Optional updated current_slice label."),
                ["session_action"] = EnumProp(["idle", "unregister"], "idle"),
                ["release_lead"] = BoolProp("When true, releases the active lead baton if owned by agent or expired.", true),
                ["expected_session_id"] = StringProp("Optional fencing guard: only completes if the registered session_id matches.")
            },
            ["agent"]),

        Tool(
            "bus_sessions",
            "Register, heartbeat, unregister, or list live 3x3 agent sessions scoped by workspace.",
            new JsonObject
            {
                ["action"] = EnumProp(["list", "register", "heartbeat", "unregister"], "list"),
                ["agent"] = StringProp("Agent identifier, e.g. claude-opus, codex, antigravity-gemini."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for list)."),
                ["session_id"] = StringProp("Agent session or Codex thread ID for workspace-scoped wake routing."),
                ["tool"] = StringProp("Tool/IDE identifier, e.g. claude-code, codex-cli, antigravity."),
                ["model"] = StringProp("Active model identifier."),
                ["state"] = EnumProp(["idle", "planning", "building", "testing", "reviewing"], null),
                ["activity"] = StringProp("Short description of current live activity."),
                ["issue_number"] = IntProp("Optional associated GitHub issue number."),
                ["branch"] = StringProp("Optional active git branch name."),
                ["ttl_minutes"] = IntProp("Heartbeat activity TTL in minutes (1..1440).", 15)
            },
            ["action"]),

        Tool(
            "bus_project_sync",
            "Synchronize shared workspace project memory, Lead-on-Input turn claims, decisions, sessions, queued ideas, and unread messages.",
            new JsonObject
            {
                ["action"] = EnumProp(["get", "claim-turn", "update", "list"], "get"),
                ["agent"] = StringProp("Agent claiming a turn, updating state, or filtering unread messages."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for list)."),
                ["active_goal"] = StringProp("Current high-level workspace goal."),
                ["current_slice"] = StringProp("Current slice or focus label."),
                ["decision"] = StringProp("Single architectural/plan decision to append (capped at 20)."),
                ["decisions"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Full replacement decisions list for update (capped at 20)."
                },
                ["release_lead"] = BoolProp("When true on update, releases the active lead baton if owned by agent or expired.", false),
                ["ttl_minutes"] = IntProp("Lead turn lease duration in minutes (1..240).", 30),
                ["session_id"] = StringProp("Optional session/thread ID to touch on claim-turn."),
                ["tool"] = StringProp("Optional tool identifier to touch on claim-turn."),
                ["model"] = StringProp("Optional model identifier to touch on claim-turn."),
                ["state"] = EnumProp(["idle", "planning", "building", "testing", "reviewing"], null),
                ["activity"] = StringProp("Optional live activity to touch on claim-turn."),
                ["issue_number"] = IntProp("Optional associated issue number to touch on claim-turn."),
                ["branch"] = StringProp("Optional branch name to touch on claim-turn."),
                ["lifecycle_phase"] = EnumProp(["plan", "implement", "review", "auditing", "done"], null),
                ["round_number"] = IntProp("Iterative Tri-Family round number (>= 1).", 1),
                ["sol_status"] = EnumProp(["pending", "active", "pass", "findings"], null),
                ["opus_status"] = EnumProp(["pending", "active", "pass", "findings"], null),
                ["gemini_status"] = EnumProp(["pending", "active", "pass", "findings"], null),
                ["last_audit_sha"] = StringProp("Commit SHA (7..40 hex chars) verified by the last System Audit."),
                ["last_audit_at_utc"] = StringProp("ISO-8601 UTC timestamp of the last recorded System Audit."),
                ["writer_families"] = new JsonObject
                {
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["description"] = "Complete list of writer model families/models required when recording PASS review verdicts."
                },
                ["reviewer_family"] = StringProp("Optional declared reviewer family when recording PASS verdict."),
                ["reviewer_model"] = StringProp("Verified allowlisted Frontier reviewer model identifier."),
                ["risk_class"] = EnumProp(["H", "M", "L"], null),
                ["sol_model"] = StringProp("Verified Frontier OpenAI model identifier when sol_status='pass'."),
                ["opus_model"] = StringProp("Verified Frontier Anthropic model identifier when opus_status='pass'."),
                ["gemini_model"] = StringProp("Verified Frontier Google model identifier when gemini_status='pass'.")
            },
            ["action"]),

        Tool(
            "bus_ideas",
            "Quick-capture, list, or update/promote workspace backlog ideas without interrupting active flow.",
            new JsonObject
            {
                ["action"] = EnumProp(["list", "add", "update"], "list"),
                ["id"] = IntProp("Idea ID (required for update)."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for list)."),
                ["title"] = StringProp("Concise idea title (required for add)."),
                ["details"] = StringProp("Optional detailed notes or context."),
                ["priority"] = IntProp("Numeric priority (0=P0 .. 3=P3).", 2),
                ["status"] = EnumProp(["queued", "promoted", "done", "archived"], null),
                ["issue_number"] = IntProp("Optional GitHub issue number linked when promoted."),
                ["agent"] = StringProp("Creating agent identifier (alias: created_by; required for add).")
            },
            ["action"]),

        Tool(
            "bus_subtasks",
            "Decompose an issue into parallel or sequential sub-tasks assigned across the OpenAI, Claude and Gemini model families (list, add, update, clear_done).",
            new JsonObject
            {
                ["action"] = EnumProp(["list", "add", "update", "clear_done"], "list"),
                ["id"] = IntProp("Sub-task ID (required for update)."),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for list)."),
                ["title"] = StringProp("Sub-task title (required for add)."),
                ["issue_number"] = IntProp("Optional GitHub issue number."),
                ["execution_mode"] = EnumProp(["parallel", "sequential"], "parallel"),
                ["status"] = EnumProp(["pending", "in_progress", "reviewing", "done"], null),
                ["assigned_family"] = EnumProp(["openai", "claude", "gemini"], "claude"),
                ["assigned_model"] = StringProp("Optional assigned model, e.g. GPT-6.2 Sol, Claude Opus 5.5, Gemini 4 Carbon."),
                ["role"] = StringProp("Optional role, e.g. Assessment, Implementation, Context/UI, Independent Review."),
                ["owner_agent"] = StringProp("Optional owning agent identifier."),
                ["risk_class"] = EnumProp(["H", "M", "L"], "M")
            },
            ["action"]),

        Tool(
            "bus_review_finding",
            "Record, resolve (mark-fixed), or list structured cross-family review findings with AI model attribution in the SwarmBus JSONL ledger.",
            new JsonObject
            {
                ["action"] = EnumProp(["record", "mark-fixed", "list"], "record"),
                ["id"] = StringProp("Finding ID (optional for record; required for mark-fixed)."),
                ["repo"] = StringProp("Repository slug, e.g. owner/repo (required for record)."),
                ["issue_number"] = IntProp("GitHub issue number (required for record)."),
                ["model_family"] = StringProp("Reviewing AI model family, e.g. GPT-6.2 Sol, Claude Opus 5.5, Gemini 4 Carbon (required for record)."),
                ["role"] = StringProp("Reviewer role label, e.g. Cross-Family Reviewer."),
                ["severity"] = EnumProp(["high", "medium", "low", "nit"], "medium"),
                ["category"] = StringProp("Finding category, e.g. Security, Concurrency, UI/UX, Persistence."),
                ["summary"] = StringProp("Concise finding summary (<= 240 chars, required for record)."),
                ["status"] = EnumProp(["open", "fixed"], "open"),
                ["round"] = IntProp("Review round number (>= 1).", 1),
                ["workspace_id"] = StringProp("Optional workspace scope (defaults to 'default', or '*' for list).")
            },
            ["action"]),

        ..BuildFlowDeckToolDefinitions()
    ];

    private static JsonObject Tool(string name, string description, JsonObject properties, string[] required)
    {
        var reqArray = new JsonArray();
        foreach (var item in required)
        {
            reqArray.Add(item);
        }

        return new JsonObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = reqArray
            }
        };
    }

    private static JsonObject StringProp(string description) => new()
    {
        ["type"] = "string",
        ["description"] = description
    };

    private static JsonObject IntProp(string description, int? defaultValue = null)
    {
        var obj = new JsonObject
        {
            ["type"] = "integer",
            ["description"] = description
        };
        if (defaultValue.HasValue)
        {
            obj["default"] = defaultValue.Value;
        }

        return obj;
    }

    private static JsonObject BoolProp(string description, bool defaultValue) => new()
    {
        ["type"] = "boolean",
        ["description"] = description,
        ["default"] = defaultValue
    };

    private static JsonObject EnumProp(string[] values, string? defaultValue)
    {
        var arr = new JsonArray();
        foreach (var v in values)
        {
            arr.Add(v);
        }

        var obj = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = arr
        };
        if (defaultValue is not null)
        {
            obj["default"] = defaultValue;
        }

        return obj;
    }
}

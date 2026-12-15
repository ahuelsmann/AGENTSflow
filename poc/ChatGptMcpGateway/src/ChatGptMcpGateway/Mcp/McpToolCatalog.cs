using System.Text.Json.Nodes;
using ChatGptMcpGateway.Auth;

namespace ChatGptMcpGateway.Mcp;

internal static class McpToolCatalog
{
    public const string SendAdvisoryToolName = "nexus_send_advisory";
    public const string ListMessagesToolName = "nexus_list_messages";
    public const string AckMessageToolName = "nexus_ack_message";

    public static bool TryGetRequiredScope(string toolName, out string requiredScope)
    {
        switch (toolName)
        {
            case SendAdvisoryToolName:
                requiredScope = AdvisoryScopes.Send;
                return true;
            case ListMessagesToolName:
                requiredScope = AdvisoryScopes.List;
                return true;
            case AckMessageToolName:
                requiredScope = AdvisoryScopes.Ack;
                return true;
            default:
                requiredScope = string.Empty;
                return false;
        }
    }

    public static JsonArray BuildToolsArray() =>
    [
        BuildSendAdvisoryTool(),
        BuildListMessagesTool(),
        BuildAckMessageTool(),
    ];

    private static JsonObject BuildSendAdvisoryTool() => new()
    {
        ["name"] = SendAdvisoryToolName,
        ["description"] = "Send a strictly advisory-only message to a recipient mailbox. Never authorizes commands, triggers actions, or wakes agents. Sender identity is bound to the authenticated caller token.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("recipient", "subject", "body", "idempotencyKey"),
            ["properties"] = new JsonObject
            {
                ["recipient"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Target recipient actor identifier.",
                },
                ["sender"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Optional sender actor identifier; if provided, it must match the authenticated caller identity.",
                },
                ["subject"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Short advisory subject line.",
                },
                ["body"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Advisory message body (secret-like patterns are redacted before persistence).",
                },
                ["idempotencyKey"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Caller-supplied idempotency key so retries within the active retention window (default 500 retained messages) return the same stable messageId without duplicates.",
                },
            },
        },
        ["annotations"] = new JsonObject
        {
            ["readOnlyHint"] = false,
            ["destructiveHint"] = false,
            ["idempotentHint"] = true,
            ["openWorldHint"] = false,
        },
    };

    private static JsonObject BuildListMessagesTool() => new()
    {
        ["name"] = ListMessagesToolName,
        ["description"] = "List advisory-only messages strictly scoped to the authenticated caller as recipient.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["recipient"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Optional recipient filter; if provided, it must match the authenticated caller identity.",
                },
                ["includeAcked"] = new JsonObject
                {
                    ["type"] = "boolean",
                    ["description"] = "Whether to include already-acknowledged messages (default: true).",
                },
                ["limit"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 1,
                    ["description"] = "Optional maximum number of messages to return (clamped to server limit).",
                },
                ["offset"] = new JsonObject
                {
                    ["type"] = "integer",
                    ["minimum"] = 0,
                    ["description"] = "Optional zero-based offset for paginating through retained messages.",
                },
            },
        },
        ["annotations"] = new JsonObject
        {
            ["readOnlyHint"] = true,
            ["destructiveHint"] = false,
            ["idempotentHint"] = true,
            ["openWorldHint"] = false,
        },
    };

    private static JsonObject BuildAckMessageTool() => new()
    {
        ["name"] = AckMessageToolName,
        ["description"] = "Acknowledge an advisory message owned by the authenticated recipient. Commits to the simulated SwarmBus before marking the mailbox message acknowledged.",
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("messageId"),
            ["properties"] = new JsonObject
            {
                ["messageId"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] = "Stable identifier of the advisory message to acknowledge.",
                },
            },
        },
        ["annotations"] = new JsonObject
        {
            ["readOnlyHint"] = false,
            ["destructiveHint"] = false,
            ["idempotentHint"] = true,
            ["openWorldHint"] = false,
        },
    };
}

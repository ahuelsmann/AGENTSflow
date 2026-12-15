using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChatGptMcpGateway.Mcp;

internal static class McpJsonRpcModels
{
    public const string ProtocolVersion = "2025-06-18";

    public static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    public static JsonObject BuildResultResponse(JsonNode? idNode, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = idNode?.DeepClone(),
        ["result"] = result,
    };

    public static JsonObject BuildErrorResponse(JsonNode? idNode, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = idNode?.DeepClone(),
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        },
    };

    public static JsonObject BuildToolCallResult(object payload, bool isError)
    {
        var serialized = JsonSerializer.Serialize(payload, SerializerOptions);
        var structured = JsonNode.Parse(serialized);
        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = serialized,
                },
            },
            ["structuredContent"] = structured,
            ["isError"] = isError,
        };
    }

    public static bool IsValidRequestId(JsonElement idElement) =>
        idElement.ValueKind == JsonValueKind.String ||
        (idElement.ValueKind == JsonValueKind.Number && idElement.TryGetInt64(out _));

    public static bool HasDuplicateJsonPropertyNames(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var prop in element.EnumerateObject())
                {
                    if (!seen.Add(prop.Name) || HasDuplicateJsonPropertyNames(prop.Value))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (HasDuplicateJsonPropertyNames(item))
                    {
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }

    public static bool HasOnlyAllowedProperties(JsonElement element, IReadOnlySet<string> allowedProperties, out string? unknownProperty)
    {
        unknownProperty = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (!allowedProperties.Contains(prop.Name))
            {
                unknownProperty = prop.Name;
                return false;
            }
        }

        return true;
    }

    public static bool TryGetRequiredString(JsonElement element, string propertyName, out string value, out string? error)
    {
        value = string.Empty;
        error = null;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var prop))
        {
            error = $"Missing required string parameter '{propertyName}'.";
            return false;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"Parameter '{propertyName}' must be a string.";
            return false;
        }

        value = prop.GetString() ?? string.Empty;
        return true;
    }

    public static bool TryGetOptionalString(JsonElement element, string propertyName, out string? value, out string? error)
    {
        value = null;
        error = null;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var prop))
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            error = $"Parameter '{propertyName}' must be a string.";
            return false;
        }

        value = prop.GetString();
        return true;
    }

    public static bool TryGetOptionalBool(JsonElement element, string propertyName, bool defaultValue, out bool value, out string? error)
    {
        value = defaultValue;
        error = null;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var prop))
        {
            return true;
        }

        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            error = $"Parameter '{propertyName}' must be a boolean.";
            return false;
        }

        value = prop.GetBoolean();
        return true;
    }

    public static bool TryGetOptionalIntInRange(
        JsonElement element,
        string propertyName,
        int minValue,
        int? defaultValue,
        out int? value,
        out string? error)
    {
        value = defaultValue;
        error = null;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var prop))
        {
            return true;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out var parsed) || parsed < minValue)
        {
            error = $"Parameter '{propertyName}' must be an integer >= {minValue}.";
            return false;
        }

        value = parsed;
        return true;
    }
}

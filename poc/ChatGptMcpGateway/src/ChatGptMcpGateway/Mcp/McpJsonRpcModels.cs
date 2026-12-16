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

    public static bool TrySafeGetString(JsonElement prop, out string? value)
    {
        value = null;
        if (prop.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        try
        {
            value = prop.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            // System.Text.Json throws InvalidOperationException on lone UTF-16 surrogates (e.g. \uD800).
            return false;
        }
    }

    public static bool TryParseRequestId(JsonElement idElement, out JsonNode? idNode)
    {
        idNode = null;
        if (!IsValidRequestId(idElement))
        {
            return false;
        }

        if (idElement.ValueKind == JsonValueKind.String && !TrySafeGetString(idElement, out _))
        {
            return false;
        }

        idNode = JsonNode.Parse(idElement.GetRawText());
        return true;
    }

    public static bool IsValidRequestId(JsonElement idElement) =>
        idElement.ValueKind == JsonValueKind.String ||
        (idElement.ValueKind == JsonValueKind.Number && idElement.TryGetInt64(out _));

    public static bool HasDuplicateJsonPropertyNames(JsonElement element)
    {
        try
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
        catch (InvalidOperationException)
        {
            // Incomplete UTF-16 surrogates in property names trigger InvalidOperationException on prop.Name.
            return true;
        }
    }

    public static bool HasOnlyAllowedProperties(JsonElement element, IReadOnlySet<string> allowedProperties, out string? unknownProperty)
    {
        unknownProperty = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        try
        {
            foreach (var prop in element.EnumerateObject())
            {
                if (!allowedProperties.Contains(prop.Name))
                {
                    unknownProperty = prop.Name;
                    return false;
                }
            }
        }
        catch (InvalidOperationException)
        {
            unknownProperty = "<invalid_utf16>";
            return false;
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

        if (!TrySafeGetString(prop, out var parsed) || parsed is null)
        {
            error = $"Parameter '{propertyName}' must be a valid UTF-8 string.";
            return false;
        }

        value = parsed;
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

        if (!TrySafeGetString(prop, out var parsed))
        {
            error = $"Parameter '{propertyName}' must be a valid UTF-8 string.";
            return false;
        }

        value = parsed;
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

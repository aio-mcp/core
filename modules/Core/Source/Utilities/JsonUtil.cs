using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk;

namespace AIO.Core.Utilities;

public static class JsonUtil
{
    public static JsonObject ParseObject(string json)
    {
        return JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Expected a JSON object.");
    }

    public static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

    public static JsonElement ToElement(JsonNode? node)
    {
        if (node is null)
        {
            return AioJson.EmptyObject();
        }

        return JsonSerializer.SerializeToElement(node, AioJson.Options);
    }

    public static JsonNode? MergeObjects(JsonNode? baseNode, JsonNode? overrideNode)
    {
        if (baseNode is JsonObject baseObject && overrideNode is JsonObject overrideObject)
        {
            var result = (JsonObject)baseObject.DeepClone();
            foreach (var (key, value) in overrideObject)
            {
                if (result[key] is JsonObject nestedBase && value is JsonObject nestedOverride)
                {
                    result[key] = MergeObjects(nestedBase, nestedOverride);
                }
                else
                {
                    result[key] = value?.DeepClone();
                }
            }

            return result;
        }

        return overrideNode?.DeepClone() ?? baseNode?.DeepClone();
    }

    public static string SerializeCompact(JsonNode? node)
    {
        return node?.ToJsonString(AioJson.Options) ?? "null";
    }

    public static string SerializeIndented(JsonNode? node)
    {
        return node?.ToJsonString(AioJson.IndentedOptions) ?? "null";
    }

    public static int GetInt(JsonElement obj, string name, int defaultValue)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number))
            {
                return number;
            }
        }

        return defaultValue;
    }

    public static bool GetBool(JsonElement obj, string name, bool defaultValue)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value))
        {
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return value.GetBoolean();
            }
        }

        return defaultValue;
    }

    public static string? GetString(JsonElement obj, string name)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    public static IReadOnlyList<string> GetStringArray(JsonElement obj, string name)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!)
                .ToList();
        }

        return [];
    }

    public static JsonObject? GetObject(JsonElement obj, string name)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.Object)
        {
            return JsonNode.Parse(value.GetRawText()) as JsonObject;
        }

        return null;
    }
}

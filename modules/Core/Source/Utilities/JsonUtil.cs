using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk;

namespace AIO.Core.Utilities
{
    /// <summary>
    /// Provides defensive JSON parsing, cloning, merging, serialization, and safe property access helpers
    /// built on <see cref="System.Text.Json.Nodes"/> and the platform's <see cref="AioJson"/> options.
    /// </summary>
    /// <example>
    /// <code>
    /// var root = JsonUtil.ParseObject("{\"name\":\"demo\"}");
    /// string? name = JsonUtil.GetString(JsonUtil.ToElement(root), "name");
    /// </code>
    /// </example>
    public static class JsonUtil
    {
        /// <summary>
        /// Parses a JSON string and requires the root value to be a JSON object.
        /// </summary>
        /// <param name="json">The JSON text to parse.</param>
        /// <returns>The parsed <see cref="JsonObject"/>.</returns>
        /// <exception cref="JsonException">
        /// Thrown when the JSON is invalid or its root value is not a JSON object.
        /// </exception>
        /// <example>
        /// <code>
        /// JsonObject root = JsonUtil.ParseObject("{\"key\":\"value\"}");
        /// </code>
        /// </example>
        public static JsonObject ParseObject(string json)
        {
            // Parse leniently then enforce the object contract with a clear exception.
            return JsonNode.Parse(json) as JsonObject ?? throw new JsonException("Expected a JSON object.");
        }

        /// <summary>
        /// Creates a deep clone of a JSON node, preserving <see langword="null"/>.
        /// </summary>
        /// <param name="node">The node to clone; may be <see langword="null"/>.</param>
        /// <returns>A detached deep copy of the node, or <see langword="null"/> when the input is <see langword="null"/>.</returns>
        /// <example>
        /// <code>
        /// JsonNode? copy = JsonUtil.Clone(original);
        /// </code>
        /// </example>
        public static JsonNode? Clone(JsonNode? node) => node?.DeepClone();

        /// <summary>
        /// Converts a JSON node into a <see cref="JsonElement"/> using the platform serializer options.
        /// </summary>
        /// <param name="node">The node to convert; when <see langword="null"/>, an empty JSON object is returned.</param>
        /// <returns>A <see cref="JsonElement"/> representation of the node.</returns>
        /// <example>
        /// <code>
        /// JsonElement element = JsonUtil.ToElement(new JsonObject { ["count"] = 1 });
        /// </code>
        /// </example>
        public static JsonElement ToElement(JsonNode? node)
        {
            // Represent a missing node as an empty object so callers can safely read optional properties.
            if (node is null)
            {
                return AioJson.EmptyObject();
            }

            return JsonSerializer.SerializeToElement(node, AioJson.Options);
        }

        /// <summary>
        /// Recursively merges two JSON values, with values from the override taking precedence.
        /// Nested objects are merged key-by-key; all other override values replace the base value.
        /// </summary>
        /// <param name="baseNode">The base JSON value; its contents are never mutated.</param>
        /// <param name="overrideNode">The JSON value whose contents take precedence.</param>
        /// <returns>
        /// A newly allocated merged node, preferring <paramref name="overrideNode"/> when either input is not an object,
        /// or <see langword="null"/> when both are <see langword="null"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// JsonNode? merged = JsonUtil.MergeObjects(
        ///     new JsonObject { ["a"] = new JsonObject { ["x"] = 1, ["y"] = 2 } },
        ///     new JsonObject { ["a"] = new JsonObject { ["y"] = 3 } });
        /// </code>
        /// </example>
        public static JsonNode? MergeObjects(JsonNode? baseNode, JsonNode? overrideNode)
        {
            if (baseNode is JsonObject baseObject && overrideNode is JsonObject overrideObject)
            {
                // Clone the base so neither input is mutated and nested nodes are not shared.
                var result = (JsonObject)baseObject.DeepClone();
                foreach (var (key, value) in overrideObject)
                {
                    // Merge nested objects recursively; otherwise replace outright with a cloned value.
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

            // For non-object values the override wins; if absent, fall back to a clone of the base.
            return overrideNode?.DeepClone() ?? baseNode?.DeepClone();
        }

        /// <summary>
        /// Serializes a JSON node to compact JSON text using the platform serializer options.
        /// </summary>
        /// <param name="node">The node to serialize; may be <see langword="null"/>.</param>
        /// <returns>Compact JSON text, or the literal "null" when the node is <see langword="null"/>.</returns>
        /// <example>
        /// <code>
        /// string json = JsonUtil.SerializeCompact(new JsonObject { ["ok"] = true });
        /// </code>
        /// </example>
        public static string SerializeCompact(JsonNode? node)
        {
            return node?.ToJsonString(AioJson.Options) ?? "null";
        }

        /// <summary>
        /// Serializes a JSON node to indented JSON text using the platform's indented serializer options.
        /// </summary>
        /// <param name="node">The node to serialize; may be <see langword="null"/>.</param>
        /// <returns>Indented JSON text, or the literal "null" when the node is <see langword="null"/>.</returns>
        /// <example>
        /// <code>
        /// string json = JsonUtil.SerializeIndented(new JsonObject { ["ok"] = true });
        /// </code>
        /// </example>
        public static string SerializeIndented(JsonNode? node)
        {
            return node?.ToJsonString(AioJson.IndentedOptions) ?? "null";
        }

        /// <summary>
        /// Reads an integer property from a JSON object, accepting either a numeric or a numeric string value.
        /// </summary>
        /// <param name="obj">The JSON value expected to be an object.</param>
        /// <param name="name">The property name to read.</param>
        /// <param name="defaultValue">The value returned when the property is missing or not a valid 32-bit integer.</param>
        /// <returns>The parsed integer value, or <paramref name="defaultValue"/>.</returns>
        /// <example>
        /// <code>
        /// int limit = JsonUtil.GetInt(element, "limit", 10);
        /// </code>
        /// </example>
        public static int GetInt(JsonElement obj, string name, int defaultValue)
        {
            // Only inspect properties when the target is itself a JSON object.
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value))
            {
                // Numeric JSON values must fit in a 32-bit signed integer.
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
                {
                    return number;
                }

                // Also accept integers encoded as JSON strings for loosely typed clients.
                if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out number))
                {
                    return number;
                }
            }

            return defaultValue;
        }

        /// <summary>
        /// Reads a boolean property from a JSON object.
        /// </summary>
        /// <param name="obj">The JSON value expected to be an object.</param>
        /// <param name="name">The property name to read.</param>
        /// <param name="defaultValue">The value returned when the property is missing or not a boolean.</param>
        /// <returns>The boolean value, or <paramref name="defaultValue"/>.</returns>
        /// <example>
        /// <code>
        /// bool enabled = JsonUtil.GetBool(element, "enabled", false);
        /// </code>
        /// </example>
        public static bool GetBool(JsonElement obj, string name, bool defaultValue)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value))
            {
                // Only accept an actual JSON boolean; strings and numbers fall back to the default.
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return value.GetBoolean();
                }
            }

            return defaultValue;
        }

        /// <summary>
        /// Reads a string property from a JSON object.
        /// </summary>
        /// <param name="obj">The JSON value expected to be an object.</param>
        /// <param name="name">The property name to read.</param>
        /// <returns>The string value, or <see langword="null"/> when the property is missing or not a string.</returns>
        /// <example>
        /// <code>
        /// string? description = JsonUtil.GetString(element, "description");
        /// </code>
        /// </example>
        public static string? GetString(JsonElement obj, string name)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }

            return null;
        }

        /// <summary>
        /// Reads a string array property from a JSON object, filtering out non-string entries and blank values.
        /// </summary>
        /// <param name="obj">The JSON value expected to be an object.</param>
        /// <param name="name">The property name to read.</param>
        /// <returns>The non-blank string elements, or an empty list when the property is missing or not an array.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; tags = JsonUtil.GetStringArray(element, "tags");
        /// </code>
        /// </example>
        public static IReadOnlyList<string> GetStringArray(JsonElement obj, string name)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Array)
            {
                return value.EnumerateArray()
                    // Ignore non-string array entries rather than failing the whole read.
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())
                    // Drop null, empty, and whitespace-only strings.
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Select(item => item!)
                    .ToList();
            }

            return [];
        }

        /// <summary>
        /// Reads a nested JSON object property from a JSON object.
        /// </summary>
        /// <param name="obj">The JSON value expected to be an object.</param>
        /// <param name="name">The property name to read.</param>
        /// <returns>
        /// A new <see cref="JsonObject"/> parsed from the property value, or <see langword="null"/> when the
        /// property is missing or not a JSON object.
        /// </returns>
        /// <example>
        /// <code>
        /// JsonObject? metadata = JsonUtil.GetObject(element, "metadata");
        /// </code>
        /// </example>
        public static JsonObject? GetObject(JsonElement obj, string name)
        {
            if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Object)
            {
                // Re-parse the raw text to obtain a detached node tree rather than a JsonElement view.
                return JsonNode.Parse(value.GetRawText()) as JsonObject;
            }

            return null;
        }
    }
}

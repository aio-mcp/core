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
        /// Reads a property from a JSON object using forgiving name matching: exact names first, then
        /// case-insensitive and separator-insensitive comparison (capability_id, capabilityId,
        /// capability-id and CAPABILITY_ID all resolve to the same property).
        /// </summary>
        /// <param name="obj">The JSON value expected to be an object.</param>
        /// <param name="name">The property name to read.</param>
        /// <param name="value">When found, receives the matching property value; otherwise default.</param>
        /// <returns><see langword="true"/> when a matching property exists; otherwise <see langword="false"/>.</returns>
        public static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
        {
            value = default;
            if (obj.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            // Exact match wins; then compare normalized names so capability_id, capabilityId,
            // capability-id and CAPABILITY_ID are all accepted.
            if (obj.TryGetProperty(name, out value))
            {
                return true;
            }

            var normalized = NormalizePropertyName(name);
            foreach (var property in obj.EnumerateObject())
            {
                if (string.Equals(NormalizePropertyName(property.Name), normalized, StringComparison.Ordinal))
                {
                    value = property.Value;
                    return true;
                }
            }

            return false;
        }

        private static string NormalizePropertyName(string name)
        {
            return new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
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
            if (TryGetProperty(obj, name, out var value))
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
            if (TryGetProperty(obj, name, out var value))
            {
                if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    return value.GetBoolean();
                }

                // Accept common loosely typed boolean spellings from clients and LLMs.
                if (value.ValueKind == JsonValueKind.String)
                {
                    var text = value.GetString()?.Trim().ToLowerInvariant();
                    if (text is "true" or "1" or "yes" or "on")
                    {
                        return true;
                    }

                    if (text is "false" or "0" or "no" or "off")
                    {
                        return false;
                    }
                }

                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
                {
                    return number != 0;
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
            if (TryGetProperty(obj, name, out var value))
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString();
                }

                // Be forgiving: allow numeric/boolean JSON scalars where a string identifier is expected.
                if (value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                {
                    return value.GetRawText();
                }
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
            if (!TryGetProperty(obj, name, out var value))
            {
                return [];
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                var single = value.GetString();
                return string.IsNullOrWhiteSpace(single) ? [] : [single];
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                var single = ReadArrayItem(value);
                return string.IsNullOrWhiteSpace(single) ? [] : [single];
            }

            if (value.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var results = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                var text = ReadArrayItem(item);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    results.Add(text);
                }
            }

            return results;
        }

        private static string? ReadArrayItem(JsonElement item)
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                return item.GetString()?.Trim();
            }

            if (item.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
            {
                return item.GetRawText();
            }

            // Forgiving object items: accept id/value/name or capability/skill/plugin identifier keys.
            if (item.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in new[]
                         {
                             "id", "value", "name", "capability_id", "capabilityId",
                             "skill_id", "skillId", "plugin_id", "pluginId"
                         })
                {
                    if (TryGetProperty(item, key, out var nested) &&
                        nested.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(nested.GetString()))
                    {
                        return nested.GetString()!.Trim();
                    }
                }
            }

            return null;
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
            if (!TryGetProperty(obj, name, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                // Re-parse the raw text to obtain a detached node tree rather than a JsonElement view.
                return JsonNode.Parse(value.GetRawText()) as JsonObject;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                try
                {
                    return JsonNode.Parse(value.GetString() ?? "") as JsonObject;
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            return null;
        }
    }
}

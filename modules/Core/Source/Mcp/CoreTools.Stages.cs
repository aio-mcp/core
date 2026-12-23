using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Stages;
using AIO.Core.Utilities;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Stage-management and workflow check-in core tool handlers. AIO-MCP validates evidence,
    /// blocks skipped transitions and exposes current gate requirements to the model.
    /// </summary>
    public sealed partial class CoreTools
    {
        /// <summary>Handles <c>get_stage</c>, returning the current stage and workflow gate state.</summary>
        private Task<ToolCallOutcome> GetStageAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var payload = _runtime.Stages.ToJson();
            payload["workflow"] = _runtime.Workflow.ToJson();
            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }

        /// <summary>
        /// Handles <c>set_stage</c>. Forward transitions are validated by the workflow coordinator;
        /// skipping stages or advancing without required evidence is rejected.
        /// </summary>
        private Task<ToolCallOutcome> SetStageAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var stageName = GetStringArgument(args, "stage", "stage_name", "stageName", "to", "target");
            var action = GetStringArgument(args, "action", "op", "direction");
            var hasStage = !string.IsNullOrWhiteSpace(stageName);
            var hasAction = !string.IsNullOrWhiteSpace(action);

            if (hasStage && hasAction)
            {
                throw new AioToolException("invalid_arguments", "Provide either 'stage' or 'action', not both.");
            }

            if (!hasStage && !hasAction)
            {
                throw new AioToolException("invalid_arguments",
                    "Provide 'stage' (a stage name) or 'action' (next, previous or reset). Use get_stage to see available stages and missing requirements.");
            }

            var currentIndex = _runtime.Stages.CurrentIndex;
            var stageCount = _runtime.Stages.Count;
            var normalizedAction = hasAction ? action!.Trim().ToLowerInvariant() : null;
            var isReset = normalizedAction == "reset";
            int targetIndex;
            string requested;
            if (hasStage)
            {
                requested = stageName!.Trim();
                if (!_runtime.Stages.TryGetStageIndex(requested, out targetIndex))
                {
                    var available = string.Join(", ", _runtime.Stages.Stages.Select(stage => stage.StageName));
                    throw NotFoundWithSuggestions(
                        "stage_not_found",
                        "Stage",
                        requested,
                        $"Available stages: {available}.",
                        StageCandidates());
                }
            }
            else
            {
                requested = normalizedAction!;
                targetIndex = normalizedAction switch
                {
                    "next" => Math.Min(currentIndex + 1, stageCount - 1),
                    "previous" or "prev" => Math.Max(currentIndex - 1, 0),
                    "reset" => 0,
                    _ => throw new AioToolException("invalid_arguments",
                        "Argument 'action' must be one of: next, previous or reset.")
                };
            }

            _runtime.Workflow.ValidateStageTransition(targetIndex, isReset);
            StageSelection selection;
            if (isReset)
            {
                selection = _runtime.Stages.Reset();
                _runtime.Workflow.Reset();
            }
            else if (hasStage)
            {
                selection = _runtime.Stages.SelectStage(requested);
            }
            else if (normalizedAction == "next")
            {
                selection = _runtime.Stages.MoveNext();
            }
            else
            {
                selection = _runtime.Stages.MovePrevious();
            }

            if (selection.Changed)
            {
                _runtime.Workflow.OnStageEntered();
            }

            var payload = _runtime.Stages.ToJson();
            payload["changed"] = selection.Changed;
            payload["previousStageName"] = selection.PreviousStageName;
            payload["requested"] = requested;
            if (!isReset && !hasStage)
            {
                payload["action"] = normalizedAction;
            }

            payload["workflow"] = _runtime.Workflow.ToJson();
            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }

        /// <summary>Handles <c>check_in</c>, recording mandatory workflow coordination evidence.</summary>
        private Task<ToolCallOutcome> CheckInAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var summary = RequireString(args, "summary", "message", "note", "text", "evidence").Trim();
            var eventName = GetStringArgument(args, "event", "event_name", "eventName", "type");
            if (string.IsNullOrWhiteSpace(eventName))
            {
                eventName = _runtime.Stages.Current.StageName;
            }

            JsonObject? details = null;
            if (TryGetArgument(args, out var detailsElement, "details", "data", "metadata", "context") &&
                detailsElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                if (detailsElement.ValueKind == JsonValueKind.Object)
                {
                    details = JsonNode.Parse(detailsElement.GetRawText()) as JsonObject;
                }
                else if (detailsElement.ValueKind == JsonValueKind.String)
                {
                    try
                    {
                        details = JsonNode.Parse(detailsElement.GetString() ?? "") as JsonObject;
                    }
                    catch (JsonException)
                    {
                        details = null;
                    }
                }

                if (details is null)
                {
                    throw new AioToolException(
                        "invalid_arguments",
                        "Argument 'details' must be a JSON object or a string containing a JSON object.");
                }
            }

            // Structured shortlist amendments let the model explicitly extend the binding tool
            // shortlist when a new capability is genuinely required, instead of silently deviating.
            JsonObject? shortlistAmendment = null;
            if (details is not null)
            {
                var add = ReadDetailsStringArray(details, "toolShortlistAdd", "tool_shortlist_add", "shortlistAdd");
                var remove = ReadDetailsStringArray(details, "toolShortlistRemove", "tool_shortlist_remove", "shortlistRemove");
                var set = ReadDetailsStringArray(details, "toolShortlistSet", "tool_shortlist_set", "shortlistSet");
                if (add is { Count: > 0 } || remove is { Count: > 0 } || set is not null)
                {
                    var reason = TryGetString(details, "reason", "shortlistReason", "shortlist_reason");
                    shortlistAmendment = _runtime.Workflow.AmendToolShortlist(add, remove, set, reason);
                }
            }

            var record = _runtime.Workflow.RecordCheckIn(eventName.Trim(), summary, details);
            var result = new JsonObject
            {
                ["recorded"] = true,
                ["checkIn"] = record,
                ["workflow"] = _runtime.Workflow.ToJson()
            };
            if (shortlistAmendment is not null)
            {
                result["shortlistAmendment"] = shortlistAmendment.DeepClone();
            }

            return Task.FromResult(ToolCallOutcome.Ok(result));
        }

        private static List<string>? ReadDetailsStringArray(JsonObject details, params string[] propertyNames)
        {
            var node = FindDetailsNode(details, propertyNames);
            if (node is null)
            {
                return null;
            }

            var values = new List<string>();
            if (node is JsonArray array)
            {
                foreach (var item in array)
                {
                    var text = ReadFlexibleString(item);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        values.Add(text.Trim());
                    }
                }

                return values;
            }

            var single = ReadFlexibleString(node);
            if (!string.IsNullOrWhiteSpace(single))
            {
                values.Add(single.Trim());
                return values;
            }

            return null;
        }

        private static string? TryGetString(JsonObject details, params string[] propertyNames)
        {
            var node = FindDetailsNode(details, propertyNames);
            return node is null ? null : ReadFlexibleString(node)?.Trim();
        }

        private static JsonNode? FindDetailsNode(JsonObject details, params string[] propertyNames)
        {
            foreach (var propertyName in propertyNames)
            {
                if (details.TryGetPropertyValue(propertyName, out var node) && node is not null)
                {
                    return node;
                }

                var normalized = NormalizeDetailKey(propertyName);
                foreach (var pair in details)
                {
                    if (pair.Value is not null &&
                        string.Equals(NormalizeDetailKey(pair.Key), normalized, StringComparison.Ordinal))
                    {
                        return pair.Value;
                    }
                }
            }

            return null;
        }

        private static string? ReadFlexibleString(JsonNode? node)
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<string>(out var text))
                {
                    return text;
                }

                if (value.TryGetValue<int>(out var number))
                {
                    return number.ToString();
                }
            }

            if (node is JsonObject obj)
            {
                foreach (var key in new[] { "id", "value", "name" })
                {
                    var nested = FindDetailsNode(obj, key);
                    var text = ReadFlexibleString(nested);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
            }

            return null;
        }

        private static string NormalizeDetailKey(string key)
        {
            return new string(key.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        }
    }
}

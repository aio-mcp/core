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
            var stageName = JsonUtil.GetString(args, "stage");
            var action = JsonUtil.GetString(args, "action");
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
                    throw new AioToolException("stage_not_found",
                        $"Stage '{requested}' was not found. Available stages: {available}.");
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
            var summary = RequireString(args, "summary").Trim();
            var eventName = JsonUtil.GetString(args, "event");
            if (string.IsNullOrWhiteSpace(eventName))
            {
                eventName = _runtime.Stages.Current.StageName;
            }

            JsonObject? details = null;
            if (args.TryGetProperty("details", out var detailsElement) &&
                detailsElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                if (detailsElement.ValueKind != JsonValueKind.Object)
                {
                    throw new AioToolException("invalid_arguments", "Argument 'details' must be a JSON object.");
                }

                details = JsonNode.Parse(detailsElement.GetRawText()) as JsonObject;
            }

            var record = _runtime.Workflow.RecordCheckIn(eventName.Trim(), summary, details);
            return Task.FromResult(ToolCallOutcome.Ok(new JsonObject
            {
                ["recorded"] = true,
                ["checkIn"] = record,
                ["workflow"] = _runtime.Workflow.ToJson()
            }));
        }
    }
}

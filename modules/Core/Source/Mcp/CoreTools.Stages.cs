using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Stages;
using AIO.Core.Utilities;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Stage-management core tool handlers: inspect the active workflow stage and move between the
    /// configured stages that orchestrate model behaviour.
    /// </summary>
    /// <remarks>
    /// Stage configuration is loaded at runtime startup from the global stage file and project
    /// override; these handlers only read the active state or move within the loaded stage list.
    /// </remarks>
    public sealed partial class CoreTools
    {
        /// <summary>
        /// Handles the <c>get_stage</c> tool, returning the active stage's instruction and
        /// considerations plus all configured stages and configuration source details.
        /// </summary>
        /// <param name="args">JSON arguments; currently unused.</param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>A success outcome containing the stage-manager JSON payload.</returns>
        /// <example>
        /// <code>
        /// {}
        /// </code>
        /// </example>
        private Task<ToolCallOutcome> GetStageAsync(JsonElement args, CancellationToken cancellationToken)
        {
            return Task.FromResult(ToolCallOutcome.Ok(_runtime.Stages.ToJson()));
        }

        /// <summary>
        /// Handles the <c>set_stage</c> tool, changing the active stage by name or by relative
        /// navigation action and returning the new active stage payload.
        /// </summary>
        /// <param name="args">JSON arguments containing optional <c>stage</c> or <c>action</c>.</param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>A success outcome containing the active stage payload plus change metadata.</returns>
        /// <exception cref="AioToolException">
        /// Thrown with <c>invalid_arguments</c> for missing/ambiguous/invalid arguments or
        /// <c>stage_not_found</c> when a named stage does not exist.
        /// </exception>
        /// <example>
        /// <code>
        /// { "stage": "plan" }
        /// { "action": "next" }
        /// </code>
        /// </example>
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
                    "Provide 'stage' (a stage name) or 'action' (next, previous or reset). Use get_stage to see available stages.");
            }

            StageSelection selection;
            string requested;
            try
            {
                if (hasStage)
                {
                    requested = stageName!.Trim();
                    selection = _runtime.Stages.SelectStage(requested);
                }
                else
                {
                    requested = action!.Trim().ToLowerInvariant();
                    selection = requested switch
                    {
                        "next" => _runtime.Stages.MoveNext(),
                        "previous" or "prev" => _runtime.Stages.MovePrevious(),
                        "reset" => _runtime.Stages.Reset(),
                        _ => throw new AioToolException("invalid_arguments",
                            "Argument 'action' must be one of: next, previous or reset.")
                    };
                }
            }
            catch (KeyNotFoundException ex)
            {
                throw new AioToolException("stage_not_found", ex.Message);
            }

            var payload = _runtime.Stages.ToJson();
            payload["changed"] = selection.Changed;
            payload["previousStageName"] = selection.PreviousStageName;
            payload["requested"] = requested;
            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }
    }
}

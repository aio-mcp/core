using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Core.Execution;
using AIO.Core.Logging;
using AIO.Core.Plugins;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Core.Session;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Files;
using AIO.Sdk.Tools;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Execution-oriented core tool handlers: file handler execution, task preparation, capability
    /// execution and execution inspection/control tools.
    /// </summary>
    /// <remarks>
    /// Capability execution is asynchronous underneath: a call starts an execution handle, waits for
    /// completion up to <c>wait_ms</c> unless <c>async=true</c>, and then returns either a terminal
    /// result or a running status payload with polling hints.
    /// </remarks>
    public sealed partial class CoreTools
    {
        /// <summary>
        /// Handles the <c>execute_file_handler</c> tool, selecting and running a plugin file handler
        /// against a project file with timeout and error isolation.
        /// </summary>
        /// <param name="args">
        /// JSON arguments containing required <c>path</c> and optional <c>handler_id</c>,
        /// <c>operation</c> (default <c>inspect</c>), <c>options</c> and <c>timeout_ms</c>.
        /// </param>
        /// <param name="cancellationToken">Caller cancellation token linked into the handler timeout.</param>
        /// <returns>
        /// A <see cref="ToolCallOutcome"/> whose payload describes success, handler identity, path,
        /// operation, duration and output, or error details when the handler failed, timed out or
        /// threw.
        /// </returns>
        /// <remarks>
        /// When <c>handler_id</c> is omitted, all permitted handlers supporting the requested
        /// operation for detected file types are considered and the first is selected; the full
        /// candidate id list is included in the response. <c>timeout_ms</c> is clamped to
        /// 1..86,400,000 ms and defaults to 30,000 ms. Handler failures are converted into error
        /// payloads rather than protocol exceptions, except for validation and permission errors
        /// which raise <see cref="AioToolException"/>.
        /// </remarks>
        /// <exception cref="AioToolException">
        /// Thrown for missing files, unknown handlers, unsupported operations, no available handler,
        /// permission denial, inactive plugin, or invalid/outside-project paths.
        /// </exception>
        /// <example>
        /// <code>
        /// {
        ///   "path": "src/Program.cs",
        ///   "operation": "inspect",
        ///   "options": { "maxLines": 200 },
        ///   "timeout_ms": 30000
        /// }
        /// </code>
        /// </example>
        private async Task<ToolCallOutcome> ExecuteFileHandlerAsync(JsonElement args, CancellationToken cancellationToken)
        {
            // Parse and validate handler selection inputs (with forgiving aliases).
            var requestedHandlerId = GetStringArgument(args, "handler_id", "handlerId", "handler", "id");
            var path = RequireString(args, "path", "file", "file_path", "filePath", "filename");
            var operation = GetStringArgument(args, "operation", "op", "action") ?? "inspect";

            // Copy the options object defensively so plugin code cannot alias caller JSON state.
            var options = AioJson.EmptyObject();
            if (TryGetArgument(args, out var optionsElement, "options", "args", "parameters") &&
                optionsElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (optionsElement.ValueKind == JsonValueKind.Object)
                {
                    options = optionsElement.Clone();
                }
                else if (optionsElement.ValueKind == JsonValueKind.String)
                {
                    try
                    {
                        var parsed = JsonNode.Parse(optionsElement.GetString() ?? "");
                        if (parsed is not JsonObject parsedObject)
                        {
                            throw new JsonException();
                        }

                        options = JsonSerializer.SerializeToElement(parsedObject, AioJson.Options);
                    }
                    catch (JsonException)
                    {
                        throw new AioToolException(
                            "invalid_arguments",
                            "Argument 'options' must be a JSON object or a string containing a JSON object.");
                    }
                }
                else
                {
                    throw new AioToolException(
                        "invalid_arguments",
                        "Argument 'options' must be a JSON object or a string containing a JSON object.");
                }
            }

            var timeoutMs = Math.Clamp(GetIntArgument(args, "timeout_ms", 30_000, "timeoutMs", "timeout"), 1, 86_400_000);
            var absolutePath = ResolveProjectPath(path);
            var relativePath = _runtime.Project.ToProjectRelativePath(absolutePath);

            // File must exist inside the project before any handler runs.
            if (!File.Exists(absolutePath))
            {
                throw new AioToolException("file_not_found", $"File '{relativePath}' was not found in the project.");
            }

            // Resolve the handler: explicit id takes priority, otherwise auto-select from candidates.
            RegisteredFileHandler? handler;
            JsonArray? candidateHandlers = null;
            if (!string.IsNullOrWhiteSpace(requestedHandlerId))
            {
                handler = _runtime.Registries.FileTypes.GetHandler(requestedHandlerId)
                    ?? throw NotFoundWithSuggestions(
                        "file_handler_not_found",
                        "File handler",
                        requestedHandlerId,
                        "Use get_file_handlers to discover handlers.",
                        FileHandlerCandidates());

                // Explicit handlers must advertise support for the requested operation.
                if (!handler.Descriptor.Operations.Contains(operation, StringComparer.OrdinalIgnoreCase))
                {
                    throw new AioToolException("operation_not_supported",
                        $"File handler '{handler.Descriptor.Id}' does not support operation '{operation}'. " +
                        $"Supported operations: {string.Join(", ", handler.Descriptor.Operations)}.");
                }
            }
            else
            {
                // Detect file types (content signatures first, extensions second), then gather all
                // permitted handlers that support the operation.
                var detected = _runtime.Registries.FileTypes.Detect(absolutePath, relativePath);
                var typeIds = detected.Select(d => d.FileType.Id).ToList();
                var candidates = _runtime.Registries.FileTypes.GetHandlersForTypes(typeIds, operation)
                    .Where(h => _runtime.Registries.FileTypes.Evaluate(h).Allowed)
                    .ToList();
                if (candidates.Count == 0)
                {
                    throw new AioToolException("no_file_handler",
                        $"No available file handler supports operation '{operation}' for '{relativePath}'.");
                }

                // Deterministic selection: first permitted candidate in registry order.
                handler = candidates[0];
                candidateHandlers = new JsonArray();
                foreach (var candidate in candidates)
                {
                    candidateHandlers.Add(candidate.Descriptor.Id);
                }
            }

            // Enforce permission policy again for explicitly requested handlers.
            var evaluation = _runtime.Registries.FileTypes.Evaluate(handler);
            if (!evaluation.Allowed)
            {
                throw new AioToolException("permission_denied",
                    $"Permission denied for file handler '{handler.Descriptor.Id}': {string.Join(" ", evaluation.Reasons)}");
            }

            // Handler can only run when its owning plugin is active and provides a context.
            var pluginContext = _runtime.Plugins.Get(handler.PluginId)?.Context
                ?? throw new AioToolException("plugin_unavailable", $"Plugin '{handler.PluginId}' is not active.");

            var request = new FileHandlerRequest
            {
                AbsolutePath = absolutePath,
                ProjectRelativePath = relativePath,
                Operation = operation,
                Options = options
            };

            // Time the invocation and enforce a hard timeout linked to the caller's cancellation.
            var stopwatch = Stopwatch.StartNew();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);
            try
            {
                var result = await handler.Handler(request, pluginContext, cts.Token);
                stopwatch.Stop();

                // Build the result envelope; output is cloned to detach it from plugin-owned state.
                var payload = new JsonObject
                {
                    ["success"] = result.Success,
                    ["handlerId"] = handler.Descriptor.Id,
                    ["pluginId"] = handler.PluginId,
                    ["fileTypeId"] = handler.Descriptor.FileTypeId,
                    ["operation"] = operation,
                    ["path"] = relativePath,
                    ["durationMs"] = stopwatch.ElapsedMilliseconds,
                    ["output"] = result.Output?.DeepClone(),
                    ["error"] = result.Error,
                    ["errorCode"] = result.ErrorCode
                };

                // Expose candidate handlers when auto-selection was used for transparency.
                if (candidateHandlers is not null)
                {
                    payload["candidateHandlers"] = candidateHandlers;
                }

                return result.Success ? ToolCallOutcome.Ok(payload) : ToolCallOutcome.Error(payload);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Only treat cancellation as a timeout when the caller did not cancel the request;
                // caller cancellation propagates to CallAsync's "cancelled" handling.
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["success"] = false,
                    ["handlerId"] = handler.Descriptor.Id,
                    ["path"] = relativePath,
                    ["operation"] = operation,
                    ["error"] = $"File handler timed out after {timeoutMs} ms.",
                    ["errorCode"] = "handler_timeout"
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Isolate plugin exceptions, log them, and return a structured handler_exception payload.
                _runtime.Logger.Log(AioLogLevel.Warning,
                    $"File handler '{handler.Descriptor.Id}' threw: {ex.Message}",
                    pluginId: handler.PluginId);
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["success"] = false,
                    ["handlerId"] = handler.Descriptor.Id,
                    ["path"] = relativePath,
                    ["operation"] = operation,
                    ["error"] = $"{ex.GetType().Name}: {ex.Message}",
                    ["errorCode"] = "handler_exception"
                });
            }
        }

        /// <summary>
        /// Handles the <c>prepare_task</c> tool, scoring categories, capabilities and skills against
        /// a natural-language task description and deriving a deterministic suggested workflow.
        /// </summary>
        /// <param name="args">
        /// JSON arguments containing required <c>description</c> and optional <c>context</c>,
        /// <c>max_capabilities</c> (default 12, clamped 1..30) and <c>max_skills</c> (default 5,
        /// clamped 0..20).
        /// </param>
        /// <param name="cancellationToken">Token checked between capability candidates during scoring.</param>
        /// <returns>
        /// A success outcome containing a saved task plan with a generated task id, matched
        /// categories, ranked capabilities, ranked skills, suggested workflow, loaded skills and
        /// explanatory notes.
        /// </returns>
        /// <remarks>
        /// Scoring combines token-based text search with category affinity bonuses and a capability
        /// link bonus for skills. Only permitted capabilities are considered. Ties are broken by
        /// capability/skill id using ordinal ignore-case ordering, making results deterministic. The
        /// generated plan is persisted through <see cref="SessionState.SaveTask"/> so capability
        /// executions can reference the task id for traceability.
        /// </remarks>
        /// <exception cref="AioToolException">Thrown with <c>invalid_arguments</c> if <c>description</c> is missing or blank.</exception>
        /// <example>
        /// <code>
        /// {
        ///   "description": "Extract text from a PDF and summarize it",
        ///   "context": { "language": "en" },
        ///   "max_capabilities": 12,
        ///   "max_skills": 5
        /// }
        /// </code>
        /// </example>
        private async Task<ToolCallOutcome> PrepareTaskAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var description = RequireString(
                args,
                "description",
                "goal",
                "message",
                "task",
                "request",
                "prompt").Trim();

            // Establish actual project context; new/empty projects may supply an explicit stack.
            var projectContext = await _runtime.ProjectIntelligence.GetContextAsync(
                _runtime.GlobalConfig.Runtime, refresh: false, cancellationToken);
            JsonObject? explicitStack = null;
            if (TryGetArgument(args, out var stackElement, "stack", "explicit_stack", "explicitStack") &&
                stackElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (stackElement.ValueKind == JsonValueKind.Object)
                {
                    explicitStack = JsonNode.Parse(stackElement.GetRawText()) as JsonObject;
                }
                else if (stackElement.ValueKind == JsonValueKind.String)
                {
                    try
                    {
                        explicitStack = JsonNode.Parse(stackElement.GetString() ?? "") as JsonObject;
                    }
                    catch (JsonException)
                    {
                        explicitStack = null;
                    }

                    if (explicitStack is null)
                    {
                        throw new AioToolException(
                            "invalid_arguments",
                            "Argument 'stack' must be a JSON object or a string containing a JSON object.");
                    }
                }
                else
                {
                    throw new AioToolException(
                        "invalid_arguments",
                        "Argument 'stack' must be a JSON object or a string containing a JSON object.");
                }
            }

            // Normalize optional context into plain text: strings are used directly, objects/primitives
            // are captured as raw JSON so the entire supplied context is searchable.
            var contextText = "";
            if (TryGetArgument(args, out var contextElement, "context", "details", "chat", "facts") &&
                contextElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                contextText = contextElement.ValueKind == JsonValueKind.String
                    ? contextElement.GetString() ?? ""
                    : contextElement.GetRawText();
            }

            // Task type hints and an optional caller-selected tool shortlist. The shortlist is validated,
            // dependency-expanded and then bound to the workflow so unlisted capabilities require an
            // explicit check_in amendment before execution.
            var taskTypes = new List<string>();
            var singleTaskType = GetStringArgument(args, "task_type", "taskType", "category", "category_id");
            if (!string.IsNullOrWhiteSpace(singleTaskType))
            {
                taskTypes.Add(singleTaskType.Trim());
            }

            foreach (var value in GetStringArrayArgument(args, "task_types", "taskTypes", "categories"))
            {
                if (!string.IsNullOrWhiteSpace(value) &&
                    !taskTypes.Contains(value.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    taskTypes.Add(value.Trim());
                }
            }

            var requestedToolShortlist = GetStringArrayArgument(
                args,
                "tool_shortlist",
                "toolShortlist",
                "shortlist",
                "tools",
                "selected_capabilities",
                "capabilities");
            var requestedShortlistSkills = GetStringArrayArgument(
                args,
                "shortlist_skills",
                "shortlistSkills",
                "skills",
                "selected_skills");
            var maxCapabilities = Math.Clamp(
                GetIntArgument(args, "max_capabilities", 8, "maxCapabilities", "max_tools"),
                1,
                30);
            var maxSkills = Math.Clamp(
                GetIntArgument(args, "max_skills", 3, "maxSkills"),
                0,
                20);

            // Run Core goal/task-type/dependency intelligence over the chat + real project context.
            var analysis = _runtime.TaskIntelligence.Analyze(
                description,
                contextText,
                projectContext,
                taskTypes,
                requestedToolShortlist,
                requestedShortlistSkills,
                maxCapabilities,
                maxSkills,
                cancellationToken);

            var taskId = "task_" + Guid.NewGuid().ToString("N");
            var createdAt = DateTimeOffset.UtcNow;
            var recommendedSkillIds = analysis.ShortlistSkillIds.ToList();

            // A new prepared task always starts a fresh lifecycle at the first stage so coding work
            // cannot inherit implementation authority from a previous task or mid-workflow state.
            var stageReset = false;
            if (_runtime.Stages.Count > 1 && _runtime.Stages.CurrentIndex != 0)
            {
                _runtime.Stages.Reset();
                _runtime.Workflow.Reset();
                _runtime.Workflow.OnStageEntered();
                stageReset = true;
            }

            _runtime.Workflow.BeginTask(
                taskId,
                description,
                projectContext,
                explicitStack,
                recommendedSkillIds,
                analysis.ShortlistCapabilityIds,
                analysis.TaskTypeIds,
                analysis.Goal);
            var workflowStatus = _runtime.Workflow.ToJson();
            var stage = _runtime.Stages.Current;
            var plan = new JsonObject
            {
                ["taskId"] = taskId,
                ["description"] = description,
                ["goal"] = analysis.Goal,
                ["contextProvided"] = contextText.Length > 0,
                ["createdAt"] = createdAt.ToString("O"),
                ["stageReset"] = stageReset,
                ["authority"] = new JsonObject
                {
                    ["coordinator"] = "AIO-MCP",
                    ["codingAuthority"] = "aio.code-intelligence",
                    ["roles"] = new JsonArray(
                        "AIO-MCP coordinates the software development lifecycle and validates stage gates.",
                        "CodeIntelligence owns coding-project identification, source understanding and targeted code changes.",
                        "Skills provide mandatory specialist guidance discovered and loaded during research.",
                        "The LLM reasons, decides and executes inside this workflow.")
                },
                ["stage"] = new JsonObject
                {
                    ["stageName"] = stage.StageName,
                    ["index"] = _runtime.Stages.CurrentIndex,
                    ["instruction"] = stage.Instruction,
                    ["considerations"] = ProjectIntelligence.ToJsonArray(stage.Considerations)
                },
                ["technologyStack"] = workflowStatus["technologyStack"]?.DeepClone(),
                ["workflow"] = workflowStatus.DeepClone(),
                ["taskUnderstanding"] = analysis.TaskUnderstanding.DeepClone(),
                ["clarifyingQuestions"] = analysis.TaskUnderstanding["clarification"]?["questions"]?.DeepClone() ?? new JsonArray(),
                ["toolShortlist"] = analysis.ToolShortlist.DeepClone(),
                ["hotPath"] = analysis.HotPath.DeepClone(),
                ["dependencies"] = analysis.Dependencies.DeepClone(),
                ["skillDiscovery"] = new JsonObject
                {
                    ["mandatory"] = true,
                    ["discovered"] = workflowStatus["skillsDiscovered"]?.DeepClone() ?? false,
                    ["rankingProvided"] = true,
                    ["recommendedSkillIds"] = ProjectIntelligence.ToJsonArray(recommendedSkillIds),
                    ["shortlistSkillIds"] = ProjectIntelligence.ToJsonArray(recommendedSkillIds),
                    ["requiredSkillPool"] = workflowStatus["requiredSkillPool"]?.DeepClone(),
                    ["minimumRelevantSkills"] = workflowStatus["skillsRequiredToLoad"]?.DeepClone(),
                    ["loadedSkills"] = workflowStatus["loadedSkills"]?.DeepClone(),
                    ["languageCoverage"] = workflowStatus["languageSkillCoverage"]?.DeepClone()
                },
                // Clone arrays so later tool responses cannot mutate the saved plan copy.
                ["categories"] = analysis.Categories.DeepClone(),
                ["capabilities"] = analysis.Capabilities.DeepClone(),
                ["skills"] = analysis.Skills.DeepClone(),
                ["suggestedWorkflow"] = analysis.SuggestedWorkflow.DeepClone(),
                ["loadedSkills"] = ProjectIntelligence.ToJsonArray(_runtime.Session.SnapshotLoadedSkills()),
                ["nextActions"] = ProjectIntelligence.ToJsonArray(
                [
                    "State the inferred goal/task type and answer taskUnderstanding.researchQuestions (what installed plugins/capabilities could help solve this task — useful options, not only strict dependencies?); if taskUnderstanding.clarification.needed is true, ask one concise question with the supplied options and recommended default, otherwise proceed with the stated assumptions.",
                    "Search installed plugins/capabilities/skills organically before planning or using generic tools; use returned suggestions/Did-you-mean hints when an identifier misses; if installed plugins do not cover a useful need, load the internal aio-official-plugins skill and use aio.plugin.official.search to find official aio-mcp plugins, then ask the user whether they want to use/install any before acting. Official plugin discovery is host-only (built-in aio.core), never third-party.",
                    "Load shortlist skills with load_skill (mandatory research evidence); search_skills first if additional specialist knowledge is needed.",
                    "Execute the shortlisted capabilities in hotPath/suggestedWorkflow order using execute_capability with this taskId; aio.guide.explain is always allowed for knowledge-first answers.",
                    "If a needed capability is missing from toolShortlist, amend first via check_in event=tool_shortlist_amendment with details.toolShortlistAdd and a reason."
                ]),
                ["notes"] = ProjectIntelligence.ToJsonArray(
                [
                    "AIO-MCP coordinates the lifecycle: comply with get_stage, check_in and set_stage gates; do not skip stages.",
                    "AIO-MCP-first: prioritise AIO MCP tools/capabilities over generic shell/file tools; use CodeIntelligence for all source inspection and edits when available, and record any genuine capability gap with check_in.",
                    "CodeIntelligence is the authoritative interface for coding work; consult it before generic shell/file tools and use its capabilities whenever they apply.",
                    "MANDATORY: the technology stack above comes from actual project context; do not infer the stack from wording alone.",
                    "BINDING TOOL SHORTLIST: execute only toolShortlist capabilities (except aio.guide.explain) unless you first amend the shortlist via check_in(event='tool_shortlist_amendment', details={toolShortlistAdd:[...], reason:'...'}).",
                    "OFFICIAL PLUGINS: official aio-mcp plugin discovery is a host-only built-in aio.core feature (skill aio-official-plugins + capability aio.plugin.official.search); never search or present third-party repos as official, and always ask the user before installing or trusting a plugin.",
                    "MANDATORY: call search_skills and load at least two relevant skills (or all available when fewer) with load_skill before advancing from research; follow their instructions throughout the task.",
                    "Resolve missing details from built-in skills, guide topics, project context and toolShortlist dependencies first; ask the user only for information not covered by those, with concrete options and a recommended default.",
                    "Call check_in with evidence and advance with set_stage only when get_stage reports no missingRequirements.",
                    "Use get_capability for input schemas and full metadata before executing a capability.",
                    "Pass this taskId when executing capabilities to keep execution traces linked to the plan."
                ])
            };

            // Persist a deep-cloned copy of the plan in session state for traceability.
            _runtime.Session.SaveTask(new PreparedTaskRecord
            {
                TaskId = taskId,
                Description = description,
                CreatedAt = createdAt,
                Plan = (JsonObject)plan.DeepClone()
            });

            return ToolCallOutcome.Ok(plan);
        }

        /// <summary>
        /// Builds a dependency-ordered execution workflow from the selected capabilities.
        /// </summary>
        /// <param name="selected">The ranked capabilities selected for the task, in recommendation order.</param>
        /// <returns>A list of capability ids ordered so every dependency appears before its dependents.</returns>
        /// <remarks>
        /// Uses depth-first post-order traversal of the descriptor <c>Requires</c> graph with a
        /// visited set to prevent cycles and duplicates. Unknown dependency ids are silently skipped,
        /// and only capabilities reachable from the selected set are included.
        /// </remarks>
        /// <example>
        /// <code>
        /// // If "capability.b" requires "capability.a", selecting b yields:
        /// // ["capability.a", "capability.b"]
        /// </code>
        /// </example>
        private List<string> BuildSuggestedWorkflow(IReadOnlyList<RegisteredCapability> selected)
        {
            var result = new List<string>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Depth-first post-order visit: dependencies are emitted before the capability itself.
            void Visit(string capabilityId)
            {
                // Guard against cycles and duplicate visits across selected roots.
                if (!visited.Add(capabilityId))
                {
                    return;
                }

                var capability = _runtime.Registries.Capabilities.Get(capabilityId);
                if (capability is null)
                {
                    // Ignore dangling dependency ids that are no longer registered.
                    return;
                }

                foreach (var dependency in capability.Descriptor.Requires)
                {
                    Visit(dependency);
                }

                result.Add(capabilityId);
            }

            // Walk each selected capability; the visited set makes repeated paths effectively no-ops.
            foreach (var capability in selected)
            {
                Visit(capability.Descriptor.Id);
            }

            return result;
        }

        /// <summary>
        /// Handles the <c>execute_capability</c> (and alias <c>invoke_capability</c>) tool, starting a
        /// capability execution and optionally waiting for completion before returning.
        /// </summary>
        /// <param name="args">
        /// JSON arguments containing required <c>capability_id</c> and optional <c>arguments</c>
        /// (JSON object), <c>task_id</c>, <c>async</c>, <c>wait_ms</c> and <c>timeout_ms</c>.
        /// </param>
        /// <param name="cancellationToken">Caller cancellation token passed to execution and waiting.</param>
        /// <returns>
        /// A <see cref="ToolCallOutcome"/> containing the execution status/result payload. Terminal
        /// failed, timed_out or cancelled statuses produce an error outcome; running or successful
        /// statuses produce a success outcome.
        /// </returns>
        /// <remarks>
        /// <para>
        /// Wait semantics: if <c>async</c> is true or the execution already completed, the call
        /// returns immediately. Otherwise it waits at most <c>wait_ms</c> (clamped 0..86,400,000 ms,
        /// defaulting to the platform <c>DefaultWaitMs</c>). When the wait elapses before completion,
        /// the payload is returned with <c>completed: false</c>, <c>waitTimedOut: true</c> and a hint
        /// describing polling, result retrieval and cancellation tools.
        /// </para>
        /// <para>
        /// Timeout semantics: optional <c>timeout_ms</c> is only accepted when it is a numeric JSON
        /// integer and is clamped to 1..86,400,000 ms as the hard execution timeout.
        /// </para>
        /// <para>
        /// Result retrieval uses <c>inline: false</c> so large outputs are returned by result
        /// reference according to the configured <c>MaxInlineResultBytes</c> threshold.
        /// </para>
        /// </remarks>
        /// <exception cref="AioToolException">
        /// Thrown with <c>invalid_arguments</c> when <c>capability_id</c> is missing or
        /// <c>arguments</c> is not an object, or <c>execution_not_found</c> if the started execution
        /// cannot be retrieved.
        /// </exception>
        /// <example>
        /// <code>
        /// {
        ///   "capability_id": "plugin.csharp.compile",
        ///   "arguments": { "target": "MyApp" },
        ///   "async": false,
        ///   "wait_ms": 30000,
        ///   "timeout_ms": 120000
        /// }
        /// </code>
        /// </example>
        private async Task<ToolCallOutcome> ExecuteCapabilityAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var capabilityId = RequireString(args, "capability_id", "capabilityId", "capability", "id", "name");

            // Resolve first so unknown identifiers produce helpful "did you mean" suggestions.
            var registeredCapability = _runtime.Registries.Capabilities.Get(capabilityId)
                ?? throw NotFoundWithSuggestions(
                    "capability_not_found",
                    "Capability",
                    capabilityId,
                    "Use search_capabilities to discover valid capability ids and get_capability for schemas.",
                    CapabilityCandidates());

            // Enforce AIO-MCP coding lifecycle gates before a mutating capability can run.
            _runtime.Workflow.ValidateCapabilityExecution(registeredCapability, capabilityId);

            // Enforce the binding tool shortlist (aio.guide.explain is always allowed) and record the
            // attempted execution so shortlist adherence and hot-path progress are visible.
            _runtime.Workflow.ValidateToolShortlist(registeredCapability, capabilityId);
            _runtime.Workflow.RecordCapabilityExecution(capabilityId);

            // Capability arguments must be a JSON object; accept common aliases and a JSON object
            // string so loosely typed clients still work.
            var capabilityArgs = AioJson.EmptyObject();
            if (TryGetArgument(args, out var argumentsElement, "arguments", "args", "parameters", "params", "input") &&
                argumentsElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (argumentsElement.ValueKind == JsonValueKind.Object)
                {
                    capabilityArgs = argumentsElement.Clone();
                }
                else if (argumentsElement.ValueKind == JsonValueKind.String)
                {
                    try
                    {
                        var parsed = JsonNode.Parse(argumentsElement.GetString() ?? "");
                        if (parsed is not JsonObject parsedObject)
                        {
                            throw new JsonException();
                        }

                        capabilityArgs = JsonSerializer.SerializeToElement(parsedObject, AioJson.Options);
                    }
                    catch (JsonException)
                    {
                        throw new AioToolException(
                            "invalid_arguments",
                            "The 'arguments' field must be a JSON object or a string containing a JSON object.");
                    }
                }
                else
                {
                    throw new AioToolException("invalid_arguments", "The 'arguments' field must be a JSON object.");
                }
            }

            var taskId = GetStringArgument(args, "task_id", "taskId", "task");
            var asyncMode = GetBoolArgument(args, "async", false, "async_mode", "background");

            // Wait duration bounds how long this MCP call blocks; 0 means return immediately.
            var waitMs = Math.Clamp(
                GetIntArgument(args, "wait_ms", _runtime.GlobalConfig.Runtime.DefaultWaitMs, "waitMs", "wait"),
                0,
                86_400_000);

            // Hard execution timeout is optional and only honored when supplied as an integer number.
            int? timeoutMs = null;
            var timeoutRaw = GetStringArgument(args, "timeout_ms", "timeoutMs", "timeout");
            if (int.TryParse(timeoutRaw, out var parsedTimeout))
            {
                timeoutMs = Math.Clamp(parsedTimeout, 1, 86_400_000);
            }

            // Start the execution with the current session's loaded skills and caller cancellation.
            var handle = _runtime.Executions.Start(capabilityId, capabilityArgs, new ExecutionOptions
            {
                TaskId = taskId,
                TimeoutMs = timeoutMs,
                LoadedSkillIds = _runtime.Session.SnapshotLoadedSkills(),
                CancellationToken = cancellationToken
            });

            // Completion can already be true for immediate/failed starts or a cached result.
            var completed = handle.Completion.IsCompleted;

            // Synchronous mode waits up to waitMs; async mode returns the running handle immediately.
            if (!asyncMode && !completed)
            {
                completed = await _runtime.Executions.WaitForCompletionAsync(handle, waitMs, cancellationToken);
            }

            // Retrieve the status/result snapshot using reference mode for large outputs.
            if (!_runtime.Executions.TryGetResult(handle.ExecutionId, inline: false,
                    _runtime.GlobalConfig.Runtime.MaxInlineResultBytes, out var payload))
            {
                throw new AioToolException("execution_not_found",
                    $"Execution '{handle.ExecutionId}' was not found after starting.");
            }

            // Determine terminal state from the payload status; pending/running/cancelling are non-terminal.
            var status = payload["status"]?.GetValue<string>() ?? "unknown";
            var terminal = status is not ("pending" or "running" or "cancelling");
            payload["completed"] = terminal;

            if (!terminal)
            {
                // Wait timed out or async mode was requested: mark as still running with guidance.
                payload["waitTimedOut"] = true;
                payload["hint"] = "Execution is still running. Poll get_execution_status(execution_id), " +
                                  "retrieve it later with get_execution_result, or stop it with cancel_execution.";
            }
            else
            {
                // Terminal result: clear any stale waitTimedOut flag and provide a tailored hint.
                payload.Remove("waitTimedOut");
                payload["hint"] = status == "succeeded"
                    ? "Result retrieved. Enrichment contributions are included under 'enrichments'."
                    : "Inspect the execution with inspect_execution for full traceability.";
            }

            // Report an error outcome only for terminal failure statuses, not for still-running work.
            var isError = terminal && status is "failed" or "timed_out" or "cancelled";
            return new ToolCallOutcome(payload, isError);
        }

        /// <summary>
        /// Handles the <c>get_execution_status</c> tool, returning compact status, progress, timing,
        /// result reference and error information for an execution.
        /// </summary>
        /// <param name="args">JSON arguments containing required <c>execution_id</c>.</param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>A success outcome containing the execution status payload.</returns>
        /// <remarks>
        /// This tool is read-only and safe to poll repeatedly while an execution runs.
        /// </remarks>
        /// <exception cref="AioToolException">Thrown with <c>execution_not_found</c> when the id is unknown.</exception>
        /// <example>
        /// <code>
        /// {
        ///   "execution_id": "exec_0123456789abcdef"
        /// }
        /// </code>
        /// </example>
        private Task<ToolCallOutcome> GetExecutionStatusAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var executionId = RequireString(args, "execution_id", "executionId", "execution", "id");
            if (!_runtime.Executions.TryGetStatus(executionId, out var payload))
            {
                throw new AioToolException("execution_not_found", $"Execution '{executionId}' was not found.");
            }

            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }

        /// <summary>
        /// Handles the <c>get_execution_result</c> tool, retrieving a completed execution's structured
        /// result and enrichment contributions.
        /// </summary>
        /// <param name="args">
        /// JSON arguments containing required <c>execution_id</c> and optional <c>inline</c> boolean.
        /// </param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>A success outcome containing the result payload.</returns>
        /// <remarks>
        /// By default large outputs are returned by result reference when they exceed the runtime's
        /// <c>MaxInlineResultBytes</c> threshold; setting <c>inline</c> to true forces complete
        /// output to be included in the response.
        /// </remarks>
        /// <exception cref="AioToolException">Thrown with <c>execution_not_found</c> when the id is unknown.</exception>
        /// <example>
        /// <code>
        /// {
        ///   "execution_id": "exec_0123456789abcdef",
        ///   "inline": false
        /// }
        /// </code>
        /// </example>
        private Task<ToolCallOutcome> GetExecutionResultAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var executionId = RequireString(args, "execution_id", "executionId", "execution", "id");

            // Caller chooses whether to override the inline-size threshold behavior.
            var inline = JsonUtil.GetBool(args, "inline", false);
            if (!_runtime.Executions.TryGetResult(executionId, inline,
                    _runtime.GlobalConfig.Runtime.MaxInlineResultBytes, out var payload))
            {
                throw new AioToolException("execution_not_found", $"Execution '{executionId}' was not found.");
            }

            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }

        /// <summary>
        /// Handles the <c>cancel_execution</c> tool, requesting cancellation of a running execution
        /// and returning the current status with cancellation outcome details.
        /// </summary>
        /// <param name="args">JSON arguments containing required <c>execution_id</c>.</param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>
        /// A success outcome containing the execution status (when available) augmented with
        /// <c>cancelRequested</c>, <c>message</c> and, on failure, <c>errorCode</c>.
        /// </returns>
        /// <remarks>
        /// An unknown execution id is converted to an <see cref="AioToolException"/>; other cases
        /// where cancellation cannot be requested (for example a terminal execution) are reported in
        /// the payload with <c>cancelRequested: false</c> and an error code.
        /// </remarks>
        /// <exception cref="AioToolException">Thrown with <c>execution_not_found</c> when the id is unknown.</exception>
        /// <example>
        /// <code>
        /// {
        ///   "execution_id": "exec_0123456789abcdef"
        /// }
        /// </code>
        /// </example>
        private Task<ToolCallOutcome> CancelExecutionAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var executionId = RequireString(args, "execution_id", "executionId", "execution", "id");
            var cancelled = _runtime.Executions.RequestCancel(executionId, out var errorCode, out var message);

            // Unknown execution ids are protocol-level errors rather than negative cancellation results.
            if (!cancelled && errorCode == "execution_not_found")
            {
                throw new AioToolException("execution_not_found", message);
            }

            // Prefer the current status snapshot; fall back to a minimal envelope if unavailable.
            var payload = _runtime.Executions.TryGetStatus(executionId, out var status)
                ? status
                : new JsonObject { ["executionId"] = executionId };
            payload["cancelRequested"] = cancelled;
            payload["message"] = message;

            // Include the failure reason code when cancellation was refused.
            if (!cancelled)
            {
                payload["errorCode"] = errorCode;
            }

            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }

        /// <summary>
        /// Handles the <c>inspect_execution</c> tool, returning full execution evidence including
        /// arguments, permission evaluation, timeline, child executions, shared state, enrichments
        /// and conflicts.
        /// </summary>
        /// <param name="args">JSON arguments containing required <c>execution_id</c>.</param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>A success outcome containing the full inspection payload.</returns>
        /// <remarks>
        /// Inspection is intended for diagnostics and audit trails; it is more verbose than
        /// <c>get_execution_status</c>.
        /// </remarks>
        /// <exception cref="AioToolException">Thrown with <c>execution_not_found</c> when the id is unknown.</exception>
        /// <example>
        /// <code>
        /// {
        ///   "execution_id": "exec_0123456789abcdef"
        /// }
        /// </code>
        /// </example>
        private Task<ToolCallOutcome> InspectExecutionAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var executionId = RequireString(args, "execution_id", "executionId", "execution", "id");
            if (!_runtime.Executions.TryInspect(executionId, out var payload))
            {
                throw new AioToolException("execution_not_found", $"Execution '{executionId}' was not found.");
            }

            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }

        /// <summary>
        /// Handles the <c>get_platform_status</c> tool, returning runtime version, storage and
        /// project paths, plugin states, registry counts, loaded skills, recent executions and
        /// diagnostics.
        /// </summary>
        /// <param name="args">JSON arguments; currently unused.</param>
        /// <param name="cancellationToken">Unused cancellation token, kept for uniform handler signature.</param>
        /// <returns>A success outcome containing the aggregated platform status payload.</returns>
        /// <remarks>
        /// Plugin state counts are computed from the discovered plugin list, and registry counts come
        /// from each live registry. The five most recent executions are included for quick
        /// operational visibility.
        /// </remarks>
        /// <example>
        /// <code>
        /// {}
        /// </code>
        /// </example>
        private Task<ToolCallOutcome> GetPlatformStatusAsync(JsonElement args, CancellationToken cancellationToken)
        {
            var plugins = _runtime.Plugins.Plugins;

            // Build compact details for every discovered plugin.
            var pluginDetails = new JsonArray();
            foreach (var plugin in plugins)
            {
                pluginDetails.Add(PluginSummary(plugin));
            }

            // Collect all plugin discovery/load diagnostics.
            var diagnostics = new JsonArray();
            foreach (var diagnostic in _runtime.Plugins.Diagnostics)
            {
                diagnostics.Add(diagnostic.ToJson());
            }

            // Assemble the status envelope from runtime, storage, project, plugin and registry state.
            var payload = new JsonObject
            {
                ["name"] = "aio-mcp",
                ["version"] = AioSdkInfo.Version,
                ["sdkVersion"] = AioSdkInfo.Version,
                ["startedAt"] = _runtime.StartedAt.ToString("O"),
                // Uptime is derived from the runtime start timestamp in milliseconds.
                ["uptimeMs"] = (long)(DateTimeOffset.UtcNow - _runtime.StartedAt).TotalMilliseconds,
                ["storage"] = new JsonObject
                {
                    ["root"] = _runtime.Storage.RootPath,
                    ["configPath"] = _runtime.Storage.ConfigPath,
                    ["logPath"] = _runtime.Logger.LogFilePath
                },
                ["project"] = new JsonObject
                {
                    ["name"] = _runtime.Project.Name,
                    ["root"] = _runtime.Project.RootPath,
                    ["configPath"] = _runtime.Project.ConfigPath,
                    ["hasProjectConfig"] = _runtime.ProjectConfig.Exists
                },
                ["runtime"] = new JsonObject
                {
                    ["defaultTimeoutMs"] = _runtime.GlobalConfig.Runtime.DefaultTimeoutMs,
                    ["defaultWaitMs"] = _runtime.GlobalConfig.Runtime.DefaultWaitMs,
                    ["maxInlineResultBytes"] = _runtime.GlobalConfig.Runtime.MaxInlineResultBytes,
                    ["enrichmentTimeoutMs"] = _runtime.GlobalConfig.Runtime.EnrichmentTimeoutMs,
                    ["contextProviderTimeoutMs"] = _runtime.GlobalConfig.Runtime.ContextProviderTimeoutMs
                },
                ["plugins"] = new JsonObject
                {
                    ["discovered"] = plugins.Count,
                    ["active"] = plugins.Count(p => p.State == PluginState.Active),
                    ["skipped"] = plugins.Count(p => p.State == PluginState.Skipped),
                    ["failed"] = plugins.Count(p => p.State == PluginState.Failed),
                    ["details"] = pluginDetails
                },
                ["registries"] = new JsonObject
                {
                    ["capabilities"] = _runtime.Registries.Capabilities.Count,
                    ["categories"] = _runtime.Registries.Categories.Count,
                    ["skills"] = _runtime.Registries.Skills.Count,
                    ["fileTypes"] = _runtime.Registries.FileTypes.TypeCount,
                    ["fileHandlers"] = _runtime.Registries.FileTypes.HandlerCount,
                    ["enrichers"] = _runtime.Registries.Enrichers.Count,
                    ["contextProviders"] = _runtime.Registries.ContextProviders.Count,
                    ["coreTools"] = ReservedToolNames.Length,
                    ["pluginTools"] = _runtime.Registries.Tools.Count,
                    ["pluginResources"] = _runtime.Registries.Resources.All().Count
                },
                ["loadedSkills"] = ProjectIntelligence.ToJsonArray(_runtime.Session.SnapshotLoadedSkills()),
                ["stage"] = _runtime.Stages.ToSummaryJson(),
                ["workflow"] = _runtime.Workflow.ToJson(),
                // Include a short recent-execution window for operational awareness.
                ["recentExecutions"] = _runtime.Executions.ListRecent(5),
                ["diagnostics"] = diagnostics
            };

            return Task.FromResult(ToolCallOutcome.Ok(payload));
        }
    }
}

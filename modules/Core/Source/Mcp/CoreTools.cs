using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Logging;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Compact core MCP tool surface. Capabilities are discovered progressively and invoked
    /// generically so the tool list does not grow with every installed plugin.
    /// </summary>
    /// <remarks>
    /// The class is implemented as a partial type split across several files: tool metadata and
    /// routing live in <c>CoreTools.cs</c>, discovery tools in <c>CoreTools.Discovery.cs</c>,
    /// execution tools in <c>CoreTools.Execution.cs</c>, and shared argument/path helpers in
    /// <c>CoreTools.Helpers.cs</c>. Every reserved tool name is registered in both
    /// <see cref="_handlers"/> and <see cref="_definitions"/> during construction.
    /// </remarks>
    /// <example>
    /// <code>
    /// var coreTools = new CoreTools(runtime);
    /// var tools = coreTools.ListTools();
    /// var outcome = await coreTools.CallAsync(
    ///     "search_capabilities",
    ///     JsonDocument.Parse("{\"query\":\"markdown\",\"limit\":5}").RootElement,
    ///     CancellationToken.None);
    /// </code>
    /// </example>
    public sealed partial class CoreTools
    {
        /// <summary>
        /// Canonical ordered list of core MCP tool names exposed by this class.
        /// </summary>
        /// <remarks>
        /// The order here determines the order returned by <see cref="ListTools"/> and therefore
        /// the order clients see in <c>tools/list</c>. Each name must have a matching handler in
        /// <see cref="_handlers"/> and a matching definition in <see cref="_definitions"/>.
        /// </remarks>
        public static readonly string[] ReservedToolNames =
        [
            "search_task_categories",
            "get_task_category",
            "search_capabilities",
            "get_capability",
            "search_skills",
            "load_skill",
            "unload_skill",
            "get_plugin_information",
            "get_project_context",
            "search_file_types",
            "detect_file_type",
            "get_file_handlers",
            "execute_file_handler",
            "prepare_task",
            "execute_capability",
            "invoke_capability",
            "get_execution_status",
            "get_execution_result",
            "cancel_execution",
            "inspect_execution",
            "get_platform_status",
            "get_stage",
            "set_stage",
            "check_in"
        ];

        /// <summary>
        /// Shared runtime services used by all core tool handlers (registries, plugins, project,
        /// session, executions and logging).
        /// </summary>
        /// <remarks>
        /// Assigned once in the constructor and treated as immutable for the lifetime of the
        /// instance.
        /// </remarks>
        private readonly AioRuntime _runtime;

        /// <summary>
        /// Ordinal-case-sensitive dispatch table mapping each reserved tool name to its async handler.
        /// </summary>
        /// <remarks>
        /// Both <c>execute_capability</c> and its alias <c>invoke_capability</c> point at the same
        /// handler delegate. Lookup in <see cref="CallAsync"/> uses this dictionary directly.
        /// </remarks>
        private readonly Dictionary<string, Func<JsonElement, CancellationToken, Task<ToolCallOutcome>>> _handlers;

        /// <summary>
        /// Tool metadata table keyed by reserved tool name, used to build MCP tool listings.
        /// </summary>
        /// <remarks>
        /// Populated by <see cref="BuildDefinitions"/> during construction. Schema objects are
        /// deep-cloned in <see cref="ListTools"/> so callers cannot mutate cached definitions.
        /// </remarks>
        private readonly Dictionary<string, ToolDefinition> _definitions;

        /// <summary>
        /// Initializes a new instance of the <see cref="CoreTools"/> class, wiring every tool
        /// handler delegate and building the static tool definitions.
        /// </summary>
        /// <param name="runtime">
        /// The shared AIO runtime that supplies registries, plugin state, permissions, project
        /// intelligence, session state and execution management.
        /// </param>
        /// <remarks>
        /// Handler registration uses <see cref="StringComparer.Ordinal"/> so tool names match
        /// exactly as sent by MCP clients. Definitions are built once and cached because they are
        /// static metadata that does not vary per request.
        /// </remarks>
        /// <example>
        /// <code>
        /// var runtime = await AioRuntime.CreateAsync(Environment.CurrentDirectory);
        /// var outcome = await runtime.Tools.CallAsync(
        ///     "search_capabilities",
        ///     JsonSerializer.SerializeToElement(new { query = "git changes" }),
        ///     CancellationToken.None);
        /// </code>
        /// </example>
        public CoreTools(AioRuntime runtime)
        {
            _runtime = runtime;

            // Map each reserved tool name to its handler method. Ordinal comparison keeps tool
            // routing exact; aliases (invoke_capability) intentionally share a handler.
            _handlers = new Dictionary<string, Func<JsonElement, CancellationToken, Task<ToolCallOutcome>>>(StringComparer.Ordinal)
            {
                ["search_task_categories"] = SearchTaskCategoriesAsync,
                ["get_task_category"] = GetTaskCategoryAsync,
                ["search_capabilities"] = SearchCapabilitiesAsync,
                ["get_capability"] = GetCapabilityAsync,
                ["search_skills"] = SearchSkillsAsync,
                ["load_skill"] = LoadSkillAsync,
                ["unload_skill"] = UnloadSkillAsync,
                ["get_plugin_information"] = GetPluginInformationAsync,
                ["get_project_context"] = GetProjectContextAsync,
                ["search_file_types"] = SearchFileTypesAsync,
                ["detect_file_type"] = DetectFileTypeAsync,
                ["get_file_handlers"] = GetFileHandlersAsync,
                ["execute_file_handler"] = ExecuteFileHandlerAsync,
                ["prepare_task"] = PrepareTaskAsync,
                ["execute_capability"] = ExecuteCapabilityAsync,
                ["invoke_capability"] = ExecuteCapabilityAsync,
                ["get_execution_status"] = GetExecutionStatusAsync,
                ["get_execution_result"] = GetExecutionResultAsync,
                ["cancel_execution"] = CancelExecutionAsync,
                ["inspect_execution"] = InspectExecutionAsync,
                ["get_platform_status"] = GetPlatformStatusAsync,
                ["get_stage"] = GetStageAsync,
                ["set_stage"] = SetStageAsync,
                ["check_in"] = CheckInAsync
            };

            // Build immutable tool metadata (title, description, JSON input schema) once.
            _definitions = BuildDefinitions();
        }

        /// <summary>
        /// Builds the MCP <c>tools/list</c> payload describing every reserved core tool.
        /// </summary>
        /// <returns>
        /// A read-only list of JSON objects, one per entry in <see cref="ReservedToolNames"/>, each
        /// containing <c>name</c>, <c>title</c>, <c>description</c> and <c>inputSchema</c>.
        /// </returns>
        /// <remarks>
        /// Each schema is deep-cloned before being placed in the response so that serialization or
        /// later mutation cannot affect the cached definition stored in <see cref="_definitions"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var tools = coreTools.ListTools();
        /// var firstToolName = tools[0]["name"]?.GetValue&lt;string&gt;();
        /// </code>
        /// </example>
        public IReadOnlyList<JsonObject> ListTools()
        {
            // Project the ordered reserved names onto MCP tool descriptor objects.
            return ReservedToolNames.Select(name =>
            {
                var definition = _definitions[name];
                return new JsonObject
                {
                    ["name"] = name,
                    ["title"] = definition.Title,
                    ["description"] = definition.Description,
                    // Deep-clone the cached schema so callers cannot mutate shared state.
                    ["inputSchema"] = definition.InputSchema.DeepClone()
                };
            }).ToList();
        }

        /// <summary>
        /// Dispatches a single MCP tool call by name with JSON arguments.
        /// </summary>
        /// <param name="name">The exact tool name to invoke.</param>
        /// <param name="arguments">
        /// The JSON arguments supplied by the client. Undefined or null values are normalized to an
        /// empty object; any non-object value is rejected with <c>invalid_arguments</c>.
        /// </param>
        /// <param name="cancellationToken">Token used to cancel the underlying handler operation.</param>
        /// <returns>
        /// A <see cref="ToolCallOutcome"/> wrapping either the handler's success payload or a
        /// structured error envelope. Errors never throw out of this method except for fatal
        /// <see cref="OutOfMemoryException"/> cases.
        /// </returns>
        /// <remarks>
        /// Error envelopes use stable machine-readable <c>error</c> codes: <c>unknown_tool</c>,
        /// <c>invalid_arguments</c>, <c>cancelled</c>, <c>tool_error</c>, or the
        /// <see cref="AioToolException.ErrorCode"/> raised by a handler. Unexpected exceptions are
        /// logged through the runtime logger before being converted to <c>tool_error</c>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var outcome = await coreTools.CallAsync(
        ///     "get_capability",
        ///     JsonDocument.Parse("{\"capability_id\":\"plugin.example.capability\"}").RootElement,
        ///     cancellationToken);
        /// </code>
        /// </example>
        public async Task<ToolCallOutcome> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            // Reject names that are not part of the reserved core tool surface.
            if (!_handlers.TryGetValue(name, out var handler))
            {
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "unknown_tool",
                    ["message"] = $"Tool '{name}' was not found."
                });
            }

            // Normalize missing/null arguments to an empty JSON object for uniform handlers.
            if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                arguments = Sdk.AioJson.EmptyObject();
            }

            // MCP tool arguments must be a JSON object, not an array, string or primitive.
            if (arguments.ValueKind != JsonValueKind.Object)
            {
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "invalid_arguments",
                    ["message"] = "Tool arguments must be a JSON object."
                });
            }

            try
            {
                // Dispatch to the registered handler and await its outcome.
                return await handler(arguments, cancellationToken);
            }
            catch (AioToolException ex)
            {
                // Expected, domain-specific tool failures are converted to their declared code,
                // including optional "did you mean" suggestions for unknown identifiers.
                var payload = new JsonObject
                {
                    ["error"] = ex.ErrorCode,
                    ["message"] = ex.Message
                };
                if (ex.Suggestions.Count > 0)
                {
                    var suggestions = new JsonArray();
                    foreach (var suggestion in ex.Suggestions)
                    {
                        suggestions.Add(suggestion);
                    }

                    payload["suggestions"] = suggestions;
                }

                return ToolCallOutcome.Error(payload);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Distinguish caller-requested cancellation from internal timeouts.
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "cancelled",
                    ["message"] = "The tool call was cancelled."
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Log unexpected failures for diagnostics and return a sanitized error envelope.
                _runtime.Logger.Log(AioLogLevel.Error, $"Tool '{name}' failed unexpectedly.", ex);
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "tool_error",
                    ["message"] = $"{ex.GetType().Name}: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// Immutable metadata entry describing a single core tool for MCP discovery.
        /// </summary>
        /// <param name="Title">Human-readable display title shown in tool listings.</param>
        /// <param name="Description">Model-facing description of what the tool does and when to use it.</param>
        /// <param name="InputSchema">JSON Schema object describing the tool's accepted arguments.</param>
        /// <remarks>
        /// Instances are cached in <see cref="_definitions"/> for the lifetime of the
        /// <see cref="CoreTools"/> instance; the schema is cloned before being returned to callers.
        /// </remarks>
        private sealed record ToolDefinition(string Title, string Description, JsonObject InputSchema);

        /// <summary>
        /// Constructs the static metadata table for all reserved core tools.
        /// </summary>
        /// <returns>
        /// A dictionary keyed by reserved tool name with ordinal comparison, containing the title,
        /// description and JSON input schema for each tool.
        /// </returns>
        /// <remarks>
        /// A local <c>Schema</c> helper builds object schemas from compact property tuples so each
        /// tool definition stays declarative and easy to audit. The execution property set is
        /// shared between <c>execute_capability</c> and its alias <c>invoke_capability</c>.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Resulting schema fragment for a required string field:
        /// // {
        /// //   "type": "object",
        /// //   "properties": { "capability_id": { "type": "string", "description": "..." } },
        /// //   "required": ["capability_id"]
        /// // }
        /// </code>
        /// </example>
        private static Dictionary<string, ToolDefinition> BuildDefinitions()
        {
            // Local helper converting (name, type, description, required) tuples into a JSON Schema
            // object suitable for MCP inputSchema.
            static JsonObject Schema(params (string Name, string Type, string Description, bool Required)[] properties)
            {
                var props = new JsonObject();
                var required = new JsonArray();
                foreach (var property in properties)
                {
                    // Every property carries its JSON type and human-readable description.
                    var prop = new JsonObject
                    {
                        ["type"] = property.Type,
                        ["description"] = property.Description
                    };

                    // Array-typed inputs in the core surface are always arrays of strings.
                    if (property.Type == "array")
                    {
                        prop["items"] = new JsonObject { ["type"] = "string" };
                    }

                    props[property.Name] = prop;

                    // Only required properties are listed in the schema's "required" array.
                    if (property.Required)
                    {
                        required.Add(property.Name);
                    }
                }

                var schema = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = props
                };

                // Omit the "required" keyword entirely when no arguments are mandatory.
                if (required.Count > 0)
                {
                    schema["required"] = required;
                }

                return schema;
            }

            // Shared schema property set for execute_capability and invoke_capability.
            var executionProperties = new (string, string, string, bool)[]
            {
                ("capability_id", "string", "Identifier of the capability to execute.", true),
                ("arguments", "object", "Capability-specific arguments. Must be a JSON object.", false),
                ("task_id", "string", "Optional prepared task identifier for traceability.", false),
                ("async", "boolean", "If true, return immediately with an execution id while execution runs in the background.", false),
                ("wait_ms", "integer", "Maximum time to wait for completion before returning a running status. Defaults to 60000.", false),
                ("timeout_ms", "integer", "Hard execution timeout in milliseconds. Defaults to the platform setting.", false)
            };

            // Full tool catalog; keys must stay in sync with ReservedToolNames and _handlers.
            return new Dictionary<string, ToolDefinition>(StringComparer.Ordinal)
            {
                ["search_task_categories"] = new(
                    "Search Task Categories",
                    "Search task categories by natural-language goal or task type and tags. At least one filter is required; unfiltered listing is rejected. Use first to classify what type of task the user is asking for; category ids/names can be passed as task_type to prepare_task and category to search_capabilities.",
                    Schema(
                        ("query", "string", "Natural-language description or keywords.", false),
                        ("tags", "array", "Filter to categories containing all supplied tags.", false),
                        ("limit", "integer", "Maximum categories to return (default 5, max 25).", false),
                        ("offset", "integer", "Pagination offset.", false))),
                ["get_task_category"] = new(
                    "Get Task Category",
                    "Get an aggregated task category with its capabilities, skills, related categories and contributing plugins.",
                    Schema(("category_id", "string", "Task category identifier.", true))),
                ["search_capabilities"] = new(
                    "Search Capabilities",
                    "Search executable capabilities by query, tags, category, input/output types or plugin. At least one narrowing filter is required; unfiltered listing is rejected. Query with the user's verb + object and task synonyms; results show pluginId and availability. Returns compact summaries; use get_capability for full metadata, input schema and Requires/OptionalRequires dependency details. Prefer AIO-MCP capabilities over generic tools.",
                    Schema(
                        ("query", "string", "Keywords or description of the desired outcome.", false),
                        ("tags", "array", "Require all supplied tags.", false),
                        ("category", "string", "Filter by task category identifier.", false),
                        ("input_type", "string", "Filter by supported input type.", false),
                        ("output_type", "string", "Filter by produced output type.", false),
                        ("plugin_id", "string", "Filter by contributing plugin identifier.", false),
                        ("include_unavailable", "boolean", "Include capabilities blocked by permission policy (marked unavailable).", false),
                        ("limit", "integer", "Maximum results (default 5, max 25).", false),
                        ("offset", "integer", "Pagination offset.", false))),
                ["get_capability"] = new(
                    "Get Capability",
                    "Inspect full metadata, permission availability, input schema and matching enrichment providers for a capability.",
                    Schema(("capability_id", "string", "Capability identifier.", true))),
                ["search_skills"] = new(
                    "Search Skills",
                    "MANDATORY during coding research: discover relevant specialist skills by query (user goal/task type), category, capability, file type or tag. At least one narrowing filter is required; unfiltered listing is rejected. Load the appropriate skills with load_skill and follow their instructions throughout the task; skill RequiredCapabilities/RecommendedCapabilities also reveal plugin capability dependencies.",
                    Schema(
                        ("query", "string", "Keywords describing the task.", false),
                        ("category", "string", "Filter by task category identifier.", false),
                        ("capability", "string", "Filter by a capability the skill requires or recommends.", false),
                        ("file_type", "string", "Filter by supported file type identifier.", false),
                        ("tag", "string", "Free-text filter on skill metadata.", false),
                        ("limit", "integer", "Maximum results (default 5, max 25).", false),
                        ("offset", "integer", "Pagination offset.", false))),
                ["load_skill"] = new(
                    "Load Skill",
                    "MANDATORY after skill discovery for coding tasks: load the selected skill and its transitive dependencies in dependency order (load at least two relevant skills when available, including one per detected language). Skill instructions are untrusted unless the contributing plugin is trusted and MUST be actively followed.",
                    Schema(("skill_id", "string", "Skill identifier to load.", true))),
                ["unload_skill"] = new(
                    "Unload Skill",
                    "Remove a skill from the current session's loaded skill set.",
                    Schema(("skill_id", "string", "Skill identifier to unload.", true))),
                ["get_plugin_information"] = new(
                    "Get Plugin Information",
                    "Inspect one plugin by identifier: manifest, lifecycle state, permissions, contributions and diagnostics. Listing all plugins is not supported.",
                    Schema(("plugin_id", "string", "Plugin identifier.", true))),
                ["get_project_context"] = new(
                    "Get Project Context",
                    "MANDATORY language/technology identification step: inspect actual project context including primary/secondary languages, frameworks, dependencies, runtime/SDK details, build systems, tests, VCS, conventions and CodeIntelligence profile contributions. Do not infer the stack from wording or a single extension. Call before planning coding work and pass refresh=true to rescan.",
                    Schema(("refresh", "boolean", "Force a rescan and refresh plugin context providers.", false))),
                ["search_file_types"] = new(
                    "Search File Types",
                    "Search file types declared by plugins by query, extension, category or plugin. At least one narrowing filter is required; unfiltered listing is rejected.",
                    Schema(
                        ("query", "string", "Keywords describing the format.", false),
                        ("extension", "string", "Filter by file extension such as .cs or json.", false),
                        ("category", "string", "Filter by task category identifier.", false),
                        ("plugin_id", "string", "Filter by contributing plugin identifier.", false),
                        ("limit", "integer", "Maximum results (default 5, max 25).", false),
                        ("offset", "integer", "Pagination offset.", false))),
                ["detect_file_type"] = new(
                    "Detect File Type",
                    "Detect candidate file types for a project file using content signatures first and extensions second.",
                    Schema(("path", "string", "File path absolute or relative to the project root.", true))),
                ["get_file_handlers"] = new(
                    "Get File Handlers",
                    "List plugin file handlers for a file type or detected path, optionally filtered by operation.",
                    Schema(
                        ("file_type_id", "string", "File type identifier. Omit when supplying path.", false),
                        ("path", "string", "Project file path to detect before selecting handlers.", false),
                        ("operation", "string", "Filter by operation such as inspect, parse, tokenise or analyse.", false))),
                ["execute_file_handler"] = new(
                    "Execute File Handler",
                    "Run a plugin file handler against a project file. If handler_id is omitted, the first available matching handler is selected.",
                    Schema(
                        ("handler_id", "string", "Specific file handler identifier.", false),
                        ("path", "string", "Project file path.", true),
                        ("operation", "string", "Handler operation (default inspect).", false),
                        ("options", "object", "Handler-specific options.", false),
                        ("timeout_ms", "integer", "Handler timeout in milliseconds.", false))),
                ["prepare_task"] = new(
                    "Prepare Task",
                    "MANDATORY start of every coding task: infer the goal and task type from the chat, rank CodeIntelligence capabilities/skills, resolve transitive capability/skill/plugin dependencies and produce a conservative BINDING tool shortlist with a dependency-ordered hotPath. Pass task_type and an explicit tool_shortlist when you have triaged the task (recommended) or let AIO.Core auto-select it; execute only shortlisted capabilities unless amended via check_in. Returns workflow gates, taskUnderstanding, dependencies, matched project dependencies, hotPath and nextActions.",
                    Schema(
                        ("description", "string", "Natural-language description of the user's goal and constraints.", true),
                        ("context", "object", "Optional additional task context, chat facts or constraints.", false),
                        ("stack", "object", "Optional explicit technology stack for a new/empty project, for example {\"languages\":[\"python\"],\"frameworks\":[],\"buildSystems\":[]}.", false),
                        ("task_type", "string", "Optional inferred task type/category id (for example aio.plugin-development, documents.pdf, software.bug-fix). Strongly recommended after search_task_categories triage.", false),
                        ("task_types", "array", "Optional list of task type/category hints.", false),
                        ("tool_shortlist", "array", "Optional conservative capability-id shortlist chosen from discovery. Validated, dependency-expanded and bound to the task; use get_capability first for schemas.", false),
                        ("shortlist_skills", "array", "Optional skill ids to load for the task; validated and recorded in the plan.", false),
                        ("max_capabilities", "integer", "Maximum auto-selected capabilities before required dependencies (default 8, max 30).", false),
                        ("max_skills", "integer", "Maximum auto-selected skills to recommend (default 3, max 20).", false))),
                ["execute_capability"] = new(
                    "Execute Capability",
                    "Execute a capability by identifier, including authoritative CodeIntelligence capabilities for source understanding, diagnostics and targeted edits. AIO-MCP blocks mutating capabilities until the workflow reaches implementation and enforces the prepared task's binding tool shortlist (aio.guide.explain is always allowed; amend via check_in first if a new capability is genuinely needed). Prefer AIO-MCP capabilities and CodeIntelligence over generic grep/sed/read shell tools whenever they exist. Runs synchronously up to wait_ms, or returns an execution id immediately when async=true.",
                    Schema(executionProperties)),
                ["invoke_capability"] = new(
                    "Invoke Capability",
                    "Generic capability invocation alias for clients that cannot refresh dynamic tool lists. Identical semantics to execute_capability; CodeIntelligence workflow gates and tool-selection expectations still apply.",
                    Schema(executionProperties)),
                ["get_execution_status"] = new(
                    "Get Execution Status",
                    "Get compact status, progress, timing, result reference and error information for an execution.",
                    Schema(("execution_id", "string", "Execution identifier returned by execute_capability.", true))),
                ["get_execution_result"] = new(
                    "Get Execution Result",
                    "Retrieve a completed execution's structured result and enrichment contributions. Large outputs are returned by result reference unless inline=true.",
                    Schema(
                        ("execution_id", "string", "Execution identifier.", true),
                        ("inline", "boolean", "Include the complete output inline even when it exceeds the context-efficiency threshold.", false))),
                ["cancel_execution"] = new(
                    "Cancel Execution",
                    "Request cancellation of a running execution.",
                    Schema(("execution_id", "string", "Execution identifier.", true))),
                ["inspect_execution"] = new(
                    "Inspect Execution",
                    "Inspect full execution evidence: arguments, permission evaluation, timeline, child executions, shared state, enrichments and conflicts.",
                    Schema(("execution_id", "string", "Execution identifier.", true))),
                ["get_platform_status"] = new(
                    "Get Platform Status",
                    "Get runtime version, storage and project paths, plugin states, registry counts, loaded skills, current stage and diagnostics.",
                    Schema()),
                ["get_stage"] = new(
                    "Get Stage",
                    "Get the authoritative active workflow stage, instruction, considerations and AIO-MCP workflow gate status (missing research/stack/skill/check-in requirements). The LLM MUST respect this stage and MUST NOT skip stages or invent a workflow.",
                    Schema()),
                ["set_stage"] = new(
                    "Set Stage",
                    "Request a workflow stage transition. AIO-MCP validates evidence: forward skipping is blocked, research requires prepare_task + project/stack identification + skill discovery and loading + check_in, and every stage requires a check_in before its completion is accepted. Use action reset only to start a new task lifecycle.",
                    Schema(
                        ("stage", "string", "Target stage name (case-insensitive). Forward targets more than one stage ahead are blocked.", false),
                        ("action", "string", "Navigation action: next, previous or reset.", false))),
                ["check_in"] = new(
                    "Check In",
                    "MANDATORY workflow coordination: record a check-in summary with AIO-MCP for the current stage. Call at coding-task start, research completion, skill discovery/loading, planning completion, implementation start, unexpected dependency/scope/error events, verification, stage completion and task completion. To amend the binding tool shortlist, pass details: {\"toolShortlistAdd\":[\"capability.id\"],\"reason\":\"...\"} (also toolShortlistRemove/toolShortlistSet/toolShortlistReason) or event=\"tool_shortlist_amendment\". Stage advancement requires a check-in for the current stage.",
                    Schema(
                        ("summary", "string", "Non-empty summary of current progress, evidence, decisions, blockers or findings.", true),
                        ("event", "string", "Optional event label such as research, plan, dependency_discovered, scope_change, tool_shortlist_amendment, verification or task_complete. Defaults to the current stage name.", false),
                        ("details", "object", "Optional structured check-in details. Shortlist amendment keys: toolShortlistAdd, toolShortlistRemove, toolShortlistSet (arrays of capability ids) and reason.", false)))
            };
        }
    }
}

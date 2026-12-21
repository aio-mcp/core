using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Logging;

namespace AIO.Core.Mcp;

/// <summary>
/// Compact core MCP tool surface. Capabilities are discovered progressively and invoked
/// generically so the tool list does not grow with every installed plugin.
/// </summary>
public sealed partial class CoreTools
{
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
        "get_platform_status"
    ];

    private readonly AioRuntime _runtime;
    private readonly Dictionary<string, Func<JsonElement, CancellationToken, Task<ToolCallOutcome>>> _handlers;
    private readonly Dictionary<string, ToolDefinition> _definitions;

    public CoreTools(AioRuntime runtime)
    {
        _runtime = runtime;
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
            ["get_platform_status"] = GetPlatformStatusAsync
        };
        _definitions = BuildDefinitions();
    }

    public IReadOnlyList<JsonObject> ListTools()
    {
        return ReservedToolNames.Select(name =>
        {
            var definition = _definitions[name];
            return new JsonObject
            {
                ["name"] = name,
                ["title"] = definition.Title,
                ["description"] = definition.Description,
                ["inputSchema"] = definition.InputSchema.DeepClone()
            };
        }).ToList();
    }

    public async Task<ToolCallOutcome> CallAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!_handlers.TryGetValue(name, out var handler))
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "unknown_tool",
                ["message"] = $"Tool '{name}' was not found."
            });
        }

        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            arguments = Sdk.AioJson.EmptyObject();
        }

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
            return await handler(arguments, cancellationToken);
        }
        catch (AioToolException ex)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = ex.ErrorCode,
                ["message"] = ex.Message
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "cancelled",
                ["message"] = "The tool call was cancelled."
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _runtime.Logger.Log(AioLogLevel.Error, $"Tool '{name}' failed unexpectedly.", ex);
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "tool_error",
                ["message"] = $"{ex.GetType().Name}: {ex.Message}"
            });
        }
    }

    private sealed record ToolDefinition(string Title, string Description, JsonObject InputSchema);

    private static Dictionary<string, ToolDefinition> BuildDefinitions()
    {
        static JsonObject Schema(params (string Name, string Type, string Description, bool Required)[] properties)
        {
            var props = new JsonObject();
            var required = new JsonArray();
            foreach (var property in properties)
            {
                var prop = new JsonObject
                {
                    ["type"] = property.Type,
                    ["description"] = property.Description
                };
                if (property.Type == "array")
                {
                    prop["items"] = new JsonObject { ["type"] = "string" };
                }

                props[property.Name] = prop;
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
            if (required.Count > 0)
            {
                schema["required"] = required;
            }

            return schema;
        }

        var executionProperties = new (string, string, string, bool)[]
        {
            ("capability_id", "string", "Identifier of the capability to execute.", true),
            ("arguments", "object", "Capability-specific arguments. Must be a JSON object.", false),
            ("task_id", "string", "Optional prepared task identifier for traceability.", false),
            ("async", "boolean", "If true, return immediately with an execution id while execution runs in the background.", false),
            ("wait_ms", "integer", "Maximum time to wait for completion before returning a running status. Defaults to 60000.", false),
            ("timeout_ms", "integer", "Hard execution timeout in milliseconds. Defaults to the platform setting.", false)
        };

        return new Dictionary<string, ToolDefinition>(StringComparer.Ordinal)
        {
            ["search_task_categories"] = new(
                "Search Task Categories",
                "Find task categories relevant to an objective. Categories aggregate capabilities and skills contributed by multiple plugins. Start here for progressive discovery.",
                Schema(
                    ("query", "string", "Natural-language description or keywords.", false),
                    ("tags", "array", "Filter to categories containing all supplied tags.", false),
                    ("limit", "integer", "Maximum categories to return (default 10, max 50).", false),
                    ("offset", "integer", "Pagination offset.", false))),
            ["get_task_category"] = new(
                "Get Task Category",
                "Get an aggregated task category with its capabilities, skills, related categories and contributing plugins.",
                Schema(("category_id", "string", "Task category identifier.", true))),
            ["search_capabilities"] = new(
                "Search Capabilities",
                "Search executable capabilities by text, tags, category, input/output types or plugin. Returns compact summaries; use get_capability for full metadata and input schema.",
                Schema(
                    ("query", "string", "Keywords or description of the desired outcome.", false),
                    ("tags", "array", "Require all supplied tags.", false),
                    ("category", "string", "Filter by task category identifier.", false),
                    ("input_type", "string", "Filter by supported input type.", false),
                    ("output_type", "string", "Filter by produced output type.", false),
                    ("plugin_id", "string", "Filter by contributing plugin identifier.", false),
                    ("include_unavailable", "boolean", "Include capabilities blocked by permission policy (marked unavailable).", false),
                    ("limit", "integer", "Maximum results (default 10, max 100).", false),
                    ("offset", "integer", "Pagination offset.", false))),
            ["get_capability"] = new(
                "Get Capability",
                "Inspect full metadata, permission availability, input schema and matching enrichment providers for a capability.",
                Schema(("capability_id", "string", "Capability identifier.", true))),
            ["search_skills"] = new(
                "Search Skills",
                "Search procedural knowledge (skills) relevant to a task, category, capability or file type.",
                Schema(
                    ("query", "string", "Keywords describing the task.", false),
                    ("category", "string", "Filter by task category identifier.", false),
                    ("capability", "string", "Filter by a capability the skill requires or recommends.", false),
                    ("file_type", "string", "Filter by supported file type identifier.", false),
                    ("tag", "string", "Free-text filter on skill metadata.", false),
                    ("limit", "integer", "Maximum results (default 10, max 100).", false),
                    ("offset", "integer", "Pagination offset.", false))),
            ["load_skill"] = new(
                "Load Skill",
                "Load a skill and its transitive dependencies in dependency order. Skill instructions are untrusted unless the contributing plugin is trusted.",
                Schema(("skill_id", "string", "Skill identifier to load.", true))),
            ["unload_skill"] = new(
                "Unload Skill",
                "Remove a skill from the current session's loaded skill set.",
                Schema(("skill_id", "string", "Skill identifier to unload.", true))),
            ["get_plugin_information"] = new(
                "Get Plugin Information",
                "Inspect one installed plugin (manifest, lifecycle state, permissions, diagnostic errors) or list all discovered plugins when plugin_id is omitted.",
                Schema(("plugin_id", "string", "Plugin identifier. Omit to list all plugins.", false))),
            ["get_project_context"] = new(
                "Get Project Context",
                "Get cached, incrementally updated project intelligence: structure, languages, frameworks, dependencies, build systems, tests, VCS and plugin context contributions.",
                Schema(("refresh", "boolean", "Force a rescan and refresh plugin context providers.", false))),
            ["search_file_types"] = new(
                "Search File Types",
                "Search file types declared by plugins, including extensions, MIME types, operations and available handlers.",
                Schema(
                    ("query", "string", "Keywords describing the format.", false),
                    ("extension", "string", "Filter by file extension such as .cs or json.", false),
                    ("category", "string", "Filter by task category identifier.", false),
                    ("plugin_id", "string", "Filter by contributing plugin identifier.", false),
                    ("limit", "integer", "Maximum results (default 10, max 100).", false),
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
                "Analyse a natural-language task description and return relevant categories, executable capabilities, skills and a suggested workflow. Creates a traceable task id.",
                Schema(
                    ("description", "string", "Natural-language description of what the user wants to accomplish.", true),
                    ("context", "object", "Optional additional task context.", false),
                    ("max_capabilities", "integer", "Maximum capabilities to recommend (default 12).", false),
                    ("max_skills", "integer", "Maximum skills to recommend (default 5).", false))),
            ["execute_capability"] = new(
                "Execute Capability",
                "Execute a capability by identifier. Runs synchronously up to wait_ms, or returns an execution id immediately when async=true. Long-running executions can be polled, inspected or cancelled.",
                Schema(executionProperties)),
            ["invoke_capability"] = new(
                "Invoke Capability",
                "Generic capability invocation alias for clients that cannot refresh dynamic tool lists. Identical semantics to execute_capability.",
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
                "Get runtime version, storage and project paths, plugin states, registry counts, loaded skills and diagnostics.",
                Schema())
        };
    }
}

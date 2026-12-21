using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Logging;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Sdk;
using AIO.Sdk.Tools;

namespace AIO.Core.Mcp;

public sealed class McpRpcException : Exception
{
    public McpRpcException(int code, string message, JsonNode? data = null)
        : base(message)
    {
        Code = code;
        ErrorData = data;
    }

    public int Code { get; }
    public JsonNode? ErrorData { get; }
}

/// <summary>
/// MCP server over newline-delimited JSON-RPC on stdin/stdout. stdout is reserved exclusively
/// for protocol messages; diagnostics are written to stderr and the platform log file.
/// </summary>
public sealed class McpServer
{
    private const string DefaultProtocolVersion = "2025-06-18";
    private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
    {
        "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"
    };

    private readonly AioRuntime _runtime;
    private readonly AioLogger _logger;

    public McpServer(AioRuntime runtime)
    {
        _runtime = runtime;
        _logger = runtime.Logger;
    }

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await input.ReadLineAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var response = await ProcessLineAsync(line, cancellationToken);
            if (response is not null)
            {
                await output.WriteLineAsync(response.ToJsonString(AioJson.Options));
                await output.FlushAsync(cancellationToken);
            }
        }
    }

    /// <summary>Process one JSON-RPC line or batch and return the serialized response (or null for notifications).</summary>
    public async Task<JsonNode?> ProcessLineAsync(string line, CancellationToken cancellationToken = default)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            return ErrorResponse(null, -32700, $"Parse error: {ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                var responses = new JsonArray();
                foreach (var item in root.EnumerateArray())
                {
                    var response = await ProcessMessageAsync(item, cancellationToken);
                    if (response is not null)
                    {
                        responses.Add(response);
                    }
                }

                return responses.Count == 0 ? null : responses;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return ErrorResponse(null, -32600, "Invalid Request: expected a JSON object.");
            }

            return await ProcessMessageAsync(root, cancellationToken);
        }
    }

    private async Task<JsonObject?> ProcessMessageAsync(JsonElement message, CancellationToken cancellationToken)
    {
        if (message.ValueKind != JsonValueKind.Object)
        {
            return ErrorResponse(null, -32600, "Invalid Request.");
        }

        JsonElement? idElement = message.TryGetProperty("id", out var idProperty) ? idProperty.Clone() : null;
        var hasId = idElement.HasValue;
        var method = message.TryGetProperty("method", out var methodElement) && methodElement.ValueKind == JsonValueKind.String
            ? methodElement.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(method))
        {
            return hasId ? ErrorResponse(idElement, -32600, "Invalid Request: missing method.") : null;
        }

        var parameters = message.TryGetProperty("params", out var paramsElement)
            ? paramsElement.Clone()
            : AioJson.EmptyObject();

        if (!hasId)
        {
            // Notifications never receive a response.
            if (method == "notifications/initialized")
            {
                _logger.Log(AioLogLevel.Debug, "MCP client completed initialization.");
            }

            return null;
        }

        try
        {
            var result = await DispatchAsync(method, parameters, cancellationToken);
            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idElement.HasValue ? JsonNode.Parse(idElement.Value.GetRawText()) : null,
                ["result"] = result
            };
        }
        catch (McpRpcException ex)
        {
            return ErrorResponse(idElement, ex.Code, ex.Message, ex.ErrorData);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.Log(AioLogLevel.Error, $"Unhandled MCP error in '{method}'.", ex);
            return ErrorResponse(idElement, -32603, $"Internal error: {ex.Message}");
        }
    }

    private async Task<JsonNode?> DispatchAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
    {
        return method switch
        {
            "initialize" => Initialize(parameters),
            "ping" => new JsonObject(),
            "tools/list" => ListTools(),
            "tools/call" => await CallToolAsync(parameters, cancellationToken),
            "resources/list" => ListResources(),
            "resources/templates/list" => ListResourceTemplates(),
            "resources/read" => await ReadResourceAsync(parameters, cancellationToken),
            "prompts/list" => ListPrompts(),
            "prompts/get" => GetPrompt(parameters),
            "logging/setLevel" => new JsonObject(),
            "completion/complete" => new JsonObject
            {
                ["completion"] = new JsonObject
                {
                    ["values"] = new JsonArray(),
                    ["total"] = 0,
                    ["hasMore"] = false
                }
            },
            _ => throw new McpRpcException(-32601, $"Method not found: {method}")
        };
    }

    private JsonObject Initialize(JsonElement parameters)
    {
        var requested = parameters.ValueKind == JsonValueKind.Object &&
                        parameters.TryGetProperty("protocolVersion", out var versionElement) &&
                        versionElement.ValueKind == JsonValueKind.String
            ? versionElement.GetString()
            : null;
        var negotiated = requested is not null && SupportedProtocolVersions.Contains(requested)
            ? requested
            : DefaultProtocolVersion;

        return new JsonObject
        {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
                ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
                ["prompts"] = new JsonObject { ["listChanged"] = false },
                ["logging"] = new JsonObject()
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "aio-mcp",
                ["title"] = "AIO MCP",
                ["version"] = AioSdkInfo.Version
            },
            ["instructions"] =
                "AIO MCP is a capability platform. Use search_task_categories or prepare_task to identify relevant " +
                "capabilities and skills, inspect them with search_capabilities/get_capability, load guidance with " +
                "load_skill, then execute through execute_capability (or invoke_capability). Use async=true for " +
                "long-running work and poll get_execution_status. Completed results include provenance-tagged " +
                "enrichments from independent plugins. Keep discovery progressive: request detailed schemas only " +
                "for capabilities you intend to use."
        };
    }

    private JsonObject ListTools()
    {
        var tools = new JsonArray();
        foreach (var descriptor in _runtime.Tools.ListTools())
        {
            tools.Add(descriptor);
        }

        foreach (var pluginTool in _runtime.Registries.Tools.All())
        {
            var descriptor = pluginTool.Descriptor;
            var tool = new JsonObject
            {
                ["name"] = descriptor.Name,
                ["title"] = string.IsNullOrWhiteSpace(descriptor.Title) ? descriptor.Name : descriptor.Title,
                ["description"] = descriptor.Description,
                ["inputSchema"] = descriptor.InputSchema?.DeepClone() ?? new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject()
                }
            };
            if (descriptor.OutputSchema is not null)
            {
                tool["outputSchema"] = descriptor.OutputSchema.DeepClone();
            }

            tools.Add(tool);
        }

        return new JsonObject { ["tools"] = tools };
    }

    private async Task<JsonNode> CallToolAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        if (parameters.ValueKind != JsonValueKind.Object)
        {
            throw new McpRpcException(-32602, "Invalid params: expected an object.");
        }

        var name = parameters.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new McpRpcException(-32602, "Invalid params: 'name' is required.");
        }

        var arguments = parameters.TryGetProperty("arguments", out var argumentsElement)
            ? argumentsElement.Clone()
            : AioJson.EmptyObject();
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            arguments = AioJson.EmptyObject();
        }

        ToolCallOutcome outcome;
        if (CoreTools.ReservedToolNames.Contains(name, StringComparer.Ordinal))
        {
            outcome = await _runtime.Tools.CallAsync(name, arguments, cancellationToken);
        }
        else
        {
            outcome = await CallPluginToolAsync(name, arguments, cancellationToken);
        }

        return ToolOutcomeToMcpResult(outcome.Payload, outcome.IsError);
    }

    private async Task<ToolCallOutcome> CallPluginToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
    {
        var tool = _runtime.Registries.Tools.Get(name);
        if (tool is null)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "unknown_tool",
                ["message"] = $"Tool '{name}' was not found."
            });
        }

        var evaluation = _runtime.Registries.Tools.Evaluate(tool);
        if (!evaluation.Allowed)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "permission_denied",
                ["message"] = $"Permission denied for tool '{name}': {string.Join(" ", evaluation.Reasons)}."
            });
        }

        var pluginContext = _runtime.Plugins.Get(tool.PluginId)?.Context;
        if (pluginContext is null)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "plugin_unavailable",
                ["message"] = $"Plugin '{tool.PluginId}' is not active."
            });
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(Math.Max(1000, _runtime.GlobalConfig.Runtime.DefaultTimeoutMs));
            var context = new ToolCallContext
            {
                ExecutionId = null,
                Arguments = arguments,
                Project = _runtime.Project
            };
            var result = await tool.Handler(context, pluginContext, cts.Token);
            return ToolCallOutcome.Ok(result ?? new JsonObject());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "tool_timeout",
                ["message"] = $"Plugin tool '{name}' timed out."
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.Log(AioLogLevel.Warning, $"Plugin tool '{name}' failed: {ex.Message}", pluginId: tool.PluginId);
            return ToolCallOutcome.Error(new JsonObject
            {
                ["error"] = "tool_error",
                ["message"] = $"{ex.GetType().Name}: {ex.Message}"
            });
        }
    }

    private static JsonObject ToolOutcomeToMcpResult(JsonNode? payload, bool isError)
    {
        var text = payload is null ? "null" : payload.ToJsonString(AioJson.Options);
        JsonNode structured = payload is JsonObject obj
            ? obj.DeepClone()
            : new JsonObject { ["result"] = payload?.DeepClone() };

        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text
                }
            },
            ["structuredContent"] = structured,
            ["isError"] = isError
        };
    }

    private JsonObject ListResources()
    {
        var resources = new JsonArray
        {
            CoreResource("aio://project/context", "Project Context", "Project Context",
                "Cached project structure, languages, frameworks, dependencies, tests, VCS and plugin contributions."),
            CoreResource("aio://catalog/categories", "Task Category Catalogue", "Task Categories",
                "Aggregated task categories from all active plugins."),
            CoreResource("aio://catalog/capabilities", "Capability Catalogue", "Capabilities",
                "Full capability metadata catalogue."),
            CoreResource("aio://catalog/skills", "Skill Catalogue", "Skills",
                "Procedural knowledge contributed by plugins."),
            CoreResource("aio://catalog/file-types", "File Type Catalogue", "File Types",
                "Registered file types and handlers."),
            CoreResource("aio://plugins", "Plugin Catalogue", "Plugins",
                "Installed plugin manifests, states and permission summaries."),
            CoreResource("aio://executions/recent", "Recent Executions", "Executions",
                "Recent execution status records.")
        };

        foreach (var resource in _runtime.Registries.Resources.All())
        {
            var descriptor = resource.Descriptor;
            resources.Add(new JsonObject
            {
                ["uri"] = descriptor.Uri,
                ["name"] = descriptor.Name,
                ["title"] = string.IsNullOrWhiteSpace(descriptor.Title) ? descriptor.Name : descriptor.Title,
                ["description"] = descriptor.Description,
                ["mimeType"] = descriptor.MimeType
            });
        }

        return new JsonObject { ["resources"] = resources };
    }

    private static JsonObject CoreResource(string uri, string name, string title, string description)
    {
        return new JsonObject
        {
            ["uri"] = uri,
            ["name"] = name,
            ["title"] = title,
            ["description"] = description,
            ["mimeType"] = "application/json"
        };
    }

    private JsonObject ListResourceTemplates()
    {
        return new JsonObject
        {
            ["resourceTemplates"] = new JsonArray
            {
                new JsonObject
                {
                    ["uriTemplate"] = "aio://executions/{execution_id}",
                    ["name"] = "Execution inspection",
                    ["title"] = "Execution Inspection",
                    ["description"] = "Full execution trace including arguments, permissions, timeline, enrichments and conflicts.",
                    ["mimeType"] = "application/json"
                },
                new JsonObject
                {
                    ["uriTemplate"] = "aio://executions/{execution_id}/result",
                    ["name"] = "Execution result",
                    ["title"] = "Execution Result",
                    ["description"] = "Completed execution result including full output and enrichments.",
                    ["mimeType"] = "application/json"
                },
                new JsonObject
                {
                    ["uriTemplate"] = "aio://results/{execution_id}",
                    ["name"] = "Result reference",
                    ["title"] = "Execution Result by Reference",
                    ["description"] = "Resolve a result reference returned by execute_capability or get_execution_result.",
                    ["mimeType"] = "application/json"
                }
            }
        };
    }

    private async Task<JsonNode> ReadResourceAsync(JsonElement parameters, CancellationToken cancellationToken)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("uri", out var uriElement) ||
            uriElement.ValueKind != JsonValueKind.String)
        {
            throw new McpRpcException(-32602, "Invalid params: 'uri' is required.");
        }

        var uri = uriElement.GetString()!;
        try
        {
            return uri switch
            {
                "aio://project/context" => JsonResource(uri,
                    await _runtime.ProjectIntelligence.GetContextAsync(_runtime.GlobalConfig.Runtime, refresh: false, cancellationToken)),
                "aio://catalog/categories" => JsonResource(uri, BuildCategoryCatalogue()),
                "aio://catalog/capabilities" => JsonResource(uri, BuildCapabilityCatalogue()),
                "aio://catalog/skills" => JsonResource(uri, BuildSkillCatalogue()),
                "aio://catalog/file-types" => JsonResource(uri, BuildFileTypeCatalogue()),
                "aio://plugins" => JsonResource(uri, BuildPluginCatalogue()),
                "aio://executions/recent" => JsonResource(uri, new JsonObject
                {
                    ["executions"] = _runtime.Executions.ListRecent(50)
                }),
                _ => await ReadDynamicResourceAsync(uri, cancellationToken)
            };
        }
        catch (McpRpcException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.Log(AioLogLevel.Warning, $"Failed to read resource '{uri}': {ex.Message}");
            throw new McpRpcException(-32603, $"Failed to read resource '{uri}': {ex.Message}");
        }
    }

    private async Task<JsonNode> ReadDynamicResourceAsync(string uri, CancellationToken cancellationToken)
    {
        const string resultsPrefix = "aio://results/";
        const string executionsPrefix = "aio://executions/";
        if (uri.StartsWith(resultsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var id = uri[resultsPrefix.Length..].TrimEnd('/');
            if (_runtime.Executions.TryGetFullResult(id, out var result))
            {
                return JsonResource(uri, result);
            }

            throw new McpRpcException(-32002, $"Result '{id}' was not found.");
        }

        if (uri.StartsWith(executionsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var suffix = uri[executionsPrefix.Length..].TrimEnd('/');
            if (suffix.EndsWith("/result", StringComparison.OrdinalIgnoreCase))
            {
                var id = suffix[..^"/result".Length];
                if (_runtime.Executions.TryGetFullResult(id, out var result))
                {
                    return JsonResource(uri, result);
                }

                throw new McpRpcException(-32002, $"Result for execution '{id}' was not found.");
            }

            if (_runtime.Executions.TryInspect(suffix, out var inspected))
            {
                return JsonResource(uri, inspected);
            }

            throw new McpRpcException(-32002, $"Execution '{suffix}' was not found.");
        }

        var pluginResource = _runtime.Registries.Resources.Get(uri);
        if (pluginResource is null)
        {
            throw new McpRpcException(-32002, $"Resource '{uri}' was not found.");
        }

        var evaluation = _runtime.Registries.Resources.Evaluate(pluginResource);
        if (!evaluation.Allowed)
        {
            throw new McpRpcException(-32002,
                $"Resource '{uri}' is not accessible: {string.Join(" ", evaluation.Reasons)}");
        }

        var pluginContext = _runtime.Plugins.Get(pluginResource.PluginId)?.Context;
        if (pluginContext is null)
        {
            throw new McpRpcException(-32603, $"Plugin '{pluginResource.PluginId}' is not active.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(Math.Max(1000, _runtime.GlobalConfig.Runtime.DefaultTimeoutMs));
        var content = await pluginResource.Handler(uri, pluginContext, cts.Token);
        if (content is null)
        {
            throw new McpRpcException(-32002, $"Resource '{uri}' returned no content.");
        }

        return new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["uri"] = content.Uri,
                    ["mimeType"] = content.MimeType,
                    ["text"] = content.Text
                }
            }
        };
    }

    private JsonObject BuildCategoryCatalogue()
    {
        var categories = new JsonArray();
        foreach (var category in _runtime.Registries.Categories.All())
        {
            categories.Add(JsonSerializer.SerializeToNode(category, AioJson.Options));
        }

        return new JsonObject { ["categories"] = categories };
    }

    private JsonObject BuildCapabilityCatalogue()
    {
        var capabilities = new JsonArray();
        foreach (var capability in _runtime.Registries.Capabilities.All())
        {
            var node = JsonSerializer.SerializeToNode(capability.Descriptor, AioJson.Options) as JsonObject ?? new JsonObject();
            node["pluginId"] = capability.PluginId;
            var evaluation = _runtime.Registries.Capabilities.Evaluate(capability);
            node["available"] = evaluation.Allowed;
            if (!evaluation.Allowed)
            {
                node["missingPermissions"] = ProjectIntelligence.ToJsonArray(evaluation.MissingNames);
            }

            capabilities.Add(node);
        }

        return new JsonObject { ["capabilities"] = capabilities };
    }

    private JsonObject BuildSkillCatalogue()
    {
        var skills = new JsonArray();
        foreach (var skill in _runtime.Registries.Skills.All())
        {
            var node = JsonSerializer.SerializeToNode(skill.Descriptor, AioJson.Options) as JsonObject ?? new JsonObject();
            node["pluginId"] = skill.PluginId;
            node["trusted"] = _runtime.Registries.Skills.IsTrusted(skill);
            skills.Add(node);
        }

        return new JsonObject { ["skills"] = skills };
    }

    private JsonObject BuildFileTypeCatalogue()
    {
        var types = new JsonArray();
        foreach (var type in _runtime.Registries.FileTypes.AllTypes())
        {
            types.Add(JsonSerializer.SerializeToNode(type, AioJson.Options));
        }

        var handlers = new JsonArray();
        foreach (var handler in _runtime.Registries.FileTypes.AllHandlers())
        {
            var node = JsonSerializer.SerializeToNode(handler.Descriptor, AioJson.Options) as JsonObject ?? new JsonObject();
            node["pluginId"] = handler.PluginId;
            node["available"] = _runtime.Registries.FileTypes.Evaluate(handler).Allowed;
            handlers.Add(node);
        }

        return new JsonObject { ["fileTypes"] = types, ["handlers"] = handlers };
    }

    private JsonObject BuildPluginCatalogue()
    {
        var plugins = new JsonArray();
        foreach (var plugin in _runtime.Plugins.Plugins)
        {
            plugins.Add(new JsonObject
            {
                ["id"] = plugin.Manifest.Id,
                ["name"] = plugin.Manifest.DisplayName,
                ["version"] = plugin.Manifest.Version,
                ["publisher"] = plugin.Manifest.Publisher,
                ["description"] = plugin.Manifest.Description,
                ["sdkVersion"] = plugin.Manifest.SdkVersion,
                ["state"] = plugin.State.ToString().ToLowerInvariant(),
                ["error"] = plugin.Error,
                ["errorCode"] = plugin.ErrorCode,
                ["trusted"] = _runtime.Permissions.IsTrusted(plugin.Manifest.Id),
                ["permissions"] = ProjectIntelligence.ToJsonArray(plugin.Manifest.Permissions),
                ["effectivePermissions"] = ProjectIntelligence.ToJsonArray(
                    _runtime.Permissions.EffectivePermissionNames(plugin.Manifest.Id))
            });
        }

        var diagnostics = new JsonArray();
        foreach (var diagnostic in _runtime.Plugins.Diagnostics)
        {
            diagnostics.Add(diagnostic.ToJson());
        }

        return new JsonObject { ["plugins"] = plugins, ["diagnostics"] = diagnostics };
    }

    private static JsonObject JsonResource(string uri, JsonNode? node)
    {
        return new JsonObject
        {
            ["contents"] = new JsonArray
            {
                new JsonObject
                {
                    ["uri"] = uri,
                    ["mimeType"] = "application/json",
                    ["text"] = node?.ToJsonString(AioJson.Options) ?? "null"
                }
            }
        };
    }

    private JsonObject ListPrompts()
    {
        var prompts = new JsonArray
        {
            PromptDescriptor("code_review", "Code Review",
                "Guide a structured, evidence-based review of recent code changes.",
                [("focus", "Optional area to emphasise, such as security, correctness or tests.")]),
            PromptDescriptor("project_planning", "Project Planning",
                "Plan a project using available project-management and analysis capabilities.",
                [("goal", "Optional project goal or constraint.")]),
            PromptDescriptor("dataset_analysis", "Dataset Analysis",
                "Analyse a dataset using available data and statistical capabilities.",
                [("dataset", "Optional dataset path or description.")]),
            PromptDescriptor("model_evaluation", "Model Evaluation",
                "Evaluate a machine-learning model using available metrics and dataset capabilities.",
                [("model", "Optional model path or description.")])
        };

        return new JsonObject { ["prompts"] = prompts };
    }

    private static JsonObject PromptDescriptor(string name, string title, string description,
        (string Name, string Description)[] arguments)
    {
        var args = new JsonArray();
        foreach (var (argName, argDescription) in arguments)
        {
            args.Add(new JsonObject
            {
                ["name"] = argName,
                ["description"] = argDescription,
                ["required"] = false
            });
        }

        return new JsonObject
        {
            ["name"] = name,
            ["title"] = title,
            ["description"] = description,
            ["arguments"] = args
        };
    }

    private JsonObject GetPrompt(JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object ||
            !parameters.TryGetProperty("name", out var nameElement) ||
            nameElement.ValueKind != JsonValueKind.String)
        {
            throw new McpRpcException(-32602, "Invalid params: 'prompt name' is required.");
        }

        var name = nameElement.GetString()!;
        var suppliedArguments = new List<string>();
        if (parameters.TryGetProperty("arguments", out var argsElement) && argsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in argsElement.EnumerateObject())
            {
                suppliedArguments.Add($"{property.Name}: {property.Value}");
            }
        }

        var argumentText = suppliedArguments.Count > 0
            ? "\nAdditional arguments supplied by the user:\n- " + string.Join("\n- ", suppliedArguments)
            : "";

        var (description, text) = name switch
        {
            "code_review" => (
                "Evidence-based code review workflow.",
                "Perform a code review using AIO MCP. Start with prepare_task using the task description " +
                "'review my code' (or search_task_categories for 'software.code-review'), then call get_task_category " +
                "to see aggregated capabilities. Load relevant skills (for example 'code-review') with load_skill. " +
                "Discover and execute the appropriate deterministic capabilities: obtain Git changes, detect file " +
                "types, parse changed source files, identify changed symbols, affected callsites and related tests, " +
                "and assemble focused review context. Prefer prepare_task/execute_capability composition where " +
                "available. Inspect the execution result and its provenance-tagged enrichments. In your review, " +
                "separate deterministic findings and verified evidence from your own interpretations, do not present " +
                "speculation as verified defects, and cite file, location, symbol, severity, category, evidence and a " +
                "suggested resolution for each finding." + argumentText),
            "project_planning" => (
                "Project planning workflow.",
                "Help plan the project with AIO MCP. Call prepare_task with the planning objective, inspect the task " +
                "categories, capabilities and skills it discovers, and load relevant skills. Execute the relevant " +
                "capabilities for decomposition, dependency analysis, scheduling, risk identification or estimation " +
                "that are available; do not assume capabilities that were not discovered. Use get_project_context for " +
                "project facts, mark assumptions clearly, and produce a structured plan with dependencies, risks and " +
                "next steps." + argumentText),
            "dataset_analysis" => (
                "Dataset analysis workflow.",
                "Analyse the dataset with AIO MCP. Use prepare_task and get_project_context to discover relevant " +
                "data capabilities, file types and skills. Inspect file handlers and execute deterministic inspection " +
                "and analysis capabilities rather than guessing file contents. Report dataset shape, quality issues, " +
                "assumptions and evidence, and reference large artefacts by result reference." + argumentText),
            "model_evaluation" => (
                "Model evaluation workflow.",
                "Evaluate the model with AIO MCP. Use prepare_task and search_capabilities to discover available " +
                "dataset, metric and model-evaluation capabilities. Load relevant skills, execute the deterministic " +
                "evaluation capabilities, and report metrics, methodology, limitations and evidence. Distinguish " +
                "measured results from interpretation." + argumentText),
            _ => throw new McpRpcException(-32602, $"Prompt '{name}' was not found.")
        };

        return new JsonObject
        {
            ["description"] = description,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = text
                    }
                }
            }
        };
    }

    private static JsonObject ErrorResponse(JsonElement? id, int code, string message, JsonNode? data = null)
    {
        var error = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        };
        if (data is not null)
        {
            error["data"] = data.DeepClone();
        }

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id.HasValue ? JsonNode.Parse(id.Value.GetRawText()) : null,
            ["error"] = error
        };
    }
}

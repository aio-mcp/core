using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Logging;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Sdk;
using AIO.Sdk.Tools;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Represents a JSON-RPC protocol error raised while processing an MCP request, carrying a
    /// standard JSON-RPC error code and optional structured error data.
    /// </summary>
    /// <remarks>
    /// The <see cref="McpServer"/> catches this exception type and serializes it into a JSON-RPC error
    /// response. Use standard JSON-RPC codes such as -32700 for parse errors, -32600 for invalid
    /// requests, -32601 for unknown methods, -32602 for invalid parameters, and -32603 for internal
    /// errors, or server-defined codes in the -32000 to -32099 range.
    /// </remarks>
    /// <example>
    /// <code>
    /// throw new McpRpcException(-32602, "Invalid params: 'name' is required.");
    /// </code>
    /// </example>
    public sealed class McpRpcException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="McpRpcException"/> class.
        /// </summary>
        /// <param name="code">The JSON-RPC error code to return to the client.</param>
        /// <param name="message">A human-readable message describing the error.</param>
        /// <param name="data">
        /// Optional structured data included in the JSON-RPC error's <c>data</c> member. The node is
        /// stored as supplied and later deep-cloned when the error response is built.
        /// </param>
        /// <remarks>
        /// The message is forwarded to the base <see cref="Exception"/> constructor so it is available
        /// on <see cref="Exception.Message"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var error = new McpRpcException(-32601, "Method not found: tools/unknown", new JsonObject
        /// {
        ///     ["method"] = "tools/unknown"
        /// });
        /// </code>
        /// </example>
        public McpRpcException(int code, string message, JsonNode? data = null)
            : base(message)
        {
            // Store the JSON-RPC specific fields separately from the base exception message.
            Code = code;
            ErrorData = data;
        }

        /// <summary>
        /// Gets the JSON-RPC error code that should be written into the response's <c>error.code</c> field.
        /// </summary>
        /// <value>A numeric JSON-RPC error code such as -32600 or -32602.</value>
        /// <remarks>
        /// Standard codes follow the JSON-RPC 2.0 specification; server-defined codes are used for
        /// MCP-level conditions such as missing resources.
        /// </remarks>
        public int Code { get; }

        /// <summary>
        /// Gets the optional structured error data serialized into the response's <c>error.data</c> field.
        /// </summary>
        /// <value>A <see cref="JsonNode"/> containing additional diagnostic details, or <see langword="null"/>.</value>
        /// <remarks>
        /// When this value is <see langword="null"/> the <c>data</c> member is omitted from the error object.
        /// </remarks>
        public JsonNode? ErrorData { get; }
    }

    /// <summary>
    /// MCP server over newline-delimited JSON-RPC on stdin/stdout. stdout is reserved exclusively
    /// for protocol messages; diagnostics are written to stderr and the platform log file.
    /// </summary>
    /// <remarks>
    /// Each non-empty input line is treated as a single JSON-RPC message, which may itself be a batch
    /// array. The server supports the MCP lifecycle methods <c>initialize</c> and <c>ping</c>, tool
    /// discovery and invocation through <c>tools/list</c> and <c>tools/call</c>, resource discovery and
    /// reads through <c>resources/list</c>, <c>resources/templates/list</c> and <c>resources/read</c>,
    /// prompt discovery and retrieval through <c>prompts/list</c> and <c>prompts/get</c>, plus the
    /// <c>logging/setLevel</c> and <c>completion/complete</c> stubs. Notifications that omit an
    /// <c>id</c> never produce a response.
    /// </remarks>
    /// <example>
    /// <code>
    /// // Initialize the MCP session
    /// {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"demo-client","version":"1.0.0"}}}
    ///
    /// // Invoke a tool
    /// {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_project_context","arguments":{}}}
    ///
    /// // Read a resource
    /// {"jsonrpc":"2.0","id":3,"method":"resources/read","params":{"uri":"aio://project/context"}}
    /// </code>
    /// </example>
    public sealed class McpServer
    {
        /// <summary>
        /// The protocol version used when the client requests a version the server does not recognize
        /// or omits the version entirely.
        /// </summary>
        /// <remarks>
        /// This must be one of the versions listed in <see cref="SupportedProtocolVersions"/>.
        /// </remarks>
        private const string DefaultProtocolVersion = "2025-06-18";

        /// <summary>
        /// The set of MCP protocol versions this server can negotiate with a client.
        /// </summary>
        /// <remarks>
        /// Comparison is ordinal and case-sensitive because protocol version strings are opaque,
        /// standardized identifiers. During <c>initialize</c> the requested version is echoed back only
        /// when it appears in this set; otherwise the server falls back to
        /// <see cref="DefaultProtocolVersion"/>.
        /// </remarks>
        private static readonly HashSet<string> SupportedProtocolVersions = new(StringComparer.Ordinal)
        {
            "2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25"
        };

        /// <summary>
        /// The runtime instance supplying tools, registries, plugins, project intelligence and execution state.
        /// </summary>
        /// <remarks>
        /// Captured from the constructor and treated as immutable for the lifetime of the server.
        /// </remarks>
        private readonly AioRuntime _runtime;

        /// <summary>
        /// The logger used to record protocol lifecycle events, tool failures and resource read errors.
        /// </summary>
        /// <remarks>
        /// Obtained from <see cref="AioRuntime.Logger"/> so diagnostics are routed consistently with the
        /// rest of the platform rather than written to stdout.
        /// </remarks>
        private readonly AioLogger _logger;

        /// <summary>
        /// Initializes a new instance of the <see cref="McpServer"/> class bound to the supplied runtime.
        /// </summary>
        /// <param name="runtime">The AIO runtime that provides all server capabilities and logging.</param>
        /// <remarks>
        /// Construction performs no I/O and does not start the protocol loop; call
        /// <see cref="RunAsync"/> to serve requests over a pair of text streams.
        /// </remarks>
        /// <example>
        /// <code>
        /// var server = new McpServer(runtime);
        /// await server.RunAsync(Console.In, Console.Out, cancellationToken);
        /// </code>
        /// </example>
        public McpServer(AioRuntime runtime)
        {
            _runtime = runtime;
            _logger = runtime.Logger;
        }

        /// <summary>
        /// Runs the newline-delimited JSON-RPC loop until the input stream ends or cancellation is requested.
        /// </summary>
        /// <param name="input">The reader supplying newline-delimited JSON-RPC requests, typically stdin.</param>
        /// <param name="output">The writer receiving newline-delimited JSON-RPC responses, typically stdout.</param>
        /// <param name="cancellationToken">A token used to stop the loop and cancel in-flight operations.</param>
        /// <returns>A task that completes when the input stream closes or cancellation occurs.</returns>
        /// <exception cref="IOException">
        /// Propagated if reading from <paramref name="input"/> or writing and flushing <paramref name="output"/> fails.
        /// </exception>
        /// <exception cref="OperationCanceledException">
        /// Thrown by the underlying writer if cancellation occurs during a write or flush.
        /// </exception>
        /// <remarks>
        /// Blank lines are ignored, and notifications (requests without an <c>id</c>) produce no output.
        /// Each response is written as a single line and flushed immediately so clients receive results
        /// without buffering delays. Responses are only written for non-null results returned by
        /// <see cref="ProcessLineAsync"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Drive the server with an MCP initialize request and a tools/call request
        /// using var input = new StringReader(
        ///     "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}\n" +
        ///     "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"get_project_context\",\"arguments\":{}}}\n");
        /// using var output = new StringWriter();
        /// await server.RunAsync(input, output, cancellationToken);
        /// </code>
        /// </example>
        public async Task RunAsync(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
        {
            // Keep reading until cancellation or end-of-stream on the input reader.
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await input.ReadLineAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // Treat cancellation during a read as a clean shutdown rather than an error.
                    break;
                }

                // A null line signals end-of-stream, so the server should stop gracefully.
                if (line is null)
                {
                    break;
                }

                // Ignore purely whitespace lines instead of reporting a parse error for them.
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var response = await ProcessLineAsync(line, cancellationToken);
                if (response is not null)
                {
                    // Serialize with the shared AIO JSON options and flush each response immediately
                    // so interactive clients do not stall waiting on buffered output.
                    await output.WriteLineAsync(response.ToJsonString(AioJson.Options));
                    await output.FlushAsync(cancellationToken);
                }
            }
        }

        /// <summary>Process one JSON-RPC line or batch and return the serialized response (or null for notifications).</summary>
        /// <param name="line">A single raw JSON text line containing one request, notification or batch array.</param>
        /// <param name="cancellationToken">A token used to cancel tool or resource execution triggered by the message.</param>
        /// <returns>
        /// A <see cref="JsonObject"/> response for a single request, a <see cref="JsonArray"/> of responses
        /// for a batch containing at least one request, or <see langword="null"/> when the line contained
        /// only notifications and therefore requires no response.
        /// </returns>
        /// <remarks>
        /// JSON parse failures are converted into a -32700 parse error response with a null id, matching
        /// JSON-RPC 2.0 framing rules. Empty batch arrays produce an empty response array rather than
        /// throwing. Non-object, non-array top-level JSON values are rejected with -32600. Batch entries
        /// are processed sequentially in input order so responses preserve the original ordering.
        /// </remarks>
        /// <example>
        /// <code>
        /// JsonNode? response = await server.ProcessLineAsync(
        ///     "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}");
        /// // response is {"jsonrpc":"2.0","id":1,"result":{}}
        /// </code>
        /// </example>
        public async Task<JsonNode?> ProcessLineAsync(string line, CancellationToken cancellationToken = default)
        {
            JsonDocument document;
            try
            {
                // Parse the line strictly as JSON; malformed input is a protocol-level parse error.
                document = JsonDocument.Parse(line);
            }
            catch (JsonException ex)
            {
                // Per JSON-RPC 2.0, parse errors carry a null id because the request id cannot be trusted.
                return ErrorResponse(null, -32700, $"Parse error: {ex.Message}");
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    // Batch request: each entry is handled independently and only responses with an id
                    // are collected. Notifications inside the batch contribute nothing to the array.
                    var responses = new JsonArray();
                    foreach (var item in root.EnumerateArray())
                    {
                        var response = await ProcessMessageAsync(item, cancellationToken);
                        if (response is not null)
                        {
                            responses.Add(response);
                        }
                    }

                    // A batch containing only notifications produces no response at all; otherwise return
                    // the collected responses even when the batch was empty (yielding an empty array).
                    return responses.Count == 0 ? null : responses;
                }

                // Top-level scalars or nulls cannot be valid JSON-RPC requests.
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return ErrorResponse(null, -32600, "Invalid Request: expected a JSON object.");
                }

                return await ProcessMessageAsync(root, cancellationToken);
            }
        }

        /// <summary>
        /// Processes a single JSON-RPC message object, dispatching requests and ignoring notifications.
        /// </summary>
        /// <param name="message">The cloned or document-backed JSON element representing one JSON-RPC message.</param>
        /// <param name="cancellationToken">A token used to cancel downstream tool or resource work.</param>
        /// <returns>
        /// A JSON-RPC result or error response object for requests, or <see langword="null"/> for
        /// notifications and malformed messages that lack both a method and an id.
        /// </returns>
        /// <remarks>
        /// The presence of an <c>id</c> member distinguishes requests from notifications, even when the
        /// id value is null. Requests are executed through <see cref="DispatchAsync"/> and any
        /// <see cref="McpRpcException"/> is translated into a matching JSON-RPC error response. Unexpected
        /// exceptions are logged and converted into -32603 internal errors while never swallowing
        /// <see cref="OutOfMemoryException"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// // A notification such as notifications/initialized has no id and yields null
        /// // {"jsonrpc":"2.0","method":"notifications/initialized"}
        /// </code>
        /// </example>
        private async Task<JsonObject?> ProcessMessageAsync(JsonElement message, CancellationToken cancellationToken)
        {
            // Batch entries may contain arbitrary JSON values; only objects can be JSON-RPC messages.
            if (message.ValueKind != JsonValueKind.Object)
            {
                return ErrorResponse(null, -32600, "Invalid Request.");
            }

            // Clone the id now so it remains valid after the enclosing JsonDocument is disposed.
            // An explicitly present null id still counts as a request per JSON-RPC 2.0.
            JsonElement? idElement = message.TryGetProperty("id", out var idProperty) ? idProperty.Clone() : null;
            var hasId = idElement.HasValue;
            var method = message.TryGetProperty("method", out var methodElement) && methodElement.ValueKind == JsonValueKind.String
                ? methodElement.GetString()
                : null;

            if (string.IsNullOrWhiteSpace(method))
            {
                // Malformed requests with an id receive an invalid-request error; without an id they are
                // treated like notifications and dropped silently.
                return hasId ? ErrorResponse(idElement, -32600, "Invalid Request: missing method.") : null;
            }

            // Missing params default to an empty object so handlers can uniformly inspect object members.
            var parameters = message.TryGetProperty("params", out var paramsElement)
                ? paramsElement.Clone()
                : AioJson.EmptyObject();

            if (!hasId)
            {
                // Notifications never receive a response.
                if (method == "notifications/initialized")
                {
                    // Observe completion of the MCP handshake for diagnostics, but produce no output.
                    _logger.Log(AioLogLevel.Debug, "MCP client completed initialization.");
                }

                return null;
            }

            try
            {
                // Dispatch the request and wrap the handler result in a JSON-RPC 2.0 success envelope.
                var result = await DispatchAsync(method, parameters, cancellationToken);
                return new JsonObject
                {
                    ["jsonrpc"] = "2.0",
                    // Echo the original id verbatim by reparsing its raw JSON text.
                    ["id"] = idElement.HasValue ? JsonNode.Parse(idElement.Value.GetRawText()) : null,
                    ["result"] = result
                };
            }
            catch (McpRpcException ex)
            {
                // Expected protocol or domain errors retain their specific code and optional data.
                return ErrorResponse(idElement, ex.Code, ex.Message, ex.ErrorData);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Unexpected failures are logged locally and exposed as generic internal errors without
                // terminating the server loop. OutOfMemoryException is deliberately not caught.
                _logger.Log(AioLogLevel.Error, $"Unhandled MCP error in '{method}'.", ex);
                return ErrorResponse(idElement, -32603, $"Internal error: {ex.Message}");
            }
        }

        /// <summary>
        /// Routes an MCP method name to its handler and produces the JSON result payload.
        /// </summary>
        /// <param name="method">The JSON-RPC method name extracted from the request.</param>
        /// <param name="parameters">The cloned <c>params</c> element, defaulting to an empty object.</param>
        /// <param name="cancellationToken">A token forwarded to asynchronous tool and resource handlers.</param>
        /// <returns>The JSON value placed in the response's <c>result</c> member.</returns>
        /// <exception cref="McpRpcException">
        /// Thrown with code -32601 when <paramref name="method"/> is not a recognized MCP method.
        /// </exception>
        /// <remarks>
        /// Tool and resource execution is async; discovery methods and prompts are synchronous.
        /// <c>ping</c> and <c>logging/setLevel</c> return empty objects as lightweight acknowledgements,
        /// and <c>completion/complete</c> returns an empty, complete completion list.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Equivalent raw request for tools/list
        /// {"jsonrpc":"2.0","id":4,"method":"tools/list","params":{}}
        /// </code>
        /// </example>
        private async Task<JsonNode?> DispatchAsync(string method, JsonElement parameters, CancellationToken cancellationToken)
        {
            // Pattern-match on the method name; unknown methods raise Method not found (-32601).
            return method switch
            {
                "initialize" => await InitializeAsync(parameters, cancellationToken),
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
                    // Completions are not implemented yet; return a well-formed empty completion result.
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

        /// <summary>
        /// Handles the MCP <c>initialize</c> request by negotiating the protocol version and describing
        /// the server's capabilities and identity.
        /// </summary>
        /// <param name="parameters">The initialization parameters supplied by the client, possibly malformed.</param>
        /// <param name="cancellationToken">A token used to cancel project context loading for instructions.</param>
        /// <returns>
        /// A JSON object containing the negotiated <c>protocolVersion</c>, advertised <c>capabilities</c>,
        /// <c>serverInfo</c> and dynamic human-readable <c>instructions</c> for the client model.
        /// </returns>
        /// <remarks>
        /// If the client requests a version contained in <see cref="SupportedProtocolVersions"/> the server
        /// echoes that exact version; otherwise it responds with <see cref="DefaultProtocolVersion"/>.
        /// Capability change notifications and resource subscriptions are advertised as unsupported.
        /// Instructions are generated by <see cref="ServerInstructions"/> and include the discovery and
        /// narrowing workflow plus a bounded summary of the launched project files, directories and skills.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"demo","version":"1.0"}}}
        ///
        /// // Response result (abridged)
        /// {"protocolVersion":"2025-06-18","capabilities":{"tools":{"listChanged":false},"resources":{"subscribe":false,"listChanged":false},"prompts":{"listChanged":false},"logging":{}},"serverInfo":{"name":"aio-mcp","title":"AIO MCP","version":"1.0.0"}}
        /// </code>
        /// </example>
        private async Task<JsonObject> InitializeAsync(JsonElement parameters, CancellationToken cancellationToken)
        {
            // Safely extract the requested protocolVersion only when params is an object with a string member.
            var requested = parameters.ValueKind == JsonValueKind.Object &&
                            parameters.TryGetProperty("protocolVersion", out var versionElement) &&
                            versionElement.ValueKind == JsonValueKind.String
                ? versionElement.GetString()
                : null;

            // Negotiate a supported version, falling back to the server default for unknown or omitted values.
            var negotiated = requested is not null && SupportedProtocolVersions.Contains(requested)
                ? requested
                : DefaultProtocolVersion;

            // Build model guidance dynamically so launch instructions include project/profile details.
            var instructions = await ServerInstructions.BuildAsync(_runtime, cancellationToken);

            return new JsonObject
            {
                ["protocolVersion"] = negotiated,
                // Advertise static capability sets; listChanged and subscribe are explicitly false.
                ["capabilities"] = new JsonObject
                {
                    ["tools"] = new JsonObject { ["listChanged"] = false },
                    ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
                    ["prompts"] = new JsonObject { ["listChanged"] = false },
                    ["logging"] = new JsonObject()
                },
                // Identify the server and its SDK version to the client.
                ["serverInfo"] = new JsonObject
                {
                    ["name"] = "aio-mcp",
                    ["title"] = "AIO MCP",
                    ["version"] = AioSdkInfo.Version
                },
                // Guidance that steers clients toward the progressive discovery workflow and
                // explains how the current project's files and directories map to skills.
                ["instructions"] = instructions
            };
        }

        /// <summary>
        /// Handles <c>tools/list</c> by combining built-in core tools with descriptors contributed by plugins.
        /// </summary>
        /// <returns>A JSON object with a <c>tools</c> array describing every available tool.</returns>
        /// <remarks>
        /// Built-in tools are serialized directly from the runtime tool registry. Plugin tools are projected
        /// into MCP tool descriptors with default titles and fallback object input schemas, and optional
        /// output schemas are included only when declared by the plugin.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}
        /// </code>
        /// </example>
        private JsonObject ListTools()
        {
            var tools = new JsonArray();

            // Add built-in core tools; their descriptors already match the MCP tool shape.
            foreach (var descriptor in _runtime.Tools.ListTools())
            {
                tools.Add(descriptor);
            }

            // Project plugin-provided tools into MCP descriptors, filling in required defaults.
            foreach (var pluginTool in _runtime.Registries.Tools.All())
            {
                var descriptor = pluginTool.Descriptor;
                var tool = new JsonObject
                {
                    ["name"] = descriptor.Name,
                    // Fall back to the tool name when no display title is provided.
                    ["title"] = string.IsNullOrWhiteSpace(descriptor.Title) ? descriptor.Name : descriptor.Title,
                    ["description"] = descriptor.Description,
                    // MCP requires an input schema object; default to an empty object schema.
                    ["inputSchema"] = descriptor.InputSchema?.DeepClone() ?? new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject()
                    }
                };
                // Output schemas are optional in MCP and omitted when not declared.
                if (descriptor.OutputSchema is not null)
                {
                    tool["outputSchema"] = descriptor.OutputSchema.DeepClone();
                }

                tools.Add(tool);
            }

            return new JsonObject { ["tools"] = tools };
        }

        /// <summary>
        /// Handles <c>tools/call</c> by validating parameters, routing to the correct tool implementation
        /// and converting the outcome into an MCP tool result.
        /// </summary>
        /// <param name="parameters">The request parameters containing <c>name</c> and optional <c>arguments</c>.</param>
        /// <param name="cancellationToken">A token forwarded to the underlying tool execution.</param>
        /// <returns>
        /// A JSON object with <c>content</c>, <c>structuredContent</c> and <c>isError</c> members as
        /// required by the MCP tool result schema.
        /// </returns>
        /// <exception cref="McpRpcException">
        /// Thrown with code -32602 when parameters are not an object or when the tool name is missing.
        /// </exception>
        /// <remarks>
        /// Names in <see cref="CoreTools.ReservedToolNames"/> are dispatched to the built-in runtime tool
        /// service, while all other names are resolved as plugin tools. Tool-level failures are returned
        /// as successful JSON-RPC responses containing an error result with <c>isError</c> set to true.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"get_project_context","arguments":{}}}
        ///
        /// // Response (abridged)
        /// {"jsonrpc":"2.0","id":5,"result":{"content":[{"type":"text","text":"{...}"}],"structuredContent":{...},"isError":false}}
        /// </code>
        /// </example>
        private async Task<JsonNode> CallToolAsync(JsonElement parameters, CancellationToken cancellationToken)
        {
            // The params member must be a JSON object containing a non-empty string name.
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

            // Arguments are optional; treat missing, undefined and null values as an empty object.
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
                // Reserved names belong to the built-in runtime tool service.
                outcome = await _runtime.Tools.CallAsync(name, arguments, cancellationToken);
            }
            else
            {
                // Everything else is resolved as a plugin-contributed tool.
                outcome = await CallPluginToolAsync(name, arguments, cancellationToken);
            }

            // Convert the domain outcome into the MCP tools/call result envelope.
            return ToolOutcomeToMcpResult(outcome.Payload, outcome.IsError);
        }

        /// <summary>
        /// Resolves and invokes a plugin-contributed tool, applying permission checks, availability checks
        /// and timeout enforcement.
        /// </summary>
        /// <param name="name">The tool name requested by the client.</param>
        /// <param name="arguments">The cloned JSON arguments object to pass to the handler.</param>
        /// <param name="cancellationToken">The outer cancellation token used to link the timeout source.</param>
        /// <returns>
        /// A successful outcome containing the handler's JSON result, or an error outcome describing why
        /// the tool could not be resolved, was denied, was unavailable, timed out or threw.
        /// </returns>
        /// <remarks>
        /// Permission evaluation runs before plugin lookup, and each failure category is mapped to a
        /// distinct error code in the returned payload. The handler runs under a linked cancellation token
        /// that expires after the configured default timeout, with a floor of one second. Timeouts are
        /// distinguished from caller-requested cancellation so only genuine timeouts become tool errors.
        /// </remarks>
        /// <example>
        /// <code>
        /// // A permission failure surfaces to the client as a normal tool result with isError true
        /// {"content":[{"type":"text","text":"{\"error\":\"permission_denied\",\"message\":\"...\"}"}],"structuredContent":{"error":"permission_denied","message":"..."},"isError":true}
        /// </code>
        /// </example>
        private async Task<ToolCallOutcome> CallPluginToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken)
        {
            var tool = _runtime.Registries.Tools.Get(name);
            if (tool is null)
            {
                // Unknown tool names are reported as tool-level errors rather than JSON-RPC errors.
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "unknown_tool",
                    ["message"] = $"Tool '{name}' was not found."
                });
            }

            // Enforce the tool's permission requirements before invoking any plugin code.
            var evaluation = _runtime.Registries.Tools.Evaluate(tool);
            if (!evaluation.Allowed)
            {
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "permission_denied",
                    ["message"] = $"Permission denied for tool '{name}': {string.Join(" ", evaluation.Reasons)}."
                });
            }

            // The owning plugin must be active and expose a context before its handler can run.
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
                // Link the caller's token with a timeout timer so either can cancel the handler,
                // while the filter below can tell which source triggered cancellation.
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(Math.Max(1000, _runtime.GlobalConfig.Runtime.DefaultTimeoutMs));
                var context = new ToolCallContext
                {
                    // Direct MCP tool calls are not tracked as asynchronous executions.
                    ExecutionId = null,
                    Arguments = arguments,
                    Project = _runtime.Project
                };
                var result = await tool.Handler(context, pluginContext, cts.Token);
                // Normalize a null handler result to an empty JSON object.
                return ToolCallOutcome.Ok(result ?? new JsonObject());
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Cancellation caused by the timeout timer (not the caller) maps to tool_timeout.
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "tool_timeout",
                    ["message"] = $"Plugin tool '{name}' timed out."
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Log the failure for diagnostics and expose only the exception type and message.
                _logger.Log(AioLogLevel.Warning, $"Plugin tool '{name}' failed: {ex.Message}", pluginId: tool.PluginId);
                return ToolCallOutcome.Error(new JsonObject
                {
                    ["error"] = "tool_error",
                    ["message"] = $"{ex.GetType().Name}: {ex.Message}"
                });
            }
        }

        /// <summary>
        /// Converts a tool payload and error flag into the MCP <c>tools/call</c> result format with text
        /// content, structured content and an error indicator.
        /// </summary>
        /// <param name="payload">The tool's JSON payload, or <see langword="null"/>.</param>
        /// <param name="isError">
        /// <see langword="true"/> when the payload represents a tool failure; otherwise <see langword="false"/>.
        /// </param>
        /// <returns>
        /// A JSON object containing a single text content item, a structured content object and the
        /// <c>isError</c> boolean.
        /// </returns>
        /// <remarks>
        /// Clients that only support text content receive the serialized payload, while clients that
        /// support structured content receive an object that preserves objects directly or wraps scalar
        /// and array values under a <c>result</c> member. A null payload serializes to the text
        /// <c>null</c> and wraps a null structured result.
        /// </remarks>
        /// <example>
        /// <code>
        /// JsonObject result = ToolOutcomeToMcpResult(
        ///     new JsonObject { ["status"] = "ok" },
        ///     isError: false);
        /// // result["isError"] is false and result["structuredContent"]["status"] is "ok"
        /// </code>
        /// </example>
        private static JsonObject ToolOutcomeToMcpResult(JsonNode? payload, bool isError)
        {
            // Provide a textual rendering for clients that do not consume structuredContent.
            var text = payload is null ? "null" : payload.ToJsonString(AioJson.Options);
            // structuredContent must be an object; wrap non-object payloads under a "result" property.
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

        /// <summary>
        /// Handles <c>resources/list</c> by returning built-in platform resources plus registered plugin resources.
        /// </summary>
        /// <returns>A JSON object with a <c>resources</c> array of MCP resource descriptors.</returns>
        /// <remarks>
        /// The built-in entries cover project context, catalogues and recent executions. Plugin resources
        /// are appended using their declared URI, name, title, description and MIME type, falling back to
        /// the resource name when no title is supplied.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":6,"method":"resources/list","params":{}}
        /// </code>
        /// </example>
        private JsonObject ListResources()
        {
            // Static core resources always exposed by the AIO MCP server.
            var resources = new JsonArray
            {
                CoreResource("aio://instructions", "Server Instructions", "Server Instructions",
                    "Dynamic model guidance: MCP-first orchestration directive, active workflow stage plus the discovery and narrowing workflow and the launched project's directories, files, file types and relevant skills."),
                CoreResource("aio://stages", "Workflow Stages", "Workflow Stages",
                    "Active workflow stage with its instruction and considerations, all configured stages and stage configuration paths."),
                CoreResource("aio://workflow", "Coding Workflow Authority", "Coding Workflow Authority",
                    "Authoritative AIO-MCP coding workflow status: technology stack, skill discovery/loading evidence, check-ins, missing stage requirements and mutation gates."),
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

            // Append plugin-contributed resources from the runtime resource registry.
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

        /// <summary>
        /// Builds an MCP resource descriptor object for a built-in JSON resource.
        /// </summary>
        /// <param name="uri">The unique resource URI exposed to clients.</param>
        /// <param name="name">The stable programmatic resource name.</param>
        /// <param name="title">The human-readable display title.</param>
        /// <param name="description">A short explanation of the resource's contents.</param>
        /// <returns>A JSON object with <c>uri</c>, <c>name</c>, <c>title</c>, <c>description</c> and <c>mimeType</c>.</returns>
        /// <remarks>
        /// All core resources are JSON documents, so the MIME type is fixed to <c>application/json</c>.
        /// </remarks>
        /// <example>
        /// <code>
        /// JsonObject descriptor = CoreResource(
        ///     "aio://catalog/skills",
        ///     "Skill Catalogue",
        ///     "Skills",
        ///     "Procedural knowledge contributed by plugins.");
        /// </code>
        /// </example>
        private static JsonObject CoreResource(string uri, string name, string title, string description)
        {
            return new JsonObject
            {
                ["uri"] = uri,
                ["name"] = name,
                ["title"] = title,
                ["description"] = description,
                // Core resources are always serialized as JSON documents.
                ["mimeType"] = "application/json"
            };
        }

        /// <summary>
        /// Handles <c>resources/templates/list</c> by advertising the dynamic execution-related URI templates.
        /// </summary>
        /// <returns>A JSON object with a <c>resourceTemplates</c> array of URI template descriptors.</returns>
        /// <remarks>
        /// The templates describe full execution inspection, completed execution results and result
        /// references. Template expansion and lookup are handled by <see cref="ReadDynamicResourceAsync"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":7,"method":"resources/templates/list","params":{}}
        /// </code>
        /// </example>
        private JsonObject ListResourceTemplates()
        {
            // Only dynamic URI templates are returned; static resources are listed by resources/list.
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

        /// <summary>
        /// Handles <c>resources/read</c> by resolving a resource URI to its MCP contents payload.
        /// </summary>
        /// <param name="parameters">The request parameters containing a required string <c>uri</c> member.</param>
        /// <param name="cancellationToken">A token forwarded to project intelligence and plugin resource handlers.</param>
        /// <returns>
        /// A JSON object with a <c>contents</c> array containing the URI, MIME type and text payload.
        /// </returns>
        /// <exception cref="McpRpcException">
        /// Thrown with code -32602 when the URI is missing or invalid, -32002 when a dynamic resource is
        /// not found or inaccessible, and -32603 when reading the resource fails unexpectedly.
        /// </exception>
        /// <remarks>
        /// Built-in core resources are served from in-memory catalogues and project intelligence; any
        /// unrecognized URI is delegated to <see cref="ReadDynamicResourceAsync"/>. Existing
        /// <see cref="McpRpcException"/> instances are rethrown unchanged, while other exceptions are logged
        /// and wrapped in an internal error.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":8,"method":"resources/read","params":{"uri":"aio://project/context"}}
        ///
        /// // Request for a dynamic result resource
        /// {"jsonrpc":"2.0","id":9,"method":"resources/read","params":{"uri":"aio://executions/exec_123"}}
        /// </code>
        /// </example>
        private async Task<JsonNode> ReadResourceAsync(JsonElement parameters, CancellationToken cancellationToken)
        {
            // Validate that params is an object containing a string uri member.
            if (parameters.ValueKind != JsonValueKind.Object ||
                !parameters.TryGetProperty("uri", out var uriElement) ||
                uriElement.ValueKind != JsonValueKind.String)
            {
                throw new McpRpcException(-32602, "Invalid params: 'uri' is required.");
            }

            var uri = uriElement.GetString()!;
            try
            {
                // Match built-in core resource URIs first; all other URIs fall through to dynamic/plugin lookup.
                return uri switch
                {
                    "aio://instructions" => JsonResource(uri, new JsonObject
                    {
                        ["instructions"] = await ServerInstructions.BuildAsync(_runtime, cancellationToken)
                    }),
                    "aio://stages" => JsonResource(uri, _runtime.Stages.ToJson()),
                    "aio://workflow" => JsonResource(uri, _runtime.Workflow.ToJson()),
                    "aio://project/context" => JsonResource(uri,
                        await _runtime.ProjectIntelligence.GetContextAsync(_runtime.GlobalConfig.Runtime, refresh: false, cancellationToken)),
                    "aio://catalog/categories" => JsonResource(uri, BuildCategoryCatalogue()),
                    "aio://catalog/capabilities" => JsonResource(uri, BuildCapabilityCatalogue()),
                    "aio://catalog/skills" => JsonResource(uri, BuildSkillCatalogue()),
                    "aio://catalog/file-types" => JsonResource(uri, BuildFileTypeCatalogue()),
                    "aio://plugins" => JsonResource(uri, BuildPluginCatalogue()),
                    "aio://executions/recent" => JsonResource(uri, new JsonObject
                    {
                        // Expose a bounded window of the most recent execution records.
                        ["executions"] = _runtime.Executions.ListRecent(50)
                    }),
                    _ => await ReadDynamicResourceAsync(uri, cancellationToken)
                };
            }
            catch (McpRpcException)
            {
                // Preserve deliberate protocol errors such as not-found and invalid params.
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Log unexpected failures and convert them into a generic internal error response.
                _logger.Log(AioLogLevel.Warning, $"Failed to read resource '{uri}': {ex.Message}");
                throw new McpRpcException(-32603, $"Failed to read resource '{uri}': {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves dynamic execution resources and plugin-contributed resources by URI.
        /// </summary>
        /// <param name="uri">The resource URI that did not match any built-in core resource.</param>
        /// <param name="cancellationToken">A token linked with a timeout for plugin resource handler execution.</param>
        /// <returns>A JSON object with a <c>contents</c> array describing the resolved resource.</returns>
        /// <exception cref="McpRpcException">
        /// Thrown with code -32002 when the resource is not found, not accessible or returns no content,
        /// and with code -32603 when the owning plugin is not active.
        /// </exception>
        /// <remarks>
        /// URIs are matched case-insensitively against the <c>aio://results/</c> and
        /// <c>aio://executions/</c> prefixes, with trailing slashes trimmed. The suffix <c>/result</c>
        /// selects the completed execution result instead of the full inspection trace. Plugin resources
        /// are evaluated for permissions before invocation and execute under a linked timeout token with
        /// a minimum of one second.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Read a completed execution result by reference
        /// {"jsonrpc":"2.0","id":10,"method":"resources/read","params":{"uri":"aio://results/exec_123"}}
        ///
        /// // Inspect an execution trace
        /// {"jsonrpc":"2.0","id":11,"method":"resources/read","params":{"uri":"aio://executions/exec_123"}}
        /// </code>
        /// </example>
        private async Task<JsonNode> ReadDynamicResourceAsync(string uri, CancellationToken cancellationToken)
        {
            const string resultsPrefix = "aio://results/";
            const string executionsPrefix = "aio://executions/";
            if (uri.StartsWith(resultsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                // Strip the prefix and any trailing slash to obtain the result identifier.
                var id = uri[resultsPrefix.Length..].TrimEnd('/');
                if (_runtime.Executions.TryGetFullResult(id, out var result))
                {
                    return JsonResource(uri, result);
                }

                // MCP server-defined resource-not-found error code.
                throw new McpRpcException(-32002, $"Result '{id}' was not found.");
            }

            if (uri.StartsWith(executionsPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var suffix = uri[executionsPrefix.Length..].TrimEnd('/');
                if (suffix.EndsWith("/result", StringComparison.OrdinalIgnoreCase))
                {
                    // The /result suffix requests the completed result; strip it to get the execution id.
                    var id = suffix[..^"/result".Length];
                    if (_runtime.Executions.TryGetFullResult(id, out var result))
                    {
                        return JsonResource(uri, result);
                    }

                    throw new McpRpcException(-32002, $"Result for execution '{id}' was not found.");
                }

                // Otherwise the suffix is an execution id for the full inspection trace.
                if (_runtime.Executions.TryInspect(suffix, out var inspected))
                {
                    return JsonResource(uri, inspected);
                }

                throw new McpRpcException(-32002, $"Execution '{suffix}' was not found.");
            }

            // Fall back to plugin-contributed resources registered in the runtime.
            var pluginResource = _runtime.Registries.Resources.Get(uri);
            if (pluginResource is null)
            {
                throw new McpRpcException(-32002, $"Resource '{uri}' was not found.");
            }

            // Check permissions before invoking plugin code; denied resources appear as not accessible.
            var evaluation = _runtime.Registries.Resources.Evaluate(pluginResource);
            if (!evaluation.Allowed)
            {
                throw new McpRpcException(-32002,
                    $"Resource '{uri}' is not accessible: {string.Join(" ", evaluation.Reasons)}");
            }

            // The owning plugin must be active with a valid context to serve the resource.
            var pluginContext = _runtime.Plugins.Get(pluginResource.PluginId)?.Context;
            if (pluginContext is null)
            {
                throw new McpRpcException(-32603, $"Plugin '{pluginResource.PluginId}' is not active.");
            }

            // Link caller cancellation with a configured timeout floor of one second for the handler.
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(Math.Max(1000, _runtime.GlobalConfig.Runtime.DefaultTimeoutMs));
            var content = await pluginResource.Handler(uri, pluginContext, cts.Token);
            if (content is null)
            {
                throw new McpRpcException(-32002, $"Resource '{uri}' returned no content.");
            }

            // Wrap the plugin's text content in the MCP resource contents envelope.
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

        /// <summary>
        /// Builds the task category catalogue resource from all categories registered by active plugins.
        /// </summary>
        /// <returns>A JSON object with a <c>categories</c> array of serialized category descriptors.</returns>
        /// <remarks>
        /// Categories are serialized using the shared <see cref="AioJson.Options"/> settings so the
        /// resource reflects the same naming and enum conventions as other AIO payloads.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Exposed through the resource read request
        /// {"jsonrpc":"2.0","id":12,"method":"resources/read","params":{"uri":"aio://catalog/categories"}}
        /// </code>
        /// </example>
        private JsonObject BuildCategoryCatalogue()
        {
            var categories = new JsonArray();

            // Serialize each registered category descriptor into a JSON node.
            foreach (var category in _runtime.Registries.Categories.All())
            {
                categories.Add(JsonSerializer.SerializeToNode(category, AioJson.Options));
            }

            return new JsonObject { ["categories"] = categories };
        }

        /// <summary>
        /// Builds the capability catalogue resource, annotating each capability with plugin ownership and
        /// permission-based availability.
        /// </summary>
        /// <returns>A JSON object with a <c>capabilities</c> array of capability descriptors.</returns>
        /// <remarks>
        /// Each entry extends the serialized capability descriptor with its <c>pluginId</c> and an
        /// <c>available</c> flag. When a capability is not permitted, the missing permission names are
        /// included under <c>missingPermissions</c> so clients can report what is required.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Exposed through the resource read request
        /// {"jsonrpc":"2.0","id":13,"method":"resources/read","params":{"uri":"aio://catalog/capabilities"}}
        /// </code>
        /// </example>
        private JsonObject BuildCapabilityCatalogue()
        {
            var capabilities = new JsonArray();
            foreach (var capability in _runtime.Registries.Capabilities.All())
            {
                // Start from the serialized descriptor and ensure the result is an object.
                var node = JsonSerializer.SerializeToNode(capability.Descriptor, AioJson.Options) as JsonObject ?? new JsonObject();
                node["pluginId"] = capability.PluginId;
                // Evaluate permissions so clients can distinguish usable capabilities from declared ones.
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

        /// <summary>
        /// Builds the skill catalogue resource, annotating each skill with plugin ownership and trust state.
        /// </summary>
        /// <returns>A JSON object with a <c>skills</c> array of skill descriptors.</returns>
        /// <remarks>
        /// Trust is resolved through the runtime skill registry so clients can decide whether to load a
        /// skill's guidance without additional lookups.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Exposed through the resource read request
        /// {"jsonrpc":"2.0","id":14,"method":"resources/read","params":{"uri":"aio://catalog/skills"}}
        /// </code>
        /// </example>
        private JsonObject BuildSkillCatalogue()
        {
            var skills = new JsonArray();
            foreach (var skill in _runtime.Registries.Skills.All())
            {
                // Serialize the descriptor into an object and attach ownership and trust metadata.
                var node = JsonSerializer.SerializeToNode(skill.Descriptor, AioJson.Options) as JsonObject ?? new JsonObject();
                node["pluginId"] = skill.PluginId;
                node["trusted"] = _runtime.Registries.Skills.IsTrusted(skill);
                skills.Add(node);
            }

            return new JsonObject { ["skills"] = skills };
        }

        /// <summary>
        /// Builds the file type catalogue resource containing registered file types and their handlers.
        /// </summary>
        /// <returns>
        /// A JSON object with a <c>fileTypes</c> array and a <c>handlers</c> array describing available
        /// file handling capabilities.
        /// </returns>
        /// <remarks>
        /// Handler entries include their owning <c>pluginId</c> and an <c>available</c> flag derived from
        /// permission evaluation, while file type entries are serialized verbatim.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Exposed through the resource read request
        /// {"jsonrpc":"2.0","id":15,"method":"resources/read","params":{"uri":"aio://catalog/file-types"}}
        /// </code>
        /// </example>
        private JsonObject BuildFileTypeCatalogue()
        {
            var types = new JsonArray();
            foreach (var type in _runtime.Registries.FileTypes.AllTypes())
            {
                // Serialize each registered file type descriptor.
                types.Add(JsonSerializer.SerializeToNode(type, AioJson.Options));
            }

            var handlers = new JsonArray();
            foreach (var handler in _runtime.Registries.FileTypes.AllHandlers())
            {
                // Attach plugin ownership and permission-derived availability to each handler descriptor.
                var node = JsonSerializer.SerializeToNode(handler.Descriptor, AioJson.Options) as JsonObject ?? new JsonObject();
                node["pluginId"] = handler.PluginId;
                node["available"] = _runtime.Registries.FileTypes.Evaluate(handler).Allowed;
                handlers.Add(node);
            }

            return new JsonObject { ["fileTypes"] = types, ["handlers"] = handlers };
        }

        /// <summary>
        /// Builds the plugin catalogue resource containing installed plugin manifests, runtime states and
        /// diagnostic records.
        /// </summary>
        /// <returns>
        /// A JSON object with a <c>plugins</c> array of plugin summaries and a <c>diagnostics</c> array of
        /// plugin diagnostics.
        /// </returns>
        /// <remarks>
        /// Each plugin summary lower-cases its state string for stable client consumption, includes trust
        /// and effective permission information, and carries the error code and message when a plugin is
        /// in a failed state.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Exposed through the resource read request
        /// {"jsonrpc":"2.0","id":16,"method":"resources/read","params":{"uri":"aio://plugins"}}
        /// </code>
        /// </example>
        private JsonObject BuildPluginCatalogue()
        {
            var plugins = new JsonArray();
            foreach (var plugin in _runtime.Plugins.Plugins)
            {
                plugins.Add(new JsonObject
                {
                    // Identify the plugin from its manifest.
                    ["id"] = plugin.Manifest.Id,
                    ["name"] = plugin.Manifest.DisplayName,
                    ["version"] = plugin.Manifest.Version,
                    ["publisher"] = plugin.Manifest.Publisher,
                    ["description"] = plugin.Manifest.Description,
                    ["sdkVersion"] = plugin.Manifest.SdkVersion,
                    // Normalize the lifecycle state to a lower-case token for clients.
                    ["state"] = plugin.State.ToString().ToLowerInvariant(),
                    // Surface load or activation errors when present.
                    ["error"] = plugin.Error,
                    ["errorCode"] = plugin.ErrorCode,
                    // Include both declared and effective permissions along with trust status.
                    ["trusted"] = _runtime.Permissions.IsTrusted(plugin.Manifest.Id),
                    ["permissions"] = ProjectIntelligence.ToJsonArray(plugin.Manifest.Permissions),
                    ["effectivePermissions"] = ProjectIntelligence.ToJsonArray(
                        _runtime.Permissions.EffectivePermissionNames(plugin.Manifest.Id))
                });
            }

            var diagnostics = new JsonArray();
            foreach (var diagnostic in _runtime.Plugins.Diagnostics)
            {
                // Diagnostics use their own JSON projection to preserve structured details.
                diagnostics.Add(diagnostic.ToJson());
            }

            return new JsonObject { ["plugins"] = plugins, ["diagnostics"] = diagnostics };
        }

        /// <summary>
        /// Wraps an arbitrary JSON node as a JSON MCP resource contents payload with the given URI.
        /// </summary>
        /// <param name="uri">The canonical URI reported back to the client in the contents entry.</param>
        /// <param name="node">
        /// The JSON value to serialize as the resource text, or <see langword="null"/> to emit the literal
        /// text <c>null</c>.
        /// </param>
        /// <returns>A JSON object with a single-entry <c>contents</c> array.</returns>
        /// <remarks>
        /// The MIME type is always <c>application/json</c>. Serialization uses <see cref="AioJson.Options"/>
        /// so the text matches the platform's JSON formatting conventions.
        /// </remarks>
        /// <example>
        /// <code>
        /// JsonObject resource = JsonResource("aio://catalog/skills", new JsonObject { ["skills"] = new JsonArray() });
        /// </code>
        /// </example>
        private static JsonObject JsonResource(string uri, JsonNode? node)
        {
            return new JsonObject
            {
                ["contents"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["uri"] = uri,
                        // All built-in and dynamic resources are exposed as JSON text.
                        ["mimeType"] = "application/json",
                        ["text"] = node?.ToJsonString(AioJson.Options) ?? "null"
                    }
                }
            };
        }

        /// <summary>
        /// Handles <c>prompts/list</c> by advertising the built-in MCP prompt templates.
        /// </summary>
        /// <returns>A JSON object with a <c>prompts</c> array of prompt descriptors.</returns>
        /// <remarks>
        /// Four workflows are exposed: code review, project planning, dataset analysis and model
        /// evaluation. Each prompt accepts optional free-form context arguments that are appended to the
        /// generated instructions.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":17,"method":"prompts/list","params":{}}
        /// </code>
        /// </example>
        private JsonObject ListPrompts()
        {
            // Declare the built-in prompts along with their optional argument metadata.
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

        /// <summary>
        /// Builds an MCP prompt descriptor object with optional, non-required string arguments.
        /// </summary>
        /// <param name="name">The unique programmatic prompt name used by <c>prompts/get</c>.</param>
        /// <param name="title">The human-readable display title of the prompt.</param>
        /// <param name="description">A short summary of what the prompt helps the client accomplish.</param>
        /// <param name="arguments">The optional argument definitions as name and description pairs.</param>
        /// <returns>
        /// A JSON object with <c>name</c>, <c>title</c>, <c>description</c> and an <c>arguments</c> array.
        /// </returns>
        /// <remarks>
        /// All arguments are emitted with <c>required</c> set to <see langword="false"/> because the
        /// prompts can operate without additional context.
        /// </remarks>
        /// <example>
        /// <code>
        /// JsonObject descriptor = PromptDescriptor(
        ///     "code_review",
        ///     "Code Review",
        ///     "Guide a structured, evidence-based review of recent code changes.",
        ///     [("focus", "Optional area to emphasise.")]);
        /// </code>
        /// </example>
        private static JsonObject PromptDescriptor(string name, string title, string description,
            (string Name, string Description)[] arguments)
        {
            var args = new JsonArray();
            foreach (var (argName, argDescription) in arguments)
            {
                // Prompt arguments are always optional; only descriptive metadata is exposed.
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

        /// <summary>
        /// Handles <c>prompts/get</c> by expanding a named built-in prompt into a single user message,
        /// incorporating any arguments supplied by the client.
        /// </summary>
        /// <param name="parameters">The request parameters containing a required prompt <c>name</c> and optional <c>arguments</c>.</param>
        /// <returns>
        /// A JSON object with a <c>description</c> and a <c>messages</c> array containing one text message
        /// with the <c>user</c> role.
        /// </returns>
        /// <exception cref="McpRpcException">
        /// Thrown with code -32602 when the prompt name is missing or does not match a known prompt.
        /// </exception>
        /// <remarks>
        /// Supplied arguments are rendered as a bulleted list appended to the workflow instructions so
        /// clients can pass ad-hoc context without a separate template mechanism. Unknown prompts are
        /// rejected with an invalid-params error rather than an internal error.
        /// </remarks>
        /// <example>
        /// <code>
        /// // Request
        /// {"jsonrpc":"2.0","id":18,"method":"prompts/get","params":{"name":"code_review","arguments":{"focus":"security"}}}
        /// </code>
        /// </example>
        private JsonObject GetPrompt(JsonElement parameters)
        {
            // Require an object params value with a string prompt name member.
            if (parameters.ValueKind != JsonValueKind.Object ||
                !parameters.TryGetProperty("name", out var nameElement) ||
                nameElement.ValueKind != JsonValueKind.String)
            {
                throw new McpRpcException(-32602, "Invalid params: 'prompt name' is required.");
            }

            var name = nameElement.GetString()!;

            // Flatten any user-supplied arguments into "key: value" lines for inclusion in the prompt text.
            var suppliedArguments = new List<string>();
            if (parameters.TryGetProperty("arguments", out var argsElement) && argsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in argsElement.EnumerateObject())
                {
                    suppliedArguments.Add($"{property.Name}: {property.Value}");
                }
            }

            // Build an optional bulleted addendum only when the client passed at least one argument.
            var argumentText = suppliedArguments.Count > 0
                ? "\nAdditional arguments supplied by the user:\n- " + string.Join("\n- ", suppliedArguments)
                : "";

            // Select the prompt description and workflow text, appending the optional argument addendum.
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
                // Unknown prompt names are a parameter error, not an internal server failure.
                _ => throw new McpRpcException(-32602, $"Prompt '{name}' was not found.")
            };

            // Prompts are returned as a single user message carrying the generated text.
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

        /// <summary>
        /// Builds a JSON-RPC 2.0 error response envelope with the supplied id, code, message and optional data.
        /// </summary>
        /// <param name="id">
        /// The request id to echo back, or <see langword="null"/> when the id is unknown or invalid.
        /// </param>
        /// <param name="code">The numeric JSON-RPC error code.</param>
        /// <param name="message">The human-readable error message.</param>
        /// <param name="data">Optional structured error data deep-cloned into the error object.</param>
        /// <returns>
        /// A JSON object containing <c>jsonrpc</c>, <c>id</c> and an <c>error</c> object with <c>code</c>
        /// and <c>message</c>, plus <c>data</c> when supplied.
        /// </returns>
        /// <remarks>
        /// The id element is converted through its raw JSON text to preserve its original scalar type
        /// and value. Error data is deep-cloned so later mutations by the caller cannot alter the response.
        /// </remarks>
        /// <example>
        /// <code>
        /// JsonObject error = ErrorResponse(null, -32700, "Parse error: unexpected end of input");
        /// // error is {"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error: unexpected end of input"}}
        /// </code>
        /// </example>
        private static JsonObject ErrorResponse(JsonElement? id, int code, string message, JsonNode? data = null)
        {
            var error = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            };
            // Include the optional data member only when the caller provided structured error details.
            if (data is not null)
            {
                // Clone so the response owns an independent copy of the caller's node.
                error["data"] = data.DeepClone();
            }

            return new JsonObject
            {
                ["jsonrpc"] = "2.0",
                // Echo the original id via raw text to retain its exact JSON representation; unknown ids are null.
                ["id"] = id.HasValue ? JsonNode.Parse(id.Value.GetRawText()) : null,
                ["error"] = error
            };
        }
    }
}

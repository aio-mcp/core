using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Core.Mcp;
using AIO.Core.Plugins;
using AIO.Core.Project;
using AIO.Core.Utilities;
using AIO.Sdk;

namespace AIO.Core
{
    /// <summary>
    /// Command-line entry point for the AIO MCP runtime. Running <c>aio-mcp</c> with no arguments
    /// starts the MCP server over stdio; additional commands manage plugin installation and show
    /// version information.
    /// </summary>
    /// <example>
    /// <code>
    /// aio-mcp
    /// aio-mcp serve --project ./my-project
    /// aio-mcp serve --plugin ./my-plugin/Source
    /// aio-mcp dev ./my-plugin/Source --project ./my-project
    /// aio-mcp --dev list-actions
    /// aio-mcp --dev call-action read_file_tokens {"path":"README.md"}
    /// aio-mcp install ./bin/Release/net10.0 --grant --trust
    /// aio-mcp --version
    /// </code>
    /// </example>
    internal static class Program
    {
        /// <summary>
        /// Parses command-line arguments, dispatches the requested command and returns a process
        /// exit code.
        /// </summary>
        /// <param name="args">The command-line arguments supplied to the process.</param>
        /// <returns>Zero on success; a non-zero value when the command fails or arguments are invalid.</returns>
        private static async Task<int> Main(string[] args)
        {
            try
            {
                if (args.Length == 0)
                {
                    return await ServeAsync([]);
                }

                var first = args[0];
                if (first is "--version" or "-v" or "version")
                {
                    Console.WriteLine($"aio-mcp {GetToolVersion()}");
                    return 0;
                }

                if (first is "--help" or "-h" or "help")
                {
                    PrintUsage();
                    return 0;
                }

                if (first == "serve")
                {
                    return await ServeAsync(args[1..]);
                }

                if (first is "--dev" or "--this")
                {
                    var rest = args[1..];
                    if (rest.Any(IsDevCommand))
                    {
                        return await DevCommandAsync(rest, Directory.GetCurrentDirectory());
                    }

                    var devServeArgs = new string[rest.Length + 2];
                    devServeArgs[0] = "--plugin";
                    devServeArgs[1] = Directory.GetCurrentDirectory();
                    Array.Copy(rest, 0, devServeArgs, 2, rest.Length);
                    return await ServeAsync(devServeArgs);
                }

                if (first == "dev")
                {
                    if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
                    {
                        throw new ArgumentException(
                            "Usage: aio-mcp dev <plugin-path> [list-actions|list-capabilities|call-action|call-capability] [--project <dir>] [--home <dir>]");
                    }

                    var devPluginPath = args[1];
                    var rest = args[2..];
                    if (rest.Any(IsDevCommand))
                    {
                        return await DevCommandAsync(rest, devPluginPath);
                    }

                    var serveArgs = new string[rest.Length + 2];
                    serveArgs[0] = "--plugin";
                    serveArgs[1] = devPluginPath;
                    Array.Copy(rest, 0, serveArgs, 2, rest.Length);
                    return await ServeAsync(serveArgs);
                }

                if (first == "install")
                {
                    return await InstallPlugin(args[1..]);
                }

                // Arguments that start with "--" are treated as serve options. This lets harnesses
                // invoke the tool directly with flags such as --project without an explicit command.
                if (first.StartsWith("--", StringComparison.Ordinal))
                {
                    return await ServeAsync(args);
                }

                Console.Error.WriteLine($"aio-mcp: unknown command '{first}'.");
                PrintUsage();
                return 2;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Console.Error.WriteLine($"aio-mcp: {ex.Message}");
                return 1;
            }
        }

        /// <summary>
        /// Starts the MCP server over stdin/stdout using the current directory (or the directory
        /// supplied with <c>--project</c>) as the project root.
        /// </summary>
        /// <param name="args">Options for the serve command.</param>
        /// <returns>Zero when the server exits cleanly; non-zero otherwise.</returns>
        private static async Task<int> ServeAsync(string[] args)
        {
            if (args.Contains("--help", StringComparer.Ordinal) || args.Contains("-h", StringComparer.Ordinal))
            {
                PrintUsage();
                return 0;
            }

            var projectDirectory = Directory.GetCurrentDirectory();
            string? homeDirectory = null;
            var pluginPaths = new List<string>();

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--project":
                        projectDirectory = RequireOptionValue(args, ref i, "--project");
                        break;
                    case "--home":
                        homeDirectory = RequireOptionValue(args, ref i, "--home");
                        break;
                    case "--plugin":
                        pluginPaths.Add(RequireOptionValue(args, ref i, "--plugin"));
                        break;
                    default:
                        throw new ArgumentException($"Unknown option '{args[i]}'. Run 'aio-mcp --help' for usage.");
                }
            }

            using var cancellation = new CancellationTokenSource();
            Console.CancelKeyPress += (_, eventArgs) =>
            {
                // Allow the finally block to shut down plugins and the execution engine cleanly.
                eventArgs.Cancel = true;
                cancellation.Cancel();
            };
            using var sigTerm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                cancellation.Cancel();
            });

            var runtime = await AioRuntime.CreateAsync(
                projectDirectory,
                homeDirectory,
                developmentPluginPaths: pluginPaths.Count == 0 ? null : pluginPaths);
            try
            {
                // stdout is reserved for MCP JSON-RPC messages, so all streams use UTF-8 without BOM
                // and newline-terminated messages with LF line endings.
                var input = new StreamReader(
                    Console.OpenStandardInput(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 8192,
                    leaveOpen: true);
                var output = new StreamWriter(
                    Console.OpenStandardOutput(),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    bufferSize: 8192,
                    leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                };

                var server = new McpServer(runtime);
                await server.RunAsync(input, output, cancellation.Token);
                return 0;
            }
            finally
            {
                await runtime.ShutdownAsync();
            }
        }

        /// <summary>
        /// Determines whether a token names a development command handled without starting the MCP server.
        /// </summary>
        /// <param name="value">The argument token to test.</param>
        /// <returns><see langword="true"/> for a recognized development command name.</returns>
        /// <example>
        /// <code>
        /// bool isCommand = IsDevCommand("list-actions");
        /// </code>
        /// </example>
        private static bool IsDevCommand(string value) =>
            value is "list-actions" or "list-capabilities" or "call-action" or "call-capability";

        /// <summary>
        /// Executes a development command against a local plugin path without installing it.
        /// </summary>
        /// <param name="args">Command arguments including the command name and local plugin paths.</param>
        /// <param name="defaultPluginPath">The local plugin path used when no <c>--plugin</c> option is supplied.</param>
        /// <returns>Zero on success, one for a failed action or capability call, or two for invalid usage.</returns>
        /// <remarks>
        /// Supported commands are <c>list-actions</c>, <c>list-capabilities</c>, <c>call-action</c>
        /// and <c>call-capability</c>. Options <c>--project</c>, <c>--home</c>, and repeatable
        /// <c>--plugin</c> apply to every development command. JSON output is printed to stdout so it
        /// can be piped to other tools.
        /// </remarks>
        /// <example>
        /// <code>
        /// await DevCommandAsync(["--dev", "list-actions"], Directory.GetCurrentDirectory());
        /// await DevCommandAsync(["call-action", "read_file_tokens", "{\"path\":\"README.md\"}"], ".");
        /// </code>
        /// </example>
        private static async Task<int> DevCommandAsync(string[] args, string? defaultPluginPath = null)
        {
            var projectDirectory = Directory.GetCurrentDirectory();
            string? homeDirectory = null;
            var pluginPaths = new List<string>();
            var filterTags = new List<string>();
            var includeSchema = false;
            var positionals = new List<string>();

            if (!string.IsNullOrWhiteSpace(defaultPluginPath))
            {
                pluginPaths.Add(defaultPluginPath);
            }

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--project":
                        projectDirectory = RequireOptionValue(args, ref i, "--project");
                        break;
                    case "--home":
                        homeDirectory = RequireOptionValue(args, ref i, "--home");
                        break;
                    case "--plugin":
                        pluginPaths.Add(RequireOptionValue(args, ref i, "--plugin"));
                        break;
                    case "--tag":
                        filterTags.Add(RequireOptionValue(args, ref i, "--tag"));
                        break;
                    case "--full":
                        includeSchema = true;
                        break;
                    case "--help":
                    case "-h":
                        PrintUsage();
                        return 0;
                    default:
                        if (args[i].StartsWith("--", StringComparison.Ordinal))
                        {
                            throw new ArgumentException($"Unknown option '{args[i]}'. Run 'aio-mcp --help' for usage.");
                        }

                        positionals.Add(args[i]);
                        break;
                }
            }

            if (positionals.Count == 0)
            {
                throw new ArgumentException(
                    "Usage: aio-mcp --dev <list-actions|list-capabilities|call-action|call-capability> [options]");
            }

            var command = positionals[0];
            var runtime = await AioRuntime.CreateAsync(
                projectDirectory,
                homeDirectory,
                developmentPluginPaths: pluginPaths.Count == 0 ? null : pluginPaths);
            try
            {
                return command switch
                {
                    "list-actions" => ListActions(runtime, filterTags, includeSchema),
                    "list-capabilities" => ListCapabilities(runtime, filterTags, includeSchema),
                    "call-action" => await CallActionAsync(runtime, positionals),
                    "call-capability" => await CallCapabilityAsync(runtime, positionals),
                    _ => throw new ArgumentException(
                        $"Unknown development command '{command}'. Use list-actions, list-capabilities, call-action or call-capability.")
                };
            }
            finally
            {
                await runtime.ShutdownAsync();
            }
        }

        /// <summary>
        /// Prints a compact JSON listing of plugin-contributed capabilities and actions (MCP tools).
        /// </summary>
        /// <param name="runtime">The initialized runtime whose plugin actions should be listed.</param>
        /// <param name="filterTags">Optional tags; only capabilities matching all supplied tags are included.</param>
        /// <param name="includeSchema">When <see langword="true"/>, includes full input schemas in the output.</param>
        /// <returns>Zero when the snapshot was written.</returns>
        /// <remarks>
        /// The listing is intentionally compact: descriptions are truncated and input schemas are omitted
        /// unless <paramref name="includeSchema"/> is set. Use <c>--tag</c> to narrow the result set.
        /// </remarks>
        /// <example>
        /// <code>
        /// int exitCode = ListActions(runtime, ["file.parse"], includeSchema: false);
        /// </code>
        /// </example>
        private static int ListActions(AioRuntime runtime, IReadOnlyList<string> filterTags, bool includeSchema)
        {
            var plugins = new JsonArray();
            foreach (var plugin in runtime.Plugins.Plugins)
            {
                plugins.Add(new JsonObject
                {
                    ["id"] = plugin.Manifest.Id,
                    ["state"] = plugin.State.ToString().ToLowerInvariant(),
                    ["error"] = plugin.Error
                });
            }

            var actions = new JsonArray();

            foreach (var capability in runtime.Registries.Capabilities.All())
            {
                if (!MatchesTags(capability.Descriptor.Tags, filterTags))
                {
                    continue;
                }

                var availability = runtime.Registries.Capabilities.Evaluate(capability);
                var item = new JsonObject
                {
                    ["kind"] = "capability",
                    ["name"] = capability.Descriptor.Id,
                    ["title"] = capability.Descriptor.Name,
                    ["description"] = TextSearch.Truncate(capability.Descriptor.Description, 160),
                    ["tags"] = ProjectIntelligence.ToJsonArray(capability.Descriptor.Tags),
                    ["pluginId"] = capability.PluginId,
                    ["available"] = availability.Allowed
                };

                if (includeSchema)
                {
                    item["inputSchema"] = capability.Descriptor.InputSchema?.DeepClone();
                }

                actions.Add(item);
            }

            if (filterTags.Count == 0)
            {
                foreach (var tool in runtime.Registries.Tools.All())
                {
                    var availability = runtime.Registries.Tools.Evaluate(tool);
                    var item = new JsonObject
                    {
                        ["kind"] = "tool",
                        ["name"] = tool.Descriptor.Name,
                        ["title"] = tool.Descriptor.Title,
                        ["description"] = TextSearch.Truncate(tool.Descriptor.Description, 160),
                        ["pluginId"] = tool.PluginId,
                        ["available"] = availability.Allowed
                    };

                    if (includeSchema)
                    {
                        item["inputSchema"] = tool.Descriptor.InputSchema?.DeepClone();
                    }

                    actions.Add(item);
                }
            }

            var output = new JsonObject
            {
                ["project"] = runtime.Project.RootPath,
                ["count"] = actions.Count,
                ["actions"] = actions,
                ["plugins"] = plugins
            };

            if (runtime.Plugins.Diagnostics.Count > 0)
            {
                var diagnostics = new JsonArray();
                foreach (var diagnostic in runtime.Plugins.Diagnostics)
                {
                    diagnostics.Add(diagnostic.ToJson());
                }

                output["diagnostics"] = diagnostics;
            }

            Console.WriteLine(output.ToJsonString(AioJson.IndentedOptions));
            return 0;
        }

        /// <summary>
        /// Prints a compact JSON listing of plugin-contributed capabilities and their availability.
        /// </summary>
        /// <param name="runtime">The initialized runtime whose capabilities should be listed.</param>
        /// <param name="filterTags">Optional tags; only capabilities matching all supplied tags are included.</param>
        /// <param name="includeSchema">When <see langword="true"/>, includes full input schemas in the output.</param>
        /// <returns>Zero when the snapshot was written.</returns>
        /// <example>
        /// <code>
        /// int exitCode = ListCapabilities(runtime, ["file.read"], includeSchema: false);
        /// </code>
        /// </example>
        private static int ListCapabilities(AioRuntime runtime, IReadOnlyList<string> filterTags, bool includeSchema)
        {
            var capabilities = new JsonArray();
            foreach (var capability in runtime.Registries.Capabilities.All())
            {
                if (!MatchesTags(capability.Descriptor.Tags, filterTags))
                {
                    continue;
                }

                var availability = runtime.Registries.Capabilities.Evaluate(capability);
                var item = new JsonObject
                {
                    ["id"] = capability.Descriptor.Id,
                    ["name"] = capability.Descriptor.Name,
                    ["description"] = TextSearch.Truncate(capability.Descriptor.Description, 160),
                    ["tags"] = ProjectIntelligence.ToJsonArray(capability.Descriptor.Tags),
                    ["pluginId"] = capability.PluginId,
                    ["available"] = availability.Allowed
                };

                if (includeSchema)
                {
                    item["inputSchema"] = capability.Descriptor.InputSchema?.DeepClone();
                }

                capabilities.Add(item);
            }

            var output = new JsonObject
            {
                ["project"] = runtime.Project.RootPath,
                ["count"] = capabilities.Count,
                ["capabilities"] = capabilities
            };
            Console.WriteLine(output.ToJsonString(AioJson.IndentedOptions));
            return 0;
        }

        /// <summary>
        /// Determines whether a contribution's tags satisfy every requested filter tag.
        /// </summary>
        /// <param name="availableTags">The tags advertised by the contribution.</param>
        /// <param name="filterTags">The requested tag filter; empty accepts everything.</param>
        /// <returns><see langword="true"/> when every requested tag is present.</returns>
        /// <example>
        /// <code>
        /// bool matches = MatchesTags(["file.read", "file.parse"], ["file.parse"]);
        /// </code>
        /// </example>
        private static bool MatchesTags(IReadOnlyList<string> availableTags, IReadOnlyList<string> filterTags)
        {
            if (filterTags.Count == 0)
            {
                return true;
            }

            foreach (var filterTag in filterTags)
            {
                if (!availableTags.Contains(filterTag, StringComparer.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Invokes a plugin-contributed MCP tool through the host server pipeline for development testing.
        /// </summary>
        /// <param name="runtime">The initialized runtime exposing the plugin action.</param>
        /// <param name="positionals">Positional arguments containing the action name and optional JSON arguments.</param>
        /// <returns>Zero when the action succeeds; one when it returns an error; two for invalid usage.</returns>
        /// <remarks>
        /// When no JSON argument is provided the action receives an empty object. The printed payload is the
        /// MCP tool result envelope, including content, structuredContent and isError.
        /// </remarks>
        /// <example>
        /// <code>
        /// int exitCode = await CallActionAsync(runtime, ["call-action", "read_file_tokens", "{\"path\":\"README.md\"}"]);
        /// </code>
        /// </example>
        private static async Task<int> CallActionAsync(AioRuntime runtime, IReadOnlyList<string> positionals)
        {
            if (positionals.Count < 2)
            {
                throw new ArgumentException("Usage: aio-mcp --dev call-action <action-name-or-capability-id> [json-arguments]");
            }

            var name = positionals[1];
            var argumentsJson = positionals.Count > 2 ? positionals[2] : "{}";

            if (runtime.Registries.Capabilities.Get(name) is not null)
            {
                return await InvokeCapabilityAsync(runtime, name, argumentsJson);
            }

            using var argumentsDocument = JsonDocument.Parse(argumentsJson);
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JsonObject
                {
                    ["name"] = name,
                    ["arguments"] = JsonNode.Parse(argumentsDocument.RootElement.GetRawText())
                }
            };

            var server = new McpServer(runtime);
            var response = await server.ProcessLineAsync(request.ToJsonString(), CancellationToken.None);
            var result = response?["result"];
            Console.WriteLine((result ?? response)?.ToJsonString(AioJson.IndentedOptions) ?? "null");
            return result?["isError"]?.GetValue<bool>() == true ? 1 : 0;
        }

        /// <summary>
        /// Executes a plugin-contributed capability through the core execution tool for development testing.
        /// </summary>
        /// <param name="runtime">The initialized runtime exposing the capability.</param>
        /// <param name="positionals">Positional arguments containing the capability id and optional JSON arguments.</param>
        /// <returns>Zero when the capability succeeds; one when execution reports an error; two for invalid usage.</returns>
        /// <example>
        /// <code>
        /// int exitCode = await CallCapabilityAsync(runtime, ["call-capability", "acme.words.count", "{\"path\":\"README.md\"}"]);
        /// </code>
        /// </example>
        private static Task<int> CallCapabilityAsync(AioRuntime runtime, IReadOnlyList<string> positionals)
        {
            if (positionals.Count < 2)
            {
                throw new ArgumentException("Usage: aio-mcp --dev call-capability <capability-id> [json-arguments]");
            }

            var id = positionals[1];
            var argumentsJson = positionals.Count > 2 ? positionals[2] : "{}";
            return InvokeCapabilityAsync(runtime, id, argumentsJson);
        }

        /// <summary>
        /// Executes a capability by identifier through the core execution tool and prints the JSON outcome.
        /// </summary>
        /// <param name="runtime">The initialized runtime exposing the capability.</param>
        /// <param name="id">The capability identifier to execute.</param>
        /// <param name="argumentsJson">The JSON arguments text passed to the capability.</param>
        /// <returns>Zero when the capability succeeds; one when execution reports an error.</returns>
        /// <example>
        /// <code>
        /// int exitCode = await InvokeCapabilityAsync(runtime, "codeintelligence.file.tokens", "{\"path\":\"README.md\"}");
        /// </code>
        /// </example>
        private static async Task<int> InvokeCapabilityAsync(AioRuntime runtime, string id, string argumentsJson)
        {
            var payload = new JsonObject
            {
                ["capability_id"] = id,
                ["arguments"] = JsonNode.Parse(argumentsJson)
            };

            using var document = JsonDocument.Parse(payload.ToJsonString());
            var outcome = await runtime.Tools.CallAsync(
                "execute_capability",
                document.RootElement.Clone(),
                CancellationToken.None);
            Console.WriteLine(outcome.Payload?.ToJsonString(AioJson.IndentedOptions) ?? "null");
            return outcome.IsError ? 1 : 0;
        }

        /// <summary>
        /// Installs a plugin from a local path or plugin reference into the AIO MCP extensions
        /// directory and optionally grants its declared permissions and marks it trusted.
        /// </summary>
        /// <param name="args">The plugin source and install flags.</param>
        /// <returns>Zero on success; non-zero when arguments are invalid.</returns>
        private static async Task<int> InstallPlugin(string[] args)
        {
            var grant = false;
            var trust = false;
            string? homeDirectory = null;
            string? source = null;

            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--grant":
                        grant = true;
                        break;
                    case "--trust":
                        trust = true;
                        break;
                    case "--home":
                        homeDirectory = RequireOptionValue(args, ref i, "--home");
                        break;
                    case "--help":
                    case "-h":
                        PrintUsage();
                        return 0;
                    default:
                        if (args[i].StartsWith('-'))
                        {
                            throw new ArgumentException($"Unknown option '{args[i]}'.");
                        }

                        if (source is not null)
                        {
                            throw new ArgumentException("Only one plugin source path may be supplied.");
                        }

                        source = args[i];
                        break;
                }
            }

            if (string.IsNullOrWhiteSpace(source))
            {
                throw new ArgumentException(
                    "Usage: aio-mcp install <plugin-reference> [--grant] [--trust] [--home <dir>]\n" +
                    "References: local path, nuget:<package>[@version], github:<owner>/<repo>[@ref][#subpath], git:<url>[@ref][#subpath].");
            }

            var storage = new GlobalStorage(homeDirectory);
            storage.Initialize();
            var config = GlobalConfigStore.LoadOrCreate(storage, out _);
            var result = await PluginSourceInstaller.InstallAsync(
                storage,
                config,
                source,
                grant,
                trust,
                CancellationToken.None);

            Console.WriteLine($"Installed {result.PluginId} {result.Version}");
            Console.WriteLine($"  location:   {result.DestinationPath}");
            Console.WriteLine($"  permissions: {(result.DeclaredPermissions.Count == 0 ? "(none)" : string.Join(", ", result.DeclaredPermissions))}");
            Console.WriteLine($"  trusted:    {(result.Trusted ? "yes" : "no")}");
            if (!grant && result.DeclaredPermissions.Count > 0)
            {
                Console.WriteLine("  note: pass --grant to grant the declared permissions to this plugin.");
            }

            if (!trust)
            {
                Console.WriteLine("  note: pass --trust to mark skills from this plugin as trusted.");
            }

            return 0;
        }

        /// <summary>
        /// Resolves the CLI version from the assembly informational version, falling back to the
        /// SDK compatibility version when no build version is present.
        /// </summary>
        /// <returns>The human-readable tool version.</returns>
        private static string GetToolVersion()
        {
            var informational = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                // Strip source-revision metadata such as "1.2.3+abc123".
                var plus = informational.IndexOf('+');
                return plus >= 0 ? informational[..plus] : informational;
            }

            var assemblyVersion = typeof(Program).Assembly.GetName().Version;
            return assemblyVersion is null ? AioSdkInfo.Version : assemblyVersion.ToString(3);
        }

        /// <summary>
        /// Reads the value following a named option, throwing when the value is missing.
        /// </summary>
        /// <param name="args">The full argument array.</param>
        /// <param name="index">The index of the option; advanced past its value.</param>
        /// <param name="option">The option name for diagnostics.</param>
        /// <returns>The option value.</returns>
        private static string RequireOptionValue(string[] args, ref int index, string option)
        {
            if (index + 1 >= args.Length)
            {
                throw new ArgumentException($"Option '{option}' requires a value.");
            }

            index++;
            return args[index];
        }

        /// <summary>
        /// Prints command usage to stdout for interactive help and version checks.
        /// </summary>
        private static void PrintUsage()
        {
            Console.WriteLine(
                """
                aio-mcp - All-in-One Model Context Protocol Platform

                Usage:
                  aio-mcp [serve] [--project <dir>] [--home <dir>] [--plugin <path>]
                      Start the MCP server over stdio. This is the default command.
                  aio-mcp dev <plugin-path> [options]
                      Start the MCP server with a local plugin path loaded directly for development.
                  aio-mcp --dev <command> [options]
                  aio-mcp --this <command> [options]
                      Load the current directory as a local development plugin and run a dev command.
                      With no command, starts the MCP server with the current directory loaded.
                  aio-mcp install <plugin-reference> [--grant] [--trust] [--home <dir>]
                      Install a plugin from a local path, nuget:<package>[@version],
                      github:<owner>/<repo>[@ref][#subpath], or git:<url>[@ref][#subpath].
                  aio-mcp --version
                      Show the tool version.
                  aio-mcp --help
                      Show this help.

                Development commands (usable with --dev, --this, or dev <path>):
                  list-actions                      List compact capability/tool summaries with tags as JSON.
                  list-capabilities                 List compact capabilities with tags as JSON.
                  call-action <name> [json]         Invoke a plugin capability id or MCP tool name.
                  call-capability <id> [json]       Execute a plugin capability through the host execution pipeline.

                Options:
                  --project <dir>   Project directory (defaults to the current directory).
                  --home <dir>      Override the global AIO MCP home directory (~/.aiomcp).
                  --plugin <path>   Load a local plugin manifest, build output, or project path without installing it.
                                    Repeatable; local plugins override installed plugins with the same identifier.
                  --tag <tag>       Dev list filter: require a tag such as file.parse. Repeatable.
                  --full            Dev list: include full input schemas (omitted by default to save tokens).
                  --grant           Grant the plugin's declared permissions in config.
                  --trust           Mark the plugin and its skills as trusted.
                """);
        }
    }
}

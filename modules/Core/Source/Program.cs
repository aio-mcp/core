using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using AIO.Core.Configuration;
using AIO.Core.Mcp;
using AIO.Core.Plugins;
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

                if (first == "install")
                {
                    return InstallPlugin(args[1..]);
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

            var runtime = await AioRuntime.CreateAsync(projectDirectory, homeDirectory);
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
        /// Installs a plugin directory or manifest into the AIO MCP extensions directory and
        /// optionally grants its declared permissions and marks it trusted.
        /// </summary>
        /// <param name="args">The plugin source path and install flags.</param>
        /// <returns>Zero on success; non-zero when arguments are invalid.</returns>
        private static int InstallPlugin(string[] args)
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
                throw new ArgumentException("Usage: aio-mcp install <plugin-dir-or-manifest> [--grant] [--trust] [--home <dir>]");
            }

            var storage = new GlobalStorage(homeDirectory);
            storage.Initialize();
            var config = GlobalConfigStore.LoadOrCreate(storage, out _);
            var result = PluginInstaller.Install(storage, config, source, grant, trust);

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
                  aio-mcp [serve] [--project <dir>] [--home <dir>]
                      Start the MCP server over stdio. This is the default command.
                  aio-mcp install <plugin-dir-or-manifest> [--grant] [--trust] [--home <dir>]
                      Install a plugin from a directory containing aio.plugin.json.
                  aio-mcp --version
                      Show the tool version.
                  aio-mcp --help
                      Show this help.

                Options:
                  --project <dir>   Project directory (defaults to the current directory).
                  --home <dir>      Override the global AIO MCP home directory (~/.aiomcp).
                  --grant           Grant the plugin's declared permissions in config.
                  --trust           Mark the plugin and its skills as trusted.
                """);
        }
    }
}

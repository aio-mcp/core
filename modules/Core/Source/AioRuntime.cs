using AIO.Core.Configuration;
using AIO.Core.Execution;
using AIO.Core.Logging;
using AIO.Core.Mcp;
using AIO.Core.Plugins;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Core.Session;
using AIO.Core.Stages;
using AIO.Core.Workflow;
using AIO.Sdk;
using AIO.Sdk.Eventing;

namespace AIO.Core
{
    /// <summary>
    /// Composition root for the AIO MCP runtime. Owns configuration, storage, plugin loading,
    /// registries, project intelligence, execution and core MCP tools.
    /// </summary>
    /// <remarks>
    /// Instances are created through <see cref="CreateAsync"/> and are immutable after
    /// construction except for <see cref="Tools"/> and the shutdown state. Callers should
    /// dispose the runtime via <see cref="DisposeAsync"/> so that executions, plugins and the
    /// logger are shut down gracefully.
    /// </remarks>
    /// <example>
    /// <code>
    /// await using var runtime = await AioRuntime.CreateAsync(workingDirectory);
    /// var result = await runtime.Tools.InvokeAsync(toolName, arguments);
    /// </code>
    /// </example>
    public sealed class AioRuntime : IAsyncDisposable
    {
        /// <summary>
        /// Prevents external construction; instances are produced by <see cref="CreateAsync"/>.
        /// </summary>
        /// <remarks>
        /// All required state is assigned through object initializer properties during
        /// composition.
        /// </remarks>
        private AioRuntime()
        {
        }

        /// <summary>
        /// Gets the global storage layout used for configuration, plugins, logs and caches.
        /// </summary>
        /// <value>The initialized global storage root.</value>
        public required GlobalStorage Storage { get; init; }

        /// <summary>
        /// Gets the global user configuration loaded from disk.
        /// </summary>
        /// <value>The effective global configuration.</value>
        public required GlobalConfig GlobalConfig { get; init; }

        /// <summary>
        /// Gets the project-level configuration discovered from the working directory tree.
        /// </summary>
        /// <value>The effective project configuration.</value>
        public required ProjectConfig ProjectConfig { get; init; }

        /// <summary>
        /// Gets the resolved project context for the working directory.
        /// </summary>
        /// <value>The project context used for intelligence and capability resolution.</value>
        public required ProjectContext Project { get; init; }

        /// <summary>
        /// Gets the runtime logger writing to the global log file and stderr.
        /// </summary>
        /// <value>The runtime logger instance.</value>
        public required AioLogger Logger { get; init; }

        /// <summary>
        /// Gets the permission policy evaluated for plugins and capabilities.
        /// </summary>
        /// <value>The composed global and project permission policy.</value>
        public required PermissionPolicy Permissions { get; init; }

        /// <summary>
        /// Gets the platform registries that hold tools, capabilities and providers.
        /// </summary>
        /// <value>The registry container populated during plugin loading.</value>
        public required PlatformRegistries Registries { get; init; }

        /// <summary>
        /// Gets the plugin manager responsible for discovery and lifecycle.
        /// </summary>
        /// <value>The manager that loaded all discovered plugins.</value>
        public required PluginManager Plugins { get; init; }

        /// <summary>
        /// Gets the project intelligence service bound to the active project.
        /// </summary>
        /// <value>The project intelligence service.</value>
        public required ProjectIntelligence ProjectIntelligence { get; init; }

        /// <summary>
        /// Gets the goal and dependency intelligence service used to turn natural-language tasks into
        /// conservative, dependency-aware capability and skill shortlists.
        /// </summary>
        /// <value>The task intelligence service, assigned after runtime construction.</value>
        public TaskIntelligence TaskIntelligence { get; internal set; } = null!;

        /// <summary>
        /// Gets the execution engine used to run capability invocations.
        /// </summary>
        /// <value>The execution engine for the runtime.</value>
        public required ExecutionEngine Executions { get; init; }

        /// <summary>
        /// Gets the session state persisted to global storage.
        /// </summary>
        /// <value>The active session state.</value>
        public required SessionState Session { get; init; }

        /// <summary>
        /// Gets the stage manager that loads and tracks the workflow stages guiding the model.
        /// </summary>
        /// <value>The loaded stage manager for the current project and user configuration.</value>
        public required StageManager Stages { get; init; }

        /// <summary>
        /// Gets the coordinator that enforces coding lifecycle gates, stack identification,
        /// skill discovery/loading evidence and check-ins.
        /// </summary>
        /// <value>The active workflow coordinator, assigned after runtime construction.</value>
        public WorkflowCoordinator Workflow { get; internal set; } = null!;

        /// <summary>
        /// Gets the core MCP tools exposed by the runtime.
        /// </summary>
        /// <value>The core toolset, assigned after the runtime is constructed.</value>
        public CoreTools Tools { get; internal set; } = null!;

        /// <summary>
        /// Gets the shared event bus exposed to plugins through <c>IPluginContext.Events</c>.
        /// </summary>
        /// <value>The process-wide in-memory event bus.</value>
        /// <remarks>
        /// The runtime uses <see cref="AioEventBus.Shared"/> so the host, the CLI and every plugin
        /// loaded into this process publish and subscribe on the same bus.
        /// </remarks>
        public IEventBus EventBus { get; init; } = AioEventBus.Shared;

        /// <summary>
        /// Gets the UTC timestamp at which the runtime finished starting.
        /// </summary>
        /// <value>The startup time recorded during composition.</value>
        public required DateTimeOffset StartedAt { get; init; }

        /// <summary>
        /// Tracks whether <see cref="ShutdownAsync"/> has already run to make shutdown idempotent.
        /// </summary>
        private bool _shutdown;

        /// <summary>
        /// Creates and starts a fully composed runtime for the given working directory.
        /// </summary>
        /// <param name="workingDirectory">The workspace directory used to discover the project configuration.</param>
        /// <param name="homeDirectory">Optional override of the global storage root; defaults to <c>$HOME/.aiomcp</c>.</param>
        /// <param name="configureGlobal">Optional callback that mutates and persists the global configuration before startup continues.</param>
        /// <param name="cancellationToken">Token used to cancel plugin loading.</param>
        /// <param name="developmentPluginPaths">
        /// Optional local plugin manifest, build output, or project paths loaded directly for development.
        /// Development plugins take precedence over installed plugins with the same identifier.
        /// </param>
        /// <returns>A started runtime instance ready to expose core tools.</returns>
        /// <exception cref="IOException">Thrown when storage or configuration files cannot be read or written.</exception>
        /// <exception cref="DirectoryNotFoundException">Thrown when the project directory cannot be resolved.</exception>
        /// <exception cref="System.Text.Json.JsonException">Thrown when the project configuration is not a JSON object.</exception>
        /// <example>
        /// <code>
        /// var runtime = await AioRuntime.CreateAsync(
        ///     workingDirectory: "/path/to/project",
        ///     configureGlobal: cfg => cfg.Runtime.LogLevel = "debug");
        ///
        /// var devRuntime = await AioRuntime.CreateAsync(
        ///     workingDirectory: "/path/to/project",
        ///     developmentPluginPaths: ["./my-plugin/bin/Debug/net10.0"]);
        /// </code>
        /// </example>
        public static async Task<AioRuntime> CreateAsync(
            string workingDirectory,
            string? homeDirectory = null,
            Action<GlobalConfig>? configureGlobal = null,
            CancellationToken cancellationToken = default,
            IReadOnlyList<string>? developmentPluginPaths = null)
        {
            // Initialize the global storage directory hierarchy before any file access.
            var storage = new GlobalStorage(homeDirectory);
            storage.Initialize();

            // Load existing global configuration or materialize defaults on first run.
            var globalConfig = GlobalConfigStore.LoadOrCreate(storage, out _);
            if (configureGlobal is not null)
            {
                // Host-specific overrides are applied in memory and persisted immediately.
                configureGlobal(globalConfig);
                GlobalConfigStore.Save(storage, globalConfig);
            }

            // Build logging and project state next so subsequent components can report diagnostics.
            var logger = AioLogger.Create(storage, globalConfig.Runtime.LogLevel);
            var projectConfig = ProjectConfig.LoadOrCreate(workingDirectory);
            var stages = StageManager.Load(storage, logger, projectConfig.RootDirectory);
            var project = new ProjectContext(projectConfig);
            var permissions = new PermissionPolicy(globalConfig, projectConfig);
            var registries = new PlatformRegistries(permissions, CoreTools.ReservedToolNames);

            // Plugin loading must finish before project intelligence, executions and tools are wired,
            // because those components consume the populated registries.
            var plugins = new PluginManager(
                storage, globalConfig, projectConfig, permissions, registries, project, logger,
                AioEventBus.Shared, developmentPluginPaths);

            await plugins.LoadAllAsync(cancellationToken);

            // Compose the remaining services against the shared configuration and registries.
            var projectIntelligence = new ProjectIntelligence(
                storage, project, projectConfig, registries, plugins, logger);
            var executions = new ExecutionEngine(
                storage, globalConfig.Runtime, registries, plugins, project, logger);
            var session = new SessionState(storage);

            // All required dependencies are known at this point; construct via object initializer.
            var runtime = new AioRuntime
            {
                Storage = storage,
                GlobalConfig = globalConfig,
                ProjectConfig = projectConfig,
                Project = project,
                Logger = logger,
                Permissions = permissions,
                Registries = registries,
                Plugins = plugins,
                ProjectIntelligence = projectIntelligence,
                Executions = executions,
                Session = session,
                Stages = stages,
                EventBus = AioEventBus.Shared,
                StartedAt = DateTimeOffset.UtcNow
            };

            // Core tools and workflow coordination need a reference to the runtime, so they are created after construction.
            runtime.TaskIntelligence = new TaskIntelligence(runtime);
            runtime.Workflow = new WorkflowCoordinator(runtime);
            runtime.Tools = new CoreTools(runtime);

            // Emit a single startup summary line for diagnostics and support bundles.
            logger.Log(AioLogLevel.Info,
                $"AIO MCP runtime started. SDK {AioSdkInfo.Version}; project '{project.Name}' at '{project.RootPath}'; " +
                $"{plugins.ActiveCount} active plugin(s), {registries.Capabilities.Count} capability(ies).");
            return runtime;
        }

        /// <summary>
        /// Gracefully shuts down executions and plugins and disposes the runtime logger.
        /// </summary>
        /// <returns>A task that completes when shutdown has finished.</returns>
        /// <remarks>
        /// Shutdown is idempotent: only the first invocation performs work. The execution engine
        /// is stopped before plugins so running work can complete against live plugins.
        /// </remarks>
        /// <exception cref="Exception">Propagates failures raised by engine or plugin shutdown.</exception>
        /// <example>
        /// <code>
        /// await runtime.ShutdownAsync();
        /// </code>
        /// </example>
        public async Task ShutdownAsync()
        {
            // Guard against concurrent or repeated shutdown calls.
            if (_shutdown)
            {
                return;
            }

            _shutdown = true;
            Logger.Log(AioLogLevel.Info, "Shutting down AIO MCP runtime.");

            // Stop active executions first because they may still reference plugin resources.
            await Executions.ShutdownAsync();
            await Plugins.ShutdownAsync();
            Logger.Log(AioLogLevel.Info, "AIO MCP runtime stopped.");
            Logger.Dispose();
        }

        /// <summary>
        /// Disposes the runtime by performing graceful shutdown.
        /// </summary>
        /// <returns>A value task that completes when shutdown has finished.</returns>
        /// <example>
        /// <code>
        /// await runtime.DisposeAsync();
        /// </code>
        /// </example>
        public async ValueTask DisposeAsync()
        {
            await ShutdownAsync();
        }
    }
}

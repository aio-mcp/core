using AIO.Core.Configuration;
using AIO.Core.Execution;
using AIO.Core.Logging;
using AIO.Core.Mcp;
using AIO.Core.Plugins;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Core.Session;
using AIO.Sdk;

namespace AIO.Core;

/// <summary>
/// Composition root for the AIO MCP runtime. Owns configuration, storage, plugin loading,
/// registries, project intelligence, execution and core MCP tools.
/// </summary>
public sealed class AioRuntime : IAsyncDisposable
{
    private AioRuntime()
    {
    }

    public required GlobalStorage Storage { get; init; }
    public required GlobalConfig GlobalConfig { get; init; }
    public required ProjectConfig ProjectConfig { get; init; }
    public required ProjectContext Project { get; init; }
    public required AioLogger Logger { get; init; }
    public required PermissionPolicy Permissions { get; init; }
    public required PlatformRegistries Registries { get; init; }
    public required PluginManager Plugins { get; init; }
    public required ProjectIntelligence ProjectIntelligence { get; init; }
    public required ExecutionEngine Executions { get; init; }
    public required SessionState Session { get; init; }
    public CoreTools Tools { get; internal set; } = null!;
    public required DateTimeOffset StartedAt { get; init; }
    private bool _shutdown;

    public static async Task<AioRuntime> CreateAsync(
        string workingDirectory,
        string? homeDirectory = null,
        Action<GlobalConfig>? configureGlobal = null,
        CancellationToken cancellationToken = default)
    {
        var storage = new GlobalStorage(homeDirectory);
        storage.Initialize();

        var globalConfig = GlobalConfigStore.LoadOrCreate(storage, out _);
        if (configureGlobal is not null)
        {
            configureGlobal(globalConfig);
            GlobalConfigStore.Save(storage, globalConfig);
        }

        var logger = AioLogger.Create(storage, globalConfig.Runtime.LogLevel);
        var projectConfig = ProjectConfig.LoadOrCreate(workingDirectory);
        var project = new ProjectContext(projectConfig);
        var permissions = new PermissionPolicy(globalConfig, projectConfig);
        var registries = new PlatformRegistries(permissions, CoreTools.ReservedToolNames);

        var plugins = new PluginManager(
            storage, globalConfig, projectConfig, permissions, registries, project, logger);

        await plugins.LoadAllAsync(cancellationToken);

        var projectIntelligence = new ProjectIntelligence(
            storage, project, projectConfig, registries, plugins, logger);
        var executions = new ExecutionEngine(
            storage, globalConfig.Runtime, registries, plugins, project, logger);
        var session = new SessionState(storage);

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
            StartedAt = DateTimeOffset.UtcNow
        };

        runtime.Tools = new CoreTools(runtime);

        logger.Log(AioLogLevel.Info,
            $"AIO MCP runtime started. SDK {AioSdkInfo.Version}; project '{project.Name}' at '{project.RootPath}'; " +
            $"{plugins.ActiveCount} active plugin(s), {registries.Capabilities.Count} capability(ies).");
        return runtime;
    }

    public async Task ShutdownAsync()
    {
        if (_shutdown)
        {
            return;
        }

        _shutdown = true;
        Logger.Log(AioLogLevel.Info, "Shutting down AIO MCP runtime.");
        await Executions.ShutdownAsync();
        await Plugins.ShutdownAsync();
        Logger.Log(AioLogLevel.Info, "AIO MCP runtime stopped.");
        Logger.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync();
    }
}

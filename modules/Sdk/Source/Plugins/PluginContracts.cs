using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Eventing;
using AIO.Sdk.Execution;

namespace AIO.Sdk;

/// <summary>The entry point implemented by every AIO MCP plugin.</summary>
public interface IAioPlugin
{
    void Configure(IPluginBuilder builder);
}

/// <summary>Optional lifecycle hooks for plugins that need to initialise or release resources.</summary>
public interface IAioPluginLifecycle
{
    Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken);

    Task ActivateAsync(CancellationToken cancellationToken);

    Task DeactivateAsync(CancellationToken cancellationToken);
}

/// <summary>Isolated per-plugin persistent storage rooted at ~/.aiomcp/plugins/{plugin-id}/.</summary>
public interface IPluginStorage
{
    string RootPath { get; }

    /// <summary>Resolve a path inside plugin storage. Paths escaping the storage root are rejected.</summary>
    string GetPath(string relativePath);

    bool Exists(string relativePath);
    Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken = default);
    Task WriteTextAsync(string relativePath, string content, CancellationToken cancellationToken = default);
    Task<byte[]?> ReadBytesAsync(string relativePath, CancellationToken cancellationToken = default);
    Task WriteBytesAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default);
    Task<T?> ReadJsonAsync<T>(string relativePath, CancellationToken cancellationToken = default);
    Task WriteJsonAsync<T>(string relativePath, T value, CancellationToken cancellationToken = default);
    IReadOnlyList<string> EnumerateFiles(string searchPattern = "*", bool recursive = true);
    bool Delete(string relativePath);
}

public interface IPluginLogger
{
    void Debug(string message);
    void Info(string message);
    void Warn(string message);
    void Error(string message, Exception? exception = null);
}

/// <summary>Controlled services available to a plugin.</summary>
public interface IPluginContext
{
    string PluginId { get; }
    IPluginStorage Storage { get; }
    IPluginLogger Logger { get; }
    IProjectContext Project { get; }

    /// <summary>Effective plugin configuration: global plugin settings deep-merged with project settings.</summary>
    JsonElement Configuration { get; }

    /// <summary>
    /// Gets the shared, process-wide event bus used by the host and all loaded plugins.
    /// </summary>
    /// <remarks>
    /// The bus is intended for notifications between plugins. Publishing an event delivers it to
    /// current subscribers; it does not enroll subscribers in an operation or guarantee that their
    /// work completes before the publisher continues.
    /// </remarks>
    /// <example>
    /// <code>
    /// using var subscription = context.Events.Subscribe&lt;ExampleEvent&gt;((evt, ct) =&gt; Task.CompletedTask);
    /// await context.Events.PublishAsync(new ExampleEvent { SourcePluginId = context.PluginId }, cancellationToken);
    /// </code>
    /// </example>
    IEventBus Events { get; }

    bool HasPermission(AioPermission permission);
}

/// <summary>Declarative builder used by plugins during configuration.</summary>
public interface IPluginBuilder
{
    IPluginBuilder AddCategory(Categories.TaskCategoryDescriptor descriptor);
    IPluginBuilder AddCategory<T>() where T : class, Categories.ITaskCategoryProvider, new();

    IPluginBuilder AddCapability(Capabilities.CapabilityDescriptor descriptor, Capabilities.CapabilityHandler handler);
    IPluginBuilder AddCapability<T>() where T : class, Capabilities.ICapability, new();

    IPluginBuilder AddFileType(Files.FileTypeDescriptor descriptor);
    IPluginBuilder AddFileType<T>() where T : class, Files.IFileTypeProvider, new();

    IPluginBuilder AddFileHandler(Files.FileHandlerDescriptor descriptor, Files.FileHandler handler);
    IPluginBuilder AddFileHandler<T>() where T : class, Files.IFileHandler, new();

    IPluginBuilder AddSkill(Skills.SkillDescriptor descriptor);
    IPluginBuilder AddSkill<T>() where T : class, Skills.ISkillProvider, new();

    IPluginBuilder AddEnricher(Enrichment.EnrichmentProviderDescriptor descriptor, Enrichment.EnrichmentHandler handler);
    IPluginBuilder AddEnricher<T>() where T : class, Enrichment.IEnricher, new();

    IPluginBuilder AddContextProvider(Context.ContextProviderDescriptor descriptor, Context.ContextProviderHandler handler);
    IPluginBuilder AddContextProvider<T>() where T : class, Context.IContextProvider, new();

    IPluginBuilder AddTool(Tools.ToolDescriptor descriptor, Tools.ToolHandler handler);
    IPluginBuilder AddTool<T>() where T : class, Tools.IToolProvider, new();

    IPluginBuilder AddResource(Tools.ResourceDescriptor descriptor, Tools.ResourceHandler handler);
    IPluginBuilder AddResource<T>() where T : class, Tools.IResourceProvider, new();
}

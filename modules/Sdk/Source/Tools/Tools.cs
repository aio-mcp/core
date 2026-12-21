using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Execution;

namespace AIO.Sdk.Tools;

public sealed record ToolDescriptor
{
    public required string Name { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public JsonNode? InputSchema { get; init; }
    public JsonNode? OutputSchema { get; init; }
    public IReadOnlyList<AioPermission> Permissions { get; init; } = [];
}

public sealed record ToolCallContext
{
    public required string? ExecutionId { get; init; }
    public required JsonElement Arguments { get; init; }
    public required IProjectContext Project { get; init; }
}

public delegate Task<JsonNode?> ToolHandler(
    ToolCallContext context,
    IPluginContext services,
    CancellationToken cancellationToken);

public interface IToolProvider
{
    ToolDescriptor Describe();

    Task<JsonNode?> CallAsync(
        ToolCallContext context,
        IPluginContext services,
        CancellationToken cancellationToken);
}

public sealed record ResourceDescriptor
{
    public required string Uri { get; init; }
    public required string Name { get; init; }
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string MimeType { get; init; } = "application/json";
    public IReadOnlyList<AioPermission> Permissions { get; init; } = [];
}

public sealed record ResourceContent
{
    public required string Uri { get; init; }
    public string MimeType { get; init; } = "application/json";
    public required string Text { get; init; }
}

public delegate Task<ResourceContent?> ResourceHandler(
    string uri,
    IPluginContext services,
    CancellationToken cancellationToken);

public interface IResourceProvider
{
    ResourceDescriptor Describe();

    Task<ResourceContent?> ReadAsync(
        string uri,
        IPluginContext services,
        CancellationToken cancellationToken);
}

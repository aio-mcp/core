using System.Text.Json.Nodes;

namespace AIO.Sdk.Context;

public sealed record ContextProviderDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> DependsOn { get; init; } = [];
    public IReadOnlyList<AioPermission> Permissions { get; init; } = [AioPermission.FileSystemRead];
    public string Version { get; init; } = "1.0.0";
}

public sealed record ProjectContextRequest
{
    public required string RootPath { get; init; }
    public required string ProjectName { get; init; }
    public required bool Incremental { get; init; }

    /// <summary>Cached contributions from all context providers for the previous snapshot.</summary>
    public IReadOnlyDictionary<string, JsonNode?> CachedContributions { get; init; } =
        new Dictionary<string, JsonNode?>();
}

public delegate Task<JsonNode?> ContextProviderHandler(
    ProjectContextRequest request,
    IPluginContext services,
    CancellationToken cancellationToken);

public interface IContextProvider
{
    ContextProviderDescriptor Describe();

    Task<JsonNode?> ProvideAsync(
        ProjectContextRequest request,
        IPluginContext services,
        CancellationToken cancellationToken);
}

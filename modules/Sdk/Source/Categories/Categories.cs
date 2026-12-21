namespace AIO.Sdk.Categories;

/// <summary>
/// A task category groups capabilities and skills around a kind of user objective.
/// Multiple plugins may contribute metadata to the same category identifier.
/// </summary>
public sealed record TaskCategoryDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Parent { get; init; }
    public IReadOnlyList<string> Related { get; init; } = [];
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<string> Skills { get; init; } = [];
    public IReadOnlyList<string> Examples { get; init; } = [];
}

public interface ITaskCategoryProvider
{
    TaskCategoryDescriptor Describe();
}

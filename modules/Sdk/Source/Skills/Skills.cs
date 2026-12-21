namespace AIO.Sdk.Skills;

public sealed record SkillReference
{
    public required string Title { get; init; }
    public string? Uri { get; init; }
    public string? Content { get; init; }
}

/// <summary>
/// Procedural knowledge describing how and when to use capabilities.
/// </summary>
public sealed record SkillDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string Instructions { get; init; } = "";
    public string Version { get; init; } = "1.0.0";
    public IReadOnlyList<string> Prerequisites { get; init; } = [];
    public IReadOnlyList<string> RequiredCapabilities { get; init; } = [];
    public IReadOnlyList<string> RecommendedCapabilities { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> FileTypes { get; init; } = [];
    public IReadOnlyList<string> Examples { get; init; } = [];
    public IReadOnlyList<string> WorkflowGuidance { get; init; } = [];
    public IReadOnlyList<SkillReference> References { get; init; } = [];
    public IReadOnlyList<string> Dependencies { get; init; } = [];
    public bool Trusted { get; init; }
}

public interface ISkillProvider
{
    SkillDescriptor Describe();
}

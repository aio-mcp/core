using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Execution;

namespace AIO.Sdk.Enrichment;

public sealed record EnrichmentProviderDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public string Version { get; init; } = "1.0.0";

    /// <summary>Subscribes to specific capability identifiers. Empty means match by category/result type.</summary>
    public IReadOnlyList<string> CapabilityIds { get; init; } = [];

    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>Result/output types this provider can enrich.</summary>
    public IReadOnlyList<string> ResultTypes { get; init; } = [];

    public IReadOnlyList<string> InputTypes { get; init; } = [];
    public IReadOnlyList<string> OutputTypes { get; init; } = [];
    public IReadOnlyList<string> Dependencies { get; init; } = [];
    public IReadOnlyList<AioPermission> Permissions { get; init; } = [];
    public int Priority { get; init; }
}

public sealed record EnrichmentFinding
{
    public required string Message { get; init; }
    public string? Severity { get; init; }
    public string? File { get; init; }
    public string? Location { get; init; }
    public string? Symbol { get; init; }
    public string? Category { get; init; }
    public string? Evidence { get; init; }
    public string? SuggestedResolution { get; init; }
    public string? RuleId { get; init; }
}

public sealed record EnrichmentContribution
{
    public JsonNode? Data { get; init; }
    public IReadOnlyList<EnrichmentFinding> Findings { get; init; } = [];
    public double? Confidence { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record EnrichmentContext
{
    public required string ExecutionId { get; init; }
    public required string TargetCapabilityId { get; init; }
    public required string TargetPluginId { get; init; }
    public required JsonElement Arguments { get; init; }
    public required JsonNode? Output { get; init; }
    public IReadOnlyList<string> TargetCategories { get; init; } = [];
    public IReadOnlyList<string> TargetOutputTypes { get; init; } = [];
    public required IProjectContext Project { get; init; }
}

public delegate Task<EnrichmentContribution?> EnrichmentHandler(
    EnrichmentContext context,
    IPluginContext services,
    CancellationToken cancellationToken);

public interface IEnricher
{
    EnrichmentProviderDescriptor Describe();

    Task<EnrichmentContribution?> EnrichAsync(
        EnrichmentContext context,
        IPluginContext services,
        CancellationToken cancellationToken);
}

using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Capabilities;

namespace AIO.Sdk.Execution;

/// <summary>
/// Project information exposed to plugins. Plugins resolve paths through this abstraction
/// so path handling and project scoping remain consistent across the platform.
/// </summary>
public interface IProjectContext
{
    string RootPath { get; }
    string Name { get; }
    string? ConfigPath { get; }

    /// <summary>Resolve a project-relative path and ensure it remains inside the project root.</summary>
    string ResolvePath(string path);

    bool IsPathWithinProject(string path);
}

/// <summary>
/// Shared, execution-scoped context. All child capabilities invoked through this context
/// participate in the same task and can exchange intermediate results through shared state.
/// </summary>
public interface IExecutionContext
{
    string ExecutionId { get; }
    string TaskId { get; }
    string? ParentExecutionId { get; }
    IProjectContext Project { get; }

    void ReportProgress(double percent, string? message = null);

    /// <summary>Store an intermediate result in the shared execution state.</summary>
    void SetValue(string key, JsonNode? value);

    bool TryGetValue(string key, out JsonNode? value);

    IReadOnlyDictionary<string, JsonNode?> SnapshotValues();

    /// <summary>
    /// Invoke another capability as a child execution. The child shares this execution's
    /// shared state but has its own execution record and trace.
    /// </summary>
    Task<CapabilityResult> InvokeAsync(
        string capabilityId,
        JsonElement? arguments = null,
        CancellationToken cancellationToken = default);
}

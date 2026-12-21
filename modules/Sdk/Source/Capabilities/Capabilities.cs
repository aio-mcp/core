using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk.Execution;

namespace AIO.Sdk.Capabilities;

/// <summary>
/// Declarative metadata for something the platform can accomplish.
/// </summary>
public sealed record CapabilityDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> Inputs { get; init; } = [];
    public IReadOnlyList<string> Outputs { get; init; } = [];
    public IReadOnlyList<string> Requires { get; init; } = [];
    public IReadOnlyList<string> OptionalRequires { get; init; } = [];
    public IReadOnlyList<string> Skills { get; init; } = [];
    public IReadOnlyList<string> ExecutionModes { get; init; } = ["in-process"];
    public IReadOnlyList<AioPermission> Permissions { get; init; } = [];
    public JsonObject? ResourceRequirements { get; init; }
    public string Version { get; init; } = "1.0.0";
    public JsonNode? InputSchema { get; init; }
    public JsonNode? OutputSchema { get; init; }
}

/// <summary>
/// Context passed to a capability handler. The same invocation also exposes the shared
/// execution context through <see cref="Execution"/>.
/// </summary>
public sealed class CapabilityInvocation
{
    public required string ExecutionId { get; init; }
    public required string CapabilityId { get; init; }
    public required JsonElement Arguments { get; init; }
    public required IPluginContext Services { get; init; }
    public required IExecutionContext Execution { get; init; }

    public T? GetArguments<T>(JsonSerializerOptions? options = null)
    {
        return Arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? default
            : Arguments.Deserialize<T>(options ?? AioJson.Options);
    }

    public bool TryGetArgument(string name, out JsonElement value)
    {
        if (Arguments.ValueKind == JsonValueKind.Object && Arguments.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    public string? GetStringArgument(string name)
    {
        return TryGetArgument(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}

/// <summary>
/// Structured result of executing a capability.
/// </summary>
public sealed record CapabilityResult
{
    public bool Success { get; init; }
    public JsonNode? Output { get; init; }
    public string? Error { get; init; }
    public string? ErrorCode { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public static CapabilityResult Ok(JsonNode? output = null, IReadOnlyList<string>? warnings = null)
    {
        return new CapabilityResult
        {
            Success = true,
            Output = output,
            Warnings = warnings ?? []
        };
    }

    public static CapabilityResult Ok(object? output, IReadOnlyList<string>? warnings = null)
    {
        return Ok(output is null ? null : JsonSerializer.SerializeToNode(output, AioJson.Options), warnings);
    }

    public static CapabilityResult Fail(string error, string? errorCode = null)
    {
        return new CapabilityResult
        {
            Success = false,
            Error = error,
            ErrorCode = errorCode ?? "capability_failed"
        };
    }
}

public delegate Task<CapabilityResult> CapabilityHandler(
    CapabilityInvocation invocation,
    CancellationToken cancellationToken);

/// <summary>
/// Strongly typed capability contributed by a plugin.
/// </summary>
public interface ICapability
{
    CapabilityDescriptor Describe();

    Task<CapabilityResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken);
}

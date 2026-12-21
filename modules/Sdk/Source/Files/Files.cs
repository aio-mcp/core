using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIO.Sdk.Files;

/// <summary>
/// Content signature used by file type detection. Supply either an ASCII pattern or a hex byte pattern.
/// </summary>
public sealed record FileSignature
{
    public int Offset { get; init; }
    public string? Ascii { get; init; }
    public string? Hex { get; init; }
    public string? Description { get; init; }
}

public sealed record FileTypeDescriptor
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Extensions { get; init; } = [];
    public IReadOnlyList<string> MimeTypes { get; init; } = [];
    public IReadOnlyList<FileSignature> Signatures { get; init; } = [];
    public IReadOnlyList<string> Operations { get; init; } = [];
    public IReadOnlyList<string> Categories { get; init; } = [];
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<string> InputTypes { get; init; } = [];
    public IReadOnlyList<string> OutputTypes { get; init; } = [];
}

public interface IFileTypeProvider
{
    FileTypeDescriptor Describe();
}

public sealed record FileHandlerDescriptor
{
    public required string Id { get; init; }
    public required string FileTypeId { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Operations { get; init; } = ["inspect"];
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<AioPermission> Permissions { get; init; } = [AioPermission.FileSystemRead];
    public string Version { get; init; } = "1.0.0";
}

public sealed record FileHandlerRequest
{
    /// <summary>Absolute path resolved by the platform inside the project root.</summary>
    public required string AbsolutePath { get; init; }

    /// <summary>Path relative to the project root, using forward slashes.</summary>
    public required string ProjectRelativePath { get; init; }

    public required string Operation { get; init; }
    public JsonElement Options { get; init; } = AioJson.EmptyObject();
}

public sealed record FileHandlerResult
{
    public bool Success { get; init; }
    public JsonNode? Output { get; init; }
    public string? Error { get; init; }
    public string? ErrorCode { get; init; }

    public static FileHandlerResult Ok(JsonNode? output = null) => new() { Success = true, Output = output };

    public static FileHandlerResult Ok(object? output) =>
        new() { Success = true, Output = output is null ? null : JsonSerializer.SerializeToNode(output, AioJson.Options) };

    public static FileHandlerResult Fail(string error, string? errorCode = null) =>
        new() { Success = false, Error = error, ErrorCode = errorCode ?? "file_handler_failed" };
}

public delegate Task<FileHandlerResult> FileHandler(
    FileHandlerRequest request,
    IPluginContext services,
    CancellationToken cancellationToken);

public interface IFileHandler
{
    FileHandlerDescriptor Describe();

    Task<FileHandlerResult> HandleAsync(
        FileHandlerRequest request,
        IPluginContext services,
        CancellationToken cancellationToken);
}

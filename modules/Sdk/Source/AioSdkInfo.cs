using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIO.Sdk;

/// <summary>
/// Version and compatibility information for the AIO MCP plugin SDK.
/// </summary>
public static class AioSdkInfo
{
    public const string Version = "1.0.0";

    public static Version Current { get; } = new(1, 0, 0);

    /// <summary>
    /// A plugin declares the minimum SDK version it requires. Compatibility follows semantic
    /// versioning: the major version must match and the host must be at least that version.
    /// </summary>
    public static bool IsCompatible(string? requiredVersion, out string? reason)
    {
        reason = null;

        if (string.IsNullOrWhiteSpace(requiredVersion))
        {
            reason = "Plugin did not declare an SDK version.";
            return false;
        }

        if (!System.Version.TryParse(requiredVersion, out var required))
        {
            reason = $"Plugin SDK version '{requiredVersion}' is not a valid version.";
            return false;
        }

        if (required.Major != Current.Major)
        {
            reason = $"Plugin requires SDK {requiredVersion}, but host SDK is {Version} (major version mismatch).";
            return false;
        }

        if (required > Current)
        {
            reason = $"Plugin requires SDK {requiredVersion}, but host SDK is {Version}.";
            return false;
        }

        return true;
    }
}

/// <summary>
/// Permissions that capabilities, file handlers, tools, resources and enrichers can require.
/// </summary>
[Flags]
public enum AioPermission
{
    None = 0,
    FileSystemRead = 1 << 0,
    FileSystemWrite = 1 << 1,
    GitRead = 1 << 2,
    GitWrite = 1 << 3,
    NetworkAccess = 1 << 4,
    ProcessExecution = 1 << 5,
    ProjectConfigurationWrite = 1 << 6,
    ModelExecution = 1 << 7,
    RemoteCompute = 1 << 8
}

/// <summary>
/// Shared JSON serialization defaults used by the platform and plugins.
/// </summary>
public static class AioJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static JsonSerializerOptions IndentedOptions { get; } = CreateOptions(indented: true);

    private static JsonSerializerOptions CreateOptions(bool indented = false)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = indented
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static JsonElement EmptyObject()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    public static JsonElement FromObject(object? value)
    {
        if (value is null)
        {
            return EmptyObject();
        }

        if (value is JsonElement element)
        {
            return element.Clone();
        }

        return JsonSerializer.SerializeToElement(value, Options);
    }
}

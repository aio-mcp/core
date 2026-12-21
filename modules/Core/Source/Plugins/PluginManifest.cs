using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIO.Core.Plugins;

public sealed class PluginDependency
{
    public required string Id { get; set; }
    public string Version { get; set; } = "*";
    public bool Optional { get; set; }
}

public sealed class ContributionsInfo
{
    public List<string> Capabilities { get; set; } = [];
    public List<string> Categories { get; set; } = [];
    public List<string> FileTypes { get; set; } = [];
    public List<string> FileHandlers { get; set; } = [];
    public List<string> Skills { get; set; } = [];
    public List<string> Enrichers { get; set; } = [];
    public List<string> ContextProviders { get; set; } = [];
    public List<string> Tools { get; set; } = [];
    public List<string> Resources { get; set; } = [];
}

/// <summary>Manifest read from aio.plugin.json next to an extension assembly.</summary>
public sealed class PluginManifest
{
    public required string Id { get; set; }
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1.0.0";
    public string Description { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string SdkVersion { get; set; } = "1.0.0";
    public string? EntryAssembly { get; set; }
    public string? EntryType { get; set; }
    public List<PluginDependency> Dependencies { get; set; } = [];
    public List<string> Permissions { get; set; } = [];
    public ContributionsInfo Contributions { get; set; } = new();
    public JsonObject? ConfigurationSchema { get; set; }
    public string? Homepage { get; set; }

    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}

public sealed record DiscoveredExtension(
    PluginManifest Manifest,
    string ManifestPath,
    string DirectoryPath,
    string AssemblyPath);

public sealed class ExtensionDiscoveryResult
{
    public List<DiscoveredExtension> Extensions { get; init; } = [];
    public List<AioDiagnostic> Issues { get; init; } = [];
}

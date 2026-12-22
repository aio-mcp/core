using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Represents a single plugin dependency declaration from a plugin manifest.
    /// </summary>
    /// <remarks>
    /// Dependencies are validated during discovery ordering and before a plugin is loaded. The
    /// <see cref="Version"/> field holds a simple constraint such as <c>*</c> or <c>&gt;=1.2.0</c>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var dependency = new PluginDependency { Id = "core.tools", Version = ">=1.0.0", Optional = false };
    /// </code>
    /// </example>
    public sealed class PluginDependency
    {
        /// <summary>
        /// Gets or sets the identifier of the required or optional dependency plugin.
        /// </summary>
        /// <remarks>Matching is performed case-insensitively by the plugin manager.</remarks>
        public required string Id { get; set; }

        /// <summary>
        /// Gets or sets the version constraint that the dependency's version must satisfy.
        /// </summary>
        /// <remarks>The default value <c>*</c> accepts any installed version.</remarks>
        public string Version { get; set; } = "*";

        /// <summary>
        /// Gets or sets a value indicating whether the dependency may be absent or fail without blocking loading.
        /// </summary>
        public bool Optional { get; set; }
    }

    /// <summary>
    /// Lists the contribution identifiers declared by a plugin manifest, primarily for documentation and diagnostics.
    /// </summary>
    /// <remarks>
    /// Actual contribution registration is performed by the plugin's <c>Configure</c> method at load time;
    /// this manifest metadata mirrors what the plugin intends to provide.
    /// </remarks>
    /// <example>
    /// <code>
    /// var contributions = new ContributionsInfo { Tools = ["echo"], Skills = ["greet"] };
    /// </code>
    /// </example>
    public sealed class ContributionsInfo
    {
        /// <summary>
        /// Gets or sets the declared capability identifiers.
        /// </summary>
        public List<string> Capabilities { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared category identifiers.
        /// </summary>
        public List<string> Categories { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared file type identifiers.
        /// </summary>
        public List<string> FileTypes { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared file handler identifiers.
        /// </summary>
        public List<string> FileHandlers { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared skill identifiers.
        /// </summary>
        public List<string> Skills { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared enricher identifiers.
        /// </summary>
        public List<string> Enrichers { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared context provider identifiers.
        /// </summary>
        public List<string> ContextProviders { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared tool identifiers.
        /// </summary>
        public List<string> Tools { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared resource identifiers.
        /// </summary>
        public List<string> Resources { get; set; } = [];
    }

    /// <summary>Manifest read from aio.plugin.json next to an extension assembly.</summary>
    /// <remarks>
    /// Deserialized from JSON using <see cref="AIO.Sdk.AioJson.Options"/>. Unknown top-level properties are
    /// preserved in <see cref="ExtensionData"/> so manifests round-trip without data loss.
    /// </remarks>
    /// <example>
    /// <code>
    /// {
    ///   "id": "demo.plugin",
    ///   "name": "Demo Plugin",
    ///   "version": "1.0.0",
    ///   "entryAssembly": "Demo.Plugin.dll",
    ///   "permissions": ["network"]
    /// }
    /// </code>
    /// </example>
    public sealed class PluginManifest
    {
        /// <summary>
        /// Gets or sets the unique plugin identifier.
        /// </summary>
        /// <remarks>The identifier is validated with <c>GlobalStorage.SanitizePluginId</c> and used as a directory name.</remarks>
        public required string Id { get; set; }

        /// <summary>
        /// Gets or sets the human-readable plugin name.
        /// </summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Gets or sets the semantic version of the plugin.
        /// </summary>
        public string Version { get; set; } = "1.0.0";

        /// <summary>
        /// Gets or sets a short description of what the plugin provides.
        /// </summary>
        public string Description { get; set; } = "";

        /// <summary>
        /// Gets or sets the plugin publisher or author.
        /// </summary>
        public string Publisher { get; set; } = "";

        /// <summary>
        /// Gets or sets the SDK version the plugin was compiled against.
        /// </summary>
        public string SdkVersion { get; set; } = "1.0.0";

        /// <summary>
        /// Gets or sets the optional relative path or file name of the entry assembly.
        /// </summary>
        /// <remarks>When omitted, the assembly is inferred from the manifest file name or the sole DLL in the directory.</remarks>
        public string? EntryAssembly { get; set; }

        /// <summary>
        /// Gets or sets the optional full type name of the <c>IAioPlugin</c> implementation.
        /// </summary>
        public string? EntryType { get; set; }

        /// <summary>
        /// Gets or sets the dependencies that must be ordered before this plugin is loaded.
        /// </summary>
        public List<PluginDependency> Dependencies { get; set; } = [];

        /// <summary>
        /// Gets or sets the permission names declared by the plugin.
        /// </summary>
        /// <remarks>Names are parsed case-insensitively against <c>AioPermission</c>; unknown names produce warnings.</remarks>
        public List<string> Permissions { get; set; } = [];

        /// <summary>
        /// Gets or sets the declared contributions metadata for documentation purposes.
        /// </summary>
        public ContributionsInfo Contributions { get; set; } = new();

        /// <summary>
        /// Gets or sets the optional JSON schema describing plugin configuration settings.
        /// </summary>
        public JsonObject? ConfigurationSchema { get; set; }

        /// <summary>
        /// Gets or sets the optional homepage URL for the plugin.
        /// </summary>
        public string? Homepage { get; set; }

        /// <summary>
        /// Gets or sets any unrecognized top-level JSON properties preserved during deserialization.
        /// </summary>
        [JsonExtensionData]
        public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

        /// <summary>
        /// Gets the name used for display, falling back to <see cref="Id"/> when <see cref="Name"/> is blank.
        /// </summary>
        public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
    }

    /// <summary>
    /// Describes a validated plugin discovered on disk together with its resolved manifest and assembly paths.
    /// </summary>
    /// <param name="Manifest">The parsed and normalized plugin manifest.</param>
    /// <param name="ManifestPath">The canonical path to the <c>*.plugin.json</c> manifest file.</param>
    /// <param name="DirectoryPath">The canonical directory containing the manifest and assembly.</param>
    /// <param name="AssemblyPath">The canonical path to the validated entry assembly.</param>
    /// <remarks>
    /// Instances are produced by <see cref="PluginManager.DiscoverExtensions"/> and are treated as immutable
    /// after discovery.
    /// </remarks>
    /// <example>
    /// <code>
    /// foreach (DiscoveredExtension extension in PluginManager.DiscoverExtensions(extensionsPath).Extensions)
    /// {
    ///     Console.WriteLine($"{extension.Manifest.Id} {extension.AssemblyPath}");
    /// }
    /// </code>
    /// </example>
    public sealed record DiscoveredExtension(
        PluginManifest Manifest,
        string ManifestPath,
        string DirectoryPath,
        string AssemblyPath);

    /// <summary>
    /// Contains the result of scanning an extensions directory for plugin manifests.
    /// </summary>
    /// <remarks>
    /// Valid and deduplicated extensions are placed in <see cref="Extensions"/>, while invalid manifests
    /// and shadowed duplicate versions are reported in <see cref="Issues"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = new ExtensionDiscoveryResult();
    /// result.Extensions.Add(extension);
    /// result.Issues.Add(new AioDiagnostic("warning", "duplicate_plugin", "Shadowed duplicate.", "demo"));
    /// </code>
    /// </example>
    public sealed class ExtensionDiscoveryResult
    {
        /// <summary>
        /// Gets the discovered extensions, one per unique plugin identifier, sorted by identifier.
        /// </summary>
        public List<DiscoveredExtension> Extensions { get; init; } = [];

        /// <summary>
        /// Gets the diagnostics emitted while scanning manifests and resolving duplicates.
        /// </summary>
        public List<AioDiagnostic> Issues { get; init; } = [];
    }
}

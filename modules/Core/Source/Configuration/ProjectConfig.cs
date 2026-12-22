using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk;

namespace AIO.Core.Configuration
{
    /// <summary>
    /// Project-level configuration loaded from the nearest aio.config file. The raw JSON object is
    /// retained so plugin-owned sections and unknown future fields are preserved.
    /// </summary>
    /// <remarks>
    /// Discovery walks upward from the working directory until an <c>aio.config</c> file is found.
    /// When none exists, an in-memory default is returned with <see cref="Exists"/> set to
    /// <see langword="false"/> and no file is written.
    /// </remarks>
    /// <example>
    /// <code>
    /// var projectConfig = ProjectConfig.LoadOrCreate(workingDirectory);
    /// if (projectConfig.IsPluginEnabled("acme.tools"))
    /// {
    ///     Console.WriteLine(projectConfig.ProjectName);
    /// }
    /// </code>
    /// </example>
    public sealed class ProjectConfig
    {
        /// <summary>
        /// The file name searched for when discovering project configuration.
        /// </summary>
        /// <value>The literal file name <c>aio.config</c>.</value>
        public const string FileName = "aio.config";

        /// <summary>
        /// Initializes a project configuration from a root directory, optional file path and raw JSON.
        /// </summary>
        /// <param name="rootDirectory">The project root directory; normalized to an absolute path.</param>
        /// <param name="configPath">The path of the discovered configuration file, or <see langword="null"/> for defaults.</param>
        /// <param name="root">The raw root JSON object backing this configuration.</param>
        /// <remarks>
        /// The constructor is private so instances are always produced by <see cref="LoadOrCreate"/>.
        /// </remarks>
        private ProjectConfig(string rootDirectory, string? configPath, JsonObject root)
        {
            // Normalize the root path so path-based defaults are stable.
            RootDirectory = Path.GetFullPath(rootDirectory);
            ConfigPath = configPath;
            Root = root;
        }

        /// <summary>
        /// Gets the normalized absolute project root directory.
        /// </summary>
        /// <value>The full path of the directory containing the project.</value>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the path of the discovered configuration file.
        /// </summary>
        /// <value>The absolute path of <c>aio.config</c>, or <see langword="null"/> when defaults are in use.</value>
        public string? ConfigPath { get; }

        /// <summary>
        /// Gets the raw root JSON object backing the configuration.
        /// </summary>
        /// <value>The mutable root JSON object; mutations affect subsequent reads.</value>
        public JsonObject Root { get; }

        /// <summary>
        /// Gets whether the configuration was loaded from a real file on disk.
        /// </summary>
        /// <value><see langword="true"/> when <see cref="ConfigPath"/> is present.</value>
        public bool Exists => ConfigPath is not null;

        /// <summary>
        /// Gets the configuration schema version declared in the project file.
        /// </summary>
        /// <value>The <c>version</c> value, defaulting to <c>1</c> when absent.</value>
        public int Version => Root["version"]?.GetValue<int>() ?? 1;

        /// <summary>
        /// Gets the human-readable project name.
        /// </summary>
        /// <value>
        /// The <c>project.name</c> value when non-blank, otherwise the directory name of
        /// <see cref="RootDirectory"/>.
        /// </value>
        public string ProjectName
        {
            get
            {
                // Fall back to the directory leaf name when no explicit name is configured.
                var name = Root["project"]?["name"]?.GetValue<string>();
                return string.IsNullOrWhiteSpace(name) ? Path.GetFileName(RootDirectory) : name;
            }
        }

        /// <summary>
        /// Gets the project description.
        /// </summary>
        /// <value>The <c>project.description</c> value, or an empty string when absent.</value>
        public string ProjectDescription => Root["project"]?["description"]?.GetValue<string>() ?? "";

        /// <summary>
        /// Gets the plugin identifiers explicitly enabled for the project.
        /// </summary>
        /// <value>The <c>plugins.enabled</c> string array, or an empty list when absent.</value>
        public IReadOnlyList<string> EnabledPlugins => ReadStringArray(Root["plugins"]?["enabled"]);

        /// <summary>
        /// Gets the plugin identifiers explicitly disabled for the project.
        /// </summary>
        /// <value>The <c>plugins.disabled</c> string array, or an empty list when absent.</value>
        public IReadOnlyList<string> DisabledPlugins => ReadStringArray(Root["plugins"]?["disabled"]);

        /// <summary>
        /// Gets the permission names allowed by the project policy.
        /// </summary>
        /// <value>The <c>permissions.allowed</c> string array, or an empty list when absent.</value>
        public IReadOnlyList<string> ProjectAllowedPermissions => ReadStringArray(Root["permissions"]?["allowed"]);

        /// <summary>
        /// Gets the permission names denied by the project policy.
        /// </summary>
        /// <value>The <c>permissions.denied</c> string array, or an empty list when absent.</value>
        public IReadOnlyList<string> ProjectDeniedPermissions => ReadStringArray(Root["permissions"]?["denied"]);

        /// <summary>
        /// Discovers the nearest project configuration from a starting directory or builds defaults.
        /// </summary>
        /// <param name="startDirectory">The directory from which upward discovery begins.</param>
        /// <returns>
        /// The discovered <see cref="ProjectConfig"/>, or an in-memory default rooted at the
        /// starting directory when no <c>aio.config</c> file is found.
        /// </returns>
        /// <remarks>
        /// Parent directories are searched up to the file system root. Discovery tolerates JSON
        /// comments and trailing commas. When no configuration file exists, a default JSON
        /// skeleton with version, project, plugins, settings, capabilities, skills and context
        /// sections is constructed in memory.
        /// </remarks>
        /// <exception cref="DirectoryNotFoundException">Thrown when <paramref name="startDirectory"/> does not exist.</exception>
        /// <exception cref="JsonException">
        /// Thrown when a discovered configuration is invalid JSON or does not contain a JSON object.
        /// </exception>
        /// <exception cref="IOException">Thrown when a discovered configuration file cannot be read.</exception>
        /// <example>
        /// <code>
        /// var config = ProjectConfig.LoadOrCreate("/repos/my-app/src");
        /// </code>
        /// </example>
        public static ProjectConfig LoadOrCreate(string startDirectory)
        {
            // Resolve and validate the starting directory before walking upward.
            var cwd = Path.GetFullPath(startDirectory);
            if (!Directory.Exists(cwd))
            {
                throw new DirectoryNotFoundException($"Working directory does not exist: {cwd}");
            }

            // Walk from the start directory toward the file system root looking for aio.config.
            var dir = new DirectoryInfo(cwd);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, FileName);
                if (File.Exists(candidate))
                {
                    // Parse permissively: comments and trailing commas are accepted for
                    // hand-edited project files, but the root must be an object.
                    var text = File.ReadAllText(candidate);
                    var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                    {
                        CommentHandling = JsonCommentHandling.Skip,
                        AllowTrailingCommas = true
                    }) as JsonObject ?? throw new JsonException($"'{candidate}' must contain a JSON object.");
                    return new ProjectConfig(dir.FullName, candidate, root);
                }

                dir = dir.Parent;
            }

            // No config file found: synthesize a default document tied to the start directory.
            var defaultRoot = new JsonObject
            {
                ["version"] = 1,
                ["project"] = new JsonObject
                {
                    // Use the trimmed leaf name of the working directory as the project name.
                    ["name"] = Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                    ["description"] = ""
                },
                ["plugins"] = new JsonObject
                {
                    ["enabled"] = new JsonArray(),
                    ["disabled"] = new JsonArray()
                },
                ["settings"] = new JsonObject(),
                ["capabilities"] = new JsonObject(),
                ["skills"] = new JsonObject(),
                ["context"] = new JsonObject()
            };

            return new ProjectConfig(cwd, null, defaultRoot);
        }

        /// <summary>Project policy controls plugin filtering. An empty enabled list means all installed plugins are eligible.</summary>
        /// <param name="pluginId">The plugin identifier to test.</param>
        /// <returns><see langword="true"/> when the plugin is eligible for the project.</returns>
        /// <remarks>
        /// Disabled plugins always return <see langword="false"/>. Otherwise, an empty enabled
        /// list allows all plugins and a non-empty list acts as an allowlist. Matching is
        /// case-insensitive.
        /// </remarks>
        /// <example>
        /// <code>
        /// if (!projectConfig.IsPluginEnabled("acme.tools")) { /* excluded */ }
        /// </code>
        /// </example>
        public bool IsPluginEnabled(string pluginId)
        {
            // Explicit denylist entries always win.
            if (DisabledPlugins.Contains(pluginId, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // Empty allowlist means no filtering; otherwise the plugin must be listed.
            var enabled = EnabledPlugins;
            return enabled.Count == 0 || enabled.Contains(pluginId, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets the raw JSON section owned by a specific plugin.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to look up under <c>plugins</c>.</param>
        /// <returns>The plugin section object, or <see langword="null"/> when absent or not an object.</returns>
        /// <remarks>
        /// Returning the live node allows plugin-owned configuration to round-trip unchanged.
        /// </remarks>
        /// <example>
        /// <code>
        /// var section = projectConfig.GetPluginSection("acme.tools");
        /// </code>
        /// </example>
        public JsonObject? GetPluginSection(string pluginId)
        {
            // The plugins container must itself be an object before lookup is meaningful.
            if (Root["plugins"] is not JsonObject plugins)
            {
                return null;
            }

            return plugins[pluginId] as JsonObject;
        }

        /// <summary>
        /// Gets the settings object nested under a plugin's project section.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to look up.</param>
        /// <returns>
        /// The plugin's <c>settings</c> object, or <see langword="null"/> when the plugin
        /// section or its settings are absent.
        /// </returns>
        /// <remarks>
        /// This is a convenience wrapper over <see cref="GetPluginSection"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var settings = projectConfig.GetPluginSettings("acme.tools");
        /// </code>
        /// </example>
        public JsonObject? GetPluginSettings(string pluginId)
        {
            // Navigate section -> settings, tolerating missing or non-object nodes.
            return GetPluginSection(pluginId)?["settings"] as JsonObject;
        }

        /// <summary>
        /// Gets a deep clone of a top-level configuration section.
        /// </summary>
        /// <param name="name">The top-level property name to retrieve.</param>
        /// <returns>
        /// A detached clone of the node, or <see langword="null"/> when the section is absent.
        /// </returns>
        /// <remarks>
        /// Cloning prevents callers from mutating the live configuration tree accidentally.
        /// </remarks>
        /// <example>
        /// <code>
        /// var context = projectConfig.GetSection("context");
        /// </code>
        /// </example>
        public JsonNode? GetSection(string name) => Root[name]?.DeepClone();

        /// <summary>
        /// Serializes the configuration back to JSON text.
        /// </summary>
        /// <param name="indented"><see langword="true"/> to produce indented JSON; <see langword="false"/> for compact output.</param>
        /// <returns>The JSON representation of <see cref="Root"/>.</returns>
        /// <remarks>
        /// Serialization uses the SDK JSON options so formatting matches configuration files
        /// written elsewhere in the runtime.
        /// </remarks>
        /// <example>
        /// <code>
        /// var json = projectConfig.ToJson(indented: false);
        /// </code>
        /// </example>
        public string ToJson(bool indented = true)
        {
            // Select indented or compact SDK serializer options.
            return Root.ToJsonString(indented ? AioJson.IndentedOptions : AioJson.Options);
        }

        /// <summary>
        /// Reads a JSON array of strings, ignoring non-array nodes and blank entries.
        /// </summary>
        /// <param name="node">The JSON node expected to be an array of strings.</param>
        /// <returns>A list of non-blank string values, or an empty list when the node is not an array.</returns>
        /// <remarks>
        /// Non-string elements cause the element accessor to throw, matching the strict
        /// interpretation of project configuration arrays.
        /// </remarks>
        /// <exception cref="InvalidOperationException">Thrown when an array element is not a string.</exception>
        /// <example>
        /// <code>
        /// var names = ProjectConfig.ReadStringArray(projectConfig.Root["plugins"]?["enabled"]);
        /// </code>
        /// </example>
        public static IReadOnlyList<string> ReadStringArray(JsonNode? node)
        {
            // Non-array values are treated as an empty configuration list.
            if (node is not JsonArray array)
            {
                return [];
            }

            // Project array items to strings, discarding nulls and whitespace-only entries.
            return array
                .Select(item => item?.GetValue<string>())
                .Where(item => !string.IsNullOrWhiteSpace(item))
                .Select(item => item!)
                .ToList();
        }
    }
}

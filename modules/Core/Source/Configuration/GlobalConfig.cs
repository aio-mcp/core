using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AIO.Sdk;

namespace AIO.Core.Configuration
{
    /// <summary>
    /// Represents the user-wide AIO configuration stored in <c>config.json</c>.
    /// </summary>
    /// <remarks>
    /// Unknown JSON properties are captured by <see cref="ExtensionData"/> so that
    /// configuration written by newer runtimes is preserved across load and save cycles.
    /// </remarks>
    /// <example>
    /// <code>
    /// var config = GlobalConfigStore.LoadOrCreate(storage, out var created);
    /// config.Runtime.LogLevel = "debug";
    /// GlobalConfigStore.Save(storage, config);
    /// </code>
    /// </example>
    public sealed class GlobalConfig
    {
        /// <summary>
        /// Gets or sets the configuration schema version.
        /// </summary>
        /// <value>The schema version, defaulting to <c>1</c>.</value>
        public int Version { get; set; } = 1;

        /// <summary>
        /// Gets or sets runtime tuning options such as timeouts and log level.
        /// </summary>
        /// <value>The runtime configuration section.</value>
        public RuntimeConfig Runtime { get; set; } = new();

        /// <summary>
        /// Gets or sets global permission grants, denials and plugin trust settings.
        /// </summary>
        /// <value>The permissions configuration section.</value>
        public PermissionsConfig Permissions { get; set; } = new();

        /// <summary>
        /// Gets or sets per-plugin global configuration keyed by plugin identifier.
        /// </summary>
        /// <value>A case-insensitive map of plugin identifiers to their global settings.</value>
        public Dictionary<string, PluginGlobalConfig> Plugins { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets arbitrary user preferences stored as raw JSON elements.
        /// </summary>
        /// <value>A case-insensitive map of preference keys to JSON values.</value>
        public Dictionary<string, JsonElement> Preferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets skill-related user configuration stored as raw JSON elements.
        /// </summary>
        /// <value>A case-insensitive map of skill names to JSON values.</value>
        public Dictionary<string, JsonElement> Skills { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets unrecognized JSON properties preserved during round-tripping.
        /// </summary>
        /// <value>A dictionary of unknown extension fields, or <see langword="null"/> when absent.</value>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }

        /// <summary>
        /// Looks up the global configuration for a specific plugin.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to look up.</param>
        /// <returns>
        /// The matching <see cref="PluginGlobalConfig"/>, or <see langword="null"/> when the
        /// plugin has no global configuration entry.
        /// </returns>
        /// <remarks>
        /// The lookup uses the comparer configured on <see cref="Plugins"/>, which is
        /// case-insensitive by default.
        /// </remarks>
        /// <example>
        /// <code>
        /// var pluginConfig = config.GetPlugin("acme.tools");
        /// if (pluginConfig?.Enabled == false) { /* disabled */ }
        /// </code>
        /// </example>
        public PluginGlobalConfig? GetPlugin(string pluginId)
        {
            // Case-insensitive lookup against the plugin configuration map.
            return Plugins.TryGetValue(pluginId, out var value) ? value : null;
        }

        /// <summary>
        /// Attempts to retrieve the serialized settings object for a plugin.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to look up.</param>
        /// <param name="settings">
        /// When this method returns <see langword="true"/>, receives the plugin settings as a
        /// JSON element; otherwise receives <c>default</c>.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the plugin exists and defines settings;
        /// otherwise <see langword="false"/>.
        /// </returns>
        /// <remarks>
        /// Settings are re-serialized using the SDK JSON options so callers receive a detached
        /// snapshot rather than the live mutable <see cref="JsonObject"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// if (config.TryGetPluginSettings("acme.tools", out var settings))
        /// {
        ///     Console.WriteLine(settings.GetRawText());
        /// }
        /// </code>
        /// </example>
        public bool TryGetPluginSettings(string pluginId, out JsonElement settings)
        {
            // Only serialize when both the plugin entry and its settings object are present.
            if (Plugins.TryGetValue(pluginId, out var plugin) && plugin.Settings is not null)
            {
                settings = JsonSerializer.SerializeToElement(plugin.Settings, AioJson.Options);
                return true;
            }

            settings = default;
            return false;
        }
    }

    /// <summary>
    /// Holds runtime-wide tuning options such as logging, timeouts and result limits.
    /// </summary>
    /// <remarks>
    /// All timeout values are expressed in milliseconds and protect the MCP server from
    /// unbounded waits on plugin or provider operations.
    /// </remarks>
    /// <example>
    /// <code>
    /// var runtime = new RuntimeConfig { LogLevel = "debug", DefaultTimeoutMs = 60_000 };
    /// </code>
    /// </example>
    public sealed class RuntimeConfig
    {
        /// <summary>
        /// Gets or sets the minimum log level name.
        /// </summary>
        /// <value>A level name such as <c>debug</c>, <c>info</c>, <c>warn</c> or <c>error</c>.</value>
        public string LogLevel { get; set; } = "info";

        /// <summary>
        /// Gets or sets the default execution timeout in milliseconds.
        /// </summary>
        /// <value>The default timeout, <c>300000</c> ms (five minutes).</value>
        public int DefaultTimeoutMs { get; set; } = 300_000;

        /// <summary>
        /// Gets or sets the default wait timeout for asynchronous tool operations in milliseconds.
        /// </summary>
        /// <value>The default wait timeout, <c>60000</c> ms.</value>
        public int DefaultWaitMs { get; set; } = 60_000;

        /// <summary>
        /// Gets or sets the maximum inline result size in bytes before results are offloaded.
        /// </summary>
        /// <value>The inline result threshold, <c>32768</c> bytes.</value>
        public int MaxInlineResultBytes { get; set; } = 32_768;

        /// <summary>
        /// Gets or sets the timeout for capability result enrichment in milliseconds.
        /// </summary>
        /// <value>The enrichment timeout, <c>20000</c> ms.</value>
        public int EnrichmentTimeoutMs { get; set; } = 20_000;

        /// <summary>
        /// Gets or sets the timeout for context provider calls in milliseconds.
        /// </summary>
        /// <value>The context provider timeout, <c>15000</c> ms.</value>
        public int ContextProviderTimeoutMs { get; set; } = 15_000;

        /// <summary>
        /// Gets or sets whether plugins are loaded automatically at startup.
        /// </summary>
        /// <value><see langword="true"/> to auto-load plugins; <see langword="false"/> otherwise.</value>
        public bool AutoLoadPlugins { get; set; } = true;
    }

    /// <summary>
    /// Describes the global permission policy: granted and denied permission names,
    /// trusted plugins and per-plugin grants.
    /// </summary>
    /// <remarks>
    /// Permission names are stored as strings so configuration remains forward-compatible
    /// with permission values that older runtimes may not recognize.
    /// </remarks>
    /// <example>
    /// <code>
    /// var permissions = new PermissionsConfig();
    /// permissions.TrustedPlugins.Add("acme.tools");
    /// </code>
    /// </example>
    public sealed class PermissionsConfig
    {
        /// <summary>
        /// Gets or sets the globally granted permission names.
        /// </summary>
        /// <value>Defaults to <c>FileSystemRead</c> and <c>GitRead</c>.</value>
        public List<string> Granted { get; set; } = ["FileSystemRead", "GitRead"];

        /// <summary>
        /// Gets or sets the globally denied permission names.
        /// </summary>
        /// <value>An initially empty list of denied permission names.</value>
        public List<string> Denied { get; set; } = [];

        /// <summary>
        /// Gets or sets the identifiers of plugins trusted by the user.
        /// </summary>
        /// <value>An initially empty list of trusted plugin identifiers.</value>
        public List<string> TrustedPlugins { get; set; } = [];

        /// <summary>
        /// Gets or sets additional permission grants keyed by plugin identifier.
        /// </summary>
        /// <value>A case-insensitive map of plugin identifiers to granted permission names.</value>
        public Dictionary<string, List<string>> PluginGrants { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Represents the global entry for a single plugin.
    /// </summary>
    /// <remarks>
    /// Unknown properties are preserved via <see cref="ExtensionData"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var entry = new PluginGlobalConfig { Enabled = true, Settings = new JsonObject() };
    /// </code>
    /// </example>
    public sealed class PluginGlobalConfig
    {
        /// <summary>
        /// Gets or sets an explicit enabled override for the plugin.
        /// </summary>
        /// <value><see langword="true"/> or <see langword="false"/> to override, or <see langword="null"/> to inherit.</value>
        public bool? Enabled { get; set; }

        /// <summary>
        /// Gets or sets the plugin-owned settings object.
        /// </summary>
        /// <value>The plugin settings, or <see langword="null"/> when none are configured.</value>
        public JsonObject? Settings { get; set; }

        /// <summary>
        /// Gets or sets unrecognized JSON properties preserved during round-tripping.
        /// </summary>
        /// <value>A dictionary of unknown extension fields, or <see langword="null"/> when absent.</value>
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    /// <summary>
    /// Provides load, save and atomic write operations for <see cref="GlobalConfig"/>.
    /// </summary>
    /// <remarks>
    /// Writes go to a unique temporary file and are moved into place so a crash mid-write
    /// cannot leave a truncated configuration file.
    /// </remarks>
    /// <example>
    /// <code>
    /// var config = GlobalConfigStore.LoadOrCreate(storage, out var created);
    /// GlobalConfigStore.Save(storage, config);
    /// </code>
    /// </example>
    public static class GlobalConfigStore
    {
        /// <summary>
        /// Loads the global configuration from disk or creates and persists defaults.
        /// </summary>
        /// <param name="storage">The global storage layout providing the configuration path.</param>
        /// <param name="created">
        /// Receives <see langword="true"/> when defaults were created, or <see langword="false"/>
        /// when an existing configuration was loaded.
        /// </param>
        /// <returns>The loaded or newly created global configuration.</returns>
        /// <remarks>
        /// When the existing file is malformed JSON, a timestamped backup is copied next to it
        /// for diagnostics and a fresh default configuration is written. Missing dictionaries
        /// are recreated with case-insensitive comparers.
        /// </remarks>
        /// <exception cref="IOException">Thrown when the configuration cannot be written.</exception>
        /// <example>
        /// <code>
        /// var config = GlobalConfigStore.LoadOrCreate(storage, out var created);
        /// Console.WriteLine(created ? "Created defaults" : "Loaded existing");
        /// </code>
        /// </example>
        public static GlobalConfig LoadOrCreate(GlobalStorage storage, out bool created)
        {
            if (File.Exists(storage.ConfigPath))
            {
                created = false;
                try
                {
                    // Read and deserialize the existing file using the shared SDK options.
                    var json = File.ReadAllText(storage.ConfigPath);
                    var config = JsonSerializer.Deserialize<GlobalConfig>(json, AioJson.Options) ?? new GlobalConfig();

                    // Rehydrate dictionaries with a case-insensitive comparer because the
                    // serializer otherwise constructs them with the default ordinal comparer.
                    config.Plugins = new Dictionary<string, PluginGlobalConfig>(config.Plugins ?? [], StringComparer.OrdinalIgnoreCase);
                    config.Permissions.PluginGrants = new Dictionary<string, List<string>>(
                        config.Permissions.PluginGrants ?? [], StringComparer.OrdinalIgnoreCase);
                    return config;
                }
                catch (JsonException)
                {
                    // Preserve the broken file for diagnostics and start from defaults.
                    var backup = storage.ConfigPath + $".invalid-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
                    try
                    {
                        File.Copy(storage.ConfigPath, backup, overwrite: true);
                    }
                    catch
                    {
                        // Ignore backup failures; defaults will still be written.
                    }
                }
            }

            // Missing or unreadable configuration: persist a fresh default instance.
            created = true;
            var defaults = new GlobalConfig();
            Save(storage, defaults);
            return defaults;
        }

        /// <summary>
        /// Persists the global configuration to disk using an atomic write.
        /// </summary>
        /// <param name="storage">The global storage layout providing the configuration path.</param>
        /// <param name="config">The configuration to serialize.</param>
        /// <remarks>
        /// The storage root is ensured before writing, and the payload is written as indented
        /// JSON via <see cref="WriteAtomic"/>.
        /// </remarks>
        /// <exception cref="IOException">Thrown when the directory cannot be created or the file cannot be written.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when write access to the configuration path is denied.</exception>
        /// <example>
        /// <code>
        /// GlobalConfigStore.Save(storage, config);
        /// </code>
        /// </example>
        public static void Save(GlobalStorage storage, GlobalConfig config)
        {
            // Ensure the storage directory exists before creating the temporary file.
            Directory.CreateDirectory(storage.RootPath);
            var json = JsonSerializer.Serialize(config, AioJson.IndentedOptions);
            WriteAtomic(storage.ConfigPath, json);
        }

        /// <summary>
        /// Grants permissions to a plugin and optionally marks the plugin as trusted, then saves.
        /// </summary>
        /// <param name="storage">The global storage layout used to persist changes.</param>
        /// <param name="config">The configuration instance to mutate in place.</param>
        /// <param name="pluginId">The plugin identifier receiving the grants.</param>
        /// <param name="permissions">The permission names to add; duplicates are ignored case-insensitively.</param>
        /// <param name="trust"><see langword="true"/> to also add the plugin to the trusted set.</param>
        /// <remarks>
        /// Existing grants for the plugin are preserved and only new names are appended. The
        /// updated configuration is saved immediately through <see cref="Save"/>.
        /// </remarks>
        /// <exception cref="IOException">Thrown when the updated configuration cannot be written.</exception>
        /// <example>
        /// <code>
        /// GlobalConfigStore.GrantPlugin(storage, config, "acme.tools", new[] { "FileSystemRead" }, trust: true);
        /// </code>
        /// </example>
        public static void GrantPlugin(
            GlobalStorage storage,
            GlobalConfig config,
            string pluginId,
            IEnumerable<string> permissions,
            bool trust)
        {
            // Create the per-plugin grant list on first use.
            if (!config.Permissions.PluginGrants.TryGetValue(pluginId, out var grants))
            {
                grants = [];
                config.Permissions.PluginGrants[pluginId] = grants;
            }

            // Append only permissions not already granted, ignoring case.
            foreach (var permission in permissions)
            {
                if (!grants.Contains(permission, StringComparer.OrdinalIgnoreCase))
                {
                    grants.Add(permission);
                }
            }

            // Trusting is idempotent and also case-insensitive.
            if (trust && !config.Permissions.TrustedPlugins.Contains(pluginId, StringComparer.OrdinalIgnoreCase))
            {
                config.Permissions.TrustedPlugins.Add(pluginId);
            }

            Save(storage, config);
        }

        /// <summary>
        /// Writes text to a file atomically by writing a temporary file and moving it into place.
        /// </summary>
        /// <param name="path">The destination file path.</param>
        /// <param name="content">The full text content to write.</param>
        /// <remarks>
        /// The temporary file is created in the same directory as the destination so the final
        /// move is normally a fast rename on the same volume. The destination is overwritten
        /// when it already exists.
        /// </remarks>
        /// <exception cref="IOException">Thrown when the temporary file cannot be written or moved.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when write access is denied.</exception>
        /// <example>
        /// <code>
        /// GlobalConfigStore.WriteAtomic(Path.Combine(root, "state.json"), "{ }");
        /// </code>
        /// </example>
        public static void WriteAtomic(string path, string content)
        {
            // Create the parent directory when the path includes one.
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Write to a unique sibling temp file first to avoid exposing partial content.
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, content);

            // Atomically replace the destination with the fully written temp file.
            File.Move(temp, path, overwrite: true);
        }
    }
}

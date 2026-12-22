using System.Security.Cryptography;
using System.Text;

namespace AIO.Core.Configuration
{
    /// <summary>
    /// Central storage layout rooted at $HOME/.aiomcp/ (or an override supplied by the host/tests).
    /// </summary>
    /// <remarks>
    /// Path properties are computed from <see cref="RootPath"/> and do not touch the file
    /// system. Call <see cref="Initialize"/> once to create the full directory hierarchy.
    /// </remarks>
    /// <example>
    /// <code>
    /// var storage = new GlobalStorage();
    /// storage.Initialize();
    /// Console.WriteLine(storage.ConfigPath);
    /// </code>
    /// </example>
    public sealed class GlobalStorage
    {
        /// <summary>
        /// The default storage directory name created under the user profile.
        /// </summary>
        /// <value>The literal directory name <c>.aiomcp</c>.</value>
        public const string DefaultDirectoryName = ".aiomcp";

        /// <summary>
        /// Initializes a storage layout rooted at an explicit path, environment override or home directory.
        /// </summary>
        /// <param name="rootPath">
        /// Optional root directory. When omitted or blank, the <c>AIO_MCP_HOME</c> environment
        /// variable is used if set, otherwise <c>$HOME/.aiomcp</c>.
        /// </param>
        /// <remarks>
        /// The resolved path is normalized with <see cref="Path.GetFullPath(string)"/> so all
        /// derived paths are absolute and free of relative segments.
        /// </remarks>
        /// <example>
        /// <code>
        /// var storage = new GlobalStorage("/tmp/aio-home");
        /// </code>
        /// </example>
        public GlobalStorage(string? rootPath = null)
        {
            // Resolve the storage root in priority order: explicit argument, environment
            // override, then the conventional directory under the user profile.
            if (string.IsNullOrWhiteSpace(rootPath))
            {
                var envRoot = Environment.GetEnvironmentVariable("AIO_MCP_HOME");
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                rootPath = !string.IsNullOrWhiteSpace(envRoot)
                    ? envRoot
                    : Path.Combine(home, DefaultDirectoryName);
            }

            // Normalize to an absolute path to keep derived paths deterministic.
            RootPath = Path.GetFullPath(rootPath);
        }

        /// <summary>
        /// Gets the normalized absolute root directory of the storage layout.
        /// </summary>
        /// <value>The absolute root path.</value>
        public string RootPath { get; }

        /// <summary>
        /// Gets the directory containing installed extensions.
        /// </summary>
        /// <value>The path <c>RootPath/extensions</c>.</value>
        public string ExtensionsPath => Path.Combine(RootPath, "extensions");

        /// <summary>
        /// Gets the directory containing installed plugins.
        /// </summary>
        /// <value>The path <c>RootPath/plugins</c>.</value>
        public string PluginsPath => Path.Combine(RootPath, "plugins");

        /// <summary>
        /// Gets the directory containing installed skills.
        /// </summary>
        /// <value>The path <c>RootPath/skills</c>.</value>
        public string SkillsPath => Path.Combine(RootPath, "skills");

        /// <summary>
        /// Gets the directory used for cached artefacts.
        /// </summary>
        /// <value>The path <c>RootPath/cache</c>.</value>
        public string CachePath => Path.Combine(RootPath, "cache");

        /// <summary>
        /// Gets the directory used for persistent plugin and runtime data.
        /// </summary>
        /// <value>The path <c>RootPath/data</c>.</value>
        public string DataPath => Path.Combine(RootPath, "data");

        /// <summary>
        /// Gets the directory used for log files.
        /// </summary>
        /// <value>The path <c>RootPath/logs</c>.</value>
        public string LogsPath => Path.Combine(RootPath, "logs");

        /// <summary>
        /// Gets the directory used for persisted runtime state.
        /// </summary>
        /// <value>The path <c>RootPath/state</c>.</value>
        public string StatePath => Path.Combine(RootPath, "state");

        /// <summary>
        /// Gets the directory backing the platform registries.
        /// </summary>
        /// <value>The path <c>RootPath/registry</c>.</value>
        public string RegistryPath => Path.Combine(RootPath, "registry");

        /// <summary>
        /// Gets the path of the global configuration file.
        /// </summary>
        /// <value>The path <c>RootPath/config.json</c>.</value>
        public string ConfigPath => Path.Combine(RootPath, "config.json");

        /// <summary>
        /// Gets the path of the primary runtime log file.
        /// </summary>
        /// <value>The path <c>LogsPath/aio.log</c>.</value>
        public string LogFilePath => Path.Combine(LogsPath, "aio.log");

        /// <summary>
        /// Gets the directory storing execution state records.
        /// </summary>
        /// <value>The path <c>StatePath/executions</c>.</value>
        public string ExecutionsStatePath => Path.Combine(StatePath, "executions");

        /// <summary>
        /// Gets the directory storing task state records.
        /// </summary>
        /// <value>The path <c>StatePath/tasks</c>.</value>
        public string TasksStatePath => Path.Combine(StatePath, "tasks");

        /// <summary>
        /// Gets the directory storing cached execution results.
        /// </summary>
        /// <value>The path <c>CachePath/results</c>.</value>
        public string ResultsCachePath => Path.Combine(CachePath, "results");

        /// <summary>
        /// Gets the directory storing per-project caches.
        /// </summary>
        /// <value>The path <c>CachePath/projects</c>.</value>
        public string ProjectCachePath => Path.Combine(CachePath, "projects");

        /// <summary>
        /// Creates the root directory and all standard storage subdirectories.
        /// </summary>
        /// <remarks>
        /// Creation is idempotent: existing directories are left untouched.
        /// </remarks>
        /// <exception cref="IOException">Thrown when a directory cannot be created.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when directory creation is denied.</exception>
        /// <example>
        /// <code>
        /// storage.Initialize();
        /// </code>
        /// </example>
        public void Initialize()
        {
            // Ensure every well-known subdirectory exists so later components can write freely.
            Directory.CreateDirectory(RootPath);
            Directory.CreateDirectory(ExtensionsPath);
            Directory.CreateDirectory(PluginsPath);
            Directory.CreateDirectory(SkillsPath);
            Directory.CreateDirectory(CachePath);
            Directory.CreateDirectory(DataPath);
            Directory.CreateDirectory(LogsPath);
            Directory.CreateDirectory(StatePath);
            Directory.CreateDirectory(RegistryPath);
            Directory.CreateDirectory(ExecutionsStatePath);
            Directory.CreateDirectory(TasksStatePath);
            Directory.CreateDirectory(ResultsCachePath);
            Directory.CreateDirectory(ProjectCachePath);
        }

        /// <summary>
        /// Gets and ensures the storage directory for a specific plugin.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to resolve.</param>
        /// <returns>The absolute path of the plugin's storage directory.</returns>
        /// <remarks>
        /// The identifier is validated and sanitized before being combined with
        /// <see cref="PluginsPath"/> to prevent path traversal, and the directory is created.
        /// </remarks>
        /// <exception cref="ArgumentException">Thrown when the plugin identifier is missing or contains invalid characters.</exception>
        /// <exception cref="IOException">Thrown when the directory cannot be created.</exception>
        /// <example>
        /// <code>
        /// var pluginDir = storage.GetPluginStoragePath("acme.tools");
        /// </code>
        /// </example>
        public string GetPluginStoragePath(string pluginId)
        {
            // Reject unsafe identifiers before touching the file system.
            var safe = SanitizePluginId(pluginId);
            var path = Path.Combine(PluginsPath, safe);
            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>
        /// Gets and ensures the cache directory for a project root path.
        /// </summary>
        /// <param name="projectRoot">The project root directory to derive a cache key for.</param>
        /// <returns>The absolute path of the project-specific cache directory.</returns>
        /// <remarks>
        /// The directory name is the first 16 lowercase hexadecimal characters of the SHA-256
        /// hash of the normalized absolute project path, avoiding collisions and invalid
        /// characters while keeping paths short.
        /// </remarks>
        /// <exception cref="ArgumentException">Thrown when the path is invalid.</exception>
        /// <exception cref="IOException">Thrown when the directory cannot be created.</exception>
        /// <example>
        /// <code>
        /// var cacheDir = storage.GetProjectCachePath("/path/to/project");
        /// </code>
        /// </example>
        public string GetProjectCachePath(string projectRoot)
        {
            // Hash the normalized path so different locations map to distinct, portable names.
            var normalized = Path.GetFullPath(projectRoot);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16].ToLowerInvariant();
            var path = Path.Combine(ProjectCachePath, hash);
            Directory.CreateDirectory(path);
            return path;
        }

        /// <summary>
        /// Validates a plugin identifier for safe use as a single path segment.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to validate.</param>
        /// <returns>The validated plugin identifier, unchanged.</returns>
        /// <remarks>
        /// Only ASCII letters, digits, dots, hyphens and underscores are accepted. The sequence
        /// <c>..</c> is rejected to block directory traversal even though dots are allowed.
        /// </remarks>
        /// <exception cref="ArgumentException">
        /// Thrown when the identifier is blank, contains unsupported characters or contains
        /// <c>..</c>.
        /// </exception>
        /// <example>
        /// <code>
        /// var safe = GlobalStorage.SanitizePluginId("acme.tools");
        /// </code>
        /// </example>
        public static string SanitizePluginId(string pluginId)
        {
            // Reject empty or whitespace-only identifiers.
            if (string.IsNullOrWhiteSpace(pluginId))
            {
                throw new ArgumentException("Plugin id is required.", nameof(pluginId));
            }

            // Restrict characters to a portable, path-safe allowlist.
            foreach (var ch in pluginId)
            {
                if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_'))
                {
                    throw new ArgumentException($"Plugin id '{pluginId}' contains unsupported characters.", nameof(pluginId));
                }
            }

            // Block parent-directory traversal segments explicitly.
            if (pluginId.Contains("..", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Plugin id '{pluginId}' is invalid.", nameof(pluginId));
            }

            return pluginId;
        }
    }
}

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AIO.Core.Configuration;
using AIO.Core.Logging;
using AIO.Core.Plugins;
using AIO.Core.Registries;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Context;

namespace AIO.Core.Project
{
    /// <summary>
    /// Represents a single file discovered during a project directory scan.
    /// </summary>
    /// <param name="RelativePath">The path of the file relative to the project root, normalized to forward slashes.</param>
    /// <param name="Extension">The lower-invariant file extension, including the leading dot.</param>
    /// <param name="Length">The size of the file in bytes at the time of the scan.</param>
    /// <param name="LastWriteUtc">The last write timestamp of the file in UTC.</param>
    /// <remarks>
    /// Instances are immutable snapshots produced by <see cref="ProjectIntelligence.ScanProject"/> and are
    /// used both for baseline analysis and for computing the project cache fingerprint.
    /// </remarks>
    /// <example>
    /// <code>
    /// var file = new ProjectScanFile("src/Program.cs", ".cs", 2048, DateTime.UtcNow);
    /// Console.WriteLine(file.RelativePath + " (" + file.Length + " bytes)");
    /// </code>
    /// </example>
    public sealed record ProjectScanFile(string RelativePath, string Extension, long Length, DateTime LastWriteUtc);

    /// <summary>
    /// Holds the complete result of a directory scan, including the discovered files, top-level entries,
    /// truncation state, and the cache fingerprint.
    /// </summary>
    /// <remarks>
    /// The result is produced by <see cref="ProjectIntelligence.ScanProject"/> and later consumed by
    /// <see cref="ProjectIntelligence.GetContextAsync"/>. The fingerprint is derived from file metadata
    /// and Git metadata so cached context snapshots can be invalidated when the working tree changes.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = new ProjectScanResult
    /// {
    ///     Files = new List&lt;ProjectScanFile&gt;(),
    ///     TopLevelEntries = new List&lt;string&gt; { "src/", "README.md" },
    ///     Truncated = false,
    ///     Fingerprint = "abc123"
    /// };
    /// Console.WriteLine(result.TopLevelEntries.Count);
    /// </code>
    /// </example>
    public sealed class ProjectScanResult
    {
        /// <summary>
        /// Gets the list of files discovered during the scan, sorted by relative path.
        /// </summary>
        /// <value>A mutable list of <see cref="ProjectScanFile"/> entries; may be empty.</value>
        /// <remarks>
        /// The scan is capped at an internal maximum number of files; when the cap is reached,
        /// <see cref="Truncated"/> is set to <see langword="true"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var count = new ProjectScanResult().Files.Count;
        /// </code>
        /// </example>
        public List<ProjectScanFile> Files { get; init; } = [];

        /// <summary>
        /// Gets the display names of entries located directly under the project root.
        /// </summary>
        /// <value>
        /// A list of entry names; directory names include a trailing forward slash and ignored
        /// directories are excluded.
        /// </value>
        /// <remarks>
        /// This list is populated before recursive traversal begins and preserves the ordinal-ignore-case
        /// ordering applied during enumeration.
        /// </remarks>
        /// <example>
        /// <code>
        /// var entries = new ProjectScanResult().TopLevelEntries;
        /// </code>
        /// </example>
        public List<string> TopLevelEntries { get; init; } = [];

        /// <summary>
        /// Gets a value indicating whether the scan stopped because the maximum file limit was reached.
        /// </summary>
        /// <value><see langword="true"/> when the file list was truncated; otherwise <see langword="false"/>.</value>
        /// <remarks>
        /// Truncation is still recorded in the fingerprint so cached snapshots reflect the limited view.
        /// </remarks>
        /// <example>
        /// <code>
        /// var truncated = new ProjectScanResult().Truncated;
        /// </code>
        /// </example>
        public bool Truncated { get; init; }

        /// <summary>
        /// Gets the SHA-256 fingerprint describing the scanned project state.
        /// </summary>
        /// <value>A lowercase hexadecimal fingerprint string, or an empty string when not computed.</value>
        /// <remarks>
        /// The fingerprint incorporates relative paths, sizes, write timestamps, the truncation flag,
        /// and selected Git metadata files.
        /// </remarks>
        /// <example>
        /// <code>
        /// var fingerprint = new ProjectScanResult().Fingerprint;
        /// </code>
        /// </example>
        public string Fingerprint { get; init; } = "";
    }

    /// <summary>
    /// Discovers reusable project intelligence, aggregates plugin context providers and caches
    /// snapshots under ~/.aiomcp/cache/projects/. The cache is never authoritative project data.
    /// </summary>
    /// <remarks>
    /// The service performs a deterministic filesystem scan, parses common project ecosystem files
    /// (for example .csproj, package.json, pyproject.toml, Cargo.toml, and go.mod), evaluates registered
    /// context providers with per-provider timeouts, and writes a JSON snapshot to a per-project cache file.
    /// A fingerprint check allows unchanged projects to reuse the last snapshot in memory or on disk.
    /// </remarks>
    /// <example>
    /// <code>
    /// var intelligence = new ProjectIntelligence(storage, project, config, registries, plugins, logger);
    /// var scan = intelligence.ScanProject();
    /// var context = await intelligence.GetContextAsync(runtime, refresh: false, cancellationToken);
    /// </code>
    /// </example>
    public sealed class ProjectIntelligence
    {
        /// <summary>
        /// Directory names that are skipped during recursive project traversal.
        /// </summary>
        /// <remarks>
        /// The comparison is case-insensitive. The set covers version control metadata, package caches,
        /// build output directories, virtual environments, and other generated content that would add
        /// noise to project intelligence.
        /// </remarks>
        private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".hg", ".svn", "node_modules", "bin", "obj", ".idea", ".vs", ".venv", "venv", "env",
            "__pycache__", ".pytest_cache", ".mypy_cache", ".next", ".nuxt", "dist", "build", "target",
            "vendor", "packages", "coverage", ".tox", ".gradle", ".cache", "tmp", "temp"
        };

        /// <summary>
        /// Maps a file extension to its language name and whether the extension is treated as source code.
        /// </summary>
        /// <remarks>
        /// Extensions are matched case-insensitively. Entries with <c>Source</c> set to
        /// <see langword="false"/> (such as Markdown, JSON, and project files) still contribute to the
        /// language summary but are excluded from source-file and test-file lists.
        /// </remarks>
        private static readonly Dictionary<string, (string Language, bool Source)> ExtensionLanguages = new(StringComparer.OrdinalIgnoreCase)
        {
            [".cs"] = ("C#", true), [".csx"] = ("C#", true), [".fs"] = ("F#", true), [".fsx"] = ("F#", true),
            [".vb"] = ("VB.NET", true), [".ts"] = ("TypeScript", true), [".tsx"] = ("TypeScript", true),
            [".js"] = ("JavaScript", true), [".jsx"] = ("JavaScript", true), [".mjs"] = ("JavaScript", true),
            [".cjs"] = ("JavaScript", true), [".py"] = ("Python", true), [".java"] = ("Java", true),
            [".kt"] = ("Kotlin", true), [".kts"] = ("Kotlin", true), [".go"] = ("Go", true),
            [".rs"] = ("Rust", true), [".c"] = ("C", true), [".h"] = ("C", true), [".cpp"] = ("C++", true),
            [".cc"] = ("C++", true), [".cxx"] = ("C++", true), [".hpp"] = ("C++", true), [".rb"] = ("Ruby", true),
            [".php"] = ("PHP", true), [".swift"] = ("Swift", true), [".scala"] = ("Scala", true),
            [".dart"] = ("Dart", true), [".lua"] = ("Lua", true), [".r"] = ("R", true), [".jl"] = ("Julia", true),
            [".sh"] = ("Shell", true), [".bash"] = ("Shell", true), [".ps1"] = ("PowerShell", true),
            [".sql"] = ("SQL", true), [".html"] = ("HTML", true), [".css"] = ("CSS", true),
            [".scss"] = ("SCSS", true), [".less"] = ("Less", true), [".vue"] = ("Vue", true),
            [".svelte"] = ("Svelte", true), [".md"] = ("Markdown", false), [".json"] = ("JSON", false),
            [".yaml"] = ("YAML", false), [".yml"] = ("YAML", false), [".toml"] = ("TOML", false),
            [".xml"] = ("XML", false), [".csproj"] = ("XML", false), [".fsproj"] = ("XML", false),
            [".vbproj"] = ("XML", false), [".sln"] = ("Solution", false), [".slnx"] = ("Solution", false)
        };

        /// <summary>
        /// File names recognized as project configuration or build manifests.
        /// </summary>
        /// <remarks>
        /// Matching is case-insensitive. This set is used to populate the bounded <c>configFiles</c> list
        /// in the baseline snapshot, in addition to extension and prefix/suffix checks applied during parsing.
        /// </remarks>
        private static readonly HashSet<string> ConfigFileNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "aio.config", "package.json", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "bun.lockb",
            "tsconfig.json", "jsconfig.json", "pyproject.toml", "requirements.txt", "setup.py", "setup.cfg",
            "Pipfile", "poetry.lock", "Cargo.toml", "Cargo.lock", "go.mod", "go.sum", "pom.xml",
            "build.gradle", "build.gradle.kts", "settings.gradle", "CMakeLists.txt", "Makefile",
            "Dockerfile", "docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml",
            ".editorconfig", ".gitignore", ".dockerignore", "global.json", "Directory.Build.props",
            "Directory.Packages.props", "NuGet.config", "nuget.config", "composer.json", "Gemfile",
            "vite.config.ts", "vite.config.js", "next.config.js", "next.config.mjs", "webpack.config.js"
        };

        /// <summary>
        /// Storage service used to resolve the per-project cache directory.
        /// </summary>
        private readonly GlobalStorage _storage;

        /// <summary>
        /// Describes the project being analyzed, including its root path and configuration path.
        /// </summary>
        private readonly ProjectContext _project;

        /// <summary>
        /// Holds the effective project configuration values exposed in the generated snapshot.
        /// </summary>
        private readonly ProjectConfig _config;

        /// <summary>
        /// Registry container used to enumerate and evaluate context providers.
        /// </summary>
        private readonly PlatformRegistries _registries;

        /// <summary>
        /// Plugin manager used to resolve plugin contexts for context provider handlers.
        /// </summary>
        private readonly PluginManager _plugins;

        /// <summary>
        /// Logger used for non-fatal warnings related to scanning, providers, and cache I/O.
        /// </summary>
        private readonly AioLogger _logger;

        /// <summary>
        /// Synchronizes access to the in-memory snapshot cache fields.
        /// </summary>
        private readonly object _cacheGate = new();

        /// <summary>
        /// Stores the fingerprint associated with <see cref="_lastSnapshot"/>.
        /// </summary>
        private string? _lastFingerprint;

        /// <summary>
        /// Stores the most recently generated snapshot for rapid in-memory cache hits.
        /// </summary>
        private JsonObject? _lastSnapshot;

        /// <summary>
        /// Initializes a new instance of the <see cref="ProjectIntelligence"/> class.
        /// </summary>
        /// <param name="storage">The storage service used to resolve the project cache path.</param>
        /// <param name="project">The project context being analyzed.</param>
        /// <param name="config">The effective project configuration.</param>
        /// <param name="registries">The registries used to discover context providers.</param>
        /// <param name="plugins">The plugin manager used to obtain plugin contexts.</param>
        /// <param name="logger">The logger used for warning diagnostics.</param>
        /// <exception cref="ArgumentNullException">
        /// Thrown implicitly when a reference argument is dereferenced later; the constructor itself does not
        /// validate arguments and simply stores them.
        /// </exception>
        /// <remarks>
        /// The constructor performs no I/O and only assigns its dependencies to fields.
        /// </remarks>
        /// <example>
        /// <code>
        /// var intelligence = new ProjectIntelligence(storage, project, config, registries, plugins, logger);
        /// </code>
        /// </example>
        public ProjectIntelligence(
            GlobalStorage storage,
            ProjectContext project,
            ProjectConfig config,
            PlatformRegistries registries,
            PluginManager plugins,
            AioLogger logger)
        {
            _storage = storage;
            _project = project;
            _config = config;
            _registries = registries;
            _plugins = plugins;
            _logger = logger;
        }

        /// <summary>
        /// Gets the full path to the JSON context cache file for the current project.
        /// </summary>
        /// <value>A path ending in <c>context.json</c> inside the project cache directory.</value>
        /// <remarks>
        /// The path is resolved on every access from the storage service and project root, so it always
        /// reflects the current project context.
        /// </remarks>
        /// <example>
        /// <code>
        /// var cachePath = intelligence.CacheFile;
        /// </code>
        /// </example>
        private string CacheFile => Path.Combine(_storage.GetProjectCachePath(_project.RootPath), "context.json");

        /// <summary>
        /// Generates or retrieves the cached project intelligence snapshot for the current project.
        /// </summary>
        /// <param name="runtime">The runtime configuration supplying the context provider timeout.</param>
        /// <param name="refresh">When <see langword="true"/>, ignores matching cache entries and rebuilds the snapshot.</param>
        /// <param name="cancellationToken">A token used to cancel scanning, provider execution, and cache writes.</param>
        /// <returns>
        /// A <see cref="JsonObject"/> describing the project, baseline analysis, aggregated provider
        /// contributions, provider diagnostics, and cache metadata.
        /// </returns>
        /// <exception cref="OperationCanceledException">
        /// Thrown when <paramref name="cancellationToken"/> is canceled during scanning, baseline analysis,
        /// provider evaluation, or cache file operations.
        /// </exception>
        /// <exception cref="OutOfMemoryException">
        /// Propagated from provider execution because it is explicitly excluded from the provider error handler.
        /// </exception>
        /// <remarks>
        /// The method first scans the project and computes a fingerprint. It checks the in-memory snapshot
        /// and then the on-disk cache envelope for a matching fingerprint. On a cache miss it builds the
        /// deterministic baseline, invokes every registered context provider with a linked timeout token,
        /// aggregates their results and errors, stores the new snapshot in memory, and writes the cache
        /// using a temporary file followed by an overwrite move. Cache read and write failures are logged
        /// as warnings and never fail the request.
        /// </remarks>
        /// <example>
        /// <code>
        /// var snapshot = await intelligence.GetContextAsync(runtime, refresh: false, cancellationToken);
        /// var cacheHit = snapshot["cache"]?["hit"]?.GetValue&lt;bool&gt;();
        /// </code>
        /// </example>
        public async Task<JsonObject> GetContextAsync(
            RuntimeConfig runtime,
            bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            // Always scan the project first so the fingerprint reflects the current working tree.
            var scan = ScanProject();
            JsonObject? previousSnapshot = null;
            Dictionary<string, JsonNode?> previousContributions = new(StringComparer.OrdinalIgnoreCase);
            string? cachedFingerprint = null;

            // Prefer the in-memory snapshot when available; clone it so callers cannot mutate cached state.
            lock (_cacheGate)
            {
                if (_lastSnapshot is not null)
                {
                    cachedFingerprint = _lastFingerprint;
                    previousSnapshot = (JsonObject)_lastSnapshot.DeepClone();
                }
            }

            // Fall back to the on-disk cache envelope when no in-memory snapshot exists.
            if (previousSnapshot is null && File.Exists(CacheFile))
            {
                try
                {
                    var cached = JsonNode.Parse(await File.ReadAllTextAsync(CacheFile, cancellationToken)) as JsonObject;
                    cachedFingerprint = cached?["fingerprint"]?.GetValue<string>();
                    previousSnapshot = cached?["snapshot"] as JsonObject;

                    // Extract prior per-provider contributions so incremental providers can reuse them.
                    if (previousSnapshot?["contextProviders"] is JsonObject providers)
                    {
                        foreach (var (key, value) in providers)
                        {
                            previousContributions[key] = value?.DeepClone();
                        }
                    }
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    // A corrupt or unreadable cache is non-fatal and should be treated as a cache miss.
                    _logger.Log(AioLogLevel.Warning, $"Ignoring unreadable project context cache: {ex.Message}");
                }
            }

            // Cache hit: fingerprint matches and refresh was not requested.
            if (!refresh && cachedFingerprint == scan.Fingerprint && previousSnapshot is not null)
            {
                var hit = (JsonObject)previousSnapshot.DeepClone();
                hit["cache"] = new JsonObject
                {
                    ["hit"] = true,
                    ["fingerprint"] = scan.Fingerprint,
                    ["refreshed"] = false
                };
                return hit;
            }

            // Cache miss: build deterministic baseline metadata from the scan.
            var baseline = BuildBaseline(scan, cancellationToken);
            var contributions = new JsonObject();
            var contributors = new JsonArray();
            var providerErrors = new JsonArray();

            // Evaluate each registered context provider independently so one failure cannot break the snapshot.
            foreach (var provider in _registries.ContextProviders.All())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var evaluation = _registries.ContextProviders.Evaluate(provider);
                if (!evaluation.Allowed)
                {
                    providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId,
                        $"Permission denied: {string.Join(" ", evaluation.Reasons)}"));
                    continue;
                }

                // Provider handlers need a live plugin context; record an error when the plugin is unavailable.
                var pluginContext = _plugins.Get(provider.PluginId)?.Context;
                if (pluginContext is null)
                {
                    providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId, "Plugin context is unavailable."));
                    continue;
                }

                var stopwatch = Stopwatch.StartNew();
                try
                {
                    // Link the caller token with an independent per-provider timeout (minimum 100 ms).
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    cts.CancelAfter(Math.Max(100, runtime.ContextProviderTimeoutMs));
                    var request = new ProjectContextRequest
                    {
                        RootPath = _project.RootPath,
                        ProjectName = _project.Name,
                        Incremental = previousSnapshot is not null,
                        CachedContributions = previousContributions
                    };
                    var result = await provider.Handler(request, pluginContext, cts.Token);
                    stopwatch.Stop();
                    if (result is not null)
                    {
                        // Store a clone so provider-owned nodes are not shared with the snapshot.
                        contributions[provider.Descriptor.Id] = result.DeepClone();
                    }

                    // Record contributor metadata regardless of whether the provider returned content.
                    contributors.Add(new JsonObject
                    {
                        ["providerId"] = provider.Descriptor.Id,
                        ["pluginId"] = provider.PluginId,
                        ["durationMs"] = stopwatch.ElapsedMilliseconds,
                        ["categories"] = ToJsonArray(provider.Descriptor.Categories)
                    });
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Only treat cancellation as a timeout when the caller's own token was not canceled.
                    providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId,
                        $"Timed out after {runtime.ContextProviderTimeoutMs} ms."));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Isolate provider failures, record a diagnostic, and log a warning.
                    providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId, $"{ex.GetType().Name}: {ex.Message}"));
                    _logger.Log(AioLogLevel.Warning,
                        $"Context provider '{provider.Descriptor.Id}' failed: {ex.Message}",
                        pluginId: provider.PluginId);
                }
            }

            // Assemble the final snapshot, cloning baseline nodes to avoid aliasing the baseline object.
            var generatedAt = DateTimeOffset.UtcNow.ToString("O");
            var snapshot = new JsonObject
            {
                ["project"] = new JsonObject
                {
                    ["name"] = _config.ProjectName,
                    ["description"] = _config.ProjectDescription,
                    ["root"] = _project.RootPath,
                    ["configPath"] = _project.ConfigPath,
                    ["configVersion"] = _config.Version,
                    ["hasProjectConfig"] = _config.Exists
                },
                ["summary"] = baseline["summary"]!.DeepClone(),
                ["topLevelEntries"] = baseline["topLevelEntries"]!.DeepClone(),
                ["sourceFiles"] = baseline["sourceFiles"]!.DeepClone(),
                ["sourceFilesTruncated"] = baseline["sourceFilesTruncated"]!.DeepClone(),
                ["configFiles"] = baseline["configFiles"]!.DeepClone(),
                ["tests"] = baseline["tests"]!.DeepClone(),
                ["projects"] = baseline["projects"]!.DeepClone(),
                ["languages"] = baseline["languages"]!.DeepClone(),
                ["frameworks"] = baseline["frameworks"]!.DeepClone(),
                ["dependencies"] = baseline["dependencies"]!.DeepClone(),
                ["buildSystems"] = baseline["buildSystems"]!.DeepClone(),
                ["vcs"] = baseline["vcs"]!.DeepClone(),
                ["contextProviders"] = contributions,
                ["contextContributors"] = contributors,
                ["providerErrors"] = providerErrors,
                ["cache"] = new JsonObject
                {
                    ["hit"] = false,
                    ["fingerprint"] = scan.Fingerprint,
                    ["generatedAt"] = generatedAt,
                    ["refreshed"] = refresh
                }
            };

            // Update the in-memory cache with a cloned snapshot under the cache lock.
            lock (_cacheGate)
            {
                _lastFingerprint = scan.Fingerprint;
                _lastSnapshot = (JsonObject)snapshot.DeepClone();
            }

            // Persist the cache envelope atomically using a temporary file and overwrite move.
            try
            {
                var cacheEnvelope = new JsonObject
                {
                    ["fingerprint"] = scan.Fingerprint,
                    ["generatedAt"] = generatedAt,
                    ["snapshot"] = snapshot.DeepClone()
                };
                var cachePath = CacheFile;
                Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                var temp = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
                await File.WriteAllTextAsync(temp, cacheEnvelope.ToJsonString(AioJson.IndentedOptions), cancellationToken);
                File.Move(temp, cachePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Cache write failures are non-fatal; the snapshot is still returned to the caller.
                _logger.Log(AioLogLevel.Warning, $"Unable to write project context cache: {ex.Message}");
            }

            return snapshot;
        }

        /// <summary>
        /// Traverses the project root and produces a bounded, sorted list of files and top-level entries.
        /// </summary>
        /// <returns>
        /// A <see cref="ProjectScanResult"/> containing discovered files, top-level entry names, the
        /// truncation flag, and the computed fingerprint.
        /// </returns>
        /// <exception cref="IOException">
        /// Not thrown; root and subdirectory enumeration failures are caught and logged or skipped.
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Not thrown; inaccessible directories and files are skipped during traversal.
        /// </exception>
        /// <remarks>
        /// The traversal is iterative and uses a stack. Top-level entries are enumerated first so the
        /// snapshot can describe the immediate project layout. Ignored directories are skipped at every
        /// level. Scanning stops once 20,000 files have been collected, marking the result as truncated.
        /// Files that become inaccessible are silently skipped by the local helper.
        /// </remarks>
        /// <example>
        /// <code>
        /// var scan = intelligence.ScanProject();
        /// Console.WriteLine(scan.Files.Count + " files; truncated=" + scan.Truncated);
        /// </code>
        /// </example>
        public ProjectScanResult ScanProject()
        {
            var files = new List<ProjectScanFile>();
            var truncated = false;
            const int maxFiles = 20_000;
            var pending = new Stack<string>();
            var topLevel = new List<string>();

            // Enumerate the root separately to capture top-level entries before descending.
            try
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(_project.RootPath)
                             .OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(entry);
                    // Do not include ignored directories in the top-level listing or traversal stack.
                    if (Directory.Exists(entry) && IgnoredDirectories.Contains(name))
                    {
                        continue;
                    }

                    topLevel.Add(name + (Directory.Exists(entry) ? "/" : ""));
                    if (Directory.Exists(entry))
                    {
                        pending.Push(entry);
                    }
                    else
                    {
                        AddFile(entry);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Log(AioLogLevel.Warning, $"Project scan failed at root: {ex.Message}");
            }

            // Depth-first traversal of subdirectories using an explicit stack to avoid recursion limits.
            while (pending.Count > 0 && !truncated)
            {
                var directory = pending.Pop();
                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(directory).OrderBy(e => e, StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Skip directories that cannot be enumerated instead of aborting the whole scan.
                    continue;
                }

                foreach (var entry in entries)
                {
                    // Enforce the maximum file count and stop traversal once it is exceeded.
                    if (files.Count >= maxFiles)
                    {
                        truncated = true;
                        break;
                    }

                    var name = Path.GetFileName(entry);
                    if (Directory.Exists(entry))
                    {
                        // Push non-ignored subdirectories for later processing.
                        if (!IgnoredDirectories.Contains(name))
                        {
                            pending.Push(entry);
                        }
                    }
                    else
                    {
                        AddFile(entry);
                    }
                }
            }

            // Sort deterministically so fingerprints and snapshots are stable across enumeration orders.
            files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
            return new ProjectScanResult
            {
                Files = files,
                TopLevelEntries = topLevel,
                Truncated = truncated,
                Fingerprint = ComputeFingerprint(files, truncated)
            };

            // Local function: AddFile(path)
            // Adds a file to the scan results using its current metadata, ignoring inaccessible files.
            // Parameters:
            //   path - The absolute file system path of the file to add.
            // Remarks:
            //   Relative paths are normalized to forward slashes and extensions are lowercased so that
            //   downstream ecosystem parsing behaves consistently across platforms.
            void AddFile(string path)
            {
                try
                {
                    var info = new FileInfo(path);
                    files.Add(new ProjectScanFile(
                        // Normalize separators so snapshots are stable on Windows and Unix.
                        Path.GetRelativePath(_project.RootPath, path).Replace('\\', '/'),
                        info.Extension.ToLowerInvariant(),
                        info.Length,
                        info.LastWriteTimeUtc));
                }
                catch
                {
                    // Skip inaccessible files.
                }
            }
        }

        /// <summary>
        /// Computes a SHA-256 fingerprint from scanned file metadata, the truncation flag, and Git metadata.
        /// </summary>
        /// <param name="files">The sorted list of scanned files.</param>
        /// <param name="truncated">Whether the scan was truncated at the maximum file limit.</param>
        /// <returns>A lowercase hexadecimal SHA-256 fingerprint.</returns>
        /// <remarks>
        /// Each file contributes its relative path, byte length, and last-write ticks in UTC. Because
        /// ignored directories such as <c>.git</c> are not traversed, selected Git metadata files
        /// (<c>HEAD</c>, <c>index</c>, and refs under <c>refs/heads</c>) are hashed separately so that
        /// checkouts and commits invalidate the cache. Directory metadata is bounded to 100 files.
        /// </remarks>
        /// <example>
        /// <code>
        /// var fingerprint = ComputeFingerprint(scan.Files, scan.Truncated);
        /// </code>
        /// </example>
        private string ComputeFingerprint(List<ProjectScanFile> files, bool truncated)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var builder = new StringBuilder();

            // Hash each file's path, size, and modification ticks.
            foreach (var file in files)
            {
                builder.Clear();
                builder.Append(file.RelativePath).Append('|').Append(file.Length).Append('|')
                    .Append(file.LastWriteUtc.Ticks).Append('\n');
                sha.AppendData(Encoding.UTF8.GetBytes(builder.ToString()));
            }

            builder.Clear();
            builder.Append("truncated=").Append(truncated).Append('\n');
            // Git metadata changes (checkout, commit) should invalidate the cache even though .git is not scanned.
            foreach (var gitFile in new[] { ".git/HEAD", ".git/index", ".git/refs/heads" })
            {
                var path = Path.Combine(_project.RootPath, gitFile.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    if (File.Exists(path))
                    {
                        // Include a regular Git metadata file directly.
                        var info = new FileInfo(path);
                        builder.Append(gitFile).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                    }
                    else if (Directory.Exists(path))
                    {
                        // Hash up to 100 sorted files when the metadata path is a directory (for example refs/heads).
                        foreach (var nested in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                                     .OrderBy(p => p, StringComparer.Ordinal).Take(100))
                        {
                            var info = new FileInfo(nested);
                            builder.Append(Path.GetRelativePath(_project.RootPath, nested)).Append('|')
                                .Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                        }
                    }
                }
                catch
                {
                    // Ignore metadata fingerprint issues.
                }
            }

            sha.AppendData(Encoding.UTF8.GetBytes(builder.ToString()));
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }

        /// <summary>
        /// Builds the deterministic baseline project analysis from a scan result.
        /// </summary>
        /// <param name="scan">The project scan result whose files and top-level entries are analyzed.</param>
        /// <param name="cancellationToken">A token checked before processing each file.</param>
        /// <returns>
        /// A <see cref="JsonObject"/> containing summary counts, file lists, projects, languages,
        /// frameworks, dependencies, build systems, and VCS information.
        /// </returns>
        /// <exception cref="OperationCanceledException">
        /// Thrown when <paramref name="cancellationToken"/> is canceled between files.
        /// </exception>
        /// <remarks>
        /// The method classifies each file by language, detects configuration files and tests, and
        /// dispatches ecosystem-specific parsers for .NET, Node.js, Python, Rust, Go, and other project
        /// types. Output collections are sorted and bounded (for example 200 source files, 100 config
        /// files, 100 test files, and 250 dependencies per ecosystem) to keep snapshots compact.
        /// </remarks>
        /// <example>
        /// <code>
        /// var baseline = BuildBaseline(scan, cancellationToken);
        /// var languageCount = baseline["languages"]?.AsArray().Count;
        /// </code>
        /// </example>
        private JsonObject BuildBaseline(ProjectScanResult scan, CancellationToken cancellationToken)
        {
            var frameworkSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var buildSystemSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var dependencyMap = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
            var projectList = new JsonArray();
            var testProjects = new List<string>();
            var languageCounts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var sourceFiles = new List<string>();
            var configFiles = new List<string>();
            var tests = new List<string>();

            // First pass: classify files per file and invoke ecosystem-specific parsers.
            foreach (var file in scan.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = file.RelativePath;
                var fileName = Path.GetFileName(path);
                var lowerPath = path.ToLowerInvariant();
                var lowerName = fileName.ToLowerInvariant();

                // Track language-to-extension mapping and collect source files.
                if (ExtensionLanguages.TryGetValue(file.Extension, out var languageInfo))
                {
                    if (!languageCounts.TryGetValue(languageInfo.Language, out var extensions))
                    {
                        extensions = [];
                        languageCounts[languageInfo.Language] = extensions;
                    }

                    if (!extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                    {
                        extensions.Add(file.Extension);
                    }

                    if (languageInfo.Source)
                    {
                        sourceFiles.Add(path);
                    }
                }

                // Recognized configuration files, project files, dotenv variants, and *.config files.
                if (ConfigFileNames.Contains(fileName) ||
                    file.Extension is ".csproj" or ".fsproj" or ".vbproj" or ".sln" or ".slnx" or ".props" or ".targets" ||
                    lowerName.StartsWith(".env", StringComparison.Ordinal) ||
                    lowerName.EndsWith(".config", StringComparison.Ordinal))
                {
                    if (configFiles.Count < 100)
                    {
                        configFiles.Add(path);
                    }
                }

                // Only source files whose path matches test conventions are counted as tests.
                if (IsTestPath(lowerPath, lowerName) && languageInfo.Source)
                {
                    tests.Add(path);
                }

                // Dispatch by file name/extension to identify build systems, frameworks, and dependencies.
                if (file.Extension is ".csproj" or ".fsproj" or ".vbproj")
                {
                    buildSystemSet.Add("dotnet");
                    frameworkSet.Add(".NET");
                    ParseDotnetProject(file, frameworkSet, dependencyMap, projectList, testProjects, cancellationToken);
                }
                else if (file.Extension is ".sln" or ".slnx")
                {
                    buildSystemSet.Add("dotnet");
                    frameworkSet.Add(".NET");
                }
                else if (lowerName == "package.json")
                {
                    buildSystemSet.Add("node");
                    ParsePackageJson(file, frameworkSet, dependencyMap, cancellationToken);
                }
                else if (lowerName is "package-lock.json")
                {
                    buildSystemSet.Add("npm");
                }
                else if (lowerName is "pnpm-lock.yaml")
                {
                    buildSystemSet.Add("pnpm");
                }
                else if (lowerName is "yarn.lock")
                {
                    buildSystemSet.Add("yarn");
                }
                else if (lowerName is "bun.lockb" or "bun.lock")
                {
                    buildSystemSet.Add("bun");
                }
                else if (lowerName is "pyproject.toml" or "requirements.txt" or "setup.py" or "setup.cfg" or "pipfile")
                {
                    buildSystemSet.Add("python");
                    ParsePython(file, frameworkSet, dependencyMap, buildSystemSet, cancellationToken);
                }
                else if (lowerName == "cargo.toml")
                {
                    buildSystemSet.Add("cargo");
                    frameworkSet.Add("Rust");
                    ParseTomlSectionDependencies(file, "dependencies", "cargo", dependencyMap, cancellationToken);
                }
                else if (lowerName == "go.mod")
                {
                    buildSystemSet.Add("go-modules");
                    frameworkSet.Add("Go");
                    ParseGoMod(file, dependencyMap, cancellationToken);
                }
                else if (lowerName == "pom.xml")
                {
                    buildSystemSet.Add("maven");
                    frameworkSet.Add("Java");
                }
                else if (lowerName is "build.gradle" or "build.gradle.kts")
                {
                    buildSystemSet.Add("gradle");
                    frameworkSet.Add("Java");
                }
                else if (lowerName == "cmakelists.txt")
                {
                    buildSystemSet.Add("cmake");
                }
                else if (lowerName is "makefile")
                {
                    buildSystemSet.Add("make");
                }
                else if (lowerName.StartsWith("dockerfile", StringComparison.Ordinal) || lowerName.StartsWith("docker-compose", StringComparison.Ordinal) ||
                         lowerName.StartsWith("compose.", StringComparison.Ordinal))
                {
                    buildSystemSet.Add("docker");
                }
                else if (lowerName is "composer.json")
                {
                    buildSystemSet.Add("composer");
                    frameworkSet.Add("PHP");
                }
                else if (lowerName is "gemfile")
                {
                    buildSystemSet.Add("bundler");
                    frameworkSet.Add("Ruby");
                }
            }

            // Second pass: count files per language for ordering the language summary.
            var languageFileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var file in scan.Files)
            {
                if (ExtensionLanguages.TryGetValue(file.Extension, out var info))
                {
                    languageFileCounts[info.Language] = languageFileCounts.GetValueOrDefault(info.Language) + 1;
                }
            }

            // Sort languages by file count descending, then by name for deterministic output.
            var languages = new JsonArray();
            foreach (var (language, extensions) in languageCounts
                         .OrderByDescending(pair => languageFileCounts.GetValueOrDefault(pair.Key))
                         .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                languages.Add(new JsonObject
                {
                    ["name"] = language,
                    ["fileCount"] = languageFileCounts.GetValueOrDefault(language),
                    ["extensions"] = ToJsonArray(extensions.OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
                });
            }

            // Cap each ecosystem's dependency list to keep the snapshot compact.
            var dependencies = new JsonObject();
            foreach (var (ecosystem, values) in dependencyMap)
            {
                dependencies[ecosystem] = ToJsonArray(values.Take(250));
            }

            // Apply bounds to source-file and test-file listings while keeping total counts accurate.
            var limitedSourceFiles = sourceFiles.Take(200).ToList();
            var testsJson = new JsonObject
            {
                ["count"] = tests.Count,
                ["files"] = ToJsonArray(tests.Take(100))
            };

            var summary = new JsonObject
            {
                ["fileCount"] = scan.Files.Count,
                ["sourceFileCount"] = sourceFiles.Count,
                ["testFileCount"] = tests.Count,
                ["languageCount"] = languages.Count,
                ["frameworkCount"] = frameworkSet.Count,
                ["buildSystemCount"] = buildSystemSet.Count,
                ["scanTruncated"] = scan.Truncated
            };

            return new JsonObject
            {
                ["summary"] = summary,
                ["topLevelEntries"] = ToJsonArray(scan.TopLevelEntries),
                ["sourceFiles"] = ToJsonArray(limitedSourceFiles),
                ["sourceFilesTruncated"] = sourceFiles.Count > limitedSourceFiles.Count,
                ["configFiles"] = ToJsonArray(configFiles),
                ["tests"] = testsJson,
                ["projects"] = projectList,
                ["testProjects"] = ToJsonArray(testProjects.Distinct(StringComparer.OrdinalIgnoreCase)),
                ["languages"] = languages,
                ["frameworks"] = ToJsonArray(frameworkSet),
                ["dependencies"] = dependencies,
                ["buildSystems"] = ToJsonArray(buildSystemSet),
                ["vcs"] = DetectVcs()
            };
        }

        /// <summary>
        /// Determines whether a file path follows common test naming or directory conventions.
        /// </summary>
        /// <param name="lowerPath">The lower-invariant relative path of the file.</param>
        /// <param name="lowerName">The lower-invariant file name extracted from the path.</param>
        /// <returns><see langword="true"/> when the path appears to be a test file; otherwise <see langword="false"/>.</returns>
        /// <remarks>
        /// Detection checks file-name patterns such as <c>.test.</c>, <c>.spec.</c>, <c>_test.</c>,
        /// and C# test suffixes, as well as path segments like <c>test/</c>, <c>tests/</c>, and
        /// <c>__tests__/</c>. All comparisons use ordinal matching on already-lowercased inputs.
        /// </remarks>
        /// <example>
        /// <code>
        /// var isTest = IsTestPath("tests/unit/widget_test.cs", "widget_test.cs");
        /// </code>
        /// </example>
        private static bool IsTestPath(string lowerPath, string lowerName)
        {
            return lowerName.Contains(".test.", StringComparison.Ordinal) ||
                   lowerName.Contains(".spec.", StringComparison.Ordinal) ||
                   lowerName.Contains("_test.", StringComparison.Ordinal) ||
                   lowerName.EndsWith("tests.cs", StringComparison.Ordinal) ||
                   lowerName.EndsWith("test.cs", StringComparison.Ordinal) ||
                   lowerPath.StartsWith("test/", StringComparison.Ordinal) ||
                   lowerPath.StartsWith("tests/", StringComparison.Ordinal) ||
                   lowerPath.Contains("/test/", StringComparison.Ordinal) ||
                   lowerPath.Contains("/tests/", StringComparison.Ordinal) ||
                   lowerPath.Contains("/__tests__/", StringComparison.Ordinal) ||
                   lowerPath.StartsWith("spec/", StringComparison.Ordinal) ||
                   lowerPath.Contains("/spec/", StringComparison.Ordinal);
        }

        /// <summary>
        /// Parses a .NET project file to collect target frameworks, packages, project references, and test status.
        /// </summary>
        /// <param name="file">The scanned project file (.csproj, .fsproj, or .vbproj).</param>
        /// <param name="frameworks">The framework set to which detected .NET frameworks and test frameworks are added.</param>
        /// <param name="dependencies">The dependency map receiving NuGet package references under the <c>nuget</c> key.</param>
        /// <param name="projects">The JSON array receiving the project summary entry.</param>
        /// <param name="testProjects">The list of relative project paths identified as test projects.</param>
        /// <param name="cancellationToken">A cancellation token available for future cooperative checks.</param>
        /// <remarks>
        /// Files larger than 2 MB are skipped. The parser reads the XML document and inspects
        /// <c>TargetFramework</c>/<c>TargetFrameworks</c>, <c>PackageReference</c>, <c>ProjectReference</c>,
        /// and <c>IsTestProject</c> elements. Project reference paths are normalized relative to the
        /// project root. Malformed or unreadable files are ignored so discovery does not fail.
        /// </remarks>
        /// <example>
        /// <code>
        /// ParseDotnetProject(file, frameworkSet, dependencyMap, projectList, testProjects, cancellationToken);
        /// </code>
        /// </example>
        private void ParseDotnetProject(
            ProjectScanFile file,
            SortedSet<string> frameworks,
            SortedDictionary<string, SortedSet<string>> dependencies,
            JsonArray projects,
            List<string> testProjects,
            CancellationToken cancellationToken)
        {
            try
            {
                // Resolve the absolute path by converting normalized separators back to platform separators.
                var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (file.Length > 2_000_000)
                {
                    return;
                }

                var document = XDocument.Load(path);
                var references = new List<string>();
                var isTest = false;
                foreach (var element in document.Descendants())
                {
                    var local = element.Name.LocalName;
                    if (local is "TargetFramework" or "TargetFrameworks")
                    {
                        // Multiple target frameworks may be semicolon-delimited in a single element.
                        foreach (var tfm in element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            frameworks.Add(".NET " + tfm);
                            if (tfm.Contains("-windows", StringComparison.OrdinalIgnoreCase))
                            {
                                // Keep the base target framework; platform suffix is still visible in the string.
                            }
                        }
                    }
                    else if (local == "PackageReference")
                    {
                        var include = element.Attribute("Include")?.Value;
                        if (!string.IsNullOrWhiteSpace(include))
                        {
                            // Lazily create the NuGet dependency set on first package reference.
                            dependencies.TryGetValue("nuget", out var set);
                            if (set is null)
                            {
                                set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                                dependencies["nuget"] = set;
                            }

                            set.Add(include);
                            // Test SDK and common test frameworks also identify the project as a test project.
                            if (include.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase) ||
                                include.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ||
                                include.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase) ||
                                include.StartsWith("MSTest", StringComparison.OrdinalIgnoreCase))
                            {
                                isTest = true;
                                frameworks.Add(include.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ? "xUnit" :
                                    include.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase) ? "NUnit" : "MSTest");
                            }
                            else if (include.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase))
                            {
                                frameworks.Add("ASP.NET Core");
                            }
                        }
                    }
                    else if (local == "ProjectReference")
                    {
                        // Normalize the reference relative to the directory containing the project file.
                        var include = element.Attribute("Include")?.Value?.Replace('\\', '/');
                        if (!string.IsNullOrWhiteSpace(include))
                        {
                            var normalized = NormalizeRelativePath(Path.GetDirectoryName(file.RelativePath) ?? "", include);
                            references.Add(normalized);
                        }
                    }
                    else if (local == "IsTestProject" && bool.TryParse(element.Value.Trim(), out var flag) && flag)
                    {
                        isTest = true;
                    }
                }

                if (isTest)
                {
                    testProjects.Add(file.RelativePath);
                }

                projects.Add(new JsonObject
                {
                    ["path"] = file.RelativePath,
                    ["references"] = ToJsonArray(references),
                    ["isTestProject"] = isTest
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
            {
                // Malformed or unreadable project files do not fail context discovery.
            }
        }

        /// <summary>
        /// Parses a Node.js package.json file to collect dependency names and detect frameworks.
        /// </summary>
        /// <param name="file">The scanned package.json file.</param>
        /// <param name="frameworks">The framework set to which recognized npm frameworks are added.</param>
        /// <param name="dependencies">The dependency map receiving package names under the <c>npm</c> key.</param>
        /// <param name="cancellationToken">A cancellation token available for future cooperative checks.</param>
        /// <remarks>
        /// Files larger than 2 MB are skipped. Dependency names are gathered from the
        /// <c>dependencies</c>, <c>devDependencies</c>, and <c>peerDependencies</c> sections.
        /// Malformed JSON or unreadable files are ignored.
        /// </remarks>
        /// <example>
        /// <code>
        /// ParsePackageJson(file, frameworkSet, dependencyMap, cancellationToken);
        /// </code>
        /// </example>
        private void ParsePackageJson(
            ProjectScanFile file,
            SortedSet<string> frameworks,
            SortedDictionary<string, SortedSet<string>> dependencies,
            CancellationToken cancellationToken)
        {
            try
            {
                // Resolve the absolute file path using platform directory separators.
                var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (file.Length > 2_000_000)
                {
                    return;
                }

                var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (root is null)
                {
                    return;
                }

                // Ensure the npm dependency set exists before adding package names.
                if (!dependencies.TryGetValue("npm", out var set))
                {
                    set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    dependencies["npm"] = set;
                }

                foreach (var section in new[] { "dependencies", "devDependencies", "peerDependencies" })
                {
                    if (root[section] is JsonObject deps)
                    {
                        foreach (var (name, _) in deps)
                        {
                            set.Add(name);
                            var framework = FrameworkForNpmPackage(name);
                            if (framework is not null)
                            {
                                frameworks.Add(framework);
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Ignore malformed package files.
            }
        }

        /// <summary>
        /// Maps an npm package name to a recognized framework display name.
        /// </summary>
        /// <param name="name">The npm package name to classify.</param>
        /// <returns>The framework name when recognized; otherwise <see langword="null"/>.</returns>
        /// <remarks>
        /// Matching is performed on the lower-invariant package name and covers common UI, server,
        /// build, testing, and desktop/mobile frameworks.
        /// </remarks>
        /// <example>
        /// <code>
        /// var framework = FrameworkForNpmPackage("next"); // "Next.js"
        /// </code>
        /// </example>
        private static string? FrameworkForNpmPackage(string name)
        {
            return name.ToLowerInvariant() switch
            {
                "react" or "react-dom" => "React",
                "next" => "Next.js",
                "vue" => "Vue",
                "@angular/core" => "Angular",
                "svelte" => "Svelte",
                "@sveltejs/kit" => "SvelteKit",
                "express" => "Express",
                "fastify" => "Fastify",
                "@nestjs/core" => "NestJS",
                "vite" => "Vite",
                "typescript" => "TypeScript",
                "jest" => "Jest",
                "vitest" => "Vitest",
                "mocha" => "Mocha",
                "electron" => "Electron",
                "react-native" => "React Native",
                "tailwindcss" => "Tailwind CSS",
                "webpack" => "Webpack",
                _ => null
            };
        }

        /// <summary>
        /// Parses Python project descriptors to detect build tools, dependencies, and frameworks.
        /// </summary>
        /// <param name="file">The scanned Python project file (pyproject.toml, requirements.txt, Pipfile, and similar).</param>
        /// <param name="frameworks">The framework set to which recognized Python frameworks are added.</param>
        /// <param name="dependencies">The dependency map receiving package names under the <c>python</c> key.</param>
        /// <param name="buildSystems">The build-system set to which detected Python build tools are added.</param>
        /// <param name="cancellationToken">A cancellation token passed to content probes for pyproject.toml.</param>
        /// <remarks>
        /// Build tool detection inspects pyproject.toml for poetry, hatch, and setuptools markers, maps
        /// Pipfile to pipenv, and treats other descriptors as pip. Dependency lines are read from the first
        /// 1,000 lines of files no larger than 2 MB. Comments, section headers, and metadata keys are skipped
        /// before extracting package names.
        /// </remarks>
        /// <example>
        /// <code>
        /// ParsePython(file, frameworkSet, dependencyMap, buildSystemSet, cancellationToken);
        /// </code>
        /// </example>
        private void ParsePython(
            ProjectScanFile file,
            SortedSet<string> frameworks,
            SortedDictionary<string, SortedSet<string>> dependencies,
            SortedSet<string> buildSystems,
            CancellationToken cancellationToken)
        {
            var lowerName = Path.GetFileName(file.RelativePath).ToLowerInvariant();
            // Detect the Python build tool from project metadata markers.
            if (lowerName == "pyproject.toml")
            {
                if (FileContains(file, "[tool.poetry]", cancellationToken))
                {
                    buildSystems.Add("poetry");
                }

                if (FileContains(file, "[tool.hatch]", cancellationToken) || FileContains(file, "hatchling", cancellationToken))
                {
                    buildSystems.Add("hatch");
                }

                if (FileContains(file, "[tool.setuptools]", cancellationToken) || FileContains(file, "[project]", cancellationToken))
                {
                    buildSystems.Add("pip");
                }
            }
            else if (lowerName == "pipfile")
            {
                buildSystems.Add("pipenv");
            }
            else
            {
                buildSystems.Add("pip");
            }

            List<string> lines;
            try
            {
                // Read a bounded number of lines to keep parsing fast for large requirement sets.
                var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (file.Length > 2_000_000)
                {
                    return;
                }

                lines = File.ReadLines(path).Take(1000).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            // Lazily create the Python dependency set.
            if (!dependencies.TryGetValue("python", out var set))
            {
                set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                dependencies["python"] = set;
            }

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                // Skip blank lines, comments, and section headers.
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('['))
                {
                    continue;
                }

                string? candidate = null;
                if (lowerName == "requirements.txt")
                {
                    // Requirements lines start with the package name followed by version specifiers or extras.
                    candidate = line.Split(['=', '<', '>', '!', '~', '[', ';', ' '], 2)[0].Trim();
                }
                else if (lowerName == "pyproject.toml" || lowerName == "pipfile")
                {
                    // Match TOML-style key = value entries, allowing an optional leading quote.
                    var match = System.Text.RegularExpressions.Regex.Match(line, "^\"?([A-Za-z0-9_.\\-]+)\"?\\s*=");
                    if (match.Success)
                    {
                        candidate = match.Groups[1].Value;
                    }
                }

                // Filter out metadata keys and empty candidates.
                if (string.IsNullOrWhiteSpace(candidate) || candidate is "name" or "version" or "description" or "python")
                {
                    continue;
                }

                set.Add(candidate);
                var framework = FrameworkForPythonPackage(candidate);
                if (framework is not null)
                {
                    frameworks.Add(framework);
                }
            }
        }

        /// <summary>
        /// Maps a Python package name to a recognized framework or library display name.
        /// </summary>
        /// <param name="name">The Python package name to classify.</param>
        /// <returns>The framework name when recognized; otherwise <see langword="null"/>.</returns>
        /// <remarks>
        /// Matching is performed on the lower-invariant package name and covers common web frameworks,
        /// scientific computing libraries, and testing/machine-learning tooling.
        /// </remarks>
        /// <example>
        /// <code>
        /// var framework = FrameworkForPythonPackage("FastAPI"); // "FastAPI"
        /// </code>
        /// </example>
        private static string? FrameworkForPythonPackage(string name)
        {
            return name.ToLowerInvariant() switch
            {
                "django" => "Django",
                "flask" => "Flask",
                "fastapi" => "FastAPI",
                "numpy" => "NumPy",
                "pandas" => "pandas",
                "pytorch" or "torch" => "PyTorch",
                "tensorflow" => "TensorFlow",
                "scikit-learn" => "scikit-learn",
                "pytest" => "pytest",
                "transformers" => "Transformers",
                "langchain" => "LangChain",
                _ => null
            };
        }

        /// <summary>
        /// Parses dependency entries from a named TOML section in a file.
        /// </summary>
        /// <param name="file">The scanned TOML file.</param>
        /// <param name="section">The section name to read, for example <c>dependencies</c>.</param>
        /// <param name="ecosystem">The dependency map key under which parsed names are stored.</param>
        /// <param name="dependencies">The dependency map to populate.</param>
        /// <param name="cancellationToken">A cancellation token available for future cooperative checks.</param>
        /// <remarks>
        /// Files larger than 2 MB are skipped and only the first 2,000 lines are inspected. Section headers
        /// are matched case-insensitively. Comment lines and blank lines are skipped, and dependency names
        /// are extracted from the key portion before <c>=</c>. Dependency sets are only stored when non-empty.
        /// Unreadable files are ignored.
        /// </remarks>
        /// <example>
        /// <code>
        /// ParseTomlSectionDependencies(file, "dependencies", "cargo", dependencyMap, cancellationToken);
        /// </code>
        /// </example>
        private void ParseTomlSectionDependencies(
            ProjectScanFile file,
            string section,
            string ecosystem,
            SortedDictionary<string, SortedSet<string>> dependencies,
            CancellationToken cancellationToken)
        {
            try
            {
                var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (file.Length > 2_000_000)
                {
                    return;
                }

                var inSection = false;
                var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var raw in File.ReadLines(path).Take(2000))
                {
                    var line = raw.Trim();
                    // Track whether we are currently inside the requested TOML section.
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        inSection = line.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    // Skip content outside the section, blank lines, and comments.
                    if (!inSection || line.Length == 0 || line.StartsWith('#'))
                    {
                        continue;
                    }

                    // Extract the dependency key before the assignment operator.
                    var name = line.Split('=', 2)[0].Trim().Trim('"');
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        set.Add(name);
                    }
                }

                if (set.Count > 0)
                {
                    dependencies[ecosystem] = set;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore unreadable files.
            }
        }

        /// <summary>
        /// Parses require directives from a Go module file.
        /// </summary>
        /// <param name="file">The scanned go.mod file.</param>
        /// <param name="dependencies">The dependency map receiving module paths under the <c>go</c> key.</param>
        /// <param name="cancellationToken">A cancellation token available for future cooperative checks.</param>
        /// <remarks>
        /// The parser scans the first 2,000 lines and supports both single-line <c>require module version</c>
        /// directives and parenthesized <c>require ( ... )</c> blocks. Comment lines inside blocks are ignored,
        /// and the dependency set is only stored when non-empty. Unreadable files are ignored.
        /// </remarks>
        /// <example>
        /// <code>
        /// ParseGoMod(file, dependencyMap, cancellationToken);
        /// </code>
        /// </example>
        private void ParseGoMod(ProjectScanFile file, SortedDictionary<string, SortedSet<string>> dependencies, CancellationToken cancellationToken)
        {
            try
            {
                var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                var inBlock = false;
                foreach (var raw in File.ReadLines(path).Take(2000))
                {
                    var line = raw.Trim();
                    // Enter a multi-line require block.
                    if (line.StartsWith("require (", StringComparison.Ordinal))
                    {
                        inBlock = true;
                        continue;
                    }

                    // Exit the current require block.
                    if (inBlock && line == ")")
                    {
                        inBlock = false;
                        continue;
                    }

                    if (line.StartsWith("require ", StringComparison.Ordinal))
                    {
                        // Single-line form: require module version.
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2)
                        {
                            set.Add(parts[1]);
                        }
                    }
                    else if (inBlock && line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                    {
                        // Block form: module version (the first token is the module path).
                        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 1)
                        {
                            set.Add(parts[0]);
                        }
                    }
                }

                if (set.Count > 0)
                {
                    dependencies["go"] = set;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Ignore unreadable files.
            }
        }

        /// <summary>
        /// Checks whether the first 500 lines of a file contain a given substring.
        /// </summary>
        /// <param name="file">The scanned file to inspect.</param>
        /// <param name="text">The substring to search for using ordinal case-insensitive comparison.</param>
        /// <param name="cancellationToken">A cancellation token available for future cooperative checks.</param>
        /// <returns><see langword="true"/> when the text is found; otherwise <see langword="false"/>.</returns>
        /// <remarks>
        /// Any I/O or access failure is treated as a negative result. The line limit bounds the cost of
        /// inspecting potentially large manifest files.
        /// </remarks>
        /// <example>
        /// <code>
        /// var hasPoetry = FileContains(file, "[tool.poetry]", cancellationToken);
        /// </code>
        /// </example>
        private bool FileContains(ProjectScanFile file, string text, CancellationToken cancellationToken)
        {
            try
            {
                var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                return File.ReadLines(path).Take(500).Any(line => line.Contains(text, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Detects the version control system used by the project and extracts basic Git metadata.
        /// </summary>
        /// <returns>
        /// A <see cref="JsonObject"/> whose <c>type</c> is <c>git</c>, <c>mercurial</c>, <c>svn</c>,
        /// or <c>none</c>. Git results also include <c>root</c>, <c>branch</c>, and <c>head</c>.
        /// </returns>
        /// <remarks>
        /// Git detection supports both a <c>.git</c> directory and a <c>.git</c> file containing a
        /// <c>gitdir:</c> pointer, as used by worktrees and submodules. Branch and commit information is
        /// read from <c>HEAD</c> and the referenced ref file when available. All metadata read failures
        /// are ignored and produce null branch or commit values.
        /// </remarks>
        /// <example>
        /// <code>
        /// var vcs = DetectVcs();
        /// Console.WriteLine(vcs["type"]?.GetValue&lt;string&gt;());
        /// </code>
        /// </example>
        private JsonObject DetectVcs()
        {
            var gitPath = Path.Combine(_project.RootPath, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath))
            {
                var gitDir = gitPath;
                // A .git file points to the actual git directory (worktrees/submodules).
                if (File.Exists(gitPath))
                {
                    try
                    {
                        var content = File.ReadAllText(gitPath).Trim();
                        if (content.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                        {
                            var relative = content["gitdir:".Length..].Trim();
                            gitDir = Path.GetFullPath(Path.Combine(_project.RootPath, relative));
                        }
                    }
                    catch
                    {
                        // Keep default.
                    }
                }

                string? branch = null;
                string? commit = null;
                try
                {
                    var headFile = Path.Combine(gitDir, "HEAD");
                    if (File.Exists(headFile))
                    {
                        var head = File.ReadAllText(headFile).Trim();
                        if (head.StartsWith("ref:", StringComparison.Ordinal))
                        {
                            // Symbolic ref: resolve the branch name and read the commit from the ref file.
                            var reference = head["ref:".Length..].Trim();
                            branch = reference.StartsWith("refs/heads/", StringComparison.Ordinal)
                                ? reference["refs/heads/".Length..]
                                : reference;
                            var refPath = Path.Combine(gitDir, reference.Replace('/', Path.DirectorySeparatorChar));
                            if (File.Exists(refPath))
                            {
                                commit = File.ReadAllText(refPath).Trim();
                            }
                        }
                        else
                        {
                            // Detached HEAD: the file contents are the commit hash itself.
                            commit = head;
                            branch = "HEAD";
                        }
                    }
                }
                catch
                {
                    // Ignore malformed HEAD.
                }

                return new JsonObject
                {
                    ["type"] = "git",
                    ["root"] = gitDir,
                    ["branch"] = branch,
                    ["head"] = commit
                };
            }

            // Fallback detection for Mercurial and Subversion metadata directories.
            if (Directory.Exists(Path.Combine(_project.RootPath, ".hg")))
            {
                return new JsonObject { ["type"] = "mercurial" };
            }

            if (Directory.Exists(Path.Combine(_project.RootPath, ".svn")))
            {
                return new JsonObject { ["type"] = "svn" };
            }

            return new JsonObject { ["type"] = "none" };
        }

        /// <summary>
        /// Normalizes a relative path against a base directory using forward slashes.
        /// </summary>
        /// <param name="baseRelativeDirectory">The base directory relative to the project root; may be empty.</param>
        /// <param name="relativePath">The path to combine and normalize.</param>
        /// <returns>A normalized relative path with forward slashes and no leading <c>./</c> segments.</returns>
        /// <remarks>
        /// Backslashes in the base directory are converted to forward slashes before combining. Segment
        /// traversal removes <c>.</c> segments and collapses <c>..</c> against the preceding segment when
        /// possible, without producing paths that escape the project root.
        /// </remarks>
        /// <example>
        /// <code>
        /// var normalized = NormalizeRelativePath("src/App", "../Shared/Shared.csproj");
        /// // Result: "src/Shared/Shared.csproj"
        /// </code>
        /// </example>
        private static string NormalizeRelativePath(string baseRelativeDirectory, string relativePath)
        {
            // Combine the base directory and relative path, normalizing backslashes in the base.
            var combined = string.IsNullOrEmpty(baseRelativeDirectory)
                ? relativePath
                : baseRelativeDirectory.Replace('\\', '/') + "/" + relativePath;
            var parts = new List<string>();
            foreach (var part in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".")
                {
                    // Skip current-directory segments.
                    continue;
                }

                if (part == "..")
                {
                    // Collapse parent segments only when there is a preceding segment to pop.
                    if (parts.Count > 0)
                    {
                        parts.RemoveAt(parts.Count - 1);
                    }
                }
                else
                {
                    parts.Add(part);
                }
            }

            return string.Join('/', parts);
        }

        /// <summary>
        /// Creates a JSON object describing an individual context provider error.
        /// </summary>
        /// <param name="providerId">The descriptor identifier of the failing provider.</param>
        /// <param name="pluginId">The identifier of the plugin that owns the provider.</param>
        /// <param name="message">A human-readable diagnostic message.</param>
        /// <returns>A <see cref="JsonObject"/> with <c>providerId</c>, <c>pluginId</c>, and <c>message</c> properties.</returns>
        /// <remarks>
        /// Provider errors are collected in the snapshot so callers can diagnose permission denials,
        /// missing plugin contexts, timeouts, and provider exceptions without failing the whole request.
        /// </remarks>
        /// <example>
        /// <code>
        /// var error = ProviderError("demo.provider", "demo.plugin", "Timed out after 5000 ms.");
        /// </code>
        /// </example>
        private static JsonObject ProviderError(string providerId, string pluginId, string message)
        {
            return new JsonObject
            {
                ["providerId"] = providerId,
                ["pluginId"] = pluginId,
                ["message"] = message
            };
        }

        /// <summary>
        /// Converts a sequence of strings into a JSON array of string values.
        /// </summary>
        /// <param name="values">The string values to include in the array.</param>
        /// <returns>A <see cref="JsonArray"/> containing each input value in order.</returns>
        /// <remarks>
        /// This helper is used throughout baseline and provider metadata construction to produce
        /// consistent JSON arrays without relying on serializer-specific collection conversion.
        /// </remarks>
        /// <example>
        /// <code>
        /// var array = ToJsonArray(new[] { "src/", "README.md" });
        /// </code>
        /// </example>
        public static JsonArray ToJsonArray(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                array.Add(value);
            }

            return array;
        }
    }
}

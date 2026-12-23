using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.BuiltIn;
using AIO.Core.Configuration;
using AIO.Core.Logging;
using AIO.Core.Registries;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Eventing;
using AIO.Sdk.Execution;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Describes the lifecycle state of a discovered plugin within the host.
    /// </summary>
    /// <example>
    /// <code>
    /// PluginState state = PluginState.Active;
    /// </code>
    /// </example>
    public enum PluginState
    {
        /// <summary>
        /// The plugin manifest was discovered but processing has not yet begun.
        /// </summary>
        Discovered,

        /// <summary>
        /// The plugin was not loaded because loading is disabled or the plugin is not enabled.
        /// </summary>
        Skipped,

        /// <summary>
        /// The plugin is currently being loaded, validated and activated.
        /// </summary>
        Loading,

        /// <summary>
        /// The plugin loaded successfully and its contributions are registered.
        /// </summary>
        Active,

        /// <summary>
        /// The plugin failed discovery validation, dependency resolution or loading.
        /// </summary>
        Failed,

        /// <summary>
        /// The plugin was deactivated during shutdown and its instance has been released.
        /// </summary>
        Deactivated
    }

    /// <summary>
    /// Tracks the runtime state and loaded objects associated with a single plugin.
    /// </summary>
    /// <remarks>
    /// Instances are created by <see cref="PluginManager.LoadAllAsync"/> and mutated while the
    /// plugin transitions through loading, active and failed states. Mutable members are internal
    /// or private to the manager so external observers see a consistent, read-only view.
    /// </remarks>
    /// <example>
    /// <code>
    /// LoadedPlugin? plugin = manager.Get("demo.plugin");
    /// if (plugin is { State: PluginState.Active })
    /// {
    ///     Console.WriteLine(plugin.Manifest.Version);
    /// }
    /// </code>
    /// </example>
    public sealed class LoadedPlugin
    {
        /// <summary>
        /// Gets the normalized manifest that describes the plugin.
        /// </summary>
        public required PluginManifest Manifest { get; init; }

        /// <summary>
        /// Gets the discovery record containing canonical manifest and assembly paths.
        /// </summary>
        public required DiscoveredExtension Extension { get; init; }

        /// <summary>
        /// Gets the current lifecycle state of the plugin.
        /// </summary>
        public PluginState State { get; internal set; } = PluginState.Discovered;

        /// <summary>
        /// Gets the human-readable error or skip reason, when applicable.
        /// </summary>
        public string? Error { get; internal set; }

        /// <summary>
        /// Gets the machine-readable diagnostic code associated with <see cref="Error"/>.
        /// </summary>
        public string? ErrorCode { get; internal set; }

        /// <summary>
        /// Gets the UTC timestamp when the plugin assembly was loaded, if it was loaded.
        /// </summary>
        public DateTimeOffset? LoadedAt { get; internal set; }

        /// <summary>
        /// Gets the UTC timestamp when the plugin was activated, if activation succeeded.
        /// </summary>
        public DateTimeOffset? ActivatedAt { get; internal set; }

        /// <summary>
        /// Gets the bitmask of permissions declared by the plugin manifest.
        /// </summary>
        public AioPermission DeclaredPermissions { get; internal set; }

        /// <summary>
        /// Gets the evaluated manifest permission decision produced by the permission policy.
        /// </summary>
        public PermissionEvaluation? ManifestPermissions { get; internal set; }

        /// <summary>
        /// Gets the builder populated by the plugin during configuration.
        /// </summary>
        public PluginBuilder? Builder { get; internal set; }

        /// <summary>
        /// Gets the plugin context supplied to the plugin instance.
        /// </summary>
        public IPluginContext? Context { get; internal set; }

        /// <summary>
        /// Gets the instantiated plugin implementation.
        /// </summary>
        public IAioPlugin? Instance { get; internal set; }

        /// <summary>
        /// Gets or sets the collectible load context that owns the plugin assembly.
        /// </summary>
        internal PluginLoadContext? LoadContext { get; set; }
    }

    /// <summary>
    /// Discovers aio.plugin.json manifests and loads compatible managed extensions in dependency
    /// order. A failure in one plugin is captured as a diagnostic and never terminates the platform.
    /// </summary>
    /// <remarks>
    /// The manager enforces configuration-based enablement, SDK compatibility, dependency and
    /// version constraints, contribution validation, permission evaluation and plugin lifecycle.
    /// Shared state is guarded by a lock while loading itself executes asynchronously.
    /// </remarks>
    /// <example>
    /// <code>
    /// var manager = new PluginManager(storage, globalConfig, projectConfig, permissions, registries, project, logger);
    /// await manager.LoadAllAsync(cancellationToken);
    /// Console.WriteLine($"{manager.ActiveCount} plugins active");
    /// await manager.ShutdownAsync();
    /// </code>
    /// </example>
    public sealed class PluginManager
    {
        /// <summary>
        /// The global storage used to locate extension directories and per-plugin storage roots.
        /// </summary>
        private readonly GlobalStorage _storage;

        /// <summary>
        /// The global configuration providing plugin enablement, settings and runtime options.
        /// </summary>
        private readonly GlobalConfig _globalConfig;

        /// <summary>
        /// The project configuration providing enabled/disabled plugin lists and settings overrides.
        /// </summary>
        private readonly ProjectConfig _projectConfig;

        /// <summary>
        /// The runtime configuration snapshot captured from the global configuration at construction.
        /// </summary>
        private readonly RuntimeConfig _runtimeConfig;

        /// <summary>
        /// The permission policy used to evaluate plugin permissions and answer permission queries.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// The platform registries where validated plugin contributions are registered.
        /// </summary>
        private readonly PlatformRegistries _registries;

        /// <summary>
        /// The project context exposed to plugins through their <c>IPluginContext</c>.
        /// </summary>
        private readonly ProjectContext _project;

        /// <summary>
        /// The host logger used for plugin lifecycle and error reporting.
        /// </summary>
        private readonly AioLogger _logger;

        /// <summary>
        /// The shared event bus exposed to plugins and used for host lifecycle notifications.
        /// </summary>
        private readonly IEventBus _eventBus;

        /// <summary>
        /// Optional local plugin manifest, build output, or project paths loaded directly for development.
        /// </summary>
        private readonly IReadOnlyList<string> _developmentPluginPaths;

        /// <summary>
        /// The map of plugin identifier to loaded plugin state, compared case-insensitively.
        /// </summary>
        private readonly Dictionary<string, LoadedPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The diagnostics accumulated during discovery, configuration checks and loading.
        /// </summary>
        private readonly List<AioDiagnostic> _diagnostics = [];

        /// <summary>
        /// The synchronization object guarding <see cref="_plugins"/> and <see cref="_diagnostics"/>.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Indicates whether <see cref="LoadAllAsync"/> has already initiated a load pass.
        /// </summary>
        private bool _loaded;

        /// <summary>
        /// Initializes a new plugin manager with the specified host services and configuration.
        /// </summary>
        /// <param name="storage">The global storage that locates extension and plugin data directories.</param>
        /// <param name="globalConfig">The global configuration for plugin enablement, settings and runtime options.</param>
        /// <param name="projectConfig">The project configuration for plugin enablement and settings overrides.</param>
        /// <param name="permissions">The permission policy used to evaluate and enforce plugin permissions.</param>
        /// <param name="registries">The platform registries that receive plugin contributions.</param>
        /// <param name="project">The project context exposed to plugin instances.</param>
        /// <param name="logger">The host logger used for plugin diagnostics.</param>
        /// <param name="eventBus">The shared event bus exposed through plugin contexts; defaults to <see cref="AioEventBus.Shared"/>.</param>
        /// <param name="developmentPluginPaths">
        /// Optional local plugin manifest, build output, or project paths loaded directly for development.
        /// Development plugins are discovered from disk without installation and take precedence over installed
        /// plugins with the same identifier.
        /// </param>
        /// <remarks>
        /// The runtime configuration is read from <paramref name="globalConfig"/> once at construction.
        /// </remarks>
        /// <example>
        /// <code>
        /// var manager = new PluginManager(
        ///     storage, globalConfig, projectConfig, permissions, registries, project, logger);
        ///
        /// var devManager = new PluginManager(
        ///     storage, globalConfig, projectConfig, permissions, registries, project, logger,
        ///     developmentPluginPaths: ["./my-plugin/bin/Debug/net10.0"]);
        /// </code>
        /// </example>
        public PluginManager(
            GlobalStorage storage,
            GlobalConfig globalConfig,
            ProjectConfig projectConfig,
            PermissionPolicy permissions,
            PlatformRegistries registries,
            ProjectContext project,
            AioLogger logger,
            IEventBus? eventBus = null,
            IReadOnlyList<string>? developmentPluginPaths = null)
        {
            _storage = storage;
            _globalConfig = globalConfig;
            _projectConfig = projectConfig;
            _runtimeConfig = globalConfig.Runtime;
            _permissions = permissions;
            _registries = registries;
            _project = project;
            _logger = logger;
            _eventBus = eventBus ?? AioEventBus.Shared;
            _developmentPluginPaths = developmentPluginPaths ?? [];
        }

        /// <summary>
        /// Gets the shared event bus exposed to every loaded plugin.
        /// </summary>
        public IEventBus Events => _eventBus;

        /// <summary>
        /// Gets a snapshot of all discovered plugins sorted by plugin identifier.
        /// </summary>
        /// <remarks>Access is synchronized so callers receive copies safe to enumerate outside the lock.</remarks>
        public IReadOnlyList<LoadedPlugin> Plugins
        {
            get
            {
                lock (_gate)
                {
                    // Materialize a sorted snapshot while holding the lock.
                    return _plugins.Values.OrderBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
        }

        /// <summary>
        /// Gets a snapshot of all diagnostics emitted since the manager was created.
        /// </summary>
        /// <remarks>Access is synchronized so callers receive copies safe to enumerate outside the lock.</remarks>
        public IReadOnlyList<AioDiagnostic> Diagnostics
        {
            get
            {
                lock (_gate)
                {
                    // Copy the diagnostics list while holding the lock to avoid concurrent modification.
                    return _diagnostics.ToList();
                }
            }
        }

        /// <summary>
        /// Retrieves a loaded plugin by its identifier.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to look up (case-insensitive).</param>
        /// <returns>The matching plugin state, or <see langword="null"/> when no plugin with that identifier exists.</returns>
        /// <example>
        /// <code>
        /// LoadedPlugin? plugin = manager.Get("demo.plugin");
        /// </code>
        /// </example>
        public LoadedPlugin? Get(string pluginId)
        {
            lock (_gate)
            {
                return _plugins.TryGetValue(pluginId, out var plugin) ? plugin : null;
            }
        }

        /// <summary>
        /// Gets the number of plugins currently in the <see cref="PluginState.Active"/> state.
        /// </summary>
        public int ActiveCount => Plugins.Count(p => p.State == PluginState.Active);

        /// <summary>
        /// Loads the built-in <c>aio.core</c> plugin and registers its contributions directly with
        /// the platform registries. The built-in plugin has no external assembly and is always
        /// active.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the built-in contribution set fails registry validation.
        /// </exception>
        private void LoadBuiltInPlugin()
        {
            var builder = BuiltInPlugin.BuildContributions();
            var validationErrors = ValidateContributions(BuiltInPlugin.PluginId, builder);
            if (validationErrors.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Built-in plugin '{BuiltInPlugin.PluginId}' has invalid contributions: {string.Join(" ", validationErrors)}");
            }

            var manifest = BuiltInPlugin.CreateManifest(builder);
            var declared = BuiltInPlugin.DeclaredPermissions;
            var now = DateTimeOffset.UtcNow;
            var configuration = BuildConfiguration(BuiltInPlugin.PluginId);
            var context = new PluginContextImpl(
                BuiltInPlugin.PluginId,
                new PluginStorage(_storage.GetPluginStoragePath(BuiltInPlugin.PluginId)),
                _logger.ForPlugin(BuiltInPlugin.PluginId),
                _project,
                configuration,
                _permissions,
                _eventBus);
            var entry = new LoadedPlugin
            {
                Manifest = manifest,
                Extension = new DiscoveredExtension(
                    manifest,
                    $"built-in://{BuiltInPlugin.PluginId}/aio.plugin.json",
                    AppContext.BaseDirectory,
                    typeof(BuiltInPlugin).Assembly.Location),
                DeclaredPermissions = declared,
                ManifestPermissions = _permissions.Evaluate(
                    BuiltInPlugin.PluginId,
                    [declared],
                    [declared]),
                Builder = builder,
                Context = context,
                Instance = new BuiltInPlugin(),
                State = PluginState.Active,
                LoadedAt = now,
                ActivatedAt = now
            };

            _registries.Capabilities.Register(BuiltInPlugin.PluginId, builder.Capabilities, declared);
            _registries.Skills.Register(BuiltInPlugin.PluginId, builder.Skills);
            _registries.Categories.Register(BuiltInPlugin.PluginId, builder.Categories);
            _registries.FileTypes.Register(BuiltInPlugin.PluginId, builder.FileTypes, builder.FileHandlers, declared);
            _registries.Enrichers.Register(BuiltInPlugin.PluginId, builder.Enrichers, declared);
            _registries.ContextProviders.Register(BuiltInPlugin.PluginId, builder.ContextProviders, declared);
            _registries.Tools.Register(BuiltInPlugin.PluginId, builder.Tools, declared);
            _registries.Resources.Register(BuiltInPlugin.PluginId, builder.Resources, declared);

            lock (_gate)
            {
                _plugins[BuiltInPlugin.PluginId] = entry;
            }

            _logger.Log(
                AioLogLevel.Info,
                $"Activated built-in plugin {BuiltInPlugin.PluginId} {manifest.Version} " +
                $"({builder.Capabilities.Count} capabilities, {builder.Skills.Count} skills, {builder.Categories.Count} categories).",
                pluginId: BuiltInPlugin.PluginId);
        }

        /// <summary>
        /// Discovers, validates, orders and loads all eligible plugin extensions.
        /// </summary>
        /// <param name="cancellationToken">A token that cancels loading between plugins and during lifecycle calls.</param>
        /// <returns>A task that completes when loading of all eligible plugins has finished.</returns>
        /// <remarks>
        /// <para>
        /// Discovery issues are recorded as diagnostics. When runtime auto-loading is disabled every
        /// discovered plugin is marked <see cref="PluginState.Skipped"/>.
        /// </para>
        /// <para>
        /// Eligible plugins are selected from project enablement or all non-disabled plugins, filtered
        /// by SDK compatibility, ordered dependency-first and loaded one at a time. Any plugin failure
        /// is captured without aborting the remaining plugins.
        /// </para>
        /// </remarks>
        /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
        /// <example>
        /// <code>
        /// await manager.LoadAllAsync(cancellationToken);
        /// foreach (var diagnostic in manager.Diagnostics)
        /// {
        ///     Console.WriteLine($"{diagnostic.Code}: {diagnostic.Message}");
        /// }
        /// </code>
        /// </example>
        public async Task LoadAllAsync(CancellationToken cancellationToken = default)
        {
            // Loading is idempotent; subsequent calls are no-ops.
            if (_loaded)
            {
                return;
            }

            // Mark as loaded early to prevent concurrent or repeated load passes.
            _loaded = true;

            // The built-in core plugin is part of the host and always active, independent of
            // auto-load settings or installed extensions.
            LoadBuiltInPlugin();

            var discovery = DiscoverForLoad();

            // Record manifest and duplicate issues from discovery as diagnostics.
            foreach (var issue in discovery.Issues)
            {
                AddDiagnostic(issue);
            }

            var extensions = discovery.Extensions;

            // The built-in plugin id is reserved by the host; ignore any colliding extension.
            for (var i = extensions.Count - 1; i >= 0; i--)
            {
                var extension = extensions[i];
                if (!BuiltInPlugin.IsBuiltInPluginId(extension.Manifest.Id))
                {
                    continue;
                }

                extensions.RemoveAt(i);
                AddDiagnostic(new AioDiagnostic(
                    "warning",
                    "plugin_id_reserved",
                    $"Plugin '{extension.Manifest.Id}' at '{extension.ManifestPath}' uses a reserved built-in plugin id and was skipped.",
                    extension.Manifest.Id));
            }

            // Create a state entry for every discovered extension and parse declared permissions.
            foreach (var extension in extensions)
            {
                var declared = ParsePermissions(extension.Manifest.Permissions, extension.Manifest.Id, out _);
                lock (_gate)
                {
                    _plugins[extension.Manifest.Id] = new LoadedPlugin
                    {
                        Manifest = extension.Manifest,
                        Extension = extension,
                        DeclaredPermissions = declared
                    };
                }
            }

            // Respect the global runtime switch before evaluating individual plugin enablement.
            if (!_runtimeConfig.AutoLoadPlugins)
            {
                foreach (var plugin in Plugins)
                {
                    if (BuiltInPlugin.IsBuiltInPluginId(plugin.Manifest.Id))
                    {
                        continue;
                    }

                    MarkSkipped(plugin, "Plugin loading is disabled by runtime configuration.");
                }

                return;
            }

            // Index extensions by identifier for dependency lookups.
            var byId = extensions.ToDictionary(e => e.Manifest.Id, StringComparer.OrdinalIgnoreCase);

            // Local function: IsHardDisabled(id)
            // Checks whether a plugin is hard-disabled by global or project configuration.
            // Parameters:
            //   id - The plugin identifier to test.
            // Returns:
            //   true when the plugin is explicitly disabled; otherwise false.
            bool IsHardDisabled(string id)
            {
                // Global configuration can explicitly disable a plugin.
                if (_globalConfig.Plugins.TryGetValue(id, out var globalPlugin) && globalPlugin.Enabled == false)
                {
                    return true;
                }

                // Project configuration can also disable a plugin by identifier.
                return _projectConfig.DisabledPlugins.Contains(id, StringComparer.OrdinalIgnoreCase);
            }

            // Build the set of plugins selected for loading.
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var projectEnabled = _projectConfig.EnabledPlugins;
            if (projectEnabled.Count > 0)
            {
                // Project-level enablement selects the exact set, expanding required dependencies.
                foreach (var requested in projectEnabled)
                {
                    if (BuiltInPlugin.IsBuiltInPluginId(requested))
                    {
                        // The built-in plugin is always active and cannot be selected/loaded from disk.
                        continue;
                    }

                    if (!byId.ContainsKey(requested))
                    {
                        AddDiagnostic(new AioDiagnostic(
                            "warning",
                            "plugin_not_found",
                            $"Plugin '{requested}' is enabled in project configuration but is not installed.",
                            requested));
                        continue;
                    }

                    AddWithDependencies(requested, byId, targets, IsHardDisabled);
                }
            }
            else
            {
                // Without project selection, every installed plugin not hard-disabled is targeted.
                foreach (var extension in extensions)
                {
                    if (!IsHardDisabled(extension.Manifest.Id))
                    {
                        targets.Add(extension.Manifest.Id);
                    }
                }
            }

            // Mark every non-targeted plugin as skipped with the most specific reason.
            foreach (var plugin in Plugins)
            {
                var id = plugin.Manifest.Id;
                if (BuiltInPlugin.IsBuiltInPluginId(id) || targets.Contains(id))
                {
                    continue;
                }

                string reason;
                if (_globalConfig.Plugins.TryGetValue(id, out var gp) && gp.Enabled == false)
                {
                    reason = "Disabled by global configuration.";
                }
                else if (_projectConfig.DisabledPlugins.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    reason = "Disabled by project configuration.";
                }
                else
                {
                    reason = "Not enabled by project configuration.";
                }

                plugin.ErrorCode = "plugin_disabled";
                MarkSkipped(plugin, reason);
            }

            // SDK compatibility is checked before loading code.
            foreach (var id in targets.ToList())
            {
                var plugin = _plugins[id];
                if (!AioSdkInfo.IsCompatible(plugin.Manifest.SdkVersion, out var reason))
                {
                    MarkFailed(plugin, "sdk_incompatible", reason ?? "Incompatible SDK version.");
                    AddDiagnostic(new AioDiagnostic("warning", "sdk_incompatible", reason ?? "Incompatible SDK version.", id));
                    targets.Remove(id);
                }
            }

            // Order targets in dependency-first order and fail missing/cyclic dependencies.
            var order = ResolveOrder(targets, byId);

            // Load each plugin in resolved order, checking runtime dependencies first.
            foreach (var id in order)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var plugin = _plugins[id];

                // Find the first required dependency that is not loaded and active.
                var dependencyFailure = plugin.Manifest.Dependencies
                    .Where(d => !d.Optional)
                    .Select(d => (Dependency: d, Plugin: Get(d.Id)))
                    .FirstOrDefault(x => x.Plugin is null || x.Plugin.State != PluginState.Active);
                if (dependencyFailure.Dependency is not null)
                {
                    var detail = dependencyFailure.Plugin is null
                        ? "is not loaded"
                        : $"failed: {dependencyFailure.Plugin.Error ?? dependencyFailure.Plugin.State.ToString()}";
                    MarkFailed(plugin, "dependency_unavailable",
                        $"Dependency '{dependencyFailure.Dependency.Id}' {detail}.");
                    AddDiagnostic(new AioDiagnostic("warning", "dependency_unavailable", plugin.Error!, id));
                    continue;
                }

                await LoadOneAsync(plugin, cancellationToken);
            }
        }

        /// <summary>
        /// Adds a plugin and all of its transitive dependencies to the target set, skipping disabled plugins.
        /// </summary>
        /// <param name="id">The plugin identifier to add.</param>
        /// <param name="byId">The map of installed extensions keyed by identifier.</param>
        /// <param name="targets">The target set being populated; also prevents revisiting already-added plugins.</param>
        /// <param name="isHardDisabled">A predicate that reports whether a plugin is explicitly disabled.</param>
        /// <remarks>
        /// Optional dependencies that are not installed are ignored by the lookup. Disabled dependencies
        /// are simply not added; required-dependency failures are reported later during ordering.
        /// </remarks>
        private static void AddWithDependencies(
            string id,
            Dictionary<string, DiscoveredExtension> byId,
            HashSet<string> targets,
            Func<string, bool> isHardDisabled)
        {
            // Stop on cycles or previously added targets, disabled plugins, or unknown identifiers.
            if (targets.Contains(id) || isHardDisabled(id) || !byId.TryGetValue(id, out var extension))
            {
                return;
            }

            // Mark before recursing so cyclic dependencies terminate.
            targets.Add(id);

            // Pull in every declared dependency transitively.
            foreach (var dependency in extension.Manifest.Dependencies)
            {
                AddWithDependencies(dependency.Id, byId, targets, isHardDisabled);
            }
        }

        /// <summary>
        /// Computes a dependency-first load order and fails plugins with missing, disabled, failed or cyclic dependencies.
        /// </summary>
        /// <param name="targets">The set of plugin identifiers selected for loading.</param>
        /// <param name="byId">The map of installed extensions keyed by identifier.</param>
        /// <returns>The identifiers of successfully ordered plugins, with dependencies before dependents.</returns>
        /// <remarks>
        /// Uses a depth-first traversal with three-state tracking: unvisited, visiting and done, plus a
        /// failed state. Version constraints on required dependencies are checked after dependency traversal.
        /// </remarks>
        private List<string> ResolveOrder(
            HashSet<string> targets,
            Dictionary<string, DiscoveredExtension> byId)
        {
            // 0 = unvisited, 1 = visiting, 2 = done, 3 = failed
            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var stack = new List<string>();

            // Local function: Visit(id)
            // Recursively visits a plugin and its dependencies, appending it to the order after its
            // dependencies have been appended. Returns true when the plugin and its required
            // dependencies resolved successfully; otherwise returns false.
            bool Visit(string id)
            {
                var plugin = _plugins[id];
                if (state.TryGetValue(id, out var current))
                {
                    // Already fully processed: nothing more to do.
                    if (current == 2)
                    {
                        return true;
                    }

                    // Already failed: propagate failure without re-reporting.
                    if (current == 3)
                    {
                        return false;
                    }

                    // Visiting state reached again indicates a dependency cycle.
                    if (current == 1)
                    {
                        // Slice the active stack from the cycle entry and close the loop for the message.
                        var start = stack.FindIndex(s => string.Equals(s, id, StringComparison.OrdinalIgnoreCase));
                        var cycle = stack.Skip(Math.Max(start, 0)).Append(id).ToList();

                        // Mark every distinct member of the cycle as failed with the cycle path.
                        foreach (var cycleId in cycle.Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            MarkFailed(_plugins[cycleId], "dependency_cycle",
                                $"Circular plugin dependency detected: {string.Join(" -> ", cycle)}");
                            state[cycleId] = 3;
                        }

                        return false;
                    }
                }

                // Mark the plugin as visiting and push it onto the active stack.
                state[id] = 1;
                stack.Add(id);

                foreach (var dependency in plugin.Manifest.Dependencies)
                {
                    var dependencyId = dependency.Id;

                    // Built-in host plugins are always loaded and satisfy dependency declarations.
                    if (BuiltInPlugin.IsBuiltInPluginId(dependencyId))
                    {
                        var builtInVersion = _plugins[dependencyId].Manifest.Version;
                        if (!dependency.Optional && !VersionSatisfies(dependency.Version, builtInVersion))
                        {
                            MarkFailed(plugin, "dependency_version",
                                $"Dependency '{dependencyId}' version {builtInVersion} does not satisfy '{dependency.Version}'.");
                            state[id] = 3;
                            stack.RemoveAt(stack.Count - 1);
                            return false;
                        }

                        continue;
                    }

                    // Missing dependency: optional ones are skipped, required ones fail the plugin.
                    if (!byId.ContainsKey(dependencyId))
                    {
                        if (dependency.Optional)
                        {
                            continue;
                        }

                        MarkFailed(plugin, "dependency_missing", $"Required dependency '{dependencyId}' is not installed.");
                        state[id] = 3;
                        stack.RemoveAt(stack.Count - 1);
                        return false;
                    }

                    // Disabled dependency: optional ones are skipped, required ones fail the plugin.
                    if (!targets.Contains(dependencyId))
                    {
                        if (dependency.Optional)
                        {
                            continue;
                        }

                        MarkFailed(plugin, "dependency_disabled",
                            $"Required dependency '{dependencyId}' is disabled by configuration.");
                        state[id] = 3;
                        stack.RemoveAt(stack.Count - 1);
                        return false;
                    }

                    // Recursively resolve the dependency.
                    if (!Visit(dependencyId))
                    {
                        // A failed dependency only blocks the plugin when the dependency is required.
                        if (!dependency.Optional)
                        {
                            MarkFailed(plugin, "dependency_failed",
                                $"Required dependency '{dependencyId}' could not be loaded.");
                            state[id] = 3;
                            stack.RemoveAt(stack.Count - 1);
                            return false;
                        }
                    }
                    else
                    {
                        // Verify the dependency version satisfies the declared constraint for required dependencies.
                        var dependencyVersion = _plugins[dependencyId].Manifest.Version;
                        if (!dependency.Optional && !VersionSatisfies(dependency.Version, dependencyVersion))
                        {
                            MarkFailed(plugin, "dependency_version",
                                $"Dependency '{dependencyId}' version {dependencyVersion} does not satisfy '{dependency.Version}'.");
                            state[id] = 3;
                            stack.RemoveAt(stack.Count - 1);
                            return false;
                        }
                    }
                }

                // Success: pop from the active stack, mark done and append after all dependencies.
                stack.RemoveAt(stack.Count - 1);
                state[id] = 2;
                order.Add(id);
                return true;
            }

            // Traverse targets deterministically, skipping ones already marked failed during earlier checks.
            foreach (var id in targets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!pluginFailed(id))
                {
                    Visit(id);
                }
            }

            // Local function: pluginFailed(id)
            // Checks whether the plugin state for an identifier is already marked failed.
            // Parameters:
            //   id - The plugin identifier to inspect.
            // Returns:
            //   true when the plugin is in the failed state; otherwise false.
            bool pluginFailed(string id) => _plugins[id].State == PluginState.Failed;

            return order;
        }

        /// <summary>
        /// Loads, validates, activates and registers a single plugin.
        /// </summary>
        /// <param name="entry">The plugin state entry to populate.</param>
        /// <param name="cancellationToken">A token that cancels loading and lifecycle initialization.</param>
        /// <returns>A task that completes when loading either succeeds or fails with captured diagnostics.</returns>
        /// <remarks>
        /// Any exception other than <see cref="OutOfMemoryException"/> is captured as a diagnostic,
        /// the plugin is marked failed and partial state is cleaned up through
        /// <see cref="CleanupFailedAsync"/>. Lifecycle initialization and activation share a 30-second
        /// timeout linked to <paramref name="cancellationToken"/>.
        /// </remarks>
        private async Task LoadOneAsync(LoadedPlugin entry, CancellationToken cancellationToken)
        {
            var id = entry.Manifest.Id;
            entry.State = PluginState.Loading;

            // Track partially constructed resources so failure cleanup can release them.
            PluginLoadContext? loadContext = null;
            IAioPlugin? instance = null;
            bool lifecycleInitialized = false;
            IPluginContext? context = null;

            try
            {
                // Load the plugin assembly into its own collectible context.
                loadContext = new PluginLoadContext(entry.Extension.AssemblyPath);
                entry.LoadContext = loadContext;
                var assembly = loadContext.LoadFromAssemblyPath(entry.Extension.AssemblyPath);

                // Locate the entry type, either explicitly declared or discovered by convention.
                var pluginType = ResolvePluginType(assembly, entry.Manifest);
                if (pluginType is null)
                {
                    throw new InvalidOperationException(
                        $"No IAioPlugin implementation was found in '{Path.GetFileName(entry.Extension.AssemblyPath)}'.");
                }

                // Construct the plugin instance and ensure it implements the contract.
                instance = Activator.CreateInstance(pluginType) as IAioPlugin
                    ?? throw new InvalidOperationException($"Type '{pluginType.FullName}' could not be constructed as IAioPlugin.");

                // Let the plugin declare its contributions before validation and registration.
                var builder = new PluginBuilder();
                instance.Configure(builder);

                // Validate contributions before lifecycle activation so invalid plugins never run.
                var validationErrors = ValidateContributions(id, builder);
                if (validationErrors.Count > 0)
                {
                    MarkFailed(entry, "plugin_contribution_invalid", string.Join(" ", validationErrors));
                    AddDiagnostic(new AioDiagnostic("error", "plugin_contribution_invalid", entry.Error!, id));
                    await PublishLifecycleAsync(entry, "failed", cancellationToken, entry.ErrorCode, entry.Error);
                    await CleanupFailedAsync(entry, instance, context, loadContext, deactivate: false);
                    return;
                }

                // Build merged configuration and isolated storage for the plugin context.
                var configuration = BuildConfiguration(id);
                var storage = new PluginStorage(_storage.GetPluginStoragePath(id));
                context = new PluginContextImpl(id, storage, _logger.ForPlugin(id), _project, configuration, _permissions, _eventBus);

                // Evaluate the declared permissions against the permission policy.
                entry.ManifestPermissions = _permissions.Evaluate(id, [entry.DeclaredPermissions], [entry.DeclaredPermissions]);

                // Run lifecycle initialization and activation with a bounded timeout.
                if (instance is IAioPluginLifecycle lifecycle)
                {
                    using var initCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    initCts.CancelAfter(TimeSpan.FromSeconds(30));
                    try
                    {
                        await lifecycle.InitializeAsync(context, initCts.Token);
                        lifecycleInitialized = true;
                        await lifecycle.ActivateAsync(initCts.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Distinguish an internal init timeout from caller-requested cancellation.
                        throw new TimeoutException("Plugin lifecycle initialization timed out after 30 seconds.");
                    }
                }

                // Commit registrations only after validation and lifecycle activation succeed.
                _registries.Capabilities.Register(id, builder.Capabilities, entry.DeclaredPermissions);
                _registries.Skills.Register(id, builder.Skills);
                _registries.Categories.Register(id, builder.Categories);
                _registries.FileTypes.Register(id, builder.FileTypes, builder.FileHandlers, entry.DeclaredPermissions);
                _registries.Enrichers.Register(id, builder.Enrichers, entry.DeclaredPermissions);
                _registries.ContextProviders.Register(id, builder.ContextProviders, entry.DeclaredPermissions);
                _registries.Tools.Register(id, builder.Tools, entry.DeclaredPermissions);
                _registries.Resources.Register(id, builder.Resources, entry.DeclaredPermissions);

                // Publish the fully initialized plugin state.
                entry.Instance = instance;
                entry.Builder = builder;
                entry.Context = context;
                entry.State = PluginState.Active;
                entry.Error = null;
                entry.ErrorCode = null;
                entry.LoadedAt = DateTimeOffset.UtcNow;
                entry.ActivatedAt = DateTimeOffset.UtcNow;
                _logger.Log(AioLogLevel.Info,
                    $"Activated plugin {id} {entry.Manifest.Version} " +
                    $"({builder.Capabilities.Count} capabilities, {builder.Skills.Count} skills, " +
                    $"{builder.FileTypes.Count} file types, {builder.Enrichers.Count} enrichers).",
                    pluginId: id);
                await PublishLifecycleAsync(entry, "activated", cancellationToken);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Capture the failure without terminating the host or other plugins.
                MarkFailed(entry, "plugin_load_failed", $"{ex.GetType().Name}: {ex.Message}");
                AddDiagnostic(new AioDiagnostic("error", "plugin_load_failed",
                    $"Plugin '{id}' failed to load: {ex.GetType().Name}: {ex.Message}", id));
                _logger.Log(AioLogLevel.Error, $"Plugin '{id}' failed to load.", ex, id);
                await CleanupFailedAsync(entry, instance, context, loadContext, deactivate: lifecycleInitialized);
                await PublishLifecycleAsync(entry, "failed", CancellationToken.None, entry.ErrorCode, entry.Error);
            }
        }

        /// <summary>
        /// Publishes a generic plugin lifecycle notification to subscribers on the shared event bus.
        /// </summary>
        /// <param name="entry">The plugin whose lifecycle changed.</param>
        /// <param name="status">The lifecycle status: activated, deactivated, installed, or failed.</param>
        /// <param name="cancellationToken">A token that cancels publication.</param>
        /// <param name="errorCode">An optional machine-readable error code.</param>
        /// <param name="error">An optional human-readable error.</param>
        /// <returns>A task that completes once delivery has been attempted.</returns>
        /// <remarks>
        /// Subscriber failures are logged and swallowed so a faulty subscriber cannot prevent plugin
        /// activation, deactivation or cleanup.
        /// </remarks>
        private async Task PublishLifecycleAsync(
            LoadedPlugin entry,
            string status,
            CancellationToken cancellationToken,
            string? errorCode = null,
            string? error = null)
        {
            try
            {
                await _eventBus.PublishAsync(new PluginLifecycleEvent
                {
                    SourcePluginId = "aio-mcp",
                    PluginId = entry.Manifest.Id,
                    PluginVersion = entry.Manifest.Version,
                    Status = status,
                    ErrorCode = errorCode,
                    Error = error
                }, cancellationToken);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.Log(AioLogLevel.Warning,
                    $"One or more subscribers failed while handling lifecycle event '{status}' for plugin '{entry.Manifest.Id}': {ex.Message}",
                    pluginId: entry.Manifest.Id);
            }
        }

        /// <summary>
        /// Releases partially initialized plugin resources after a failed load.
        /// </summary>
        /// <param name="entry">The failed plugin state entry to clear.</param>
        /// <param name="instance">The partially constructed plugin instance, if any.</param>
        /// <param name="context">The plugin context created for the plugin, if any.</param>
        /// <param name="loadContext">The collectible load context hosting the plugin assembly, if any.</param>
        /// <param name="deactivate">When <see langword="true"/>, invokes lifecycle deactivation with a short timeout before unloading.</param>
        /// <returns>A task that completes when cleanup has finished.</returns>
        /// <remarks>
        /// Both deactivation and unload failures are swallowed and logged at warning level where possible
        /// so cleanup never masks the original load failure.
        /// </remarks>
        private async Task CleanupFailedAsync(
            LoadedPlugin entry,
            IAioPlugin? instance,
            IPluginContext? context,
            PluginLoadContext? loadContext,
            bool deactivate)
        {
            // Deactivate only if initialization succeeded and the caller requested it.
            if (deactivate && instance is IAioPluginLifecycle lifecycle)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await lifecycle.DeactivateAsync(cts.Token);
                }
                catch (Exception ex)
                {
                    // Deactivation exceptions must not prevent releasing references and unloading.
                    _logger.Log(AioLogLevel.Warning,
                        $"Plugin '{entry.Manifest.Id}' threw during deactivation cleanup: {ex.Message}",
                        pluginId: entry.Manifest.Id);
                }
            }

            // Drop references so the collectible load context can be reclaimed by the runtime.
            entry.Instance = null;
            entry.Builder = null;
            entry.Context = null;
            entry.LoadContext = null;

            try
            {
                loadContext?.Unload();
            }
            catch
            {
                // Unload failures are non-fatal.
            }
        }

        /// <summary>
        /// Validates all contributions declared by a plugin against their target registries.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the contributions.</param>
        /// <param name="builder">The builder populated by the plugin's configuration method.</param>
        /// <returns>A list of validation error messages; empty when all contributions are valid.</returns>
        /// <remarks>
        /// Validation covers capabilities, skills, categories, file types and handlers, enrichers,
        /// context providers, tools (including reserved tool names) and resources.
        /// </remarks>
        private IReadOnlyList<string> ValidateContributions(string pluginId, PluginBuilder builder)
        {
            var errors = new List<string>();

            // Official plugin discovery is a host-internal aio.core feature. Never allow third-party
            // plugins to claim its capability/skill ids or namespace even if load order changes.
            if (!BuiltInPlugin.IsBuiltInPluginId(pluginId))
            {
                foreach (var capability in builder.Capabilities)
                {
                    if (BuiltInPlugin.IsHostReservedCapabilityId(capability.Descriptor.Id))
                    {
                        errors.Add(
                            $"Capability '{capability.Descriptor.Id}' from plugin '{pluginId}' uses the host-reserved " +
                            "aio.plugin.official.* namespace; official plugin discovery is only available to the built-in aio.core plugin.");
                    }
                }

                foreach (var skill in builder.Skills)
                {
                    if (BuiltInPlugin.IsHostReservedSkillId(skill.Descriptor.Id))
                    {
                        errors.Add(
                            $"Skill '{skill.Descriptor.Id}' from plugin '{pluginId}' uses a host-reserved official " +
                            "plugin discovery id/prefix; this functionality is only available to the built-in aio.core plugin.");
                    }
                }

                foreach (var category in builder.Categories)
                {
                    if (string.Equals(category.Descriptor.Id, "aio.official-plugins", StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add(
                            $"Category '{category.Descriptor.Id}' from plugin '{pluginId}' is reserved for the built-in aio.core official plugin discovery feature.");
                    }
                }
            }

            // Aggregate validation errors from every registry so all problems are reported together.
            errors.AddRange(_registries.Capabilities.Validate(pluginId, builder.Capabilities));
            errors.AddRange(_registries.Skills.Validate(pluginId, builder.Skills));
            errors.AddRange(_registries.Categories.Validate(pluginId, builder.Categories));
            errors.AddRange(_registries.FileTypes.Validate(pluginId, builder.FileTypes, builder.FileHandlers));
            errors.AddRange(_registries.Enrichers.Validate(pluginId, builder.Enrichers));
            errors.AddRange(_registries.ContextProviders.Validate(pluginId, builder.ContextProviders));
            errors.AddRange(_registries.Tools.Validate(pluginId, builder.Tools, _registries.ReservedToolNames));
            errors.AddRange(_registries.Resources.Validate(pluginId, builder.Resources));
            return errors;
        }

        /// <summary>
        /// Resolves the concrete <see cref="IAioPlugin"/> implementation type from a plugin assembly.
        /// </summary>
        /// <param name="assembly">The loaded plugin assembly to inspect.</param>
        /// <param name="manifest">The plugin manifest that may specify an explicit entry type name.</param>
        /// <returns>The plugin implementation type, or <see langword="null"/> when none can be resolved.</returns>
        /// <remarks>
        /// When <see cref="PluginManifest.EntryType"/> is set, only that exact type is accepted if it is
        /// non-abstract and assignable to <see cref="IAioPlugin"/>. Otherwise the first concrete class
        /// implementing <see cref="IAioPlugin"/> in ordinal type-name order is selected.
        /// </remarks>
        private Type? ResolvePluginType(Assembly assembly, PluginManifest manifest)
        {
            // Explicit entry type takes precedence and must satisfy the plugin contract.
            if (!string.IsNullOrWhiteSpace(manifest.EntryType))
            {
                var type = assembly.GetType(manifest.EntryType, throwOnError: false);
                return type is not null &&
                       !type.IsAbstract &&
                       typeof(IAioPlugin).IsAssignableFrom(type)
                    ? type
                    : null;
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                // Tolerate partially loadable assemblies by using the types that did load.
                types = ex.Types.Where(t => t is not null).Select(t => t!).ToArray();
            }

            // Fall back to convention: first concrete IAioPlugin class sorted by full name for determinism.
            return types
                .Where(t => !t.IsAbstract && t.IsClass && typeof(IAioPlugin).IsAssignableFrom(t))
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .FirstOrDefault();
        }

        /// <summary>
        /// Builds the effective JSON configuration for a plugin by merging global and project settings.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin whose settings should be merged.</param>
        /// <returns>A cloned JSON object element containing the merged configuration.</returns>
        /// <remarks>Project settings override global settings at the object-property level.</remarks>
        private JsonElement BuildConfiguration(string pluginId)
        {
            JsonObject? globalSettings = null;
            if (_globalConfig.Plugins.TryGetValue(pluginId, out var globalPlugin))
            {
                globalSettings = globalPlugin.Settings;
            }

            // Project-level settings take precedence over global settings during the merge.
            var projectSettings = _projectConfig.GetPluginSettings(pluginId);
            var merged = JsonUtil.MergeObjects(globalSettings, projectSettings) as JsonObject ?? new JsonObject();
            return JsonSerializer.SerializeToElement(merged, AioJson.Options);
        }

        /// <summary>
        /// Deactivates all active plugins in reverse activation order and unloads their load contexts.
        /// </summary>
        /// <returns>A task that completes when all eligible plugins have been deactivated and unloaded.</returns>
        /// <remarks>
        /// Each deactivation is bounded by a 10-second timeout. Deactivation exceptions are logged and
        /// swallowed so remaining plugins are still shut down. All plugin load contexts are unloaded
        /// after deactivation completes.
        /// </remarks>
        /// <example>
        /// <code>
        /// await manager.ShutdownAsync();
        /// </code>
        /// </example>
        public async Task ShutdownAsync()
        {
            // Shut down active plugins newest-first, matching typical LIFO lifecycle expectations.
            var active = Plugins
                .Where(p => p.State == PluginState.Active)
                .OrderByDescending(p => p.ActivatedAt ?? DateTimeOffset.MinValue)
                .ToList();

            foreach (var plugin in active)
            {
                if (plugin.Instance is IAioPluginLifecycle lifecycle)
                {
                    try
                    {
                        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await lifecycle.DeactivateAsync(cts.Token);
                    }
                    catch (Exception ex)
                    {
                        // A failing plugin must not block shutdown of the others.
                        _logger.Log(AioLogLevel.Warning,
                            $"Plugin '{plugin.Manifest.Id}' failed during deactivation: {ex.Message}",
                            pluginId: plugin.Manifest.Id);
                    }
                }

                // Mark deactivated, notify subscribers, then drop references regardless of outcome.
                plugin.State = PluginState.Deactivated;
                await PublishLifecycleAsync(plugin, "deactivated", CancellationToken.None);
                plugin.Instance = null;
                plugin.Builder = null;
                plugin.Context = null;
            }

            // Unload every remaining load context after all plugins are deactivated.
            foreach (var plugin in Plugins)
            {
                var loadContext = plugin.LoadContext;
                plugin.LoadContext = null;
                try
                {
                    loadContext?.Unload();
                }
                catch
                {
                    // Ignore unload issues during shutdown.
                }
            }
        }

        /// <summary>
        /// Combines installed extension discovery with any development plugin paths, giving development plugins
        /// precedence when identifiers collide.
        /// </summary>
        /// <returns>The merged extension discovery result used by <see cref="LoadAllAsync"/>.</returns>
        /// <remarks>
        /// Local development plugins are not copied into storage; they are discovered directly from the paths
        /// supplied at startup and replace any installed extension with the same plugin identifier.
        /// </remarks>
        /// <example>
        /// <code>
        /// var discovery = DiscoverForLoad();
        /// foreach (var extension in discovery.Extensions)
        /// {
        ///     Console.WriteLine(extension.Manifest.Id);
        /// }
        /// </code>
        /// </example>
        private ExtensionDiscoveryResult DiscoverForLoad()
        {
            var result = DiscoverExtensions(_storage.ExtensionsPath, _logger);
            if (_developmentPluginPaths.Count == 0)
            {
                return result;
            }

            var development = DiscoverDevelopmentExtensions(_developmentPluginPaths, _logger);
            foreach (var extension in development.Extensions)
            {
                result.Extensions.RemoveAll(existing =>
                    string.Equals(existing.Manifest.Id, extension.Manifest.Id, StringComparison.OrdinalIgnoreCase));
                result.Extensions.Add(extension);
            }

            result.Issues.AddRange(development.Issues);
            result.Extensions.Sort((left, right) =>
                string.Compare(left.Manifest.Id, right.Manifest.Id, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// Discovers local development plugin extensions from manifest files, build output directories,
        /// or plugin project directories.
        /// </summary>
        /// <param name="paths">The local manifest, output, or project paths to scan.</param>
        /// <param name="logger">Optional logger for manifest parse warnings.</param>
        /// <returns>The discovered local extensions and any path or manifest diagnostics.</returns>
        /// <remarks>
        /// A project directory with a <c>bin</c> folder is scanned through its build output first so stale
        /// source-level manifests do not interfere. A direct manifest file selects only that manifest.
        /// </remarks>
        /// <example>
        /// <code>
        /// var discovery = DiscoverDevelopmentExtensions(
        ///     ["./my-plugin/Source", "./other/plugin/bin/Debug/net10.0"],
        ///     logger);
        /// </code>
        /// </example>
        private static ExtensionDiscoveryResult DiscoverDevelopmentExtensions(
            IReadOnlyList<string> paths,
            AioLogger? logger)
        {
            var result = new ExtensionDiscoveryResult();
            var seenManifests = new HashSet<string>(StringComparer.Ordinal);
            var byId = new Dictionary<string, DiscoveredExtension>(StringComparer.OrdinalIgnoreCase);

            void Merge(ExtensionDiscoveryResult discovery)
            {
                foreach (var extension in discovery.Extensions)
                {
                    if (seenManifests.Add(extension.ManifestPath))
                    {
                        byId[extension.Manifest.Id] = extension;
                    }
                }

                result.Issues.AddRange(discovery.Issues);
            }

            foreach (var rawPath in paths)
            {
                var path = Path.GetFullPath(rawPath);

                if (File.Exists(path))
                {
                    if (!path.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Issues.Add(new AioDiagnostic(
                            "error",
                            "development_plugin_invalid",
                            $"Development plugin path '{path}' must be a *.plugin.json manifest or a directory."));
                        continue;
                    }

                    var discovery = DiscoverExtensions(Path.GetDirectoryName(path)!, logger);
                    foreach (var extension in discovery.Extensions)
                    {
                        if (string.Equals(extension.ManifestPath, path, StringComparison.Ordinal) &&
                            seenManifests.Add(extension.ManifestPath))
                        {
                            byId[extension.Manifest.Id] = extension;
                        }
                    }

                    result.Issues.AddRange(discovery.Issues);
                    continue;
                }

                if (!Directory.Exists(path))
                {
                    result.Issues.Add(new AioDiagnostic(
                        "error",
                        "development_plugin_not_found",
                        $"Development plugin path '{path}' was not found."));
                    continue;
                }

                var bin = Path.Combine(path, "bin");
                if (Directory.Exists(bin))
                {
                    var binDiscovery = DiscoverExtensions(bin, logger);
                    if (binDiscovery.Extensions.Count > 0)
                    {
                        Merge(binDiscovery);
                        continue;
                    }
                }

                // For repository or solution directories, prefer nested build output folders so
                // source-level manifests without a next-to-manifest assembly do not create noise.
                var nestedBins = new List<string>();
                try
                {
                    foreach (var nestedBin in Directory.EnumerateDirectories(path, "bin", SearchOption.AllDirectories))
                    {
                        nestedBins.Add(nestedBin);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // Ignore unreadable subdirectories during development discovery.
                }

                var mergedNested = false;
                foreach (var nestedBin in nestedBins)
                {
                    var binDiscovery = DiscoverExtensions(nestedBin, logger);
                    if (binDiscovery.Extensions.Count > 0)
                    {
                        Merge(binDiscovery);
                        mergedNested = true;
                    }
                }

                if (mergedNested)
                {
                    continue;
                }

                Merge(DiscoverExtensions(path, logger));
            }

            result.Extensions.AddRange(byId.Values.OrderBy(e => e.Manifest.Id, StringComparer.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// Scans an extensions directory for plugin manifests, validates them and resolves duplicates by highest version.
        /// </summary>
        /// <param name="extensionsPath">The root directory to search recursively for <c>*.plugin.json</c> manifests.</param>
        /// <param name="logger">An optional logger that receives warnings for invalid manifests.</param>
        /// <returns>An <see cref="ExtensionDiscoveryResult"/> containing unique extensions and discovery diagnostics.</returns>
        /// <remarks>
        /// <para>
        /// Each manifest is deserialized, validated for a non-blank safe identifier and has its entry
        /// assembly resolved and confined to the manifest directory. Invalid manifests become error
        /// diagnostics rather than terminating discovery.
        /// </para>
        /// <para>
        /// When multiple manifests declare the same identifier, the highest version wins and the others
        /// are reported as shadowed duplicates.
        /// </para>
        /// </remarks>
        /// <example>
        /// <code>
        /// ExtensionDiscoveryResult result = PluginManager.DiscoverExtensions("/plugins", logger);
        /// foreach (DiscoveredExtension extension in result.Extensions)
        /// {
        ///     Console.WriteLine($"{extension.Manifest.Id} {extension.Manifest.Version}");
        /// }
        /// </code>
        /// </example>
        public static ExtensionDiscoveryResult DiscoverExtensions(string extensionsPath, AioLogger? logger = null)
        {
            var result = new ExtensionDiscoveryResult();
            if (!Directory.Exists(extensionsPath))
            {
                return result;
            }

            var candidates = new List<DiscoveredExtension>();

            // Enumerate manifests deterministically so diagnostics are reproducible.
            foreach (var manifestPath in Directory.EnumerateFiles(extensionsPath, "*.plugin.json", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                try
                {
                    var json = File.ReadAllText(manifestPath);
                    var manifest = JsonSerializer.Deserialize<PluginManifest>(json, AioJson.Options)
                        ?? throw new JsonException("Manifest is empty.");
                    if (string.IsNullOrWhiteSpace(manifest.Id))
                    {
                        throw new JsonException("Manifest is missing 'id'.");
                    }

                    // Validate the identifier early so unsafe or malformed ids are rejected during discovery.
                    GlobalStorage.SanitizePluginId(manifest.Id);
                    if (manifest.Dependencies is null)
                    {
                        manifest.Dependencies = [];
                    }

                    // Resolve and validate the entry assembly path relative to the manifest directory.
                    var directory = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
                    var assemblyPath = ResolveAssemblyPath(manifest, manifestPath, directory);
                    candidates.Add(new DiscoveredExtension(manifest, Path.GetFullPath(manifestPath), directory, assemblyPath));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Report invalid manifests as diagnostics and continue scanning remaining files.
                    result.Issues.Add(new AioDiagnostic(
                        "error",
                        "manifest_invalid",
                        $"Failed to read plugin manifest '{manifestPath}': {ex.Message}"));
                    logger?.Log(AioLogLevel.Warning, $"Invalid plugin manifest '{manifestPath}': {ex.Message}");
                }
            }

            // Deduplicate by plugin identifier, keeping the highest version and reporting the rest.
            foreach (var group in candidates.GroupBy(c => c.Manifest.Id, StringComparer.OrdinalIgnoreCase))
            {
                var ordered = group
                    .OrderByDescending(c => c.Manifest.Version, Comparer<string>.Create(CompareVersions))
                    .ThenBy(c => c.ManifestPath, StringComparer.Ordinal)
                    .ToList();
                result.Extensions.Add(ordered[0]);
                foreach (var duplicate in ordered.Skip(1))
                {
                    result.Issues.Add(new AioDiagnostic(
                        "warning",
                        "duplicate_plugin",
                        $"Plugin '{duplicate.Manifest.Id}' version {duplicate.Manifest.Version} at '{duplicate.ManifestPath}' " +
                        $"is shadowed by version {ordered[0].Manifest.Version} at '{ordered[0].ManifestPath}'.",
                        duplicate.Manifest.Id));
                }
            }

            // Present extensions in a stable identifier order.
            result.Extensions.Sort((a, b) => string.Compare(a.Manifest.Id, b.Manifest.Id, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// Resolves and validates the entry assembly path declared or inferred from a plugin manifest.
        /// </summary>
        /// <param name="manifest">The plugin manifest, which may specify <see cref="PluginManifest.EntryAssembly"/>.</param>
        /// <param name="manifestPath">The path to the manifest file, used for default name inference and error messages.</param>
        /// <param name="directory">The canonical directory containing the manifest.</param>
        /// <returns>The full path to the existing entry assembly within <paramref name="directory"/>.</returns>
        /// <remarks>
        /// When no entry assembly is specified, the manifest file stem is used unless the stem is
        /// <c>aio</c> or <c>plugin</c>, in which case the directory must contain exactly one plugin DLL
        /// other than <c>AIO.Sdk.dll</c>. The resolved path must stay inside the plugin directory.
        /// </remarks>
        /// <exception cref="FileNotFoundException">
        /// Thrown when the assembly cannot be inferred uniquely or the resolved file does not exist.
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">
        /// Thrown when the resolved entry assembly path escapes the plugin directory.
        /// </exception>
        private static string ResolveAssemblyPath(PluginManifest manifest, string manifestPath, string directory)
        {
            string? assemblyName = manifest.EntryAssembly;
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                // Infer from the manifest file name by stripping the ".plugin.json" suffix when present.
                var manifestFileName = Path.GetFileName(manifestPath);
                var stem = manifestFileName.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase)
                    ? manifestFileName[..^".plugin.json".Length]
                    : Path.GetFileNameWithoutExtension(manifestFileName);

                if (string.Equals(stem, "aio", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stem, "plugin", StringComparison.OrdinalIgnoreCase))
                {
                    // Generic manifest names require exactly one candidate plugin DLL beside the manifest.
                    var dlls = Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly)
                        .Where(d => !string.Equals(Path.GetFileName(d), "AIO.Sdk.dll", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (dlls.Count != 1)
                    {
                        throw new FileNotFoundException(
                            "Manifest does not specify entryAssembly and the directory does not contain exactly one plugin DLL.");
                    }

                    assemblyName = Path.GetFileName(dlls[0]);
                }
                else
                {
                    assemblyName = stem + ".dll";
                }
            }

            // Canonicalize the assembly path and enforce that it stays within the plugin directory.
            var full = Path.GetFullPath(Path.Combine(directory, assemblyName));
            var directoryWithSeparator = Path.GetFullPath(directory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(directoryWithSeparator, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("entryAssembly must reside inside the plugin directory.");
            }

            if (!File.Exists(full))
            {
                throw new FileNotFoundException($"Plugin assembly '{assemblyName}' was not found next to '{Path.GetFileName(manifestPath)}'.");
            }

            return full;
        }

        /// <summary>
        /// Marks a plugin as skipped while preserving any existing error details.
        /// </summary>
        /// <param name="plugin">The plugin state entry to update.</param>
        /// <param name="reason">The human-readable reason the plugin was skipped.</param>
        /// <remarks>
        /// Existing <see cref="LoadedPlugin.Error"/> and <see cref="LoadedPlugin.ErrorCode"/> values are
        /// retained when present; otherwise they are populated from the reason and <c>plugin_skipped</c>.
        /// </remarks>
        private void MarkSkipped(LoadedPlugin plugin, string reason)
        {
            plugin.State = PluginState.Skipped;
            plugin.Error ??= reason;
            plugin.ErrorCode ??= "plugin_skipped";
        }

        /// <summary>
        /// Marks a plugin as failed, recording the first failure code and message only.
        /// </summary>
        /// <param name="plugin">The plugin state entry to update.</param>
        /// <param name="code">The machine-readable failure code.</param>
        /// <param name="error">The human-readable failure message.</param>
        /// <remarks>Subsequent failure reports for the same plugin do not overwrite the first cause.</remarks>
        private void MarkFailed(LoadedPlugin plugin, string code, string error)
        {
            plugin.State = PluginState.Failed;
            if (plugin.ErrorCode is null)
            {
                plugin.ErrorCode = code;
                plugin.Error = error;
            }
        }

        /// <summary>
        /// Appends a diagnostic to the shared diagnostics list under the manager lock.
        /// </summary>
        /// <param name="diagnostic">The diagnostic to record.</param>
        private void AddDiagnostic(AioDiagnostic diagnostic)
        {
            lock (_gate)
            {
                _diagnostics.Add(diagnostic);
            }
        }

        /// <summary>
        /// Parses manifest permission names into a bitmask, reporting unknown names as warnings.
        /// </summary>
        /// <param name="values">The raw permission names declared by the manifest; null is treated as empty.</param>
        /// <param name="pluginId">The identifier of the plugin declaring the permissions, used in diagnostics.</param>
        /// <param name="unknown">Receives the raw permission names that could not be parsed.</param>
        /// <returns>The bitwise combination of recognized permissions, or <c>AioPermission.None</c> when none match.</returns>
        /// <remarks>
        /// Parsing is case-insensitive and trims surrounding whitespace. Blank entries are ignored.
        /// </remarks>
        private AioPermission ParsePermissions(IEnumerable<string> values, string pluginId, out List<string> unknown)
        {
            unknown = [];
            var result = AioPermission.None;

            // Combine every recognized permission and collect unrecognized non-blank names.
            foreach (var raw in values ?? [])
            {
                if (Enum.TryParse<AioPermission>(raw?.Trim(), ignoreCase: true, out var permission))
                {
                    result |= permission;
                }
                else if (!string.IsNullOrWhiteSpace(raw))
                {
                    unknown.Add(raw);
                }
            }

            // Emit a single warning listing all unrecognized permissions for the plugin.
            if (unknown.Count > 0)
            {
                AddDiagnostic(new AioDiagnostic(
                    "warning",
                    "unknown_permission",
                    $"Plugin '{pluginId}' declares unknown permissions: {string.Join(", ", unknown)}.",
                    pluginId));
            }

            return result;
        }

        /// <summary>
        /// Evaluates whether an actual plugin version satisfies a simple version constraint.
        /// </summary>
        /// <param name="constraint">The constraint text, for example <c>*</c>, <c>&gt;=1.2.0</c> or <c>^2.0.0</c>.</param>
        /// <param name="actual">The installed plugin version to test.</param>
        /// <returns><see langword="true"/> when the constraint is empty/wildcard or the actual version is at least the normalized constraint.</returns>
        /// <remarks>
        /// Leading comparator characters (<c>&gt;</c>, <c>=</c>, <c>^</c>, <c>~</c>) are stripped and the
        /// remaining text is compared as a minimum bound.
        /// </remarks>
        private static bool VersionSatisfies(string constraint, string actual)
        {
            // Any version satisfies an absent or wildcard constraint.
            if (string.IsNullOrWhiteSpace(constraint) || constraint.Trim() == "*")
            {
                return true;
            }

            // Strip common comparator prefixes and treat the remainder as a minimum version.
            var normalized = constraint.Trim().TrimStart('>', '=', '^', '~').Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return true;
            }

            return CompareVersions(actual, normalized) >= 0;
        }

        /// <summary>
        /// Compares two plugin version strings using numeric four-part version semantics.
        /// </summary>
        /// <param name="left">The left version string; may be null or empty.</param>
        /// <param name="right">The right version string; may be null or empty.</param>
        /// <returns>A negative value, zero or a positive value when <paramref name="left"/> is less than, equal to or greater than <paramref name="right"/>.</returns>
        private static int CompareVersions(string? left, string? right)
        {
            return ParseComparableVersion(left).CompareTo(ParseComparableVersion(right));
        }

        /// <summary>
        /// Parses a version string into a normalized four-component <see cref="Version"/> for comparison.
        /// </summary>
        /// <param name="value">The version text, optionally containing prerelease or build metadata after <c>-</c> or <c>+</c>.</param>
        /// <returns>A four-component version; missing components default to zero and null/blank input yields <c>0.0.0.0</c>.</returns>
        /// <remarks>
        /// Pre-release and build suffixes are stripped, at most four numeric components are parsed and
        /// non-numeric components fall back to zero.
        /// </remarks>
        private static Version ParseComparableVersion(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return new Version(0, 0, 0, 0);
            }

            // Drop any semver pre-release or build metadata suffix before parsing numeric components.
            var cleaned = value.Trim();
            var cut = cleaned.IndexOfAny(['-', '+']);
            if (cut >= 0)
            {
                cleaned = cleaned[..cut];
            }

            // Parse up to four numeric components, ignoring malformed values by defaulting them to zero.
            var parts = cleaned.Split('.');
            var numbers = new int[4];
            for (var i = 0; i < Math.Min(4, parts.Length); i++)
            {
                int.TryParse(parts[i], out numbers[i]);
            }

            return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
        }

        /// <summary>
        /// Provides the isolated context and services exposed to a single loaded plugin.
        /// </summary>
        /// <param name="pluginId">The unique identifier of the plugin that owns this context.</param>
        /// <param name="storage">The plugin-scoped storage rooted in the plugin's data directory.</param>
        /// <param name="logger">The plugin-scoped logger that tags messages with the plugin identifier.</param>
        /// <param name="project">The project context shared with core services.</param>
        /// <param name="configuration">The merged configuration element for the plugin.</param>
        /// <param name="permissions">The permission policy used to evaluate effective plugin permissions.</param>
        /// <param name="events">The shared event bus exposed to the plugin.</param>
        /// <remarks>
        /// The configuration passed to the constructor is cloned so later mutations of the source
        /// element cannot affect the plugin, and each read of <see cref="Configuration"/> returns a fresh clone.
        /// </remarks>
        /// <example>
        /// <code>
        /// IPluginContext context = new PluginContextImpl(
        ///     "demo.plugin", storage, logger, project, configuration, permissions, AioEventBus.Shared);
        /// bool allowed = context.HasPermission(AioPermission.Network);
        /// </code>
        /// </example>
        private sealed class PluginContextImpl(
            string pluginId,
            IPluginStorage storage,
            IPluginLogger logger,
            IProjectContext project,
            JsonElement configuration,
            PermissionPolicy permissions,
            IEventBus events) : IPluginContext
        {
            /// <summary>
            /// Holds the privately owned clone of the plugin configuration element.
            /// </summary>
            private readonly JsonElement _configuration = configuration.Clone();

            /// <summary>
            /// Gets the identifier of the plugin that owns this context.
            /// </summary>
            public string PluginId { get; } = pluginId;

            /// <summary>
            /// Gets the isolated storage available to the plugin.
            /// </summary>
            public IPluginStorage Storage { get; } = storage;

            /// <summary>
            /// Gets the logger scoped to the plugin.
            /// </summary>
            public IPluginLogger Logger { get; } = logger;

            /// <summary>
            /// Gets the project context shared with core services.
            /// </summary>
            public IProjectContext Project { get; } = project;

            /// <summary>
            /// Gets a fresh clone of the plugin's merged configuration element.
            /// </summary>
            /// <remarks>Returning a clone prevents plugins from mutating the shared backing element.</remarks>
            public JsonElement Configuration => _configuration.Clone();

            /// <summary>
            /// Gets the shared event bus for publishing and subscribing to plugin events.
            /// </summary>
            public IEventBus Events { get; } = events;

            /// <summary>
            /// Determines whether the plugin has been granted the specified permission under the current policy.
            /// </summary>
            /// <param name="permission">The permission bitmask to check, which may contain multiple flags.</param>
            /// <returns>
            /// <see langword="true"/> when all flags in <paramref name="permission"/> are present in the
            /// effective permission set; otherwise <see langword="false"/>.
            /// </returns>
            /// <remarks>The effective permissions are recomputed from the permission policy on each call.</remarks>
            /// <example>
            /// <code>
            /// if (context.HasPermission(AioPermission.Network))
            /// {
            ///     // perform network access
            /// }
            /// </code>
            /// </example>
            public bool HasPermission(AioPermission permission)
            {
                // Recompute effective permissions so configuration changes are observed immediately.
                var effective = permissions.ComputeEffective(PluginId);

                // Every requested bit must be present for the check to succeed.
                return (effective & permission) == permission;
            }
        }
    }
}

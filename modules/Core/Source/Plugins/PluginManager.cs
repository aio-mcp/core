using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Core.Logging;
using AIO.Core.Registries;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Execution;

namespace AIO.Core.Plugins;

public enum PluginState
{
    Discovered,
    Skipped,
    Loading,
    Active,
    Failed,
    Deactivated
}

public sealed class LoadedPlugin
{
    public required PluginManifest Manifest { get; init; }
    public required DiscoveredExtension Extension { get; init; }
    public PluginState State { get; internal set; } = PluginState.Discovered;
    public string? Error { get; internal set; }
    public string? ErrorCode { get; internal set; }
    public DateTimeOffset? LoadedAt { get; internal set; }
    public DateTimeOffset? ActivatedAt { get; internal set; }
    public AioPermission DeclaredPermissions { get; internal set; }
    public PermissionEvaluation? ManifestPermissions { get; internal set; }
    public PluginBuilder? Builder { get; internal set; }
    public IPluginContext? Context { get; internal set; }
    public IAioPlugin? Instance { get; internal set; }
    internal PluginLoadContext? LoadContext { get; set; }
}

/// <summary>
/// Discovers aio.plugin.json manifests and loads compatible managed extensions in dependency
/// order. A failure in one plugin is captured as a diagnostic and never terminates the platform.
/// </summary>
public sealed class PluginManager
{
    private readonly GlobalStorage _storage;
    private readonly GlobalConfig _globalConfig;
    private readonly ProjectConfig _projectConfig;
    private readonly RuntimeConfig _runtimeConfig;
    private readonly PermissionPolicy _permissions;
    private readonly PlatformRegistries _registries;
    private readonly ProjectContext _project;
    private readonly AioLogger _logger;
    private readonly Dictionary<string, LoadedPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AioDiagnostic> _diagnostics = [];
    private readonly object _gate = new();
    private bool _loaded;

    public PluginManager(
        GlobalStorage storage,
        GlobalConfig globalConfig,
        ProjectConfig projectConfig,
        PermissionPolicy permissions,
        PlatformRegistries registries,
        ProjectContext project,
        AioLogger logger)
    {
        _storage = storage;
        _globalConfig = globalConfig;
        _projectConfig = projectConfig;
        _runtimeConfig = globalConfig.Runtime;
        _permissions = permissions;
        _registries = registries;
        _project = project;
        _logger = logger;
    }

    public IReadOnlyList<LoadedPlugin> Plugins
    {
        get
        {
            lock (_gate)
            {
                return _plugins.Values.OrderBy(p => p.Manifest.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }

    public IReadOnlyList<AioDiagnostic> Diagnostics
    {
        get
        {
            lock (_gate)
            {
                return _diagnostics.ToList();
            }
        }
    }

    public LoadedPlugin? Get(string pluginId)
    {
        lock (_gate)
        {
            return _plugins.TryGetValue(pluginId, out var plugin) ? plugin : null;
        }
    }

    public int ActiveCount => Plugins.Count(p => p.State == PluginState.Active);

    public async Task LoadAllAsync(CancellationToken cancellationToken = default)
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        var discovery = DiscoverExtensions(_storage.ExtensionsPath, _logger);
        foreach (var issue in discovery.Issues)
        {
            AddDiagnostic(issue);
        }

        var extensions = discovery.Extensions;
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

        if (!_runtimeConfig.AutoLoadPlugins)
        {
            foreach (var plugin in Plugins)
            {
                MarkSkipped(plugin, "Plugin loading is disabled by runtime configuration.");
            }

            return;
        }

        var byId = extensions.ToDictionary(e => e.Manifest.Id, StringComparer.OrdinalIgnoreCase);

        bool IsHardDisabled(string id)
        {
            if (_globalConfig.Plugins.TryGetValue(id, out var globalPlugin) && globalPlugin.Enabled == false)
            {
                return true;
            }

            return _projectConfig.DisabledPlugins.Contains(id, StringComparer.OrdinalIgnoreCase);
        }

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projectEnabled = _projectConfig.EnabledPlugins;
        if (projectEnabled.Count > 0)
        {
            foreach (var requested in projectEnabled)
            {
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
            foreach (var extension in extensions)
            {
                if (!IsHardDisabled(extension.Manifest.Id))
                {
                    targets.Add(extension.Manifest.Id);
                }
            }
        }

        foreach (var plugin in Plugins)
        {
            var id = plugin.Manifest.Id;
            if (targets.Contains(id))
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

        foreach (var id in order)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var plugin = _plugins[id];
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

    private static void AddWithDependencies(
        string id,
        Dictionary<string, DiscoveredExtension> byId,
        HashSet<string> targets,
        Func<string, bool> isHardDisabled)
    {
        if (targets.Contains(id) || isHardDisabled(id) || !byId.TryGetValue(id, out var extension))
        {
            return;
        }

        targets.Add(id);
        foreach (var dependency in extension.Manifest.Dependencies)
        {
            AddWithDependencies(dependency.Id, byId, targets, isHardDisabled);
        }
    }

    private List<string> ResolveOrder(
        HashSet<string> targets,
        Dictionary<string, DiscoveredExtension> byId)
    {
        // 0 = unvisited, 1 = visiting, 2 = done, 3 = failed
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var stack = new List<string>();

        bool Visit(string id)
        {
            var plugin = _plugins[id];
            if (state.TryGetValue(id, out var current))
            {
                if (current == 2)
                {
                    return true;
                }

                if (current == 3)
                {
                    return false;
                }

                if (current == 1)
                {
                    var start = stack.FindIndex(s => string.Equals(s, id, StringComparison.OrdinalIgnoreCase));
                    var cycle = stack.Skip(Math.Max(start, 0)).Append(id).ToList();
                    foreach (var cycleId in cycle.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        MarkFailed(_plugins[cycleId], "dependency_cycle",
                            $"Circular plugin dependency detected: {string.Join(" -> ", cycle)}");
                        state[cycleId] = 3;
                    }

                    return false;
                }
            }

            state[id] = 1;
            stack.Add(id);

            foreach (var dependency in plugin.Manifest.Dependencies)
            {
                var dependencyId = dependency.Id;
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

                if (!Visit(dependencyId))
                {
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

            stack.RemoveAt(stack.Count - 1);
            state[id] = 2;
            order.Add(id);
            return true;
        }

        foreach (var id in targets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (!pluginFailed(id))
            {
                Visit(id);
            }
        }

        bool pluginFailed(string id) => _plugins[id].State == PluginState.Failed;

        return order;
    }

    private async Task LoadOneAsync(LoadedPlugin entry, CancellationToken cancellationToken)
    {
        var id = entry.Manifest.Id;
        entry.State = PluginState.Loading;
        PluginLoadContext? loadContext = null;
        IAioPlugin? instance = null;
        bool lifecycleInitialized = false;
        IPluginContext? context = null;

        try
        {
            loadContext = new PluginLoadContext(entry.Extension.AssemblyPath);
            entry.LoadContext = loadContext;
            var assembly = loadContext.LoadFromAssemblyPath(entry.Extension.AssemblyPath);
            var pluginType = ResolvePluginType(assembly, entry.Manifest);
            if (pluginType is null)
            {
                throw new InvalidOperationException(
                    $"No IAioPlugin implementation was found in '{Path.GetFileName(entry.Extension.AssemblyPath)}'.");
            }

            instance = Activator.CreateInstance(pluginType) as IAioPlugin
                ?? throw new InvalidOperationException($"Type '{pluginType.FullName}' could not be constructed as IAioPlugin.");

            var builder = new PluginBuilder();
            instance.Configure(builder);

            var validationErrors = ValidateContributions(id, builder);
            if (validationErrors.Count > 0)
            {
                MarkFailed(entry, "plugin_contribution_invalid", string.Join(" ", validationErrors));
                AddDiagnostic(new AioDiagnostic("error", "plugin_contribution_invalid", entry.Error!, id));
                await CleanupFailedAsync(entry, instance, context, loadContext, deactivate: false);
                return;
            }

            var configuration = BuildConfiguration(id);
            var storage = new PluginStorage(_storage.GetPluginStoragePath(id));
            context = new PluginContextImpl(id, storage, _logger.ForPlugin(id), _project, configuration, _permissions);
            entry.ManifestPermissions = _permissions.Evaluate(id, [entry.DeclaredPermissions], [entry.DeclaredPermissions]);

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
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MarkFailed(entry, "plugin_load_failed", $"{ex.GetType().Name}: {ex.Message}");
            AddDiagnostic(new AioDiagnostic("error", "plugin_load_failed",
                $"Plugin '{id}' failed to load: {ex.GetType().Name}: {ex.Message}", id));
            _logger.Log(AioLogLevel.Error, $"Plugin '{id}' failed to load.", ex, id);
            await CleanupFailedAsync(entry, instance, context, loadContext, deactivate: lifecycleInitialized);
        }
    }

    private async Task CleanupFailedAsync(
        LoadedPlugin entry,
        IAioPlugin? instance,
        IPluginContext? context,
        PluginLoadContext? loadContext,
        bool deactivate)
    {
        if (deactivate && instance is IAioPluginLifecycle lifecycle)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await lifecycle.DeactivateAsync(cts.Token);
            }
            catch (Exception ex)
            {
                _logger.Log(AioLogLevel.Warning,
                    $"Plugin '{entry.Manifest.Id}' threw during deactivation cleanup: {ex.Message}",
                    pluginId: entry.Manifest.Id);
            }
        }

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

    private IReadOnlyList<string> ValidateContributions(string pluginId, PluginBuilder builder)
    {
        var errors = new List<string>();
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

    private Type? ResolvePluginType(Assembly assembly, PluginManifest manifest)
    {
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
            types = ex.Types.Where(t => t is not null).Select(t => t!).ToArray();
        }

        return types
            .Where(t => !t.IsAbstract && t.IsClass && typeof(IAioPlugin).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private JsonElement BuildConfiguration(string pluginId)
    {
        JsonObject? globalSettings = null;
        if (_globalConfig.Plugins.TryGetValue(pluginId, out var globalPlugin))
        {
            globalSettings = globalPlugin.Settings;
        }

        var projectSettings = _projectConfig.GetPluginSettings(pluginId);
        var merged = JsonUtil.MergeObjects(globalSettings, projectSettings) as JsonObject ?? new JsonObject();
        return JsonSerializer.SerializeToElement(merged, AioJson.Options);
    }

    public async Task ShutdownAsync()
    {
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
                    _logger.Log(AioLogLevel.Warning,
                        $"Plugin '{plugin.Manifest.Id}' failed during deactivation: {ex.Message}",
                        pluginId: plugin.Manifest.Id);
                }
            }

            plugin.State = PluginState.Deactivated;
            plugin.Instance = null;
            plugin.Builder = null;
            plugin.Context = null;
        }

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

    public static ExtensionDiscoveryResult DiscoverExtensions(string extensionsPath, AioLogger? logger = null)
    {
        var result = new ExtensionDiscoveryResult();
        if (!Directory.Exists(extensionsPath))
        {
            return result;
        }

        var candidates = new List<DiscoveredExtension>();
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

                GlobalStorage.SanitizePluginId(manifest.Id);
                if (manifest.Dependencies is null)
                {
                    manifest.Dependencies = [];
                }

                var directory = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
                var assemblyPath = ResolveAssemblyPath(manifest, manifestPath, directory);
                candidates.Add(new DiscoveredExtension(manifest, Path.GetFullPath(manifestPath), directory, assemblyPath));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result.Issues.Add(new AioDiagnostic(
                    "error",
                    "manifest_invalid",
                    $"Failed to read plugin manifest '{manifestPath}': {ex.Message}"));
                logger?.Log(AioLogLevel.Warning, $"Invalid plugin manifest '{manifestPath}': {ex.Message}");
            }
        }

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

        result.Extensions.Sort((a, b) => string.Compare(a.Manifest.Id, b.Manifest.Id, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static string ResolveAssemblyPath(PluginManifest manifest, string manifestPath, string directory)
    {
        string? assemblyName = manifest.EntryAssembly;
        if (string.IsNullOrWhiteSpace(assemblyName))
        {
            var manifestFileName = Path.GetFileName(manifestPath);
            var stem = manifestFileName.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase)
                ? manifestFileName[..^".plugin.json".Length]
                : Path.GetFileNameWithoutExtension(manifestFileName);

            if (string.Equals(stem, "aio", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(stem, "plugin", StringComparison.OrdinalIgnoreCase))
            {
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

    private void MarkSkipped(LoadedPlugin plugin, string reason)
    {
        plugin.State = PluginState.Skipped;
        plugin.Error ??= reason;
        plugin.ErrorCode ??= "plugin_skipped";
    }

    private void MarkFailed(LoadedPlugin plugin, string code, string error)
    {
        plugin.State = PluginState.Failed;
        if (plugin.ErrorCode is null)
        {
            plugin.ErrorCode = code;
            plugin.Error = error;
        }
    }

    private void AddDiagnostic(AioDiagnostic diagnostic)
    {
        lock (_gate)
        {
            _diagnostics.Add(diagnostic);
        }
    }

    private AioPermission ParsePermissions(IEnumerable<string> values, string pluginId, out List<string> unknown)
    {
        unknown = [];
        var result = AioPermission.None;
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

    private static bool VersionSatisfies(string constraint, string actual)
    {
        if (string.IsNullOrWhiteSpace(constraint) || constraint.Trim() == "*")
        {
            return true;
        }

        var normalized = constraint.Trim().TrimStart('>', '=', '^', '~').Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return true;
        }

        return CompareVersions(actual, normalized) >= 0;
    }

    private static int CompareVersions(string? left, string? right)
    {
        return ParseComparableVersion(left).CompareTo(ParseComparableVersion(right));
    }

    private static Version ParseComparableVersion(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new Version(0, 0, 0, 0);
        }

        var cleaned = value.Trim();
        var cut = cleaned.IndexOfAny(['-', '+']);
        if (cut >= 0)
        {
            cleaned = cleaned[..cut];
        }

        var parts = cleaned.Split('.');
        var numbers = new int[4];
        for (var i = 0; i < Math.Min(4, parts.Length); i++)
        {
            int.TryParse(parts[i], out numbers[i]);
        }

        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }

    private sealed class PluginContextImpl(
        string pluginId,
        IPluginStorage storage,
        IPluginLogger logger,
        IProjectContext project,
        JsonElement configuration,
        PermissionPolicy permissions) : IPluginContext
    {
        private readonly JsonElement _configuration = configuration.Clone();

        public string PluginId { get; } = pluginId;
        public IPluginStorage Storage { get; } = storage;
        public IPluginLogger Logger { get; } = logger;
        public IProjectContext Project { get; } = project;
        public JsonElement Configuration => _configuration.Clone();

        public bool HasPermission(AioPermission permission)
        {
            var effective = permissions.ComputeEffective(PluginId);
            return (effective & permission) == permission;
        }
    }
}

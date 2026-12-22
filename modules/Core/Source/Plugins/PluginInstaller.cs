using System.Text.Json;
using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Eventing;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Describes the outcome of installing a managed plugin extension package.
    /// </summary>
    /// <param name="PluginId">The unique identifier of the installed plugin.</param>
    /// <param name="Version">The semantic version of the installed plugin.</param>
    /// <param name="DestinationPath">The canonical directory where the plugin files were copied.</param>
    /// <param name="DeclaredPermissions">The permissions declared by the plugin manifest and recognized by the host.</param>
    /// <param name="GrantedPermissions">The effective permissions granted to the plugin after installation.</param>
    /// <param name="Trusted">Whether the plugin is trusted after installation.</param>
    /// <remarks>
    /// This immutable record is returned by <see cref="PluginInstaller.Install"/> so callers can
    /// report the installed location and the effective permission/trust state without re-reading
    /// configuration.
    /// </remarks>
    /// <example>
    /// <code>
    /// PluginInstallResult result = PluginInstaller.Install(storage, config, "C:\\plugins\\demo", false, false);
    /// Console.WriteLine($"{result.PluginId} {result.Version} -> {result.DestinationPath}");
    /// </code>
    /// </example>
    public sealed record PluginInstallResult(
        string PluginId,
        string Version,
        string DestinationPath,
        IReadOnlyList<string> DeclaredPermissions,
        IReadOnlyList<string> GrantedPermissions,
        bool Trusted);

    /// <summary>
    /// Installs managed DLL extension packages into ~/.aiomcp/extensions/{plugin-id}/{version}/.
    /// Installation does not silently grant permissions unless explicitly requested.
    /// </summary>
    /// <remarks>
    /// The installer validates the manifest and entry assembly by reusing
    /// <see cref="PluginManager.DiscoverExtensions"/>, copies the plugin payload while excluding
    /// build output directories and host-shared assemblies, and optionally updates the global
    /// permission and trust configuration.
    /// </remarks>
    /// <example>
    /// <code>
    /// var result = PluginInstaller.Install(
    ///     storage,
    ///     config,
    ///     "/path/to/my-plugin",
    ///     grantPermissions: true,
    ///     trust: false);
    /// Console.WriteLine(result.DestinationPath);
    /// </code>
    /// </example>
    public static class PluginInstaller
    {
        /// <summary>
        /// Installs a plugin from a manifest file or a directory containing a single manifest.
        /// </summary>
        /// <param name="storage">The global storage that provides the extensions root directory.</param>
        /// <param name="config">The global configuration whose plugin grants and trust list may be updated.</param>
        /// <param name="sourcePath">A path to a <c>*.plugin.json</c> file or to a directory containing one.</param>
        /// <param name="grantPermissions">When <see langword="true"/>, declared permissions are added to the plugin's grant list.</param>
        /// <param name="trust">When <see langword="true"/>, the plugin identifier is added to the trusted plugin list.</param>
        /// <returns>The installation result describing the copied payload and effective permissions.</returns>
        /// <exception cref="FileNotFoundException">Thrown when the source path or the resolved entry assembly does not exist.</exception>
        /// <exception cref="InvalidOperationException">
        /// Thrown when the source directory does not contain exactly one manifest, when discovery fails,
        /// or when the manifest is invalid.
        /// </exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the manifest entry assembly escapes the plugin directory.</exception>
        /// <remarks>
        /// Any previously installed copy for the same plugin identifier is removed before the new
        /// version is copied into place. The global configuration is persisted only when permissions
        /// or trust were explicitly modified.
        /// </remarks>
        /// <example>
        /// <code>
        /// var result = PluginInstaller.Install(
        ///     storage,
        ///     config,
        ///     "/tmp/echo.plugin.json",
        ///     grantPermissions: false,
        ///     trust: false);
        /// Console.WriteLine(result.DeclaredPermissions.Count);
        /// </code>
        /// </example>
        public static PluginInstallResult Install(
            GlobalStorage storage,
            GlobalConfig config,
            string sourcePath,
            bool grantPermissions,
            bool trust)
        {
            // Ensure the global storage layout (including extensions and plugin data roots) exists.
            storage.Initialize();
            var fullSource = Path.GetFullPath(sourcePath);
            string manifestPath;

            // Resolve the manifest: either an explicit *.plugin.json file or the sole manifest in a directory.
            if (File.Exists(fullSource) && fullSource.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase))
            {
                manifestPath = fullSource;
            }
            else if (Directory.Exists(fullSource))
            {
                // Deterministic ordering keeps error messages and selection stable across file systems.
                var manifests = Directory.EnumerateFiles(fullSource, "*.plugin.json", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.Ordinal)
                    .ToList();
                if (manifests.Count != 1)
                {
                    throw new InvalidOperationException(
                        $"Expected exactly one *.plugin.json manifest in '{fullSource}', found {manifests.Count}.");
                }

                manifestPath = manifests[0];
            }
            else
            {
                throw new FileNotFoundException($"Plugin source '{fullSource}' was not found.");
            }

            // Discover extensions next to the manifest so installation shares the same validation as runtime loading.
            var sourceDirectory = Path.GetDirectoryName(manifestPath)!;
            var discovery = PluginManager.DiscoverExtensions(sourceDirectory);
            var extension = discovery.Extensions.FirstOrDefault(e =>
                string.Equals(Path.GetFullPath(e.ManifestPath), Path.GetFullPath(manifestPath), StringComparison.Ordinal));
            if (extension is null)
            {
                // Surface the first discovery diagnostic so the caller understands why the manifest was rejected.
                var reason = discovery.Issues.FirstOrDefault()?.Message ?? "The manifest or its entry assembly is invalid.";
                throw new InvalidOperationException($"Cannot install plugin from '{manifestPath}': {reason}");
            }

            var manifest = extension.Manifest;

            // Validate the plugin id before using it as a directory segment to prevent path traversal.
            GlobalStorage.SanitizePluginId(manifest.Id);
            var pluginRoot = Path.Combine(storage.ExtensionsPath, manifest.Id);
            var destination = Path.Combine(pluginRoot, manifest.Version);

            // Replace any previously installed versions of this plugin in one atomic-ish sweep.
            if (Directory.Exists(pluginRoot))
            {
                Directory.Delete(pluginRoot, recursive: true);
            }

            Directory.CreateDirectory(destination);

            // Copy the payload recursively, skipping build artifacts and host-shared assemblies.
            foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(sourceDirectory, file);

                // Skip intermediate build output directories, which are not part of the distributable payload.
                if (relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                    relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                {
                    continue;
                }

                // The SDK and Core assemblies must always come from the host to preserve assembly identity.
                var fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "AIO.Sdk.dll", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(fileName, "AIO.Core.dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var target = Path.Combine(destination, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }

            // Parse declared permissions, silently ignoring unknown names, normalized to canonical enum text.
            var declared = manifest.Permissions
                .Where(p => Enum.TryParse<AioPermission>(p, ignoreCase: true, out _))
                .Select(p => Enum.Parse<AioPermission>(p, ignoreCase: true).ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Track the effective grants returned to the caller.
            var granted = new List<string>();
            if (grantPermissions)
            {
                // Explicit grant request: merge declared permissions into the persisted grant list.
                if (!config.Permissions.PluginGrants.TryGetValue(manifest.Id, out var existing))
                {
                    existing = [];
                    config.Permissions.PluginGrants[manifest.Id] = existing;
                }

                foreach (var permission in declared)
                {
                    if (!existing.Contains(permission, StringComparer.OrdinalIgnoreCase))
                    {
                        existing.Add(permission);
                    }
                }

                granted = existing.ToList();
            }
            else if (config.Permissions.PluginGrants.TryGetValue(manifest.Id, out var existingGrants))
            {
                // No new grant requested, but report any grants that were configured previously.
                granted = existingGrants.ToList();
            }

            // Trust is opt-in and idempotent.
            if (trust && !config.Permissions.TrustedPlugins.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase))
            {
                config.Permissions.TrustedPlugins.Add(manifest.Id);
            }

            // Persist configuration only when this installation actually changed permission or trust state.
            if (grantPermissions || trust)
            {
                GlobalConfigStore.Save(storage, config);
            }

            var result = new PluginInstallResult(
                manifest.Id,
                manifest.Version,
                destination,
                declared,
                granted,
                config.Permissions.TrustedPlugins.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase));

            // Notify any in-process subscribers that a plugin has been installed. Publication failures
            // must not turn a completed local installation into a reported failure.
            try
            {
                AioEventBus.Shared.PublishAsync(new PluginLifecycleEvent
                {
                    SourcePluginId = "aio-mcp",
                    PluginId = result.PluginId,
                    PluginVersion = result.Version,
                    Status = "installed"
                }).GetAwaiter().GetResult();
            }
            catch
            {
                // Best-effort notification.
            }

            return result;
        }
    }
}

using System.Text.Json;
using AIO.Core.Configuration;
using AIO.Sdk;

namespace AIO.Core.Plugins;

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
public static class PluginInstaller
{
    public static PluginInstallResult Install(
        GlobalStorage storage,
        GlobalConfig config,
        string sourcePath,
        bool grantPermissions,
        bool trust)
    {
        storage.Initialize();
        var fullSource = Path.GetFullPath(sourcePath);
        string manifestPath;
        if (File.Exists(fullSource) && fullSource.EndsWith(".plugin.json", StringComparison.OrdinalIgnoreCase))
        {
            manifestPath = fullSource;
        }
        else if (Directory.Exists(fullSource))
        {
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

        var sourceDirectory = Path.GetDirectoryName(manifestPath)!;
        var discovery = PluginManager.DiscoverExtensions(sourceDirectory);
        var extension = discovery.Extensions.FirstOrDefault(e =>
            string.Equals(Path.GetFullPath(e.ManifestPath), Path.GetFullPath(manifestPath), StringComparison.Ordinal));
        if (extension is null)
        {
            var reason = discovery.Issues.FirstOrDefault()?.Message ?? "The manifest or its entry assembly is invalid.";
            throw new InvalidOperationException($"Cannot install plugin from '{manifestPath}': {reason}");
        }

        var manifest = extension.Manifest;
        GlobalStorage.SanitizePluginId(manifest.Id);
        var pluginRoot = Path.Combine(storage.ExtensionsPath, manifest.Id);
        var destination = Path.Combine(pluginRoot, manifest.Version);

        if (Directory.Exists(pluginRoot))
        {
            Directory.Delete(pluginRoot, recursive: true);
        }

        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceDirectory, file);
            if (relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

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

        var declared = manifest.Permissions
            .Where(p => Enum.TryParse<AioPermission>(p, ignoreCase: true, out _))
            .Select(p => Enum.Parse<AioPermission>(p, ignoreCase: true).ToString())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var granted = new List<string>();
        if (grantPermissions)
        {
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
            granted = existingGrants.ToList();
        }

        if (trust && !config.Permissions.TrustedPlugins.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase))
        {
            config.Permissions.TrustedPlugins.Add(manifest.Id);
        }

        if (grantPermissions || trust)
        {
            GlobalConfigStore.Save(storage, config);
        }

        return new PluginInstallResult(
            manifest.Id,
            manifest.Version,
            destination,
            declared,
            granted,
            config.Permissions.TrustedPlugins.Contains(manifest.Id, StringComparer.OrdinalIgnoreCase));
    }
}

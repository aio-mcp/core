using System.Reflection;
using System.Runtime.Loader;
using AIO.Sdk;

namespace AIO.Core.Plugins;

/// <summary>
/// Collectible load context for managed plugin extensions. The SDK assembly is always shared
/// with the default context so plugin and host types have identical identity.
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _pluginDirectory;

    public PluginLoadContext(string pluginAssemblyPath)
        : base(name: $"AIO.Plugin:{Path.GetFileNameWithoutExtension(pluginAssemblyPath)}", isCollectible: true)
    {
        _pluginDirectory = Path.GetDirectoryName(Path.GetFullPath(pluginAssemblyPath))!;
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (string.Equals(assemblyName.Name, typeof(IAioPlugin).Assembly.GetName().Name, StringComparison.Ordinal))
        {
            return typeof(IAioPlugin).Assembly;
        }

        var path = _resolver.ResolveAssemblyToPath(assemblyName);
        if (path is not null && File.Exists(path))
        {
            return LoadFromAssemblyPath(path);
        }

        var local = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
        if (File.Exists(local))
        {
            return LoadFromAssemblyPath(local);
        }

        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }
}

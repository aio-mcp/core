using System.Reflection;
using System.Runtime.Loader;
using AIO.Sdk;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Collectible load context for managed plugin extensions. The SDK assembly is always shared
    /// with the default context so plugin and host types have identical identity. Other shared
    /// contract assemblies whose simple name ends in <c>.Sdk</c> are also unified in the default
    /// context, so event and contract types crossing plugin boundaries keep one type identity.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each plugin assembly is loaded into its own collectible <see cref="AssemblyLoadContext"/>.
    /// Dependency resolution first consults the <c>.deps.json</c> metadata through
    /// <see cref="AssemblyDependencyResolver"/>, then falls back to probing the plugin directory.
    /// </para>
    /// <para>
    /// Collectibility allows failed or deactivated plugins to be unloaded once references are dropped.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var context = new PluginLoadContext("/plugins/demo/Demo.Plugin.dll");
    /// Assembly assembly = context.LoadFromAssemblyPath("/plugins/demo/Demo.Plugin.dll");
    /// // Later, when the plugin is no longer used:
    /// // context.Unload();
    /// </code>
    /// </example>
    internal sealed class PluginLoadContext : AssemblyLoadContext
    {
        /// <summary>
        /// Synchronizes first-time loading of shared contract assemblies into the default context.
        /// </summary>
        private static readonly object SharedContractGate = new();

        /// <summary>
        /// Resolves managed and native dependency paths declared in the plugin's dependency manifest.
        /// </summary>
        private readonly AssemblyDependencyResolver _resolver;

        /// <summary>
        /// The canonical directory containing the plugin entry assembly, used as a fallback probe path.
        /// </summary>
        private readonly string _pluginDirectory;

        /// <summary>
        /// Initializes a new collectible load context for the specified plugin assembly.
        /// </summary>
        /// <param name="pluginAssemblyPath">The path to the plugin's managed entry assembly.</param>
        /// <remarks>
        /// The context name is derived from the assembly file name without its extension and the
        /// context is marked collectible so the runtime can release the loaded assembly after unload.
        /// </remarks>
        /// <exception cref="ArgumentNullException">Thrown when the runtime rejects a null path.</exception>
        /// <example>
        /// <code>
        /// var context = new PluginLoadContext("/plugins/demo/Demo.Plugin.dll");
        /// </code>
        /// </example>
        public PluginLoadContext(string pluginAssemblyPath)
            : base(name: $"AIO.Plugin:{Path.GetFileNameWithoutExtension(pluginAssemblyPath)}", isCollectible: true)
        {
            // Canonicalize the entry assembly directory so fallback probing is independent of the working directory.
            _pluginDirectory = Path.GetDirectoryName(Path.GetFullPath(pluginAssemblyPath))!;
            _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
        }

        /// <summary>
        /// Loads an assembly requested by a plugin, sharing the SDK and other contract assemblies with the host.
        /// </summary>
        /// <param name="assemblyName">The identity of the assembly being resolved.</param>
        /// <returns>
        /// The shared contract assembly, a plugin-local assembly loaded from disk, or <see langword="null"/>
        /// to defer resolution to the default context.
        /// </returns>
        /// <remarks>
        /// Returning <see langword="null"/> lets the runtime fall back to the default
        /// <see cref="AssemblyLoadContext"/> for framework assemblies.
        /// </remarks>
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Always unify the SDK assembly with the host instance so IAioPlugin types compare equal across contexts.
            if (string.Equals(assemblyName.Name, typeof(IAioPlugin).Assembly.GetName().Name, StringComparison.Ordinal))
            {
                return typeof(IAioPlugin).Assembly;
            }

            // Unify other plugin contract assemblies (simple names ending in ".Sdk") in the default
            // context. Event and contract types must have one identity across plugin load contexts,
            // otherwise a subscriber's handler type differs from the publisher's event type.
            if (assemblyName.Name is not null &&
                assemblyName.Name.EndsWith(".Sdk", StringComparison.OrdinalIgnoreCase))
            {
                var shared = LoadSharedContractAssembly(assemblyName);
                if (shared is not null)
                {
                    return shared;
                }
            }

            // Prefer the dependency manifest, which is the most accurate source for published plugins.
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            if (path is not null && File.Exists(path))
            {
                return LoadFromAssemblyPath(path);
            }

            // Fall back to a simple next-to-assembly probe for plugins without a complete deps.json.
            var local = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
            if (File.Exists(local))
            {
                return LoadFromAssemblyPath(local);
            }

            // Defer framework and shared-host assemblies to the default load context.
            return null;
        }

        /// <summary>
        /// Loads a shared contract assembly into the default context exactly once.
        /// </summary>
        /// <param name="assemblyName">The shared contract assembly identity.</param>
        /// <returns>The assembly loaded in the default context, or <see langword="null"/> when it cannot be found.</returns>
        private Assembly? LoadSharedContractAssembly(AssemblyName assemblyName)
        {
            var existing = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(assembly =>
                string.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.Ordinal));
            if (existing is not null)
            {
                return existing;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            if (path is null || !File.Exists(path))
            {
                var local = Path.Combine(_pluginDirectory, assemblyName.Name + ".dll");
                path = File.Exists(local) ? local : null;
            }

            if (path is null)
            {
                return null;
            }

            lock (SharedContractGate)
            {
                existing = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(assembly =>
                    string.Equals(assembly.GetName().Name, assemblyName.Name, StringComparison.Ordinal));
                return existing ?? AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            }
        }

        /// <summary>
        /// Resolves a native library dependency for a plugin.
        /// </summary>
        /// <param name="unmanagedDllName">The platform-specific or logical name of the native library.</param>
        /// <returns>
        /// A handle to the loaded native library, or <see cref="IntPtr.Zero"/> when resolution fails.
        /// </returns>
        /// <remarks>
        /// Resolution is delegated entirely to the dependency resolver's native metadata.
        /// </remarks>
        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            // Defer to the deps.json native library mapping; a null path signals failure to the runtime.
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}

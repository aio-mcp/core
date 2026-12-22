using System.Text.RegularExpressions;
using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Tools;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents a plugin tool that has been registered, pairing its declaration
    /// metadata with the runtime handler and the permissions declared by the plugin.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the tool.</param>
    /// <param name="Descriptor">The descriptor describing the tool's name and requested permissions.</param>
    /// <param name="Handler">The delegate invoked to execute the tool.</param>
    /// <param name="DeclaredPermissions">The permission set declared by the owning plugin.</param>
    /// <example>
    /// <code>
    /// var tool = registry.Get("read_file");
    /// if (tool is not null)
    /// {
    ///     var evaluation = registry.Evaluate(tool);
    /// }
    /// </code>
    /// </example>
    public sealed record RegisteredTool(
        string PluginId,
        ToolDescriptor Descriptor,
        ToolHandler Handler,
        AioPermission DeclaredPermissions);

    /// <summary>
    /// Thread-safe registry of plugin-contributed tools. Registrations are validated for
    /// name format, uniqueness, reserved core-tool collisions, and conflicts before storage,
    /// and permission requests are evaluated through the shared <see cref="PermissionPolicy"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// var registry = new ToolRegistry(permissions);
    /// var errors = registry.Validate("my-plugin", registrations, reservedNames);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("my-plugin", registrations, declaredPermissions);
    /// }
    /// </code>
    /// </example>
    public sealed partial class ToolRegistry
    {
        /// <summary>
        /// Maps tool names to their registered entries using case-insensitive lookup.
        /// </summary>
        private readonly Dictionary<string, RegisteredTool> _tools = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The shared permission policy used to evaluate tool permission requests.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// Synchronizes access to the tool dictionary across concurrent callers.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="ToolRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate tool permission requests.</param>
        /// <example>
        /// <code>
        /// var registry = new ToolRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public ToolRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the number of tools currently registered.
        /// </summary>
        /// <value>The count of registered tools.</value>
        /// <example>
        /// <code>
        /// int total = registry.Count;
        /// </code>
        /// </example>
        public int Count
        {
            get
            {
                // Guard the dictionary read so a concurrent registration cannot race the count.
                lock (_gate)
                {
                    return _tools.Count;
                }
            }
        }

        /// <summary>
        /// Validates a plugin's tool registrations without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The tool registrations to validate.</param>
        /// <param name="reservedNames">Optional core tool names that plugins may not claim.</param>
        /// <returns>A list of human-readable validation errors; empty when the registrations are valid.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; errors = registry.Validate("my-plugin", registrations, ["query"]);
        /// if (errors.Count == 0)
        /// {
        ///     registry.Register("my-plugin", registrations, permissions);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<ToolRegistration> registrations, IEnumerable<string>? reservedNames = null)
        {
            var errors = new List<string>();
            // Track names declared within the current batch to detect duplicates.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Copy the reserved names into a case-insensitive set for constant-time checks.
            var reserved = new HashSet<string>(reservedNames ?? [], StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    var descriptor = registration.Descriptor;
                    // Tool names must be 1-64 letters, digits, underscores, or hyphens.
                    if (string.IsNullOrWhiteSpace(descriptor.Name) || !ToolNameRegex().IsMatch(descriptor.Name))
                    {
                        errors.Add($"Plugin tool name '{descriptor.Name}' is invalid. Use 1-64 letters, digits, underscores or hyphens.");
                        // Skip remaining checks for an entry with an unusable name.
                        continue;
                    }

                    // Duplicate declarations inside the same plugin are reported so all issues surface.
                    if (!seen.Add(descriptor.Name))
                    {
                        errors.Add($"Tool '{descriptor.Name}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // Plugin tools may not shadow core platform tools.
                    if (reserved.Contains(descriptor.Name))
                    {
                        errors.Add($"Tool '{descriptor.Name}' from plugin '{pluginId}' conflicts with a core platform tool.");
                    }

                    // A collision with an already-registered tool from another plugin is a conflict.
                    if (_tools.TryGetValue(descriptor.Name, out var existing))
                    {
                        errors.Add($"Tool '{descriptor.Name}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // A tool without a handler cannot be invoked at runtime.
                    if (registration.Handler is null)
                    {
                        errors.Add($"Tool '{descriptor.Name}' has no handler.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers a plugin's tools, replacing any existing entries with the same name.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The tool registrations to store.</param>
        /// <param name="declaredPermissions">The permission set declared by the owning plugin.</param>
        /// <example>
        /// <code>
        /// registry.Register("my-plugin", registrations, declaredPermissions);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<ToolRegistration> registrations, AioPermission declaredPermissions)
        {
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    // Insert or overwrite by name so repeated registrations are last-writer-wins.
                    _tools[registration.Descriptor.Name] = new RegisteredTool(
                        pluginId,
                        registration.Descriptor,
                        registration.Handler,
                        declaredPermissions);
                }
            }
        }

        /// <summary>
        /// Looks up a registered tool by name.
        /// </summary>
        /// <param name="name">The tool name to look up; comparison is case-insensitive.</param>
        /// <returns>The matching tool, or <see langword="null"/> when no tool is registered.</returns>
        /// <example>
        /// <code>
        /// RegisteredTool? tool = registry.Get("read_file");
        /// </code>
        /// </example>
        public RegisteredTool? Get(string name)
        {
            lock (_gate)
            {
                return _tools.TryGetValue(name, out var tool) ? tool : null;
            }
        }

        /// <summary>
        /// Returns all registered tools ordered by name.
        /// </summary>
        /// <returns>A snapshot list of registered tools sorted case-insensitively by name.</returns>
        /// <example>
        /// <code>
        /// foreach (var tool in registry.All())
        /// {
        ///     Console.WriteLine(tool.Descriptor.Name);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredTool> All()
        {
            lock (_gate)
            {
                // Materialize a sorted snapshot so callers can enumerate without holding the lock.
                return _tools.Values.OrderBy(t => t.Descriptor.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Evaluates the permission request of a registered tool against the plugin's declared permissions.
        /// </summary>
        /// <param name="tool">The registered tool whose permissions should be evaluated.</param>
        /// <returns>The permission evaluation result produced by the shared policy.</returns>
        /// <example>
        /// <code>
        /// var tool = registry.Get("read_file");
        /// if (tool is not null)
        /// {
        ///     PermissionEvaluation result = registry.Evaluate(tool);
        /// }
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(RegisteredTool tool)
        {
            // Pass the plugin identity, the plugin's declared permission set, and the tool's requested permissions.
            return _permissions.Evaluate(tool.PluginId, [tool.DeclaredPermissions], tool.Descriptor.Permissions);
        }

        /// <summary>
        /// Gets the source-generated regex that validates plugin tool names.
        /// Accepts 1 to 64 ASCII letters, digits, underscores, or hyphens.
        /// </summary>
        /// <returns>The compiled regular expression instance used for tool name validation.</returns>
        /// <example>
        /// <code>
        /// bool valid = ToolNameRegex().IsMatch("read_file");
        /// </code>
        /// </example>
        [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
        private static partial Regex ToolNameRegex();
    }

    /// <summary>
    /// Represents a resource that has been registered by a plugin, pairing its declaration
    /// metadata with the runtime handler and the permissions declared by the plugin.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the resource.</param>
    /// <param name="Descriptor">The descriptor describing the resource's URI and requested permissions.</param>
    /// <param name="Handler">The delegate invoked to read the resource.</param>
    /// <param name="DeclaredPermissions">The permission set declared by the owning plugin.</param>
    /// <example>
    /// <code>
    /// var resource = registry.Get("file:///docs/readme.md");
    /// if (resource is not null)
    /// {
    ///     var evaluation = registry.Evaluate(resource);
    /// }
    /// </code>
    /// </example>
    public sealed record RegisteredResource(
        string PluginId,
        ResourceDescriptor Descriptor,
        ResourceHandler Handler,
        AioPermission DeclaredPermissions);

    /// <summary>
    /// Thread-safe registry of plugin-contributed resources. Registrations are validated for
    /// absolute URI syntax, reserved scheme usage, uniqueness, and conflicts before storage.
    /// </summary>
    /// <example>
    /// <code>
    /// var registry = new ResourceRegistry(permissions);
    /// var errors = registry.Validate("my-plugin", registrations);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("my-plugin", registrations, declaredPermissions);
    /// }
    /// </code>
    /// </example>
    public sealed class ResourceRegistry
    {
        /// <summary>
        /// Maps resource URIs to their registered entries using case-insensitive lookup.
        /// </summary>
        private readonly Dictionary<string, RegisteredResource> _resources = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The shared permission policy used to evaluate resource permission requests.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// Synchronizes access to the resource dictionary across concurrent callers.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="ResourceRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate resource permission requests.</param>
        /// <example>
        /// <code>
        /// var registry = new ResourceRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public ResourceRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Validates a plugin's resource registrations without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The resource registrations to validate.</param>
        /// <returns>A list of human-readable validation errors; empty when the registrations are valid.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; errors = registry.Validate("my-plugin", registrations);
        /// if (errors.Count == 0)
        /// {
        ///     registry.Register("my-plugin", registrations, permissions);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<ResourceRegistration> registrations)
        {
            var errors = new List<string>();
            // Track URIs declared within the current batch to detect duplicates.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    var descriptor = registration.Descriptor;
                    // Resource URIs must be non-blank and parse as absolute URIs.
                    if (string.IsNullOrWhiteSpace(descriptor.Uri) ||
                        !Uri.TryCreate(descriptor.Uri, UriKind.Absolute, out _))
                    {
                        errors.Add($"Resource URI '{descriptor.Uri}' is invalid; an absolute URI is required.");
                        // Skip remaining checks for an entry with an unusable URI.
                        continue;
                    }

                    // The aio:// scheme is reserved for built-in platform resources.
                    if (descriptor.Uri.StartsWith("aio://", StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add($"Resource URI '{descriptor.Uri}' from plugin '{pluginId}' uses the reserved aio:// scheme.");
                    }

                    // Duplicate declarations inside the same plugin are reported so all issues surface.
                    if (!seen.Add(descriptor.Uri))
                    {
                        errors.Add($"Resource URI '{descriptor.Uri}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // A collision with an already-registered resource from another plugin is a conflict.
                    if (_resources.TryGetValue(descriptor.Uri, out var existing))
                    {
                        errors.Add($"Resource URI '{descriptor.Uri}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // A resource without a handler cannot be read at runtime.
                    if (registration.Handler is null)
                    {
                        errors.Add($"Resource '{descriptor.Uri}' has no handler.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers a plugin's resources, replacing any existing entries with the same URI.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The resource registrations to store.</param>
        /// <param name="declaredPermissions">The permission set declared by the owning plugin.</param>
        /// <example>
        /// <code>
        /// registry.Register("my-plugin", registrations, declaredPermissions);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<ResourceRegistration> registrations, AioPermission declaredPermissions)
        {
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    // Insert or overwrite by URI so repeated registrations are last-writer-wins.
                    _resources[registration.Descriptor.Uri] = new RegisteredResource(
                        pluginId,
                        registration.Descriptor,
                        registration.Handler,
                        declaredPermissions);
                }
            }
        }

        /// <summary>
        /// Looks up a registered resource by URI.
        /// </summary>
        /// <param name="uri">The resource URI to look up; comparison is case-insensitive.</param>
        /// <returns>The matching resource, or <see langword="null"/> when no resource is registered.</returns>
        /// <example>
        /// <code>
        /// RegisteredResource? resource = registry.Get("file:///docs/readme.md");
        /// </code>
        /// </example>
        public RegisteredResource? Get(string uri)
        {
            lock (_gate)
            {
                return _resources.TryGetValue(uri, out var resource) ? resource : null;
            }
        }

        /// <summary>
        /// Returns all registered resources ordered by URI.
        /// </summary>
        /// <returns>A snapshot list of registered resources sorted case-insensitively by URI.</returns>
        /// <example>
        /// <code>
        /// foreach (var resource in registry.All())
        /// {
        ///     Console.WriteLine(resource.Descriptor.Uri);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredResource> All()
        {
            lock (_gate)
            {
                // Materialize a sorted snapshot so callers can enumerate without holding the lock.
                return _resources.Values.OrderBy(r => r.Descriptor.Uri, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Evaluates the permission request of a registered resource against the plugin's declared permissions.
        /// </summary>
        /// <param name="resource">The registered resource whose permissions should be evaluated.</param>
        /// <returns>The permission evaluation result produced by the shared policy.</returns>
        /// <example>
        /// <code>
        /// var resource = registry.Get("file:///docs/readme.md");
        /// if (resource is not null)
        /// {
        ///     PermissionEvaluation result = registry.Evaluate(resource);
        /// }
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(RegisteredResource resource)
        {
            // Pass the plugin identity, the plugin's declared permission set, and the resource's requested permissions.
            return _permissions.Evaluate(resource.PluginId, [resource.DeclaredPermissions], resource.Descriptor.Permissions);
        }
    }
}

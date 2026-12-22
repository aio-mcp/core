using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Context;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents a context provider that has been registered by a plugin, pairing its
    /// declaration metadata with the runtime handler and the permissions declared by the plugin.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the context provider.</param>
    /// <param name="Descriptor">The descriptor describing the provider's identifier and requested permissions.</param>
    /// <param name="Handler">The delegate invoked to produce context for a request.</param>
    /// <param name="DeclaredPermissions">The permission set declared by the owning plugin.</param>
    /// <example>
    /// <code>
    /// var provider = registry.Get("context.docs");
    /// if (provider is not null)
    /// {
    ///     var evaluation = registry.Evaluate(provider);
    /// }
    /// </code>
    /// </example>
    public sealed record RegisteredContextProvider(
        string PluginId,
        ContextProviderDescriptor Descriptor,
        ContextProviderHandler Handler,
        AioPermission DeclaredPermissions);

    /// <summary>
    /// Thread-safe registry of plugin-contributed context providers. Registrations are validated
    /// for uniqueness and conflicts before being stored, and permission requests are evaluated
    /// through the shared <see cref="PermissionPolicy"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// var registry = new ContextProviderRegistry(permissions);
    /// var errors = registry.Validate("my-plugin", registrations);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("my-plugin", registrations, declaredPermissions);
    /// }
    /// </code>
    /// </example>
    public sealed class ContextProviderRegistry
    {
        /// <summary>
        /// Maps context provider identifiers to their registered entries using case-insensitive lookup.
        /// </summary>
        private readonly Dictionary<string, RegisteredContextProvider> _providers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The shared permission policy used to evaluate provider permission requests.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// Synchronizes access to the provider dictionary across concurrent callers.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="ContextProviderRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate provider permission requests.</param>
        /// <example>
        /// <code>
        /// var registry = new ContextProviderRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public ContextProviderRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the number of context providers currently registered.
        /// </summary>
        /// <value>The count of registered providers.</value>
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
                    return _providers.Count;
                }
            }
        }

        /// <summary>
        /// Validates a plugin's context provider registrations without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The registrations to validate.</param>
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
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<ContextProviderRegistration> registrations)
        {
            var errors = new List<string>();
            // Track identifiers declared within the current batch to detect duplicates early.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    var descriptor = registration.Descriptor;
                    if (string.IsNullOrWhiteSpace(descriptor.Id))
                    {
                        errors.Add("Context provider id is required.");
                        // Skip remaining checks for an entry that cannot be keyed.
                        continue;
                    }

                    // Duplicate declarations inside the same plugin are reported but validation continues
                    // so that every problem in the batch is surfaced at once.
                    if (!seen.Add(descriptor.Id))
                    {
                        errors.Add($"Context provider '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // A collision with an already-registered provider from another plugin is a conflict.
                    if (_providers.TryGetValue(descriptor.Id, out var existing))
                    {
                        errors.Add($"Context provider '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // A provider without a handler cannot be invoked at runtime.
                    if (registration.Handler is null)
                    {
                        errors.Add($"Context provider '{descriptor.Id}' has no handler.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers a plugin's context providers, replacing any entries with the same identifier.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The context provider registrations to store.</param>
        /// <param name="declaredPermissions">The permission set declared by the owning plugin.</param>
        /// <example>
        /// <code>
        /// registry.Register("my-plugin", registrations, declaredPermissions);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<ContextProviderRegistration> registrations, AioPermission declaredPermissions)
        {
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    // Insert or overwrite by identifier so repeated registrations are last-writer-wins.
                    _providers[registration.Descriptor.Id] = new RegisteredContextProvider(
                        pluginId,
                        registration.Descriptor,
                        registration.Handler,
                        declaredPermissions);
                }
            }
        }

        /// <summary>
        /// Looks up a registered context provider by identifier.
        /// </summary>
        /// <param name="id">The context provider identifier to look up; comparison is case-insensitive.</param>
        /// <returns>The matching provider, or <see langword="null"/> when no provider is registered.</returns>
        /// <example>
        /// <code>
        /// RegisteredContextProvider? provider = registry.Get("context.docs");
        /// </code>
        /// </example>
        public RegisteredContextProvider? Get(string id)
        {
            lock (_gate)
            {
                return _providers.TryGetValue(id, out var provider) ? provider : null;
            }
        }

        /// <summary>
        /// Returns all registered context providers ordered by identifier.
        /// </summary>
        /// <returns>A snapshot list of registered providers sorted case-insensitively by identifier.</returns>
        /// <example>
        /// <code>
        /// foreach (var provider in registry.All())
        /// {
        ///     Console.WriteLine(provider.Descriptor.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredContextProvider> All()
        {
            lock (_gate)
            {
                // Materialize a sorted snapshot so callers can enumerate without holding the lock.
                return _providers.Values.OrderBy(p => p.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Evaluates the permission request of a registered context provider against the plugin's declared permissions.
        /// </summary>
        /// <param name="provider">The registered provider whose permissions should be evaluated.</param>
        /// <returns>The permission evaluation result produced by the shared policy.</returns>
        /// <example>
        /// <code>
        /// var provider = registry.Get("context.docs");
        /// if (provider is not null)
        /// {
        ///     PermissionEvaluation result = registry.Evaluate(provider);
        /// }
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(RegisteredContextProvider provider)
        {
            // Pass the plugin identity, the plugin's declared permission set, and the provider's requested permissions.
            return _permissions.Evaluate(provider.PluginId, [provider.DeclaredPermissions], provider.Descriptor.Permissions);
        }
    }
}

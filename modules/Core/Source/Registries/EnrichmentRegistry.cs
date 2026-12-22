using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Enrichment;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents an enrichment provider that has been registered by a plugin, pairing its
    /// declaration metadata with the runtime handler and the permissions declared by the plugin.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the enricher.</param>
    /// <param name="Descriptor">The descriptor describing the enricher's subscriptions and permissions.</param>
    /// <param name="Handler">The delegate invoked to perform enrichment.</param>
    /// <param name="DeclaredPermissions">The permission set declared by the owning plugin.</param>
    /// <example>
    /// <code>
    /// var enricher = registry.Get("enrich.markdown");
    /// if (enricher is not null)
    /// {
    ///     var evaluation = registry.Evaluate(enricher);
    /// }
    /// </code>
    /// </example>
    public sealed record RegisteredEnricher(
        string PluginId,
        EnrichmentProviderDescriptor Descriptor,
        EnrichmentHandler Handler,
        AioPermission DeclaredPermissions);

    /// <summary>
    /// Thread-safe registry of plugin-contributed enrichment providers. Registrations are validated
    /// for uniqueness, required metadata, and conflicts before being stored. Matching selects
    /// providers subscribed to a target capability without allowing self-enrichment.
    /// </summary>
    /// <example>
    /// <code>
    /// var registry = new EnrichmentRegistry(permissions);
    /// var errors = registry.Validate("my-plugin", registrations);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("my-plugin", registrations, declaredPermissions);
    /// }
    /// </code>
    /// </example>
    public sealed class EnrichmentRegistry
    {
        /// <summary>
        /// Maps enrichment provider identifiers to their registered entries using case-insensitive lookup.
        /// </summary>
        private readonly Dictionary<string, RegisteredEnricher> _enrichers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The shared permission policy used to evaluate enricher permission requests.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// Synchronizes access to the enricher dictionary across concurrent callers.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="EnrichmentRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate enricher permission requests.</param>
        /// <example>
        /// <code>
        /// var registry = new EnrichmentRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public EnrichmentRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the number of enrichment providers currently registered.
        /// </summary>
        /// <value>The count of registered enrichers.</value>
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
                    return _enrichers.Count;
                }
            }
        }

        /// <summary>
        /// Validates a plugin's enrichment provider registrations without mutating the registry.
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
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<EnricherRegistration> registrations)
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
                        errors.Add("Enrichment provider id is required.");
                        // Skip remaining checks for an entry that cannot be keyed.
                        continue;
                    }

                    // Duplicate declarations inside the same plugin are reported but validation continues
                    // so that every problem in the batch is surfaced at once.
                    if (!seen.Add(descriptor.Id))
                    {
                        errors.Add($"Enrichment provider '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // A collision with an already-registered enricher from another plugin is a conflict.
                    if (_enrichers.TryGetValue(descriptor.Id, out var existing))
                    {
                        errors.Add($"Enrichment provider '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // Enrichers must expose a display name for discovery and diagnostics.
                    if (string.IsNullOrWhiteSpace(descriptor.Name))
                    {
                        errors.Add($"Enrichment provider '{descriptor.Id}' must have a name.");
                    }

                    // An enricher with no subscriptions can never match a target capability.
                    if (descriptor.CapabilityIds.Count == 0 &&
                        descriptor.Categories.Count == 0 &&
                        descriptor.ResultTypes.Count == 0)
                    {
                        errors.Add($"Enrichment provider '{descriptor.Id}' must subscribe to at least one capability, category or result type.");
                    }

                    // An enricher without a handler cannot be invoked at runtime.
                    if (registration.Handler is null)
                    {
                        errors.Add($"Enrichment provider '{descriptor.Id}' has no handler.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers a plugin's enrichment providers, replacing any entries with the same identifier.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the registrations.</param>
        /// <param name="registrations">The enrichment provider registrations to store.</param>
        /// <param name="declaredPermissions">The permission set declared by the owning plugin.</param>
        /// <example>
        /// <code>
        /// registry.Register("my-plugin", registrations, declaredPermissions);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<EnricherRegistration> registrations, AioPermission declaredPermissions)
        {
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    // Insert or overwrite by identifier so repeated registrations are last-writer-wins.
                    _enrichers[registration.Descriptor.Id] = new RegisteredEnricher(
                        pluginId,
                        registration.Descriptor,
                        registration.Handler,
                        declaredPermissions);
                }
            }
        }

        /// <summary>
        /// Looks up a registered enrichment provider by identifier.
        /// </summary>
        /// <param name="id">The enricher identifier to look up; comparison is case-insensitive.</param>
        /// <returns>The matching enricher, or <see langword="null"/> when no enricher is registered.</returns>
        /// <example>
        /// <code>
        /// RegisteredEnricher? enricher = registry.Get("enrich.markdown");
        /// </code>
        /// </example>
        public RegisteredEnricher? Get(string id)
        {
            lock (_gate)
            {
                return _enrichers.TryGetValue(id, out var enricher) ? enricher : null;
            }
        }

        /// <summary>
        /// Returns all registered enrichment providers ordered by identifier.
        /// </summary>
        /// <returns>A snapshot list of registered enrichers sorted case-insensitively by identifier.</returns>
        /// <example>
        /// <code>
        /// foreach (var enricher in registry.All())
        /// {
        ///     Console.WriteLine(enricher.Descriptor.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredEnricher> All()
        {
            lock (_gate)
            {
                // Materialize a sorted snapshot so callers can enumerate without holding the lock.
                return _enrichers.Values.OrderBy(e => e.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Evaluates the permission request of a registered enrichment provider against the plugin's declared permissions.
        /// </summary>
        /// <param name="enricher">The registered enricher whose permissions should be evaluated.</param>
        /// <returns>The permission evaluation result produced by the shared policy.</returns>
        /// <example>
        /// <code>
        /// var enricher = registry.Get("enrich.markdown");
        /// if (enricher is not null)
        /// {
        ///     PermissionEvaluation result = registry.Evaluate(enricher);
        /// }
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(RegisteredEnricher enricher)
        {
            // Pass the plugin identity, the plugin's declared permission set, and the enricher's requested permissions.
            return _permissions.Evaluate(enricher.PluginId, [enricher.DeclaredPermissions], enricher.Descriptor.Permissions);
        }

        /// <summary>
        /// Find providers subscribed to the target capability by capability id, task category or output type.
        /// A provider never enriches a capability from its own plugin.
        /// </summary>
        /// <param name="targetPluginId">The identifier of the plugin that owns the target capability.</param>
        /// <param name="targetCapabilityId">The identifier of the target capability.</param>
        /// <param name="targetCategories">The task categories associated with the target capability.</param>
        /// <param name="targetOutputTypes">The output types produced by the target capability.</param>
        /// <returns>Matching enrichers ordered by descending priority, then by identifier.</returns>
        /// <example>
        /// <code>
        /// var matches = registry.FindMatches(
        ///     "other-plugin",
        ///     "capability.summarize",
        ///     ["analysis"],
        ///     ["text/markdown"]);
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredEnricher> FindMatches(
            string targetPluginId,
            string targetCapabilityId,
            IReadOnlyList<string> targetCategories,
            IReadOnlyList<string> targetOutputTypes)
        {
            return All()
                // Never let a plugin enrich its own capability, even if it subscribes to it.
                .Where(e => !string.Equals(e.PluginId, targetPluginId, StringComparison.OrdinalIgnoreCase))
                // A match occurs on any of: exact capability id, overlapping output type,
                // or overlapping category (only when the provider declares categories).
                .Where(e =>
                    e.Descriptor.CapabilityIds.Contains(targetCapabilityId, StringComparer.OrdinalIgnoreCase) ||
                    e.Descriptor.ResultTypes.Any(t => targetOutputTypes.Contains(t, StringComparer.OrdinalIgnoreCase)) ||
                    (e.Descriptor.Categories.Count > 0 &&
                     e.Descriptor.Categories.Any(c => targetCategories.Contains(c, StringComparer.OrdinalIgnoreCase))))
                // Higher priority runs first; identifier provides a deterministic tie-breaker.
                .OrderByDescending(e => e.Descriptor.Priority)
                .ThenBy(e => e.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Finds providers that match the supplied capability descriptor by delegating to
        /// <see cref="FindMatches"/> using its identifier, categories, and outputs.
        /// </summary>
        /// <param name="targetPluginId">The identifier of the plugin that owns the target capability.</param>
        /// <param name="descriptor">The capability descriptor describing the target.</param>
        /// <returns>Matching enrichers ordered by descending priority, then by identifier.</returns>
        /// <example>
        /// <code>
        /// var matches = registry.FindMatchesForCapability("other-plugin", capability.Descriptor);
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredEnricher> FindMatchesForCapability(string targetPluginId, Sdk.Capabilities.CapabilityDescriptor descriptor)
        {
            // Reuse the general matching pipeline with the capability's declared metadata.
            return FindMatches(targetPluginId, descriptor.Id, descriptor.Categories, descriptor.Outputs);
        }
    }
}

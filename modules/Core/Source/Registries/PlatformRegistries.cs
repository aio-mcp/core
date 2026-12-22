using AIO.Core.Configuration;

namespace AIO.Core.Registries
{
    /// <summary>All contribution registries owned by the platform.</summary>
    /// <example>
    /// <code>
    /// var registries = new PlatformRegistries(permissions, new[] { "core_tool" });
    /// var toolCount = registries.Tools.Count;
    /// </code>
    /// </example>
    public sealed class PlatformRegistries
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="PlatformRegistries"/> class and creates
        /// each registry that shares the supplied permission policy.
        /// </summary>
        /// <param name="permissions">The shared permission policy used by all owned registries.</param>
        /// <param name="reservedToolNames">
        /// Optional tool names reserved by the core platform that plugins may not register.
        /// </param>
        /// <example>
        /// <code>
        /// var registries = new PlatformRegistries(permissions, new[] { "core_tool" });
        /// </code>
        /// </example>
        public PlatformRegistries(PermissionPolicy permissions, IEnumerable<string>? reservedToolNames = null)
        {
            Permissions = permissions;
            // Each registry receives the same policy so permission evaluation is consistent platform-wide.
            Capabilities = new CapabilityRegistry(permissions);
            Skills = new SkillRegistry(permissions);
            // Categories depend on the capability and skill registries to resolve cross-references.
            Categories = new CategoryRegistry(Capabilities, Skills);
            FileTypes = new FileTypeRegistry(permissions);
            Enrichers = new EnrichmentRegistry(permissions);
            ContextProviders = new ContextProviderRegistry(permissions);
            Tools = new ToolRegistry(permissions);
            Resources = new ResourceRegistry(permissions);
            // Normalize reserved names into a case-insensitive set for fast lookups during validation.
            ReservedToolNames = (reservedToolNames ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Gets the shared permission policy used by all registries.
        /// </summary>
        /// <value>The permission policy instance supplied at construction.</value>
        /// <example>
        /// <code>
        /// PermissionPolicy policy = registries.Permissions;
        /// </code>
        /// </example>
        public PermissionPolicy Permissions { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed capabilities.
        /// </summary>
        /// <value>The capability registry.</value>
        /// <example>
        /// <code>
        /// var capabilities = registries.Capabilities.All();
        /// </code>
        /// </example>
        public CapabilityRegistry Capabilities { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed skills.
        /// </summary>
        /// <value>The skill registry.</value>
        /// <example>
        /// <code>
        /// var skills = registries.Skills.All();
        /// </code>
        /// </example>
        public SkillRegistry Skills { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed task categories.
        /// </summary>
        /// <value>The category registry.</value>
        /// <example>
        /// <code>
        /// var categories = registries.Categories.All();
        /// </code>
        /// </example>
        public CategoryRegistry Categories { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed file types and file handlers.
        /// </summary>
        /// <value>The file type registry.</value>
        /// <example>
        /// <code>
        /// var fileTypes = registries.FileTypes.AllTypes();
        /// </code>
        /// </example>
        public FileTypeRegistry FileTypes { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed enrichment providers.
        /// </summary>
        /// <value>The enrichment registry.</value>
        /// <example>
        /// <code>
        /// var enrichers = registries.Enrichers.All();
        /// </code>
        /// </example>
        public EnrichmentRegistry Enrichers { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed context providers.
        /// </summary>
        /// <value>The context provider registry.</value>
        /// <example>
        /// <code>
        /// var providers = registries.ContextProviders.All();
        /// </code>
        /// </example>
        public ContextProviderRegistry ContextProviders { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed tools.
        /// </summary>
        /// <value>The tool registry.</value>
        /// <example>
        /// <code>
        /// var tools = registries.Tools.All();
        /// </code>
        /// </example>
        public ToolRegistry Tools { get; }

        /// <summary>
        /// Gets the registry for plugin-contributed resources.
        /// </summary>
        /// <value>The resource registry.</value>
        /// <example>
        /// <code>
        /// var resources = registries.Resources.All();
        /// </code>
        /// </example>
        public ResourceRegistry Resources { get; }

        /// <summary>
        /// Gets the set of core tool names that plugins are not permitted to register.
        /// </summary>
        /// <value>A case-insensitive read-only set of reserved tool names.</value>
        /// <example>
        /// <code>
        /// bool isReserved = registries.ReservedToolNames.Contains("core_tool");
        /// </code>
        /// </example>
        public IReadOnlySet<string> ReservedToolNames { get; }
    }
}

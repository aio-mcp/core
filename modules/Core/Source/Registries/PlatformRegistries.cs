using AIO.Core.Configuration;

namespace AIO.Core.Registries;

/// <summary>All contribution registries owned by the platform.</summary>
public sealed class PlatformRegistries
{
    public PlatformRegistries(PermissionPolicy permissions, IEnumerable<string>? reservedToolNames = null)
    {
        Permissions = permissions;
        Capabilities = new CapabilityRegistry(permissions);
        Skills = new SkillRegistry(permissions);
        Categories = new CategoryRegistry(Capabilities, Skills);
        FileTypes = new FileTypeRegistry(permissions);
        Enrichers = new EnrichmentRegistry(permissions);
        ContextProviders = new ContextProviderRegistry(permissions);
        Tools = new ToolRegistry(permissions);
        Resources = new ResourceRegistry(permissions);
        ReservedToolNames = (reservedToolNames ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public PermissionPolicy Permissions { get; }
    public CapabilityRegistry Capabilities { get; }
    public SkillRegistry Skills { get; }
    public CategoryRegistry Categories { get; }
    public FileTypeRegistry FileTypes { get; }
    public EnrichmentRegistry Enrichers { get; }
    public ContextProviderRegistry ContextProviders { get; }
    public ToolRegistry Tools { get; }
    public ResourceRegistry Resources { get; }
    public IReadOnlySet<string> ReservedToolNames { get; }
}

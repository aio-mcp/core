using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Enrichment;

namespace AIO.Core.Registries;

public sealed record RegisteredEnricher(
    string PluginId,
    EnrichmentProviderDescriptor Descriptor,
    EnrichmentHandler Handler,
    AioPermission DeclaredPermissions);

public sealed class EnrichmentRegistry
{
    private readonly Dictionary<string, RegisteredEnricher> _enrichers = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public EnrichmentRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _enrichers.Count;
            }
        }
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<EnricherRegistration> registrations)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                var descriptor = registration.Descriptor;
                if (string.IsNullOrWhiteSpace(descriptor.Id))
                {
                    errors.Add("Enrichment provider id is required.");
                    continue;
                }

                if (!seen.Add(descriptor.Id))
                {
                    errors.Add($"Enrichment provider '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                }

                if (_enrichers.TryGetValue(descriptor.Id, out var existing))
                {
                    errors.Add($"Enrichment provider '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (string.IsNullOrWhiteSpace(descriptor.Name))
                {
                    errors.Add($"Enrichment provider '{descriptor.Id}' must have a name.");
                }

                if (descriptor.CapabilityIds.Count == 0 &&
                    descriptor.Categories.Count == 0 &&
                    descriptor.ResultTypes.Count == 0)
                {
                    errors.Add($"Enrichment provider '{descriptor.Id}' must subscribe to at least one capability, category or result type.");
                }

                if (registration.Handler is null)
                {
                    errors.Add($"Enrichment provider '{descriptor.Id}' has no handler.");
                }
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<EnricherRegistration> registrations, AioPermission declaredPermissions)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _enrichers[registration.Descriptor.Id] = new RegisteredEnricher(
                    pluginId,
                    registration.Descriptor,
                    registration.Handler,
                    declaredPermissions);
            }
        }
    }

    public RegisteredEnricher? Get(string id)
    {
        lock (_gate)
        {
            return _enrichers.TryGetValue(id, out var enricher) ? enricher : null;
        }
    }

    public IReadOnlyList<RegisteredEnricher> All()
    {
        lock (_gate)
        {
            return _enrichers.Values.OrderBy(e => e.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public PermissionEvaluation Evaluate(RegisteredEnricher enricher)
    {
        return _permissions.Evaluate(enricher.PluginId, [enricher.DeclaredPermissions], enricher.Descriptor.Permissions);
    }

    /// <summary>
    /// Find providers subscribed to the target capability by capability id, task category or output type.
    /// A provider never enriches a capability from its own plugin.
    /// </summary>
    public IReadOnlyList<RegisteredEnricher> FindMatches(
        string targetPluginId,
        string targetCapabilityId,
        IReadOnlyList<string> targetCategories,
        IReadOnlyList<string> targetOutputTypes)
    {
        return All()
            .Where(e => !string.Equals(e.PluginId, targetPluginId, StringComparison.OrdinalIgnoreCase))
            .Where(e =>
                e.Descriptor.CapabilityIds.Contains(targetCapabilityId, StringComparer.OrdinalIgnoreCase) ||
                e.Descriptor.ResultTypes.Any(t => targetOutputTypes.Contains(t, StringComparer.OrdinalIgnoreCase)) ||
                (e.Descriptor.Categories.Count > 0 &&
                 e.Descriptor.Categories.Any(c => targetCategories.Contains(c, StringComparer.OrdinalIgnoreCase))))
            .OrderByDescending(e => e.Descriptor.Priority)
            .ThenBy(e => e.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<RegisteredEnricher> FindMatchesForCapability(string targetPluginId, Sdk.Capabilities.CapabilityDescriptor descriptor)
    {
        return FindMatches(targetPluginId, descriptor.Id, descriptor.Categories, descriptor.Outputs);
    }
}

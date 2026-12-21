using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Capabilities;

namespace AIO.Core.Registries;

public sealed record RegisteredCapability(
    string PluginId,
    CapabilityDescriptor Descriptor,
    CapabilityHandler Handler,
    AioPermission DeclaredPermissions);

public sealed record CapabilityQuery
{
    public string? Query { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Category { get; init; }
    public string? InputType { get; init; }
    public string? OutputType { get; init; }
    public string? PluginId { get; init; }
    public bool IncludeUnavailable { get; init; }
    public int Limit { get; init; } = 10;
    public int Offset { get; init; }
}

public sealed record CapabilitySearchHit(
    RegisteredCapability Registration,
    double Score,
    IReadOnlyList<string> Reasons,
    PermissionEvaluation Availability);

public sealed class CapabilityRegistry
{
    private readonly Dictionary<string, RegisteredCapability> _capabilities = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public CapabilityRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _capabilities.Count;
            }
        }
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<CapabilityRegistration> registrations)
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
                    errors.Add("Capability id is required.");
                    continue;
                }

                if (!seen.Add(descriptor.Id))
                {
                    errors.Add($"Capability '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                }

                if (_capabilities.TryGetValue(descriptor.Id, out var existing))
                {
                    errors.Add($"Capability '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (string.IsNullOrWhiteSpace(descriptor.Name))
                {
                    errors.Add($"Capability '{descriptor.Id}' must have a name.");
                }

                if (registration.Handler is null)
                {
                    errors.Add($"Capability '{descriptor.Id}' has no handler.");
                }
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<CapabilityRegistration> registrations, AioPermission declaredPermissions)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _capabilities[registration.Descriptor.Id] = new RegisteredCapability(
                    pluginId,
                    registration.Descriptor,
                    registration.Handler,
                    declaredPermissions);
            }
        }
    }

    public bool TryGet(string id, out RegisteredCapability capability)
    {
        lock (_gate)
        {
            return _capabilities.TryGetValue(id, out capability!);
        }
    }

    public RegisteredCapability? Get(string id)
    {
        lock (_gate)
        {
            return _capabilities.TryGetValue(id, out var capability) ? capability : null;
        }
    }

    public IReadOnlyList<RegisteredCapability> All()
    {
        lock (_gate)
        {
            return _capabilities.Values.OrderBy(c => c.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public PermissionEvaluation Evaluate(RegisteredCapability capability)
    {
        return _permissions.Evaluate(capability.PluginId, [capability.DeclaredPermissions], capability.Descriptor.Permissions);
    }

    public IReadOnlyList<CapabilitySearchHit> Search(CapabilityQuery query)
    {
        var hits = CollectHits(query);
        var offset = Math.Max(0, query.Offset);
        var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 100);
        return hits.Skip(offset).Take(limit).ToList();
    }

    public int CountSearch(CapabilityQuery query)
    {
        return CollectHits(query).Count;
    }

    private List<CapabilitySearchHit> CollectHits(CapabilityQuery query)
    {
        var queryTokens = TextSearch.Tokenize(query.Query);
        var hits = new List<CapabilitySearchHit>();

        foreach (var capability in All())
        {
            if (!string.IsNullOrWhiteSpace(query.PluginId) &&
                !string.Equals(capability.PluginId, query.PluginId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var descriptor = capability.Descriptor;
            if (!MatchesFilters(descriptor, query))
            {
                continue;
            }

            var searchDescription = BuildSearchDescription(descriptor);
            var score = queryTokens.Count == 0
                ? 0
                : TextSearch.ScoreTokens(
                    queryTokens,
                    descriptor.Id,
                    descriptor.Name,
                    searchDescription,
                    descriptor.Tags,
                    descriptor.Categories,
                    descriptor.Skills);

            if (queryTokens.Count > 0 && score <= 0)
            {
                continue;
            }

            var availability = Evaluate(capability);
            if (!query.IncludeUnavailable && !availability.Allowed)
            {
                continue;
            }

            var reasons = TextSearch.MatchReasons(
                queryTokens,
                descriptor.Id,
                descriptor.Name,
                searchDescription,
                descriptor.Tags,
                descriptor.Categories);

            hits.Add(new CapabilitySearchHit(capability, score, reasons, availability));
        }

        return queryTokens.Count == 0
            ? hits.OrderBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList()
            : hits.OrderByDescending(h => h.Score).ThenBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string BuildSearchDescription(CapabilityDescriptor descriptor)
    {
        return $"{descriptor.Description} {string.Join(' ', descriptor.Tags)} " +
               $"{string.Join(' ', descriptor.Categories)} {string.Join(' ', descriptor.Inputs)} " +
               $"{string.Join(' ', descriptor.Outputs)}";
    }

    private static bool MatchesFilters(CapabilityDescriptor descriptor, CapabilityQuery query)
    {
        if (query.Tags.Count > 0 &&
            !query.Tags.All(tag => descriptor.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Category) &&
            !descriptor.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.InputType) &&
            !descriptor.Inputs.Contains(query.InputType, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.OutputType) &&
            !descriptor.Outputs.Contains(query.OutputType, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }
}

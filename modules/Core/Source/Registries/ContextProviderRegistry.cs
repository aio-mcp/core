using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Context;

namespace AIO.Core.Registries;

public sealed record RegisteredContextProvider(
    string PluginId,
    ContextProviderDescriptor Descriptor,
    ContextProviderHandler Handler,
    AioPermission DeclaredPermissions);

public sealed class ContextProviderRegistry
{
    private readonly Dictionary<string, RegisteredContextProvider> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public ContextProviderRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _providers.Count;
            }
        }
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<ContextProviderRegistration> registrations)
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
                    errors.Add("Context provider id is required.");
                    continue;
                }

                if (!seen.Add(descriptor.Id))
                {
                    errors.Add($"Context provider '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                }

                if (_providers.TryGetValue(descriptor.Id, out var existing))
                {
                    errors.Add($"Context provider '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (registration.Handler is null)
                {
                    errors.Add($"Context provider '{descriptor.Id}' has no handler.");
                }
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<ContextProviderRegistration> registrations, AioPermission declaredPermissions)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _providers[registration.Descriptor.Id] = new RegisteredContextProvider(
                    pluginId,
                    registration.Descriptor,
                    registration.Handler,
                    declaredPermissions);
            }
        }
    }

    public RegisteredContextProvider? Get(string id)
    {
        lock (_gate)
        {
            return _providers.TryGetValue(id, out var provider) ? provider : null;
        }
    }

    public IReadOnlyList<RegisteredContextProvider> All()
    {
        lock (_gate)
        {
            return _providers.Values.OrderBy(p => p.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public PermissionEvaluation Evaluate(RegisteredContextProvider provider)
    {
        return _permissions.Evaluate(provider.PluginId, [provider.DeclaredPermissions], provider.Descriptor.Permissions);
    }
}

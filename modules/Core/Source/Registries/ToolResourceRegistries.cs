using System.Text.RegularExpressions;
using AIO.Core.Configuration;
using AIO.Sdk;
using AIO.Sdk.Tools;

namespace AIO.Core.Registries;

public sealed record RegisteredTool(
    string PluginId,
    ToolDescriptor Descriptor,
    ToolHandler Handler,
    AioPermission DeclaredPermissions);

public sealed partial class ToolRegistry
{
    private readonly Dictionary<string, RegisteredTool> _tools = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public ToolRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _tools.Count;
            }
        }
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<ToolRegistration> registrations, IEnumerable<string>? reservedNames = null)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reserved = new HashSet<string>(reservedNames ?? [], StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                var descriptor = registration.Descriptor;
                if (string.IsNullOrWhiteSpace(descriptor.Name) || !ToolNameRegex().IsMatch(descriptor.Name))
                {
                    errors.Add($"Plugin tool name '{descriptor.Name}' is invalid. Use 1-64 letters, digits, underscores or hyphens.");
                    continue;
                }

                if (!seen.Add(descriptor.Name))
                {
                    errors.Add($"Tool '{descriptor.Name}' is declared more than once by plugin '{pluginId}'.");
                }

                if (reserved.Contains(descriptor.Name))
                {
                    errors.Add($"Tool '{descriptor.Name}' from plugin '{pluginId}' conflicts with a core platform tool.");
                }

                if (_tools.TryGetValue(descriptor.Name, out var existing))
                {
                    errors.Add($"Tool '{descriptor.Name}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (registration.Handler is null)
                {
                    errors.Add($"Tool '{descriptor.Name}' has no handler.");
                }
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<ToolRegistration> registrations, AioPermission declaredPermissions)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _tools[registration.Descriptor.Name] = new RegisteredTool(
                    pluginId,
                    registration.Descriptor,
                    registration.Handler,
                    declaredPermissions);
            }
        }
    }

    public RegisteredTool? Get(string name)
    {
        lock (_gate)
        {
            return _tools.TryGetValue(name, out var tool) ? tool : null;
        }
    }

    public IReadOnlyList<RegisteredTool> All()
    {
        lock (_gate)
        {
            return _tools.Values.OrderBy(t => t.Descriptor.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public PermissionEvaluation Evaluate(RegisteredTool tool)
    {
        return _permissions.Evaluate(tool.PluginId, [tool.DeclaredPermissions], tool.Descriptor.Permissions);
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ToolNameRegex();
}

public sealed record RegisteredResource(
    string PluginId,
    ResourceDescriptor Descriptor,
    ResourceHandler Handler,
    AioPermission DeclaredPermissions);

public sealed class ResourceRegistry
{
    private readonly Dictionary<string, RegisteredResource> _resources = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public ResourceRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<ResourceRegistration> registrations)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                var descriptor = registration.Descriptor;
                if (string.IsNullOrWhiteSpace(descriptor.Uri) ||
                    !Uri.TryCreate(descriptor.Uri, UriKind.Absolute, out _))
                {
                    errors.Add($"Resource URI '{descriptor.Uri}' is invalid; an absolute URI is required.");
                    continue;
                }

                if (descriptor.Uri.StartsWith("aio://", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Resource URI '{descriptor.Uri}' from plugin '{pluginId}' uses the reserved aio:// scheme.");
                }

                if (!seen.Add(descriptor.Uri))
                {
                    errors.Add($"Resource URI '{descriptor.Uri}' is declared more than once by plugin '{pluginId}'.");
                }

                if (_resources.TryGetValue(descriptor.Uri, out var existing))
                {
                    errors.Add($"Resource URI '{descriptor.Uri}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (registration.Handler is null)
                {
                    errors.Add($"Resource '{descriptor.Uri}' has no handler.");
                }
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<ResourceRegistration> registrations, AioPermission declaredPermissions)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _resources[registration.Descriptor.Uri] = new RegisteredResource(
                    pluginId,
                    registration.Descriptor,
                    registration.Handler,
                    declaredPermissions);
            }
        }
    }

    public RegisteredResource? Get(string uri)
    {
        lock (_gate)
        {
            return _resources.TryGetValue(uri, out var resource) ? resource : null;
        }
    }

    public IReadOnlyList<RegisteredResource> All()
    {
        lock (_gate)
        {
            return _resources.Values.OrderBy(r => r.Descriptor.Uri, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public PermissionEvaluation Evaluate(RegisteredResource resource)
    {
        return _permissions.Evaluate(resource.PluginId, [resource.DeclaredPermissions], resource.Descriptor.Permissions);
    }
}

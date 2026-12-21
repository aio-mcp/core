using AIO.Sdk;

namespace AIO.Core.Configuration;

public sealed record PermissionEvaluation
{
    public bool Allowed { get; init; }
    public AioPermission Required { get; init; }
    public AioPermission EffectiveGranted { get; init; }
    public AioPermission Declared { get; init; }
    public AioPermission Missing { get; init; }
    public AioPermission Undeclared { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];

    public IReadOnlyList<string> MissingNames => Split(Missing).Select(p => p.ToString()).ToList();
    public IReadOnlyList<string> UndeclaredNames => Split(Undeclared).Select(p => p.ToString()).ToList();

    private static IEnumerable<AioPermission> Split(AioPermission permissions)
    {
        foreach (var value in Enum.GetValues<AioPermission>())
        {
            if (value != AioPermission.None && permissions.HasFlag(value))
            {
                yield return value;
            }
        }
    }
}

/// <summary>
/// Central permission evaluation. Global policy grants permissions; project policy can only
/// restrict them. Capabilities cannot use permissions their plugin manifest did not declare.
/// </summary>
public sealed class PermissionPolicy
{
    private readonly GlobalConfig _global;
    private readonly ProjectConfig _project;
    private readonly HashSet<string> _trustedPlugins;

    public PermissionPolicy(GlobalConfig global, ProjectConfig project)
    {
        _global = global;
        _project = project;
        _trustedPlugins = new HashSet<string>(global.Permissions.TrustedPlugins ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public bool IsTrusted(string pluginId) => _trustedPlugins.Contains(pluginId);

    public IReadOnlySet<string> TrustedPlugins => _trustedPlugins;

    public AioPermission GlobalGranted =>
        Parse(global: true, _global.Permissions.Granted) & ~Parse(global: true, _global.Permissions.Denied);

    public PermissionEvaluation Evaluate(
        string pluginId,
        IEnumerable<AioPermission> declaredByPlugin,
        IEnumerable<AioPermission> required)
    {
        var declared = Aggregate(declaredByPlugin);
        var requiredMask = Aggregate(required);
        var effective = ComputeEffective(pluginId);
        var undeclared = requiredMask & ~declared;
        var missing = requiredMask & ~effective;
        var allowed = undeclared == AioPermission.None && missing == AioPermission.None;

        var reasons = new List<string>();
        if (undeclared != AioPermission.None)
        {
            reasons.Add($"Permissions not declared in plugin manifest: {Format(undeclared)}");
        }

        if (missing != AioPermission.None)
        {
            reasons.Add($"Permissions not granted by policy: {Format(missing)}");
        }

        return new PermissionEvaluation
        {
            Allowed = allowed,
            Required = requiredMask,
            Declared = declared,
            EffectiveGranted = effective,
            Missing = missing,
            Undeclared = undeclared,
            Reasons = reasons
        };
    }

    public AioPermission ComputeEffective(string pluginId)
    {
        var granted = Parse(global: true, _global.Permissions.Granted);
        if (_global.Permissions.PluginGrants.TryGetValue(pluginId, out var pluginGrants))
        {
            granted |= Parse(global: true, pluginGrants);
        }

        var denied = Parse(global: true, _global.Permissions.Denied);
        var projectAllowed = Parse(global: false, _project.ProjectAllowedPermissions);
        var projectDenied = Parse(global: false, _project.ProjectDeniedPermissions);

        var effective = granted & ~denied;

        // Project policy can restrict but never expand global grants.
        if (projectAllowed != AioPermission.None)
        {
            effective &= projectAllowed;
        }

        effective &= ~projectDenied;
        return effective;
    }

    public static AioPermission Parse(IEnumerable<string> values)
    {
        return Parse(global: false, values);
    }

    private static AioPermission Parse(bool global, IEnumerable<string> values)
    {
        var result = AioPermission.None;
        foreach (var raw in values ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (Enum.TryParse<AioPermission>(raw.Trim(), ignoreCase: true, out var permission))
            {
                result |= permission;
            }
        }

        return result;
    }

    private static AioPermission Aggregate(IEnumerable<AioPermission> permissions)
    {
        var mask = AioPermission.None;
        foreach (var permission in permissions ?? [])
        {
            mask |= permission;
        }

        return mask;
    }

    public static string Format(AioPermission permissions)
    {
        if (permissions == AioPermission.None)
        {
            return "None";
        }

        var names = new List<string>();
        foreach (var value in Enum.GetValues<AioPermission>())
        {
            if (value != AioPermission.None && permissions.HasFlag(value))
            {
                names.Add(value.ToString());
            }
        }

        return string.Join(", ", names);
    }

    public IReadOnlyList<string> EffectivePermissionNames(string pluginId)
    {
        var effective = ComputeEffective(pluginId);
        return Format(effective) == "None"
            ? []
            : Format(effective).Split(", ", StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}

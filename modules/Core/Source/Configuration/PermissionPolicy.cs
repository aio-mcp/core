using AIO.Core.BuiltIn;
using AIO.Sdk;

namespace AIO.Core.Configuration
{
    /// <summary>
    /// Represents the outcome of evaluating required permissions against policy and declarations.
    /// </summary>
    /// <remarks>
    /// The record exposes both bitmask flags and human-readable reasons so callers can render
    /// precise denial messages. All masks use <see cref="AioPermission"/> flags.
    /// </remarks>
    /// <example>
    /// <code>
    /// var evaluation = policy.Evaluate("acme.tools", declared, required);
    /// if (!evaluation.Allowed) Console.WriteLine(string.Join("; ", evaluation.Reasons));
    /// </code>
    /// </example>
    public sealed record PermissionEvaluation
    {
        /// <summary>
        /// Gets whether all required permissions are declared and effectively granted.
        /// </summary>
        /// <value><see langword="true"/> when the operation is permitted.</value>
        public bool Allowed { get; init; }

        /// <summary>
        /// Gets the aggregated bitmask of permissions required by the operation.
        /// </summary>
        /// <value>The required permission flags.</value>
        public AioPermission Required { get; init; }

        /// <summary>
        /// Gets the effective permissions granted to the plugin after all policy rules.
        /// </summary>
        /// <value>The effective granted permission flags.</value>
        public AioPermission EffectiveGranted { get; init; }

        /// <summary>
        /// Gets the permissions declared by the plugin manifest.
        /// </summary>
        /// <value>The declared permission flags.</value>
        public AioPermission Declared { get; init; }

        /// <summary>
        /// Gets the required permissions not covered by the effective grant.
        /// </summary>
        /// <value>The missing permission flags.</value>
        public AioPermission Missing { get; init; }

        /// <summary>
        /// Gets the required permissions not declared by the plugin.
        /// </summary>
        /// <value>The undeclared permission flags.</value>
        public AioPermission Undeclared { get; init; }

        /// <summary>
        /// Gets the human-readable reasons explaining why the evaluation failed.
        /// </summary>
        /// <value>An empty list when allowed; otherwise one reason per failure category.</value>
        public IReadOnlyList<string> Reasons { get; init; } = [];

        /// <summary>
        /// Gets the names of the missing permissions.
        /// </summary>
        /// <value>A list of permission names corresponding to <see cref="Missing"/>.</value>
        public IReadOnlyList<string> MissingNames => Split(Missing).Select(p => p.ToString()).ToList();

        /// <summary>
        /// Gets the names of the undeclared permissions.
        /// </summary>
        /// <value>A list of permission names corresponding to <see cref="Undeclared"/>.</value>
        public IReadOnlyList<string> UndeclaredNames => Split(Undeclared).Select(p => p.ToString()).ToList();

        /// <summary>
        /// Enumerates the individual permission flags present in a mask.
        /// </summary>
        /// <param name="permissions">The permission bitmask to decompose.</param>
        /// <returns>Each non-<c>None</c> flag contained in the mask.</returns>
        /// <remarks>
        /// Iterating the enum values avoids enumerating undefined combined flag names.
        /// </remarks>
        private static IEnumerable<AioPermission> Split(AioPermission permissions)
        {
            foreach (var value in Enum.GetValues<AioPermission>())
            {
                // Skip the empty flag and only yield values actually set in the mask.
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
    /// <remarks>
    /// Evaluation combines four sources: global grants, global denials, per-plugin grants and
    /// project allow/deny lists. Project rules intersect or subtract from the global result and
    /// can never widen it.
    /// </remarks>
    /// <example>
    /// <code>
    /// var policy = new PermissionPolicy(globalConfig, projectConfig);
    /// var result = policy.Evaluate("acme.tools", declared, required);
    /// </code>
    /// </example>
    public sealed class PermissionPolicy
    {
        /// <summary>
        /// The global configuration providing granted, denied and per-plugin permissions.
        /// </summary>
        private readonly GlobalConfig _global;

        /// <summary>
        /// The project configuration providing project-level allow and deny lists.
        /// </summary>
        private readonly ProjectConfig _project;

        /// <summary>
        /// The case-insensitive set of trusted plugin identifiers.
        /// </summary>
        private readonly HashSet<string> _trustedPlugins;

        /// <summary>
        /// Initializes a permission policy from global and project configuration.
        /// </summary>
        /// <param name="global">The global configuration supplying grants and trust settings.</param>
        /// <param name="project">The project configuration supplying restrictive project rules.</param>
        /// <remarks>
        /// Trusted plugin identifiers are snapshotted into a case-insensitive set so later
        /// lookups are fast and independent of list ordering.
        /// </remarks>
        /// <example>
        /// <code>
        /// var policy = new PermissionPolicy(globalConfig, projectConfig);
        /// var evaluation = policy.Evaluate(
        ///     "demo.plugin",
        ///     [AioPermission.FileSystemRead],
        ///     [AioPermission.FileSystemRead]);
        /// </code>
        /// </example>
        public PermissionPolicy(GlobalConfig global, ProjectConfig project)
        {
            _global = global;
            _project = project;

            // Snapshot trusted plugins with case-insensitive comparison; null lists are tolerated.
            _trustedPlugins = new HashSet<string>(global.Permissions.TrustedPlugins ?? [], StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Determines whether a plugin is trusted.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to check.</param>
        /// <returns><see langword="true"/> when the plugin is in the trusted set.</returns>
        /// <remarks>
        /// Trusted plugins are typically allowed to run without interactive confirmation.
        /// </remarks>
        /// <example>
        /// <code>
        /// if (policy.IsTrusted("acme.tools")) { /* trusted */ }
        /// </code>
        /// </example>
        public bool IsTrusted(string pluginId) =>
            BuiltInPlugin.IsBuiltInPluginId(pluginId) || _trustedPlugins.Contains(pluginId);

        /// <summary>
        /// Gets the set of trusted plugin identifiers.
        /// </summary>
        /// <value>A read-only view over the case-insensitive trusted plugin set.</value>
        public IReadOnlySet<string> TrustedPlugins => _trustedPlugins;

        /// <summary>
        /// Gets the permissions granted globally after subtracting global denials.
        /// </summary>
        /// <value>The net global permission mask, excluding per-plugin and project rules.</value>
        public AioPermission GlobalGranted =>
            // Global grants minus global denials.
            Parse(global: true, _global.Permissions.Granted) & ~Parse(global: true, _global.Permissions.Denied);

        /// <summary>
        /// Evaluates whether a plugin may exercise the required permissions.
        /// </summary>
        /// <param name="pluginId">The plugin identifier being evaluated.</param>
        /// <param name="declaredByPlugin">The permissions declared by the plugin manifest.</param>
        /// <param name="required">The permissions required by the capability or operation.</param>
        /// <returns>An evaluation describing allowance, masks and failure reasons.</returns>
        /// <remarks>
        /// A request is allowed only when every required permission is both declared by the
        /// plugin and present in the effective policy grant.
        /// </remarks>
        /// <example>
        /// <code>
        /// var evaluation = policy.Evaluate(
        ///     "acme.tools",
        ///     new[] { AioPermission.FileSystemRead },
        ///     new[] { AioPermission.FileSystemRead });
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(
            string pluginId,
            IEnumerable<AioPermission> declaredByPlugin,
            IEnumerable<AioPermission> required)
        {
            // Collapse sequences of flags into single bitmasks for set arithmetic.
            var declared = Aggregate(declaredByPlugin);
            var requiredMask = Aggregate(required);
            var effective = ComputeEffective(pluginId);

            // Undeclared = required bits absent from manifest declarations.
            var undeclared = requiredMask & ~declared;

            // Missing = required bits absent from the effective policy grant.
            var missing = requiredMask & ~effective;

            // Both checks must pass for the request to be allowed.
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

        /// <summary>
        /// Computes the effective permission mask for a plugin under all policy layers.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to compute permissions for.</param>
        /// <returns>The effective permission flags granted to the plugin.</returns>
        /// <remarks>
        /// Starts from global grants plus per-plugin grants, removes global denials, then applies
        /// project restrictions. Project allow lists intersect the result and project deny lists
        /// subtract from it, so project policy can never expand global grants.
        /// </remarks>
        /// <example>
        /// <code>
        /// var mask = policy.ComputeEffective("acme.tools");
        /// Console.WriteLine(PermissionPolicy.Format(mask));
        /// </code>
        /// </example>
        public AioPermission ComputeEffective(string pluginId)
        {
            // Built-in host plugins (aio.core) run as part of the platform and are always granted
            // every permission they declare; policy restrictions apply to third-party plugins.
            if (BuiltInPlugin.IsBuiltInPluginId(pluginId))
            {
                return Enum.GetValues<AioPermission>().Aggregate(AioPermission.None, (current, value) => current | value);
            }

            // Global base grants, optionally extended by grants specific to this plugin.
            var granted = Parse(global: true, _global.Permissions.Granted);
            if (_global.Permissions.PluginGrants.TryGetValue(pluginId, out var pluginGrants))
            {
                granted |= Parse(global: true, pluginGrants);
            }

            // Parse global denials and project-level constraints.
            var denied = Parse(global: true, _global.Permissions.Denied);
            var projectAllowed = Parse(global: false, _project.ProjectAllowedPermissions);
            var projectDenied = Parse(global: false, _project.ProjectDeniedPermissions);

            // Apply global denials first.
            var effective = granted & ~denied;

            // Project policy can restrict but never expand global grants.
            if (projectAllowed != AioPermission.None)
            {
                effective &= projectAllowed;
            }

            // Project denials always win.
            effective &= ~projectDenied;
            return effective;
        }

        /// <summary>
        /// Parses permission names into a bitmask using non-global parsing rules.
        /// </summary>
        /// <param name="values">Permission names to parse; blank entries are ignored.</param>
        /// <returns>The combined permission mask of all recognized names.</returns>
        /// <remarks>
        /// Unknown names are ignored to keep configuration forward-compatible.
        /// </remarks>
        /// <example>
        /// <code>
        /// var mask = PermissionPolicy.Parse(new[] { "FileSystemRead", "GitRead" });
        /// </code>
        /// </example>
        public static AioPermission Parse(IEnumerable<string> values)
        {
            return Parse(global: false, values);
        }

        /// <summary>
        /// Parses permission names into a bitmask.
        /// </summary>
        /// <param name="global">Indicates whether the values originate from global configuration.</param>
        /// <param name="values">Permission names to parse; blank or null entries are ignored.</param>
        /// <returns>The combined permission mask of all recognized names.</returns>
        /// <remarks>
        /// Parsing is case-insensitive and trims surrounding whitespace. Unrecognized names are
        /// skipped so older runtimes can read newer configurations.
        /// </remarks>
        private static AioPermission Parse(bool global, IEnumerable<string> values)
        {
            var result = AioPermission.None;
            foreach (var raw in values ?? [])
            {
                // Ignore blank entries that may result from hand-edited configuration.
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                // OR recognized names into the accumulated mask.
                if (Enum.TryParse<AioPermission>(raw.Trim(), ignoreCase: true, out var permission))
                {
                    result |= permission;
                }
            }

            return result;
        }

        /// <summary>
        /// Combines a sequence of permission flags into a single bitmask.
        /// </summary>
        /// <param name="permissions">The permissions to combine; a null sequence yields <c>None</c>.</param>
        /// <returns>The bitwise OR of all supplied permissions.</returns>
        /// <remarks>
        /// Null sequences are tolerated so callers can pass optional declarative lists.
        /// </remarks>
        private static AioPermission Aggregate(IEnumerable<AioPermission> permissions)
        {
            var mask = AioPermission.None;
            foreach (var permission in permissions ?? [])
            {
                mask |= permission;
            }

            return mask;
        }

        /// <summary>
        /// Formats a permission mask as a comma-separated list of flag names.
        /// </summary>
        /// <param name="permissions">The permission mask to format.</param>
        /// <returns>
        /// The literal <c>None</c> when the mask is empty, otherwise the comma-separated names
        /// of the set flags.
        /// </returns>
        /// <remarks>
        /// Each defined flag is emitted in enum declaration order.
        /// </remarks>
        /// <example>
        /// <code>
        /// var text = PermissionPolicy.Format(AioPermission.FileSystemRead);
        /// </code>
        /// </example>
        public static string Format(AioPermission permissions)
        {
            if (permissions == AioPermission.None)
            {
                return "None";
            }

            // Collect individual flag names in enum order.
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

        /// <summary>
        /// Lists the names of all permissions effectively granted to a plugin.
        /// </summary>
        /// <param name="pluginId">The plugin identifier to inspect.</param>
        /// <returns>A list of effective permission names; empty when no permissions are granted.</returns>
        /// <remarks>
        /// The result is derived by formatting the effective mask, so ordering matches
        /// <see cref="Format"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var names = policy.EffectivePermissionNames("acme.tools");
        /// </code>
        /// </example>
        public IReadOnlyList<string> EffectivePermissionNames(string pluginId)
        {
            var effective = ComputeEffective(pluginId);
            return Format(effective) == "None"
                ? []
                : Format(effective).Split(", ", StringSplitOptions.RemoveEmptyEntries).ToList();
        }
    }
}

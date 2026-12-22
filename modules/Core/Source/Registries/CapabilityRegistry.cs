using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Capabilities;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents a capability that has been registered by a plugin together with
    /// the handler that executes it and the permissions the owning plugin declared.
    /// </summary>
    /// <param name="PluginId">The unique identifier of the plugin that registered the capability.</param>
    /// <param name="Descriptor">The metadata describing the capability's identity, inputs, outputs, and taxonomy.</param>
    /// <param name="Handler">The delegate that executes the capability.</param>
    /// <param name="DeclaredPermissions">The permissions declared by the plugin at registration time.</param>
    /// <example>
    /// <code>
    /// var registered = new RegisteredCapability(
    ///     "acme.plugin",
    ///     descriptor,
    ///     handler,
    ///     AioPermission.None);
    /// </code>
    /// </example>
    public sealed record RegisteredCapability(
        string PluginId,
        CapabilityDescriptor Descriptor,
        CapabilityHandler Handler,
        AioPermission DeclaredPermissions);

    /// <summary>
    /// Describes the criteria used to filter, rank, and paginate capability searches.
    /// </summary>
    /// <remarks>
    /// All string filters are matched case-insensitively. An empty query still applies the
    /// structural filters (tags, category, input/output types, and plugin id) and returns
    /// matching capabilities ordered by identifier.
    /// </remarks>
    /// <example>
    /// <code>
    /// var query = new CapabilityQuery
    /// {
    ///     Query = "image resize",
    ///     Tags = ["media"],
    ///     Limit = 5,
    ///     Offset = 0
    /// };
    /// </code>
    /// </example>
    public sealed record CapabilityQuery
    {
        /// <summary>
        /// Gets the free-text search expression used to score capabilities.
        /// </summary>
        /// <remarks>When null or whitespace, no token-based filtering or scoring is performed.</remarks>
        public string? Query { get; init; }

        /// <summary>
        /// Gets the collection of tags that a capability must all contain to match the query.
        /// </summary>
        public IReadOnlyList<string> Tags { get; init; } = [];

        /// <summary>
        /// Gets the category that a capability must belong to in order to match the query.
        /// </summary>
        public string? Category { get; init; }

        /// <summary>
        /// Gets the input type that must appear in the capability's declared inputs.
        /// </summary>
        public string? InputType { get; init; }

        /// <summary>
        /// Gets the output type that must appear in the capability's declared outputs.
        /// </summary>
        public string? OutputType { get; init; }

        /// <summary>
        /// Gets the plugin identifier used to restrict results to a single plugin.
        /// </summary>
        public string? PluginId { get; init; }

        /// <summary>
        /// Gets a value indicating whether capabilities that are not permitted should be included in results.
        /// </summary>
        public bool IncludeUnavailable { get; init; }

        /// <summary>
        /// Gets the maximum number of results to return. Non-positive values fall back to the default of 10.
        /// </summary>
        public int Limit { get; init; } = 10;

        /// <summary>
        /// Gets the number of leading results to skip for pagination. Negative values are treated as zero.
        /// </summary>
        public int Offset { get; init; }
    }

    /// <summary>
    /// Represents a single ranked result returned from a capability search.
    /// </summary>
    /// <param name="Registration">The registered capability that matched the query.</param>
    /// <param name="Score">The relevance score computed for the query tokens; zero when no query text was supplied.</param>
    /// <param name="Reasons">The human-readable explanations of which query tokens matched and where.</param>
    /// <param name="Availability">The permission evaluation describing whether the capability may be invoked.</param>
    /// <example>
    /// <code>
    /// foreach (var hit in registry.Search(query))
    /// {
    ///     Console.WriteLine($"{hit.Registration.Descriptor.Id}: {hit.Score} (allowed={hit.Availability.Allowed})");
    /// }
    /// </code>
    /// </example>
    public sealed record CapabilitySearchHit(
        RegisteredCapability Registration,
        double Score,
        IReadOnlyList<string> Reasons,
        PermissionEvaluation Availability);

    /// <summary>
    /// Thread-safe registry that stores capabilities declared by plugins and supports
    /// validation, lookup, permission evaluation, and ranked text search.
    /// </summary>
    /// <remarks>
    /// All mutations and reads of the internal dictionary are guarded by a private lock object.
    /// Capability identifiers are compared with ordinal case-insensitive semantics.
    /// </remarks>
    /// <example>
    /// <code>
    /// var registry = new CapabilityRegistry(permissionPolicy);
    /// var errors = registry.Validate("acme.plugin", registrations);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("acme.plugin", registrations, AioPermission.None);
    /// }
    /// var hits = registry.Search(new CapabilityQuery { Query = "resize" });
    /// </code>
    /// </example>
    public sealed class CapabilityRegistry
    {
        /// <summary>
        /// The case-insensitive map of capability identifiers to their registrations.
        /// </summary>
        private readonly Dictionary<string, RegisteredCapability> _capabilities = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The permission policy used to evaluate whether a registered capability is available.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// The synchronization object that guards access to <see cref="_capabilities"/>.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="CapabilityRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate registered capabilities.</param>
        /// <example>
        /// <code>
        /// var registry = new CapabilityRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public CapabilityRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the number of capabilities currently registered.
        /// </summary>
        /// <remarks>The count is read under the registry lock to avoid torn reads during concurrent registration.</remarks>
        /// <example>
        /// <code>
        /// var count = registry.Count;
        /// </code>
        /// </example>
        public int Count
        {
            get
            {
                // Acquire the registry lock before reading the dictionary size so concurrent
                // registrations cannot mutate the collection while it is being measured.
                lock (_gate)
                {
                    return _capabilities.Count;
                }
            }
        }

        /// <summary>
        /// Validates a set of capability registrations for a plugin without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin submitting the registrations.</param>
        /// <param name="registrations">The capability registrations to validate.</param>
        /// <returns>A list of validation error messages; empty when all registrations are valid.</returns>
        /// <remarks>
        /// Validation checks required identifiers, duplicate identifiers within the submission,
        /// conflicts with already-registered capabilities from any plugin, missing names, and
        /// missing handlers. The registry is locked while checking against existing entries.
        /// </remarks>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; errors = registry.Validate("acme.plugin", registrations);
        /// if (errors.Count &gt; 0)
        /// {
        ///     throw new InvalidOperationException(string.Join("; ", errors));
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<CapabilityRegistration> registrations)
        {
            var errors = new List<string>();
            // Tracks identifiers already seen within this batch to detect duplicates from the same plugin.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Hold the lock for the entire validation pass so conflict checks observe a consistent snapshot.
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    var descriptor = registration.Descriptor;
                    // An empty id makes every other check meaningless, so report and skip the entry.
                    if (string.IsNullOrWhiteSpace(descriptor.Id))
                    {
                        errors.Add("Capability id is required.");
                        continue;
                    }

                    // Duplicate identifiers within the same submission are rejected even though
                    // registration itself is last-write-wins.
                    if (!seen.Add(descriptor.Id))
                    {
                        errors.Add($"Capability '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // Reject identifiers that collide with any capability already stored in the registry.
                    if (_capabilities.TryGetValue(descriptor.Id, out var existing))
                    {
                        errors.Add($"Capability '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // The display name is required for search and reason generation.
                    if (string.IsNullOrWhiteSpace(descriptor.Name))
                    {
                        errors.Add($"Capability '{descriptor.Id}' must have a name.");
                    }

                    // A null handler would make the capability impossible to invoke.
                    if (registration.Handler is null)
                    {
                        errors.Add($"Capability '{descriptor.Id}' has no handler.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers or replaces the supplied capabilities under the owning plugin identifier.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the capabilities.</param>
        /// <param name="registrations">The capability registrations to store.</param>
        /// <param name="declaredPermissions">The permissions declared by the plugin and recorded on each capability.</param>
        /// <remarks>
        /// Existing entries with the same identifier are overwritten. All writes occur atomically
        /// with respect to other registry operations because they are performed inside the lock.
        /// </remarks>
        /// <example>
        /// <code>
        /// registry.Register("acme.plugin", registrations, AioPermission.None);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<CapabilityRegistration> registrations, AioPermission declaredPermissions)
        {
            // Serialize writes so concurrent registrations cannot interleave updates to the dictionary.
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    // Index by descriptor id (case-insensitive) and replace any prior registration.
                    _capabilities[registration.Descriptor.Id] = new RegisteredCapability(
                        pluginId,
                        registration.Descriptor,
                        registration.Handler,
                        declaredPermissions);
                }
            }
        }

        /// <summary>
        /// Attempts to retrieve a registered capability by its identifier.
        /// </summary>
        /// <param name="id">The capability identifier to look up.</param>
        /// <param name="capability">When this method returns true, receives the matching registration; otherwise null.</param>
        /// <returns><c>true</c> if a matching capability was found; otherwise <c>false</c>.</returns>
        /// <example>
        /// <code>
        /// if (registry.TryGet("image.resize", out var capability))
        /// {
        ///     Console.WriteLine(capability.Descriptor.Name);
        /// }
        /// </code>
        /// </example>
        public bool TryGet(string id, out RegisteredCapability capability)
        {
            // Read under the lock to avoid concurrent modification of the dictionary.
            lock (_gate)
            {
                return _capabilities.TryGetValue(id, out capability!);
            }
        }

        /// <summary>
        /// Retrieves a registered capability by its identifier, or null when it is not found.
        /// </summary>
        /// <param name="id">The capability identifier to look up.</param>
        /// <returns>The matching registration, or <c>null</c> if no capability with the identifier exists.</returns>
        /// <example>
        /// <code>
        /// var capability = registry.Get("image.resize");
        /// </code>
        /// </example>
        public RegisteredCapability? Get(string id)
        {
            // Use a guarded lookup so the dictionary is never read while being mutated.
            lock (_gate)
            {
                return _capabilities.TryGetValue(id, out var capability) ? capability : null;
            }
        }

        /// <summary>
        /// Returns all registered capabilities ordered by identifier.
        /// </summary>
        /// <returns>A snapshot list of all registrations sorted case-insensitively by identifier.</returns>
        /// <remarks>The returned list is a detached copy, safe to enumerate after the lock is released.</remarks>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;RegisteredCapability&gt; all = registry.All();
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredCapability> All()
        {
            // Materialize a sorted copy while holding the lock, then release before returning it.
            lock (_gate)
            {
                return _capabilities.Values.OrderBy(c => c.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Evaluates whether a registered capability is permitted to run under the current policy.
        /// </summary>
        /// <param name="capability">The registered capability whose permissions should be checked.</param>
        /// <returns>The permission evaluation describing whether the capability is allowed and why.</returns>
        /// <remarks>
        /// Evaluation combines the plugin's declared permissions with the capability's own
        /// required permissions and delegates to the configured <see cref="PermissionPolicy"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var capability = registry.Get("image.resize");
        /// if (capability is not null)
        /// {
        ///     PermissionEvaluation availability = registry.Evaluate(capability);
        /// }
        /// </code>
        /// </example>
        public PermissionEvaluation Evaluate(RegisteredCapability capability)
        {
            return _permissions.Evaluate(capability.PluginId, [capability.DeclaredPermissions], capability.Descriptor.Permissions);
        }

        /// <summary>
        /// Searches registered capabilities using the supplied query and returns a paginated page of ranked hits.
        /// </summary>
        /// <param name="query">The filter, text, and pagination criteria for the search.</param>
        /// <returns>The requested page of matching capability search hits.</returns>
        /// <remarks>
        /// Matches are first collected and ranked, then sliced with offset and limit. The offset is
        /// clamped to a minimum of zero and the limit is clamped to the range 1 through 100,
        /// defaulting to 10 when a non-positive limit is supplied.
        /// </remarks>
        /// <example>
        /// <code>
        /// var hits = registry.Search(new CapabilityQuery
        /// {
        ///     Query = "resize image",
        ///     Limit = 10,
        ///     Offset = 0
        /// });
        /// foreach (var hit in hits)
        /// {
        ///     Console.WriteLine(hit.Registration.Descriptor.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<CapabilitySearchHit> Search(CapabilityQuery query)
        {
            var hits = CollectHits(query);
            // Normalize pagination inputs: negative offsets become zero and limits are bounded.
            var offset = Math.Max(0, query.Offset);
            var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 100);
            return hits.Skip(offset).Take(limit).ToList();
        }

        /// <summary>
        /// Counts all capability search hits matching the query, ignoring pagination.
        /// </summary>
        /// <param name="query">The filter and text criteria for the search.</param>
        /// <returns>The total number of capabilities that match the query.</returns>
        /// <remarks>The <see cref="CapabilityQuery.Offset"/> and <see cref="CapabilityQuery.Limit"/> values are ignored.</remarks>
        /// <example>
        /// <code>
        /// var total = registry.CountSearch(new CapabilityQuery { Query = "resize" });
        /// </code>
        /// </example>
        public int CountSearch(CapabilityQuery query)
        {
            return CollectHits(query).Count;
        }

        /// <summary>
        /// Collects, filters, scores, and orders all capability search hits for a query.
        /// </summary>
        /// <param name="query">The filter and text criteria applied to every registered capability.</param>
        /// <returns>The complete ordered list of matching hits, before pagination is applied.</returns>
        /// <remarks>
        /// Filtering proceeds in stages: plugin id, structural filters, token scoring, and finally
        /// permission availability. Results with query tokens are ordered by descending score then
        /// identifier; tokenless queries are ordered by identifier only.
        /// </remarks>
        /// <example>
        /// <code>
        /// // CollectHits is private; callers normally use Search or CountSearch instead.
        /// var allHits = registry.CountSearch(query);
        /// </code>
        /// </example>
        private List<CapabilitySearchHit> CollectHits(CapabilityQuery query)
        {
            var queryTokens = TextSearch.Tokenize(query.Query);
            var hits = new List<CapabilitySearchHit>();

            foreach (var capability in All())
            {
                // Apply the plugin filter first because it is an inexpensive exact comparison.
                if (!string.IsNullOrWhiteSpace(query.PluginId) &&
                    !string.Equals(capability.PluginId, query.PluginId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var descriptor = capability.Descriptor;
                // Skip capabilities that do not satisfy the structural filters (tags, category, types).
                if (!MatchesFilters(descriptor, query))
                {
                    continue;
                }

                // Build a combined searchable string from the descriptive metadata fields.
                var searchDescription = BuildSearchDescription(descriptor);
                // Score only when the query contains tokens; otherwise every match receives a neutral score of zero.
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

                // Drop non-matches when scoring was requested.
                if (queryTokens.Count > 0 && score <= 0)
                {
                    continue;
                }

                // Evaluate permissions before revealing availability unless the caller opted in to unavailable items.
                var availability = Evaluate(capability);
                if (!query.IncludeUnavailable && !availability.Allowed)
                {
                    continue;
                }

                // Produce per-token match explanations for the UI or diagnostics.
                var reasons = TextSearch.MatchReasons(
                    queryTokens,
                    descriptor.Id,
                    descriptor.Name,
                    searchDescription,
                    descriptor.Tags,
                    descriptor.Categories);

                hits.Add(new CapabilitySearchHit(capability, score, reasons, availability));
            }

            // Without tokens, rank purely by identifier for deterministic alphabetical ordering.
            // With tokens, rank by descending relevance and break ties by identifier.
            return queryTokens.Count == 0
                ? hits.OrderBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList()
                : hits.OrderByDescending(h => h.Score).ThenBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Builds the composite searchable text for a capability descriptor.
        /// </summary>
        /// <param name="descriptor">The descriptor whose descriptive fields are concatenated.</param>
        /// <returns>A space-separated string containing the description, tags, categories, inputs, and outputs.</returns>
        /// <remarks>This text is passed to the token scorer and reason generator as supplementary content.</remarks>
        /// <example>
        /// <code>
        /// var text = BuildSearchDescription(descriptor);
        /// </code>
        /// </example>
        private static string BuildSearchDescription(CapabilityDescriptor descriptor)
        {
            // Concatenate list-valued metadata using spaces so tokenization remains consistent.
            return $"{descriptor.Description} {string.Join(' ', descriptor.Tags)} " +
                   $"{string.Join(' ', descriptor.Categories)} {string.Join(' ', descriptor.Inputs)} " +
                   $"{string.Join(' ', descriptor.Outputs)}";
        }

        /// <summary>
        /// Determines whether a capability descriptor satisfies the structural filters of a query.
        /// </summary>
        /// <param name="descriptor">The descriptor being tested.</param>
        /// <param name="query">The query supplying tag, category, input type, and output type filters.</param>
        /// <returns><c>true</c> if the descriptor matches every populated filter; otherwise <c>false</c>.</returns>
        /// <remarks>All comparisons are ordinal and case-insensitive. Tags require every requested tag to be present.</remarks>
        /// <example>
        /// <code>
        /// bool matches = MatchesFilters(descriptor, query);
        /// </code>
        /// </example>
        private static bool MatchesFilters(CapabilityDescriptor descriptor, CapabilityQuery query)
        {
            // Every requested tag must be present on the capability (logical AND across tags).
            if (query.Tags.Count > 0 &&
                !query.Tags.All(tag => descriptor.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
            {
                return false;
            }

            // Category is an optional single-value exact membership filter.
            if (!string.IsNullOrWhiteSpace(query.Category) &&
                !descriptor.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // Input type must be one of the declared inputs.
            if (!string.IsNullOrWhiteSpace(query.InputType) &&
                !descriptor.Inputs.Contains(query.InputType, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // Output type must be one of the declared outputs.
            if (!string.IsNullOrWhiteSpace(query.OutputType) &&
                !descriptor.Outputs.Contains(query.OutputType, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }
    }
}

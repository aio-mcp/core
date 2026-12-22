using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Categories;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents a single plugin's declaration of a task category before aggregation.
    /// </summary>
    /// <param name="PluginId">The identifier of the plugin that contributed the category declaration.</param>
    /// <param name="Descriptor">The category metadata contributed by the plugin.</param>
    /// <example>
    /// <code>
    /// var contribution = new CategoryContribution("acme.plugin", descriptor);
    /// </code>
    /// </example>
    public sealed record CategoryContribution(string PluginId, TaskCategoryDescriptor Descriptor);

    /// <summary>
    /// Represents the merged view of a task category aggregated from one or more plugin contributions.
    /// </summary>
    /// <remarks>
    /// Scalar fields are derived from the ordered contributions, while collections are deduplicated
    /// case-insensitively and include both explicitly declared and implicitly associated members.
    /// </remarks>
    /// <example>
    /// <code>
    /// var category = new AggregatedCategory
    /// {
    ///     Id = "media.image",
    ///     Name = "Image",
    ///     Parent = "media"
    /// };
    /// </code>
    /// </example>
    public sealed record AggregatedCategory
    {
        /// <summary>
        /// Gets the case-insensitive identifier of the aggregated category.
        /// </summary>
        public required string Id { get; init; }

        /// <summary>
        /// Gets the display name of the aggregated category, derived from the first contribution.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets the merged description assembled from all contributions.
        /// </summary>
        public string Description { get; init; } = "";

        /// <summary>
        /// Gets the deduplicated tags declared across all contributions.
        /// </summary>
        public IReadOnlyList<string> Tags { get; init; } = [];

        /// <summary>
        /// Gets the identifier of the parent category, if any contribution declared one.
        /// </summary>
        public string? Parent { get; init; }

        /// <summary>
        /// Gets the deduplicated identifiers of related categories declared across all contributions.
        /// </summary>
        public IReadOnlyList<string> Related { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of capabilities associated explicitly or implicitly with this category.
        /// </summary>
        public IReadOnlyList<string> Capabilities { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of skills associated explicitly or implicitly with this category.
        /// </summary>
        public IReadOnlyList<string> Skills { get; init; } = [];

        /// <summary>
        /// Gets the deduplicated examples declared across all contributions.
        /// </summary>
        public IReadOnlyList<string> Examples { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of plugins that contributed to this category.
        /// </summary>
        public IReadOnlyList<string> ContributingPlugins { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of categories whose parent is this category.
        /// </summary>
        public IReadOnlyList<string> Children { get; init; } = [];
    }

    /// <summary>
    /// Describes the criteria used to filter, rank, and paginate category searches.
    /// </summary>
    /// <remarks>Tags and parent filters are matched case-insensitively against the aggregated category.</remarks>
    /// <example>
    /// <code>
    /// var query = new CategoryQuery
    /// {
    ///     Query = "image",
    ///     Parent = "media",
    ///     Limit = 5
    /// };
    /// </code>
    /// </example>
    public sealed record CategoryQuery
    {
        /// <summary>
        /// Gets the free-text search expression used to score categories.
        /// </summary>
        public string? Query { get; init; }

        /// <summary>
        /// Gets the collection of tags that a category must all contain to match the query.
        /// </summary>
        public IReadOnlyList<string> Tags { get; init; } = [];

        /// <summary>
        /// Gets the identifier of the parent category used to restrict results.
        /// </summary>
        public string? Parent { get; init; }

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
    /// Represents a single ranked result returned from a category search.
    /// </summary>
    /// <param name="Category">The aggregated category that matched the query.</param>
    /// <param name="Score">The relevance score computed for the query tokens; zero when no query text was supplied.</param>
    /// <param name="Reasons">The human-readable explanations of which query tokens matched and where.</param>
    /// <example>
    /// <code>
    /// foreach (var hit in registry.Search(new CategoryQuery { Query = "image" }))
    /// {
    ///     Console.WriteLine($"{hit.Category.Id}: {hit.Score}");
    /// }
    /// </code>
    /// </example>
    public sealed record CategorySearchHit(AggregatedCategory Category, double Score, IReadOnlyList<string> Reasons);

    /// <summary>
    /// Aggregates task category declarations from all plugins. Capabilities and skills are attached
    /// both explicitly and implicitly through their category metadata.
    /// </summary>
    /// <remarks>
    /// Contributions are stored in a list protected by a private lock. Aggregation rebuilds a
    /// current snapshot on each read so newly registered categories and capabilities are reflected.
    /// </remarks>
    /// <example>
    /// <code>
    /// var registry = new CategoryRegistry(capabilityRegistry, skillRegistry);
    /// registry.Register("acme.plugin", categoryRegistrations);
    /// var allCategories = registry.All();
    /// </code>
    /// </example>
    public sealed class CategoryRegistry
    {
        /// <summary>
        /// The list of raw category contributions supplied by plugins.
        /// </summary>
        private readonly List<CategoryContribution> _contributions = [];

        /// <summary>
        /// The capability registry consulted to attach capabilities and their descriptive text.
        /// </summary>
        private readonly CapabilityRegistry _capabilities;

        /// <summary>
        /// The skill registry consulted to attach skills to categories.
        /// </summary>
        private readonly SkillRegistry _skills;

        /// <summary>
        /// The synchronization object that guards access to <see cref="_contributions"/>.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="CategoryRegistry"/> class.
        /// </summary>
        /// <param name="capabilities">The capability registry used to enrich and attach capabilities.</param>
        /// <param name="skills">The skill registry used to attach skills to categories.</param>
        /// <example>
        /// <code>
        /// var registry = new CategoryRegistry(capabilityRegistry, skillRegistry);
        /// </code>
        /// </example>
        public CategoryRegistry(CapabilityRegistry capabilities, SkillRegistry skills)
        {
            _capabilities = capabilities;
            _skills = skills;
        }

        /// <summary>
        /// Gets the number of distinct aggregated categories currently declared.
        /// </summary>
        /// <remarks>Counts distinct category identifiers case-insensitively under the registry lock.</remarks>
        /// <example>
        /// <code>
        /// var count = registry.Count;
        /// </code>
        /// </example>
        public int Count
        {
            get
            {
                // Take the lock before enumerating contributions to avoid concurrent modification.
                lock (_gate)
                {
                    return _contributions.Select(c => c.Descriptor.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                }
            }
        }

        /// <summary>
        /// Validates category registrations for a plugin without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin submitting the registrations.</param>
        /// <param name="registrations">The category registrations to validate.</param>
        /// <returns>A list of validation error messages; empty when all registrations are valid.</returns>
        /// <remarks>
        /// Checks that each descriptor has a non-empty identifier and display name. The plugin
        /// identifier is currently not used in validation messages but is retained for parity.
        /// </remarks>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; errors = registry.Validate("acme.plugin", registrations);
        /// </code>
        /// </example>
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<CategoryRegistration> registrations)
        {
            var errors = new List<string>();
            foreach (var registration in registrations)
            {
                // The category identifier is the aggregation key and must be present.
                if (string.IsNullOrWhiteSpace(registration.Descriptor.Id))
                {
                    errors.Add("Category id is required.");
                }

                // A display name is required so aggregated categories have a human-readable label.
                if (string.IsNullOrWhiteSpace(registration.Descriptor.Name))
                {
                    errors.Add($"Category '{registration.Descriptor.Id}' must have a name.");
                }
            }

            return errors;
        }

        /// <summary>
        /// Adds a plugin's category contributions to the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the contributions.</param>
        /// <param name="registrations">The category registrations to append.</param>
        /// <remarks>
        /// Registrations are appended rather than replacing existing contributions, allowing
        /// multiple plugins to contribute metadata to the same category identifier. The append
        /// operation is performed under the registry lock.
        /// </remarks>
        /// <example>
        /// <code>
        /// registry.Register("acme.plugin", categoryRegistrations);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<CategoryRegistration> registrations)
        {
            // Append all contributions atomically so readers never observe a partial batch.
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    _contributions.Add(new CategoryContribution(pluginId, registration.Descriptor));
                }
            }
        }

        /// <summary>
        /// Retrieves a single aggregated category by identifier.
        /// </summary>
        /// <param name="id">The category identifier to look up.</param>
        /// <returns>The matching aggregated category, or <c>null</c> if no category with the identifier exists.</returns>
        /// <remarks>Each call rebuilds the aggregated view from the current contribution snapshot.</remarks>
        /// <example>
        /// <code>
        /// var category = registry.Get("media.image");
        /// </code>
        /// </example>
        public AggregatedCategory? Get(string id)
        {
            return BuildAggregated().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns all aggregated categories ordered by identifier.
        /// </summary>
        /// <returns>A snapshot list of all aggregated categories sorted case-insensitively by identifier.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;AggregatedCategory&gt; all = registry.All();
        /// </code>
        /// </example>
        public IReadOnlyList<AggregatedCategory> All()
        {
            return BuildAggregated().OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Searches aggregated categories using the supplied query and returns a paginated page of ranked hits.
        /// </summary>
        /// <param name="query">The filter, text, and pagination criteria for the search.</param>
        /// <returns>The requested page of matching category search hits.</returns>
        /// <remarks>
        /// Hits are collected and ranked before pagination. The offset is clamped to a minimum of
        /// zero and the limit is clamped to the range 1 through 50, defaulting to 10 when a
        /// non-positive limit is supplied.
        /// </remarks>
        /// <example>
        /// <code>
        /// var hits = registry.Search(new CategoryQuery { Query = "image", Limit = 10 });
        /// foreach (var hit in hits)
        /// {
        ///     Console.WriteLine(hit.Category.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<CategorySearchHit> Search(CategoryQuery query)
        {
            var ordered = CollectHits(query);
            // Normalize pagination inputs: negative offsets become zero and limits are bounded.
            var offset = Math.Max(0, query.Offset);
            var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 50);
            return ordered.Skip(offset).Take(limit).ToList();
        }

        /// <summary>
        /// Counts all category search hits matching the query, ignoring pagination.
        /// </summary>
        /// <param name="query">The filter and text criteria for the search.</param>
        /// <returns>The total number of aggregated categories that match the query.</returns>
        /// <remarks>The <see cref="CategoryQuery.Offset"/> and <see cref="CategoryQuery.Limit"/> values are ignored.</remarks>
        /// <example>
        /// <code>
        /// var total = registry.CountSearch(new CategoryQuery { Query = "image" });
        /// </code>
        /// </example>
        public int CountSearch(CategoryQuery query)
        {
            return CollectHits(query).Count;
        }

        /// <summary>
        /// Collects, filters, scores, and orders all category search hits for a query.
        /// </summary>
        /// <param name="query">The filter and text criteria applied to every aggregated category.</param>
        /// <returns>The complete ordered list of matching hits, before pagination is applied.</returns>
        /// <remarks>
        /// Categories are filtered by tags and parent, scored against their own metadata plus the
        /// descriptive text of their attached capabilities, and then fall back to a discounted
        /// capability-only score when the category itself does not match.
        /// </remarks>
        /// <example>
        /// <code>
        /// // CollectHits is private; callers normally use Search or CountSearch instead.
        /// var total = registry.CountSearch(query);
        /// </code>
        /// </example>
        private List<CategorySearchHit> CollectHits(CategoryQuery query)
        {
            var tokens = TextSearch.Tokenize(query.Query);
            // Build a fresh aggregated snapshot so the search sees current contributions and attachments.
            var all = BuildAggregated().ToList();
            var hits = new List<CategorySearchHit>();

            foreach (var category in all)
            {
                // Every requested tag must be present on the category (logical AND across tags).
                if (query.Tags.Count > 0 &&
                    !query.Tags.All(tag => category.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // Optionally restrict results to categories whose parent matches exactly.
                if (!string.IsNullOrWhiteSpace(query.Parent) &&
                    !string.Equals(category.Parent, query.Parent, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Gather the names, descriptions, and tags of attached capabilities to widen the searchable text.
                var capabilityText = string.Join(' ', category.Capabilities
                    .Select(id => _capabilities.Get(id))
                    .Where(c => c is not null)
                    .SelectMany(c => new[] { c!.Descriptor.Name, c.Descriptor.Description }
                        .Concat(c.Descriptor.Tags)));
                var description = $"{category.Description} {capabilityText}";
                // Score the category's own metadata together with the capability-derived description.
                var score = tokens.Count == 0
                    ? 0
                    : TextSearch.ScoreTokens(
                        tokens,
                        category.Id,
                        category.Name,
                        description,
                        category.Tags,
                        category.Capabilities,
                        category.Examples);

                // Allow category discovery through capability text even when the query token is not a tag.
                if (tokens.Count > 0 && score <= 0)
                {
                    // Score each attached capability individually and discount the best score by half
                    // so capability-only matches rank below direct category matches.
                    var capScores = category.Capabilities
                        .Select(id => _capabilities.Get(id))
                        .Where(c => c is not null)
                        .Select(c => TextSearch.ScoreTokens(
                            tokens,
                            c!.Descriptor.Id,
                            c.Descriptor.Name,
                            c.Descriptor.Description,
                            c.Descriptor.Tags,
                            c.Descriptor.Categories))
                        .DefaultIfEmpty(0)
                        .Max();
                    score = capScores * 0.5;
                }

                // Exclude categories that still have no relevance when a text query was supplied.
                if (tokens.Count > 0 && score <= 0)
                {
                    continue;
                }

                // Generate per-token explanations using the same fields that were scored.
                var reasons = TextSearch.MatchReasons(
                    tokens,
                    category.Id,
                    category.Name,
                    description,
                    category.Tags,
                    category.Capabilities,
                    category.Examples);

                hits.Add(new CategorySearchHit(category, score, reasons));
            }

            // Without tokens, order alphabetically by identifier for deterministic output.
            // With tokens, order by descending relevance and break ties by identifier.
            return tokens.Count == 0
                ? hits.OrderBy(h => h.Category.Id, StringComparer.OrdinalIgnoreCase).ToList()
                : hits.OrderByDescending(h => h.Score).ThenBy(h => h.Category.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Builds the full aggregated category list, including computed child relationships.
        /// </summary>
        /// <returns>A list of aggregated categories with their <see cref="AggregatedCategory.Children"/> populated.</returns>
        /// <remarks>
        /// The contribution list is snapshotted under the lock, grouped case-insensitively by
        /// category identifier, and then enriched with child identifiers derived from parent links.
        /// </remarks>
        /// <example>
        /// <code>
        /// var categories = BuildAggregated();
        /// </code>
        /// </example>
        private List<AggregatedCategory> BuildAggregated()
        {
            List<CategoryContribution> snapshot;
            // Copy the contributions while holding the lock so aggregation runs on a stable snapshot.
            lock (_gate)
            {
                snapshot = _contributions.ToList();
            }

            // Group contributions by category identifier (case-insensitive) preserving contribution order.
            var plugins = snapshot
                .GroupBy(c => c.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var all = BuildWithoutChildren(plugins);
            // Populate each category's Children by finding entries that declare it as their parent.
            return all.Select(category => category with
            {
                Children = all
                    .Where(other => string.Equals(other.Parent, category.Id, StringComparison.OrdinalIgnoreCase))
                    .Select(other => other.Id)
                    .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                    .ToList()
            }).ToList();
        }

        /// <summary>
        /// Builds aggregated categories from grouped contributions without populating child lists.
        /// </summary>
        /// <param name="plugins">The contributions grouped by category identifier.</param>
        /// <returns>A list of aggregated categories with merged metadata and attached capabilities and skills.</returns>
        /// <remarks>
        /// Capabilities and skills are attached both from explicit declarations and from implicit
        /// reverse links where a capability or skill lists the category in its own metadata.
        /// </remarks>
        /// <example>
        /// <code>
        /// var categories = BuildWithoutChildren(groupedContributions);
        /// </code>
        /// </example>
        private List<AggregatedCategory> BuildWithoutChildren(Dictionary<string, List<CategoryContribution>> plugins)
        {
            // Snapshot the current capabilities and skills once for all categories in this build.
            var capabilities = _capabilities.All();
            var skills = _skills.All();
            var result = new List<AggregatedCategory>();

            foreach (var (id, contributions) in plugins)
            {
                // Order contributions deterministically so scalar fields derive from a stable sequence.
                var ordered = contributions
                    .OrderBy(c => c.PluginId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.Descriptor.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var definitions = ordered.Select(c => c.Descriptor).ToList();
                // Sorted sets deduplicate identifiers case-insensitively while keeping output ordered.
                var capabilityIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                var skillIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

                // Collect capabilities and skills explicitly declared by the category definitions.
                foreach (var definition in definitions)
                {
                    foreach (var capability in definition.Capabilities)
                    {
                        capabilityIds.Add(capability);
                    }

                    foreach (var skill in definition.Skills)
                    {
                        skillIds.Add(skill);
                    }
                }

                // Add capabilities that implicitly reference this category in their own metadata.
                foreach (var capability in capabilities.Where(c =>
                             c.Descriptor.Categories.Contains(id, StringComparer.OrdinalIgnoreCase)))
                {
                    capabilityIds.Add(capability.Descriptor.Id);
                }

                // Add skills that implicitly reference this category in their own metadata.
                foreach (var skill in skills.Where(s =>
                             s.Descriptor.Categories.Contains(id, StringComparer.OrdinalIgnoreCase)))
                {
                    skillIds.Add(skill.Descriptor.Id);
                }

                // Merge textual metadata, preferring the first non-empty value in contribution order.
                var names = OrderedUnique(definitions.Select(d => d.Name));
                var descriptions = OrderedUnique(definitions.Select(d => d.Description));
                var parents = OrderedUnique(definitions.Select(d => d.Parent));

                result.Add(new AggregatedCategory
                {
                    Id = id,
                    Name = names.FirstOrDefault() ?? id,
                    Description = string.Join(" ", descriptions),
                    Tags = OrderedUnique(definitions.SelectMany(d => d.Tags)).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList(),
                    Parent = parents.FirstOrDefault(),
                    Related = OrderedUnique(definitions.SelectMany(d => d.Related)).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList(),
                    Capabilities = capabilityIds.ToList(),
                    Skills = skillIds.ToList(),
                    Examples = OrderedUnique(definitions.SelectMany(d => d.Examples)),
                    ContributingPlugins = ordered.Select(c => c.PluginId).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
                });
            }

            return result;
        }

        /// <summary>
        /// Returns non-empty values with case-insensitive duplicates removed while preserving input order.
        /// </summary>
        /// <param name="values">The sequence of possibly null or whitespace strings to deduplicate.</param>
        /// <returns>A list containing each distinct non-empty value in its first-seen order.</returns>
        /// <example>
        /// <code>
        /// var unique = OrderedUnique(new[] { "Image", "image", "Audio" });
        /// // unique contains "Image" and "Audio".
        /// </code>
        /// </example>
        private static List<string> OrderedUnique(IEnumerable<string?> values)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            foreach (var value in values)
            {
                // Blank values are skipped; the set rejects case-insensitive duplicates.
                if (!string.IsNullOrWhiteSpace(value) && seen.Add(value))
                {
                    result.Add(value);
                }
            }

            return result;
        }
    }
}

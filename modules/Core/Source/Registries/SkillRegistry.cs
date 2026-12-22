using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Skills;

namespace AIO.Core.Registries
{
    /// <summary>
    /// Represents a skill that has been registered by a plugin together with its metadata.
    /// </summary>
    /// <param name="PluginId">The unique identifier of the plugin that registered the skill.</param>
    /// <param name="Descriptor">The metadata describing the skill's identity, dependencies, and capabilities.</param>
    /// <example>
    /// <code>
    /// var registered = new RegisteredSkill("acme.plugin", descriptor);
    /// </code>
    /// </example>
    public sealed record RegisteredSkill(string PluginId, SkillDescriptor Descriptor);

    /// <summary>
    /// Describes the criteria used to filter, rank, and paginate skill searches.
    /// </summary>
    /// <remarks>All string filters are matched case-insensitively against the skill descriptor.</remarks>
    /// <example>
    /// <code>
    /// var query = new SkillQuery
    /// {
    ///     Query = "pdf",
    ///     FileType = ".pdf",
    ///     Limit = 5
    /// };
    /// </code>
    /// </example>
    public sealed record SkillQuery
    {
        /// <summary>
        /// Gets the free-text search expression used to score skills.
        /// </summary>
        public string? Query { get; init; }

        /// <summary>
        /// Gets the category that a skill must belong to in order to match the query.
        /// </summary>
        public string? Category { get; init; }

        /// <summary>
        /// Gets the capability identifier that must appear as required or recommended on the skill.
        /// </summary>
        public string? Capability { get; init; }

        /// <summary>
        /// Gets the file type that the skill must support in order to match the query.
        /// </summary>
        public string? FileType { get; init; }

        /// <summary>
        /// Gets a text fragment searched across the skill's examples, description, categories, and name.
        /// </summary>
        public string? Tag { get; init; }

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
    /// Represents a single ranked result returned from a skill search.
    /// </summary>
    /// <param name="Registration">The registered skill that matched the query.</param>
    /// <param name="Score">The relevance score computed for the query tokens; zero when no query text was supplied.</param>
    /// <param name="Reasons">The human-readable explanations of which query tokens matched and where.</param>
    /// <example>
    /// <code>
    /// foreach (var hit in registry.Search(new SkillQuery { Query = "pdf" }))
    /// {
    ///     Console.WriteLine($"{hit.Registration.Descriptor.Id}: {hit.Score}");
    /// }
    /// </code>
    /// </example>
    public sealed record SkillSearchHit(RegisteredSkill Registration, double Score, IReadOnlyList<string> Reasons);

    /// <summary>
    /// Represents the result of resolving a skill and all of its transitive dependencies for loading.
    /// </summary>
    /// <remarks>
    /// On success, <see cref="Skills"/> contains the dependency-first load order. On failure,
    /// <see cref="Error"/> and <see cref="ErrorCode"/> describe the missing skill or detected cycle.
    /// </remarks>
    /// <example>
    /// <code>
    /// var resolution = registry.ResolveLoad("document.pdf.extract");
    /// if (!resolution.Success)
    /// {
    ///     Console.WriteLine($"{resolution.ErrorCode}: {resolution.Error}");
    /// }
    /// </code>
    /// </example>
    public sealed record SkillLoadResolution
    {
        /// <summary>
        /// Gets a value indicating whether the skill load graph was resolved successfully.
        /// </summary>
        public bool Success { get; init; }

        /// <summary>
        /// Gets the resolved skills in dependency-first order, or an empty list on failure.
        /// </summary>
        public IReadOnlyList<RegisteredSkill> Skills { get; init; } = [];

        /// <summary>
        /// Gets the human-readable error message when resolution fails.
        /// </summary>
        public string? Error { get; init; }

        /// <summary>
        /// Gets the machine-readable error code when resolution fails.
        /// </summary>
        public string? ErrorCode { get; init; }

        /// <summary>
        /// Gets non-fatal warnings produced while resolving the skill load graph.
        /// </summary>
        public IReadOnlyList<string> Warnings { get; init; } = [];
    }

    /// <summary>
    /// Thread-safe registry that stores skills declared by plugins and supports validation,
    /// lookup, trust checks, ranked search, and dependency-ordered load resolution.
    /// </summary>
    /// <remarks>
    /// All mutations and reads of the internal dictionary are guarded by a private lock object.
    /// Skill identifiers are compared with ordinal case-insensitive semantics.
    /// </remarks>
    /// <example>
    /// <code>
    /// var registry = new SkillRegistry(permissionPolicy);
    /// var errors = registry.Validate("acme.plugin", skillRegistrations);
    /// if (errors.Count == 0)
    /// {
    ///     registry.Register("acme.plugin", skillRegistrations);
    /// }
    /// var resolution = registry.ResolveLoad("document.pdf.extract");
    /// </code>
    /// </example>
    public sealed class SkillRegistry
    {
        /// <summary>
        /// The case-insensitive map of skill identifiers to their registrations.
        /// </summary>
        private readonly Dictionary<string, RegisteredSkill> _skills = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The permission policy used to evaluate whether a skill's plugin is trusted.
        /// </summary>
        private readonly PermissionPolicy _permissions;

        /// <summary>
        /// The synchronization object that guards access to <see cref="_skills"/>.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="SkillRegistry"/> class.
        /// </summary>
        /// <param name="permissions">The permission policy used to evaluate skill trust.</param>
        /// <example>
        /// <code>
        /// var registry = new SkillRegistry(new PermissionPolicy());
        /// </code>
        /// </example>
        public SkillRegistry(PermissionPolicy permissions)
        {
            _permissions = permissions;
        }

        /// <summary>
        /// Gets the number of skills currently registered.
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
                    return _skills.Count;
                }
            }
        }

        /// <summary>
        /// Validates a set of skill registrations for a plugin without mutating the registry.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin submitting the registrations.</param>
        /// <param name="registrations">The skill registrations to validate.</param>
        /// <returns>A list of validation error messages; empty when all registrations are valid.</returns>
        /// <remarks>
        /// Validation checks required identifiers, duplicate identifiers within the submission,
        /// conflicts with already-registered skills from any plugin, and missing names. The registry
        /// is locked while checking against existing entries.
        /// </remarks>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; errors = registry.Validate("acme.plugin", skillRegistrations);
        /// if (errors.Count &gt; 0)
        /// {
        ///     throw new InvalidOperationException(string.Join("; ", errors));
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<SkillRegistration> registrations)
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
                        errors.Add("Skill id is required.");
                        continue;
                    }

                    // Duplicate identifiers within the same submission are rejected even though
                    // registration itself is last-write-wins.
                    if (!seen.Add(descriptor.Id))
                    {
                        errors.Add($"Skill '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                    }

                    // Reject identifiers that collide with any skill already stored in the registry.
                    if (_skills.TryGetValue(descriptor.Id, out var existing))
                    {
                        errors.Add($"Skill '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                    }

                    // The display name is required for search and reason generation.
                    if (string.IsNullOrWhiteSpace(descriptor.Name))
                    {
                        errors.Add($"Skill '{descriptor.Id}' must have a name.");
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// Registers or replaces the supplied skills under the owning plugin identifier.
        /// </summary>
        /// <param name="pluginId">The identifier of the plugin that owns the skills.</param>
        /// <param name="registrations">The skill registrations to store.</param>
        /// <remarks>
        /// Existing entries with the same identifier are overwritten. All writes occur atomically
        /// with respect to other registry operations because they are performed inside the lock.
        /// </remarks>
        /// <example>
        /// <code>
        /// registry.Register("acme.plugin", skillRegistrations);
        /// </code>
        /// </example>
        public void Register(string pluginId, IReadOnlyList<SkillRegistration> registrations)
        {
            // Serialize writes so concurrent registrations cannot interleave updates to the dictionary.
            lock (_gate)
            {
                foreach (var registration in registrations)
                {
                    // Index by descriptor id (case-insensitive) and replace any prior registration.
                    _skills[registration.Descriptor.Id] = new RegisteredSkill(pluginId, registration.Descriptor);
                }
            }
        }

        /// <summary>
        /// Retrieves a registered skill by its identifier, or null when it is not found.
        /// </summary>
        /// <param name="id">The skill identifier to look up.</param>
        /// <returns>The matching registration, or <c>null</c> if no skill with the identifier exists.</returns>
        /// <example>
        /// <code>
        /// var skill = registry.Get("document.pdf.extract");
        /// </code>
        /// </example>
        public RegisteredSkill? Get(string id)
        {
            // Use a guarded lookup so the dictionary is never read while being mutated.
            lock (_gate)
            {
                return _skills.TryGetValue(id, out var skill) ? skill : null;
            }
        }

        /// <summary>
        /// Returns all registered skills ordered by identifier.
        /// </summary>
        /// <returns>A snapshot list of all registrations sorted case-insensitively by identifier.</returns>
        /// <remarks>The returned list is a detached copy, safe to enumerate after the lock is released.</remarks>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;RegisteredSkill&gt; all = registry.All();
        /// </code>
        /// </example>
        public IReadOnlyList<RegisteredSkill> All()
        {
            // Materialize a sorted copy while holding the lock, then release before returning it.
            lock (_gate)
            {
                return _skills.Values.OrderBy(s => s.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Determines whether the plugin that registered a skill is trusted by the permission policy.
        /// </summary>
        /// <param name="skill">The registered skill whose owning plugin should be checked.</param>
        /// <returns><c>true</c> if the skill's plugin is trusted; otherwise <c>false</c>.</returns>
        /// <example>
        /// <code>
        /// var skill = registry.Get("document.pdf.extract");
        /// if (skill is not null &amp;&amp; registry.IsTrusted(skill))
        /// {
        ///     Console.WriteLine("Trusted skill");
        /// }
        /// </code>
        /// </example>
        public bool IsTrusted(RegisteredSkill skill) => _permissions.IsTrusted(skill.PluginId);

        /// <summary>
        /// Searches registered skills using the supplied query and returns a paginated page of ranked hits.
        /// </summary>
        /// <param name="query">The filter, text, and pagination criteria for the search.</param>
        /// <returns>The requested page of matching skill search hits.</returns>
        /// <remarks>
        /// Filters are applied first, followed by token scoring. The offset is clamped to a minimum
        /// of zero and the limit is clamped to the range 1 through 100, defaulting to 10 when a
        /// non-positive limit is supplied.
        /// </remarks>
        /// <example>
        /// <code>
        /// var hits = registry.Search(new SkillQuery
        /// {
        ///     Query = "pdf extract",
        ///     FileType = ".pdf",
        ///     Limit = 10,
        ///     Offset = 0
        /// });
        /// foreach (var hit in hits)
        /// {
        ///     Console.WriteLine(hit.Registration.Descriptor.Id);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<SkillSearchHit> Search(SkillQuery query)
        {
            var tokens = TextSearch.Tokenize(query.Query);
            var hits = new List<SkillSearchHit>();

            foreach (var skill in All())
            {
                var descriptor = skill.Descriptor;
                // Category must be one of the skill's declared categories.
                if (!string.IsNullOrWhiteSpace(query.Category) &&
                    !descriptor.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Capability matches when it is listed as either required or recommended.
                if (!string.IsNullOrWhiteSpace(query.Capability) &&
                    !descriptor.RequiredCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase) &&
                    !descriptor.RecommendedCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                // File type must be explicitly supported by the skill.
                if (!string.IsNullOrWhiteSpace(query.FileType) &&
                    !descriptor.FileTypes.Contains(query.FileType, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Tag is a substring match against examples, description, categories, or name.
                if (!string.IsNullOrWhiteSpace(query.Tag) &&
                    !descriptor.Examples.Any(e => e.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
                    !descriptor.Description.Contains(query.Tag, StringComparison.OrdinalIgnoreCase) &&
                    !descriptor.Categories.Any(c => c.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
                    !descriptor.Name.Contains(query.Tag, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Build the concatenated searchable text that supplements the name and id.
                var searchable = $"{descriptor.Description} {string.Join(' ', descriptor.Examples)} " +
                                 $"{string.Join(' ', descriptor.WorkflowGuidance)} {string.Join(' ', descriptor.Categories)} " +
                                 $"{string.Join(' ', descriptor.RequiredCapabilities)}";
                // Score only when tokens exist; otherwise assign a neutral score of zero.
                var score = tokens.Count == 0
                    ? 0
                    : TextSearch.ScoreTokens(
                        tokens,
                        descriptor.Id,
                        descriptor.Name,
                        searchable,
                        descriptor.Categories,
                        descriptor.Categories,
                        descriptor.Examples);

                // Drop non-matches when scoring was requested.
                if (tokens.Count > 0 && score <= 0)
                {
                    continue;
                }

                // Produce per-token match explanations using the same fields that were scored.
                var reasons = TextSearch.MatchReasons(
                    tokens,
                    descriptor.Id,
                    descriptor.Name,
                    searchable,
                    descriptor.Categories,
                    descriptor.Categories,
                    descriptor.Examples);

                hits.Add(new SkillSearchHit(skill, score, reasons));
            }

            // Without tokens, order alphabetically by identifier for deterministic output.
            // With tokens, order by descending relevance and break ties by identifier.
            var ordered = tokens.Count == 0
                ? hits.OrderBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
                : hits.OrderByDescending(h => h.Score).ThenBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase);

            // Normalize pagination inputs: negative offsets become zero and limits are bounded.
            var offset = Math.Max(0, query.Offset);
            var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 100);
            return ordered.Skip(offset).Take(limit).ToList();
        }

        /// <summary>
        /// Counts all skill search hits matching the query, ignoring pagination.
        /// </summary>
        /// <param name="query">The filter and text criteria for the search.</param>
        /// <returns>The total number of skills that match the query.</returns>
        /// <remarks>
        /// The count is computed directly with <see cref="MatchesQuery"/> rather than by paging
        /// through <see cref="Search"/>, ensuring accuracy even beyond the search result cap.
        /// </remarks>
        /// <example>
        /// <code>
        /// var total = registry.CountSearch(new SkillQuery { Query = "pdf" });
        /// </code>
        /// </example>
        public int CountSearch(SkillQuery query)
        {
            var probe = Search(query with { Limit = 100, Offset = 0 });
            // Search is capped at 100; pagination counts are small in practice. Compute directly for accuracy.
            return All().Count(skill => MatchesQuery(skill, query));
        }

        /// <summary>
        /// Determines whether a registered skill satisfies all structural filters and, when
        /// supplied, the text search of a query.
        /// </summary>
        /// <param name="skill">The registered skill being tested.</param>
        /// <param name="query">The query supplying category, capability, file type, tag, and text filters.</param>
        /// <returns><c>true</c> if the skill matches the query; otherwise <c>false</c>.</returns>
        /// <remarks>
        /// This mirrors the filtering and scoring logic used by <see cref="Search"/> so that
        /// counts remain consistent with the results that search would produce.
        /// </remarks>
        /// <example>
        /// <code>
        /// bool matches = MatchesQuery(skill, query);
        /// </code>
        /// </example>
        private bool MatchesQuery(RegisteredSkill skill, SkillQuery query)
        {
            var descriptor = skill.Descriptor;
            // Category must be one of the skill's declared categories.
            if (!string.IsNullOrWhiteSpace(query.Category) &&
                !descriptor.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // Capability matches when it is listed as either required or recommended.
            if (!string.IsNullOrWhiteSpace(query.Capability) &&
                !descriptor.RequiredCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase) &&
                !descriptor.RecommendedCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // File type must be explicitly supported by the skill.
            if (!string.IsNullOrWhiteSpace(query.FileType) &&
                !descriptor.FileTypes.Contains(query.FileType, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            // Tag is a substring match against examples, description, categories, or name.
            if (!string.IsNullOrWhiteSpace(query.Tag) &&
                !descriptor.Examples.Any(e => e.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
                !descriptor.Description.Contains(query.Tag, StringComparison.OrdinalIgnoreCase) &&
                !descriptor.Categories.Any(c => c.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
                !descriptor.Name.Contains(query.Tag, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var tokens = TextSearch.Tokenize(query.Query);
            // With no query tokens every skill that passed the structural filters matches.
            if (tokens.Count == 0)
            {
                return true;
            }

            // Build the concatenated searchable text that supplements the name and id.
            var searchable = $"{descriptor.Description} {string.Join(' ', descriptor.Examples)} " +
                             $"{string.Join(' ', descriptor.WorkflowGuidance)} {string.Join(' ', descriptor.Categories)} " +
                             $"{string.Join(' ', descriptor.RequiredCapabilities)}";
            // A positive score indicates at least one query token matched the skill.
            return TextSearch.ScoreTokens(
                tokens,
                descriptor.Id,
                descriptor.Name,
                searchable,
                descriptor.Categories,
                descriptor.Categories,
                descriptor.Examples) > 0;
        }

        /// <summary>
        /// Resolve a skill and all transitive dependencies in dependency-first order.
        /// Missing dependencies and cycles produce structured errors.
        /// </summary>
        /// <param name="skillId">The identifier of the root skill to resolve.</param>
        /// <returns>
        /// A <see cref="SkillLoadResolution"/> containing the dependency-first skill list on success,
        /// or an error message and error code on failure.
        /// </returns>
        /// <remarks>
        /// Dependency traversal uses depth-first search with tri-state coloring (unvisited, visiting,
        /// done) to detect cycles. The root skill must exist; missing dependencies and cycles yield
        /// deterministic machine-readable codes. A warning is emitted when any resolved skill
        /// declares required capabilities that should be verified before execution.
        /// </remarks>
        /// <example>
        /// <code>
        /// var resolution = registry.ResolveLoad("document.pdf.extract");
        /// if (resolution.Success)
        /// {
        ///     foreach (var skill in resolution.Skills)
        ///     {
        ///         Console.WriteLine(skill.Descriptor.Id);
        ///     }
        /// }
        /// else
        /// {
        ///     Console.WriteLine($"{resolution.ErrorCode}: {resolution.Error}");
        /// }
        /// </code>
        /// </example>
        public SkillLoadResolution ResolveLoad(string skillId)
        {
            var ordered = new List<RegisteredSkill>();
            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 1 = visiting, 2 = done
            var stack = new List<string>();
            var warnings = new List<string>();

            // Local function: Visit(id, out error, out code)
            // Recursively visits a skill node, detecting cycles and appending resolved skills
            // to the captured ordered list after all of their dependencies.
            // Parameters:
            //   id    - The identifier of the skill node being visited.
            //   error - Receives an error message when visiting fails; otherwise null.
            //   code  - Receives a machine-readable error code when visiting fails; otherwise null.
            // Returns:
            //   true if the node and its dependencies resolved successfully; otherwise false.
            bool Visit(string id, out string? error, out string? code)
            {
                error = null;
                code = null;

                // Check the DFS coloring to short-circuit completed nodes and detect back edges.
                if (state.TryGetValue(id, out var status))
                {
                    // Status 2 means the node was already fully resolved earlier in the traversal.
                    if (status == 2)
                    {
                        return true;
                    }

                    // Status 1 means the node is on the current recursion stack, forming a cycle.
                    if (status == 1)
                    {
                        // Reconstruct the cycle path from the first occurrence of the node in the stack.
                        var cycleStart = stack.FindIndex(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));
                        var cycle = cycleStart >= 0 ? stack.Skip(cycleStart).Append(id) : [id];
                        error = $"Circular skill dependency detected: {string.Join(" -> ", cycle)}";
                        code = "skill_dependency_cycle";
                        return false;
                    }
                }

                var skill = Get(id);
                // A dependency that cannot be found aborts resolution with a structured error.
                if (skill is null)
                {
                    error = $"Skill '{id}' was not found.";
                    code = "skill_not_found";
                    return false;
                }

                // Mark the node as visiting and push it onto the active path for cycle reporting.
                state[id] = 1;
                stack.Add(id);

                foreach (var dependency in skill.Descriptor.Dependencies)
                {
                    // Propagate the first dependency failure and unwind the active path.
                    if (!Visit(dependency, out error, out code))
                    {
                        stack.RemoveAt(stack.Count - 1);
                        return false;
                    }
                }

                // Pop the node, mark it done, and append it after its dependencies (post-order).
                stack.RemoveAt(stack.Count - 1);
                state[id] = 2;
                ordered.Add(skill);
                return true;
            }

            if (!Visit(skillId, out var visitError, out var visitCode))
            {
                return new SkillLoadResolution
                {
                    Success = false,
                    Error = visitError,
                    ErrorCode = visitCode,
                    Warnings = warnings
                };
            }

            // Collect unique required capabilities across the resolved graph for a usage warning.
            var requiredCapabilities = ordered
                .SelectMany(s => s.Descriptor.RequiredCapabilities)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (requiredCapabilities.Count > 0)
            {
                warnings.Add($"Skill declares required capabilities: {string.Join(", ", requiredCapabilities)}. " +
                             "Verify availability with search_capabilities/get_capability before execution.");
            }

            return new SkillLoadResolution
            {
                Success = true,
                Skills = ordered,
                Warnings = warnings
            };
        }
    }
}

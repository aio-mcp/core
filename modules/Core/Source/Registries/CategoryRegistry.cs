using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Categories;

namespace AIO.Core.Registries;

public sealed record CategoryContribution(string PluginId, TaskCategoryDescriptor Descriptor);

public sealed record AggregatedCategory
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Parent { get; init; }
    public IReadOnlyList<string> Related { get; init; } = [];
    public IReadOnlyList<string> Capabilities { get; init; } = [];
    public IReadOnlyList<string> Skills { get; init; } = [];
    public IReadOnlyList<string> Examples { get; init; } = [];
    public IReadOnlyList<string> ContributingPlugins { get; init; } = [];
    public IReadOnlyList<string> Children { get; init; } = [];
}

public sealed record CategoryQuery
{
    public string? Query { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Parent { get; init; }
    public int Limit { get; init; } = 10;
    public int Offset { get; init; }
}

public sealed record CategorySearchHit(AggregatedCategory Category, double Score, IReadOnlyList<string> Reasons);

/// <summary>
/// Aggregates task category declarations from all plugins. Capabilities and skills are attached
/// both explicitly and implicitly through their category metadata.
/// </summary>
public sealed class CategoryRegistry
{
    private readonly List<CategoryContribution> _contributions = [];
    private readonly CapabilityRegistry _capabilities;
    private readonly SkillRegistry _skills;
    private readonly object _gate = new();

    public CategoryRegistry(CapabilityRegistry capabilities, SkillRegistry skills)
    {
        _capabilities = capabilities;
        _skills = skills;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _contributions.Select(c => c.Descriptor.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            }
        }
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<CategoryRegistration> registrations)
    {
        var errors = new List<string>();
        foreach (var registration in registrations)
        {
            if (string.IsNullOrWhiteSpace(registration.Descriptor.Id))
            {
                errors.Add("Category id is required.");
            }

            if (string.IsNullOrWhiteSpace(registration.Descriptor.Name))
            {
                errors.Add($"Category '{registration.Descriptor.Id}' must have a name.");
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<CategoryRegistration> registrations)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _contributions.Add(new CategoryContribution(pluginId, registration.Descriptor));
            }
        }
    }

    public AggregatedCategory? Get(string id)
    {
        return BuildAggregated().FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<AggregatedCategory> All()
    {
        return BuildAggregated().OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public IReadOnlyList<CategorySearchHit> Search(CategoryQuery query)
    {
        var ordered = CollectHits(query);
        var offset = Math.Max(0, query.Offset);
        var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 50);
        return ordered.Skip(offset).Take(limit).ToList();
    }

    public int CountSearch(CategoryQuery query)
    {
        return CollectHits(query).Count;
    }

    private List<CategorySearchHit> CollectHits(CategoryQuery query)
    {
        var tokens = TextSearch.Tokenize(query.Query);
        var all = BuildAggregated().ToList();
        var hits = new List<CategorySearchHit>();

        foreach (var category in all)
        {
            if (query.Tags.Count > 0 &&
                !query.Tags.All(tag => category.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query.Parent) &&
                !string.Equals(category.Parent, query.Parent, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var capabilityText = string.Join(' ', category.Capabilities
                .Select(id => _capabilities.Get(id))
                .Where(c => c is not null)
                .SelectMany(c => new[] { c!.Descriptor.Name, c.Descriptor.Description }
                    .Concat(c.Descriptor.Tags)));
            var description = $"{category.Description} {capabilityText}";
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

            if (tokens.Count > 0 && score <= 0)
            {
                continue;
            }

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

        return tokens.Count == 0
            ? hits.OrderBy(h => h.Category.Id, StringComparer.OrdinalIgnoreCase).ToList()
            : hits.OrderByDescending(h => h.Score).ThenBy(h => h.Category.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<AggregatedCategory> BuildAggregated()
    {
        List<CategoryContribution> snapshot;
        lock (_gate)
        {
            snapshot = _contributions.ToList();
        }

        var plugins = snapshot
            .GroupBy(c => c.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var all = BuildWithoutChildren(plugins);
        return all.Select(category => category with
        {
            Children = all
                .Where(other => string.Equals(other.Parent, category.Id, StringComparison.OrdinalIgnoreCase))
                .Select(other => other.Id)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList()
        }).ToList();
    }

    private List<AggregatedCategory> BuildWithoutChildren(Dictionary<string, List<CategoryContribution>> plugins)
    {
        var capabilities = _capabilities.All();
        var skills = _skills.All();
        var result = new List<AggregatedCategory>();

        foreach (var (id, contributions) in plugins)
        {
            var ordered = contributions
                .OrderBy(c => c.PluginId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(c => c.Descriptor.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var definitions = ordered.Select(c => c.Descriptor).ToList();
            var capabilityIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var skillIds = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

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

            foreach (var capability in capabilities.Where(c =>
                         c.Descriptor.Categories.Contains(id, StringComparer.OrdinalIgnoreCase)))
            {
                capabilityIds.Add(capability.Descriptor.Id);
            }

            foreach (var skill in skills.Where(s =>
                         s.Descriptor.Categories.Contains(id, StringComparer.OrdinalIgnoreCase)))
            {
                skillIds.Add(skill.Descriptor.Id);
            }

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

    private static List<string> OrderedUnique(IEnumerable<string?> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value) && seen.Add(value))
            {
                result.Add(value);
            }
        }

        return result;
    }
}

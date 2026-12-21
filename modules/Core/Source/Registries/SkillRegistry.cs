using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Skills;

namespace AIO.Core.Registries;

public sealed record RegisteredSkill(string PluginId, SkillDescriptor Descriptor);

public sealed record SkillQuery
{
    public string? Query { get; init; }
    public string? Category { get; init; }
    public string? Capability { get; init; }
    public string? FileType { get; init; }
    public string? Tag { get; init; }
    public int Limit { get; init; } = 10;
    public int Offset { get; init; }
}

public sealed record SkillSearchHit(RegisteredSkill Registration, double Score, IReadOnlyList<string> Reasons);

public sealed record SkillLoadResolution
{
    public bool Success { get; init; }
    public IReadOnlyList<RegisteredSkill> Skills { get; init; } = [];
    public string? Error { get; init; }
    public string? ErrorCode { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed class SkillRegistry
{
    private readonly Dictionary<string, RegisteredSkill> _skills = new(StringComparer.OrdinalIgnoreCase);
    private readonly PermissionPolicy _permissions;
    private readonly object _gate = new();

    public SkillRegistry(PermissionPolicy permissions)
    {
        _permissions = permissions;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _skills.Count;
            }
        }
    }

    public IReadOnlyList<string> Validate(string pluginId, IReadOnlyList<SkillRegistration> registrations)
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
                    errors.Add("Skill id is required.");
                    continue;
                }

                if (!seen.Add(descriptor.Id))
                {
                    errors.Add($"Skill '{descriptor.Id}' is declared more than once by plugin '{pluginId}'.");
                }

                if (_skills.TryGetValue(descriptor.Id, out var existing))
                {
                    errors.Add($"Skill '{descriptor.Id}' from plugin '{pluginId}' conflicts with plugin '{existing.PluginId}'.");
                }

                if (string.IsNullOrWhiteSpace(descriptor.Name))
                {
                    errors.Add($"Skill '{descriptor.Id}' must have a name.");
                }
            }
        }

        return errors;
    }

    public void Register(string pluginId, IReadOnlyList<SkillRegistration> registrations)
    {
        lock (_gate)
        {
            foreach (var registration in registrations)
            {
                _skills[registration.Descriptor.Id] = new RegisteredSkill(pluginId, registration.Descriptor);
            }
        }
    }

    public RegisteredSkill? Get(string id)
    {
        lock (_gate)
        {
            return _skills.TryGetValue(id, out var skill) ? skill : null;
        }
    }

    public IReadOnlyList<RegisteredSkill> All()
    {
        lock (_gate)
        {
            return _skills.Values.OrderBy(s => s.Descriptor.Id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public bool IsTrusted(RegisteredSkill skill) => _permissions.IsTrusted(skill.PluginId);

    public IReadOnlyList<SkillSearchHit> Search(SkillQuery query)
    {
        var tokens = TextSearch.Tokenize(query.Query);
        var hits = new List<SkillSearchHit>();

        foreach (var skill in All())
        {
            var descriptor = skill.Descriptor;
            if (!string.IsNullOrWhiteSpace(query.Category) &&
                !descriptor.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query.Capability) &&
                !descriptor.RequiredCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase) &&
                !descriptor.RecommendedCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query.FileType) &&
                !descriptor.FileTypes.Contains(query.FileType, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(query.Tag) &&
                !descriptor.Examples.Any(e => e.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
                !descriptor.Description.Contains(query.Tag, StringComparison.OrdinalIgnoreCase) &&
                !descriptor.Categories.Any(c => c.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
                !descriptor.Name.Contains(query.Tag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var searchable = $"{descriptor.Description} {string.Join(' ', descriptor.Examples)} " +
                             $"{string.Join(' ', descriptor.WorkflowGuidance)} {string.Join(' ', descriptor.Categories)} " +
                             $"{string.Join(' ', descriptor.RequiredCapabilities)}";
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

            if (tokens.Count > 0 && score <= 0)
            {
                continue;
            }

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

        var ordered = tokens.Count == 0
            ? hits.OrderBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            : hits.OrderByDescending(h => h.Score).ThenBy(h => h.Registration.Descriptor.Id, StringComparer.OrdinalIgnoreCase);

        var offset = Math.Max(0, query.Offset);
        var limit = Math.Clamp(query.Limit <= 0 ? 10 : query.Limit, 1, 100);
        return ordered.Skip(offset).Take(limit).ToList();
    }

    public int CountSearch(SkillQuery query)
    {
        var probe = Search(query with { Limit = 100, Offset = 0 });
        // Search is capped at 100; pagination counts are small in practice. Compute directly for accuracy.
        return All().Count(skill => MatchesQuery(skill, query));
    }

    private bool MatchesQuery(RegisteredSkill skill, SkillQuery query)
    {
        var descriptor = skill.Descriptor;
        if (!string.IsNullOrWhiteSpace(query.Category) &&
            !descriptor.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Capability) &&
            !descriptor.RequiredCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase) &&
            !descriptor.RecommendedCapabilities.Contains(query.Capability, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.FileType) &&
            !descriptor.FileTypes.Contains(query.FileType, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Tag) &&
            !descriptor.Examples.Any(e => e.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
            !descriptor.Description.Contains(query.Tag, StringComparison.OrdinalIgnoreCase) &&
            !descriptor.Categories.Any(c => c.Contains(query.Tag, StringComparison.OrdinalIgnoreCase)) &&
            !descriptor.Name.Contains(query.Tag, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var tokens = TextSearch.Tokenize(query.Query);
        if (tokens.Count == 0)
        {
            return true;
        }

        var searchable = $"{descriptor.Description} {string.Join(' ', descriptor.Examples)} " +
                         $"{string.Join(' ', descriptor.WorkflowGuidance)} {string.Join(' ', descriptor.Categories)} " +
                         $"{string.Join(' ', descriptor.RequiredCapabilities)}";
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
    public SkillLoadResolution ResolveLoad(string skillId)
    {
        var ordered = new List<RegisteredSkill>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 1 = visiting, 2 = done
        var stack = new List<string>();
        var warnings = new List<string>();

        bool Visit(string id, out string? error, out string? code)
        {
            error = null;
            code = null;

            if (state.TryGetValue(id, out var status))
            {
                if (status == 2)
                {
                    return true;
                }

                if (status == 1)
                {
                    var cycleStart = stack.FindIndex(item => string.Equals(item, id, StringComparison.OrdinalIgnoreCase));
                    var cycle = cycleStart >= 0 ? stack.Skip(cycleStart).Append(id) : [id];
                    error = $"Circular skill dependency detected: {string.Join(" -> ", cycle)}";
                    code = "skill_dependency_cycle";
                    return false;
                }
            }

            var skill = Get(id);
            if (skill is null)
            {
                error = $"Skill '{id}' was not found.";
                code = "skill_not_found";
                return false;
            }

            state[id] = 1;
            stack.Add(id);

            foreach (var dependency in skill.Descriptor.Dependencies)
            {
                if (!Visit(dependency, out error, out code))
                {
                    stack.RemoveAt(stack.Count - 1);
                    return false;
                }
            }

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

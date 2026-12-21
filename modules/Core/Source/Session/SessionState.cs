using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Sdk;

namespace AIO.Core.Session;

public sealed record PreparedTaskRecord
{
    public required string TaskId { get; init; }
    public required string Description { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required JsonObject Plan { get; init; }
}

/// <summary>
/// Per-server-session state: skills explicitly loaded by the client and prepared task plans.
/// Loaded skills are also persisted to the session state directory for traceability.
/// </summary>
public sealed class SessionState
{
    private readonly GlobalStorage _storage;
    private readonly HashSet<string> _loadedSkills = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PreparedTaskRecord> _tasks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public SessionState(GlobalStorage storage)
    {
        _storage = storage;
    }

    public IReadOnlyList<string> MarkSkillsLoaded(IEnumerable<string> skillIds)
    {
        lock (_gate)
        {
            foreach (var id in skillIds)
            {
                _loadedSkills.Add(id);
            }

            return _loadedSkills.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public bool UnloadSkill(string skillId)
    {
        lock (_gate)
        {
            return _loadedSkills.Remove(skillId);
        }
    }

    public void ClearLoadedSkills()
    {
        lock (_gate)
        {
            _loadedSkills.Clear();
        }
    }

    public IReadOnlyList<string> SnapshotLoadedSkills()
    {
        lock (_gate)
        {
            return _loadedSkills.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public void SaveTask(PreparedTaskRecord task)
    {
        lock (_gate)
        {
            _tasks[task.TaskId] = task;
        }

        try
        {
            var path = Path.Combine(_storage.TasksStatePath, task.TaskId + ".json");
            var json = new JsonObject
            {
                ["taskId"] = task.TaskId,
                ["description"] = task.Description,
                ["createdAt"] = task.CreatedAt.ToString("O"),
                ["loadedSkills"] = new JsonArray(SnapshotLoadedSkills().Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
                ["plan"] = task.Plan.DeepClone()
            };
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, json.ToJsonString(AioJson.IndentedOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // Task persistence is best-effort and must not fail task preparation.
        }
    }

    public bool TryGetTask(string taskId, out PreparedTaskRecord task)
    {
        lock (_gate)
        {
            return _tasks.TryGetValue(taskId, out task!);
        }
    }
}

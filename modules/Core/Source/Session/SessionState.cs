using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Sdk;

namespace AIO.Core.Session
{
    /// <summary>
    /// Represents a prepared task plan stored in a session, including its creation timestamp
    /// and the JSON plan produced during task preparation.
    /// </summary>
    /// <example>
    /// <code>
    /// if (session.TryGetTask("task-1", out var task))
    /// {
    ///     Console.WriteLine(task.Description);
    /// }
    /// </code>
    /// </example>
    public sealed record PreparedTaskRecord
    {
        /// <summary>
        /// Gets the unique identifier of the prepared task.
        /// </summary>
        /// <value>The task identifier used as the in-memory and on-disk key.</value>
        public required string TaskId { get; init; }

        /// <summary>
        /// Gets the human-readable description of the task.
        /// </summary>
        /// <value>The task description.</value>
        public required string Description { get; init; }

        /// <summary>
        /// Gets the timestamp when the task was prepared.
        /// </summary>
        /// <value>The task creation time.</value>
        public required DateTimeOffset CreatedAt { get; init; }

        /// <summary>
        /// Gets the JSON plan associated with the prepared task.
        /// </summary>
        /// <value>The plan object; it is cloned when persisted to disk.</value>
        public required JsonObject Plan { get; init; }
    }

    /// <summary>
    /// Per-server-session state: skills explicitly loaded by the client and prepared task plans.
    /// Loaded skills are also persisted to the session state directory for traceability.
    /// </summary>
    /// <example>
    /// <code>
    /// var session = new SessionState(storage);
    /// session.MarkSkillsLoaded(["skill.docs"]);
    /// session.SaveTask(taskRecord);
    /// </code>
    /// </example>
    public sealed class SessionState
    {
        /// <summary>
        /// Provides access to the global storage paths used when persisting task state.
        /// </summary>
        private readonly GlobalStorage _storage;

        /// <summary>
        /// Tracks the identifiers of skills currently loaded in this session using case-insensitive lookup.
        /// </summary>
        private readonly HashSet<string> _loadedSkills = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Maps prepared task identifiers to their records using case-insensitive lookup.
        /// </summary>
        private readonly Dictionary<string, PreparedTaskRecord> _tasks = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Synchronizes access to the loaded-skill set and task dictionary across concurrent callers.
        /// </summary>
        private readonly object _gate = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="SessionState"/> class.
        /// </summary>
        /// <param name="storage">The global storage providing the task state directory.</param>
        /// <example>
        /// <code>
        /// var session = new SessionState(storage);
        /// </code>
        /// </example>
        public SessionState(GlobalStorage storage)
        {
            _storage = storage;
        }

        /// <summary>
        /// Marks the supplied skills as loaded and returns the sorted snapshot of all loaded skills.
        /// </summary>
        /// <param name="skillIds">The skill identifiers to add to the loaded set.</param>
        /// <returns>All loaded skill identifiers ordered case-insensitively.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; loaded = session.MarkSkillsLoaded(["skill.docs"]);
        /// </code>
        /// </example>
        public IReadOnlyList<string> MarkSkillsLoaded(IEnumerable<string> skillIds)
        {
            lock (_gate)
            {
                foreach (var id in skillIds)
                {
                    // HashSet ignores duplicates, so repeated marks are idempotent.
                    _loadedSkills.Add(id);
                }

                // Return a sorted snapshot so callers can display a deterministic list.
                return _loadedSkills.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Removes a skill from the loaded set.
        /// </summary>
        /// <param name="skillId">The skill identifier to unload; comparison is case-insensitive.</param>
        /// <returns><see langword="true"/> when the skill was loaded and removed; otherwise <see langword="false"/>.</returns>
        /// <example>
        /// <code>
        /// bool removed = session.UnloadSkill("skill.docs");
        /// </code>
        /// </example>
        public bool UnloadSkill(string skillId)
        {
            lock (_gate)
            {
                return _loadedSkills.Remove(skillId);
            }
        }

        /// <summary>
        /// Removes all skills from the loaded set.
        /// </summary>
        /// <example>
        /// <code>
        /// session.ClearLoadedSkills();
        /// </code>
        /// </example>
        public void ClearLoadedSkills()
        {
            lock (_gate)
            {
                _loadedSkills.Clear();
            }
        }

        /// <summary>
        /// Returns a sorted snapshot of the skills currently loaded in this session.
        /// </summary>
        /// <returns>Loaded skill identifiers ordered case-insensitively.</returns>
        /// <example>
        /// <code>
        /// foreach (var skillId in session.SnapshotLoadedSkills())
        /// {
        ///     Console.WriteLine(skillId);
        /// }
        /// </code>
        /// </example>
        public IReadOnlyList<string> SnapshotLoadedSkills()
        {
            lock (_gate)
            {
                // Return a sorted copy rather than the mutable internal set.
                return _loadedSkills.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>
        /// Stores a prepared task in memory and writes a best-effort JSON copy to the session task state directory.
        /// </summary>
        /// <param name="task">The prepared task record to store and persist.</param>
        /// <example>
        /// <code>
        /// session.SaveTask(new PreparedTaskRecord
        /// {
        ///     TaskId = "task-1",
        ///     Description = "Summarize the repository",
        ///     CreatedAt = DateTimeOffset.UtcNow,
        ///     Plan = new JsonObject()
        /// });
        /// </code>
        /// </example>
        public void SaveTask(PreparedTaskRecord task)
        {
            lock (_gate)
            {
                // Update the in-memory map first so the task is available even if disk persistence fails.
                _tasks[task.TaskId] = task;
            }

            try
            {
                var path = Path.Combine(_storage.TasksStatePath, task.TaskId + ".json");
                var json = new JsonObject
                {
                    ["taskId"] = task.TaskId,
                    ["description"] = task.Description,
                    // Round-trip format preserves the full timestamp precision and offset.
                    ["createdAt"] = task.CreatedAt.ToString("O"),
                    // Snapshot loaded skills as a JSON array of values (nullable nodes required by JsonArray).
                    ["loadedSkills"] = new JsonArray(SnapshotLoadedSkills().Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
                    // Clone the plan so later mutations by the caller do not alter the persisted copy.
                    ["plan"] = task.Plan.DeepClone()
                };
                // Write to a unique temporary file first, then atomically replace the target to avoid partial writes.
                var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, json.ToJsonString(AioJson.IndentedOptions));
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                // Task persistence is best-effort and must not fail task preparation.
            }
        }

        /// <summary>
        /// Looks up a previously saved task by identifier.
        /// </summary>
        /// <param name="taskId">The task identifier to look up; comparison is case-insensitive.</param>
        /// <param name="task">When found, receives the stored task record; otherwise the default value.</param>
        /// <returns><see langword="true"/> when the task exists; otherwise <see langword="false"/>.</returns>
        /// <example>
        /// <code>
        /// if (session.TryGetTask("task-1", out var task))
        /// {
        ///     Console.WriteLine(task.Description);
        /// }
        /// </code>
        /// </example>
        public bool TryGetTask(string taskId, out PreparedTaskRecord task)
        {
            lock (_gate)
            {
                return _tasks.TryGetValue(taskId, out task!);
            }
        }
    }
}

using System.Text.Json.Nodes;
using AIO.Core.Mcp;
using AIO.Core.Registries;
using AIO.Core.Stages;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Skills;

namespace AIO.Core.Workflow
{
    /// <summary>
    /// Coordinates the mandatory AIO-MCP coding workflow: stage gates, technology-stack
    /// identification, skill discovery/loading evidence, check-ins and mutation authorization.
    /// </summary>
    /// <remarks>
    /// The coordinator is the source of truth for whether a coding task may advance stages or
    /// execute mutating CodeIntelligence capabilities. It is reset for each prepared task and
    /// records the evidence collected through MCP check-ins and capability/tool calls.
    /// </remarks>
    public sealed class WorkflowCoordinator
    {
        private static readonly string[] MutatingTags = ["code.edit", "file.write"];

        private readonly AioRuntime _runtime;
        private readonly object _gate = new();
        private readonly List<WorkflowCheckIn> _checkIns = [];
        private readonly List<string> _recommendedSkillIds = [];
        private readonly List<string> _requiredSkillPool = [];
        private readonly List<string> _toolShortlist = [];
        private readonly List<string> _taskTypes = [];
        private readonly HashSet<string> _executedCapabilities = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _shortlistAmendments = [];
        private readonly HashSet<string> _stackLanguageIds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _projectExtensions = new(StringComparer.OrdinalIgnoreCase);

        private bool _taskPrepared;
        private bool _projectContextInspected;
        private bool _stackIdentified;
        private bool _skillsDiscovered;
        private bool _checkInForCurrentStage;
        private bool _codingTask;
        private string? _taskId;
        private string? _taskDescription;
        private string? _goalSummary;
        private JsonObject? _technologyStack;

        internal WorkflowCoordinator(AioRuntime runtime)
        {
            _runtime = runtime;
        }

        /// <summary>Gets whether a task has been prepared in the current coding lifecycle.</summary>
        public bool TaskPrepared { get { lock (_gate) { return _taskPrepared; } } }

        /// <summary>Starts a fresh lifecycle for a prepared task.</summary>
        /// <param name="taskId">The prepared task identifier.</param>
        /// <param name="description">The user task description.</param>
        /// <param name="projectContext">The current project context snapshot.</param>
        /// <param name="explicitStack">Optional user-declared stack for new or empty projects.</param>
        /// <param name="recommendedSkillIds">Task-relevant skills ranked by prepare_task.</param>
        /// <param name="toolShortlist">Binding capability shortlist selected by the caller or auto-derived conservatively.</param>
        /// <param name="taskTypes">Inferred or requested task type identifiers for the task.</param>
        /// <param name="goalSummary">Short normalized goal summary for the prepared task.</param>
        public void BeginTask(
            string taskId,
            string description,
            JsonObject? projectContext,
            JsonObject? explicitStack,
            IReadOnlyList<string> recommendedSkillIds,
            IReadOnlyList<string>? toolShortlist = null,
            IReadOnlyList<string>? taskTypes = null,
            string? goalSummary = null)
        {
            lock (_gate)
            {
                _taskId = taskId;
                _taskDescription = description;
                _goalSummary = goalSummary;
                _checkIns.Clear();
                _recommendedSkillIds.Clear();
                _requiredSkillPool.Clear();
                _toolShortlist.Clear();
                _taskTypes.Clear();
                _executedCapabilities.Clear();
                _shortlistAmendments.Clear();
                _stackLanguageIds.Clear();
                _projectExtensions.Clear();
                _checkInForCurrentStage = false;
                _recommendedSkillIds.AddRange(recommendedSkillIds);
                if (toolShortlist is not null)
                {
                    foreach (var capabilityId in toolShortlist)
                    {
                        if (!string.IsNullOrWhiteSpace(capabilityId) &&
                            !_toolShortlist.Contains(capabilityId, StringComparer.OrdinalIgnoreCase))
                        {
                            _toolShortlist.Add(capabilityId.Trim());
                        }
                    }
                }

                if (taskTypes is not null)
                {
                    foreach (var taskType in taskTypes)
                    {
                        if (!string.IsNullOrWhiteSpace(taskType) &&
                            !_taskTypes.Contains(taskType, StringComparer.OrdinalIgnoreCase))
                        {
                            _taskTypes.Add(taskType.Trim());
                        }
                    }
                }

                _taskPrepared = true;
                _projectContextInspected = false;
                _stackIdentified = false;
                _skillsDiscovered = false; // Explicit search_skills discovery is mandatory during research.
                _codingTask = IsCodingTask(description, projectContext, explicitStack);
                _technologyStack = BuildTechnologyStack(projectContext, explicitStack);
                ApplyStackEvidenceLocked(_technologyStack);
                _projectContextInspected = projectContext is not null;
                LoadSkillRequirementsLocked();
            }
        }

        /// <summary>Marks project context as inspected and updates technology-stack evidence.</summary>
        /// <param name="context">The project context snapshot.</param>
        public void MarkProjectContextInspected(JsonObject? context)
        {
            lock (_gate)
            {
                _projectContextInspected = true;
                var explicitStack = _technologyStack?["explicitStack"] as JsonObject;
                _technologyStack = BuildTechnologyStack(context, explicitStack);
                ApplyStackEvidenceLocked(_technologyStack);
                LoadSkillRequirementsLocked();
            }
        }

        /// <summary>Records that skill discovery was performed through MCP.</summary>
        public void MarkSkillsDiscovered()
        {
            lock (_gate)
            {
                _skillsDiscovered = true;
                LoadSkillRequirementsLocked();
            }
        }

        /// <summary>Records a mandatory workflow check-in against the current stage.</summary>
        /// <param name="eventName">The event label, such as research, plan or verification.</param>
        /// <param name="summary">A non-empty summary of the check-in evidence.</param>
        /// <param name="details">Optional structured details.</param>
        /// <returns>A snapshot of the recorded check-in.</returns>
        public JsonObject RecordCheckIn(string eventName, string summary, JsonObject? details)
        {
            lock (_gate)
            {
                var stageName = _runtime.Stages.Current.StageName;
                var record = new WorkflowCheckIn(
                    eventName,
                    stageName,
                    _runtime.Stages.CurrentIndex,
                    summary,
                    DateTimeOffset.UtcNow,
                    details?.DeepClone());
                _checkIns.Add(record);
                _checkInForCurrentStage = true;
                var json = new JsonObject
                {
                    ["event"] = eventName,
                    ["stageName"] = stageName,
                    ["stageIndex"] = record.StageIndex,
                    ["summary"] = summary,
                    ["recordedAt"] = record.RecordedAt.ToString("O"),
                    ["details"] = details?.DeepClone()
                };
                return json;
            }
        }

        /// <summary>Clears current-stage check-in evidence after a stage transition.</summary>
        public void OnStageEntered()
        {
            lock (_gate)
            {
                _checkInForCurrentStage = false;
            }
        }

        /// <summary>Resets all task workflow evidence for a new lifecycle.</summary>
        public void Reset()
        {
            lock (_gate)
            {
                _taskPrepared = false;
                _projectContextInspected = false;
                _stackIdentified = false;
                _skillsDiscovered = false;
                _checkInForCurrentStage = false;
                _codingTask = false;
                _taskId = null;
                _taskDescription = null;
                _goalSummary = null;
                _technologyStack = null;
                _checkIns.Clear();
                _recommendedSkillIds.Clear();
                _requiredSkillPool.Clear();
                _toolShortlist.Clear();
                _taskTypes.Clear();
                _executedCapabilities.Clear();
                _shortlistAmendments.Clear();
                _stackLanguageIds.Clear();
                _projectExtensions.Clear();
            }
        }

        /// <summary>
        /// Validates a stage transition before it is applied by <see cref="StageManager"/>.
        /// </summary>
        /// <param name="targetIndex">The requested target stage index.</param>
        /// <param name="isReset">Whether the request is a reset to the beginning of the workflow.</param>
        /// <exception cref="AioToolException">Thrown when the transition skips a stage or lacks required evidence.</exception>
        public void ValidateStageTransition(int targetIndex, bool isReset)
        {
            if (isReset)
            {
                return;
            }

            var currentIndex = _runtime.Stages.CurrentIndex;
            var stageCount = _runtime.Stages.Count;
            if (targetIndex > currentIndex + 1)
            {
                var nextName = stageCount > currentIndex + 1
                    ? _runtime.Stages.Stages[currentIndex + 1].StageName
                    : "(none)";
                throw new AioToolException(
                    "stage_skip_blocked",
                    $"AIO-MCP blocks skipping workflow stages. Current stage is '{_runtime.Stages.Current.StageName}' (index {currentIndex}); advance to '{nextName}' first.");
            }

            if (targetIndex != currentIndex + 1)
            {
                return;
            }

            var missing = GetMissingRequirementsLocked();
            if (missing.Count > 0)
            {
                throw new AioToolException(
                    "stage_requirements_unmet",
                    $"AIO-MCP blocked advancing from '{_runtime.Stages.Current.StageName}' to '{_runtime.Stages.Stages[targetIndex].StageName}': {string.Join(" ", missing)}");
            }
        }

        /// <summary>
        /// Blocks mutating coding capabilities until the workflow has reached an implementation-capable stage.
        /// </summary>
        /// <param name="capability">The registered capability about to execute, when registered.</param>
        /// <param name="capabilityId">The requested capability identifier.</param>
        /// <exception cref="AioToolException">Thrown when code modification is attempted too early in the lifecycle.</exception>
        public void ValidateCapabilityExecution(RegisteredCapability? capability, string capabilityId)
        {
            var descriptor = capability?.Descriptor;
            var isMutating = descriptor is not null &&
                             descriptor.Tags.Any(tag => MutatingTags.Contains(tag, StringComparer.OrdinalIgnoreCase));
            if (!isMutating && capabilityId.Equals("codeintelligence.code.edit", StringComparison.OrdinalIgnoreCase))
            {
                isMutating = true;
            }

            if (!isMutating)
            {
                return;
            }

            var current = _runtime.Stages.Current;
            var index = _runtime.Stages.CurrentIndex;
            var stageAllowsMutation = index >= 2 ||
                                      current.StageName is "implement" or "implementation" or "development" or "develop" or
                                          "validate" or "validation" or "verification" or "deliver" or "delivery" or "completion";
            if (!stageAllowsMutation)
            {
                throw new AioToolException(
                    "workflow_stage_blocked",
                    $"AIO-MCP blocks code modifications during stage '{current.StageName}'. Complete research/planning requirements, record check_in evidence and advance to implementation before executing '{capabilityId}'.");
            }

            if (!TaskPrepared)
            {
                throw new AioToolException(
                    "workflow_task_required",
                    $"AIO-MCP requires prepare_task and a completed research/planning lifecycle before executing '{capabilityId}'.");
            }
        }

        /// <summary>
        /// Enforces the binding tool shortlist produced or amended for the prepared task.
        /// Executing a capability outside the shortlist requires an explicit check_in amendment first.
        /// The knowledge-first <c>aio.guide.explain</c> capability is always allowed.
        /// </summary>
        /// <param name="capability">The registered capability being executed, when found.</param>
        /// <param name="capabilityId">The requested capability identifier.</param>
        /// <exception cref="AioToolException">
        /// Thrown with <c>tool_shortlist_deviation</c> when the capability is not in the binding shortlist.
        /// </exception>
        public void ValidateToolShortlist(RegisteredCapability? capability, string capabilityId)
        {
            if (capability is null)
            {
                return;
            }

            if (string.Equals(capabilityId, "aio.guide.explain", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            lock (_gate)
            {
                if (!_taskPrepared || _toolShortlist.Count == 0)
                {
                    return;
                }

                if (_toolShortlist.Contains(capabilityId, StringComparer.OrdinalIgnoreCase) ||
                    IsRequiredDependencyOfShortlistLocked(capabilityId))
                {
                    return;
                }

                var current = string.Join(", ", _toolShortlist);
                throw new AioToolException(
                    "tool_shortlist_deviation",
                    $"Capability '{capabilityId}' is outside the binding tool shortlist [{current}]. " +
                    $"Use the shortlisted capabilities in hotPath order, or amend the shortlist first with " +
                    $"check_in event=\"tool_shortlist_amendment\" details={{\"toolShortlistAdd\":[\"{capabilityId}\"],\"reason\":\"...\"}}.");
            }
        }

        /// <summary>
        /// Records that a capability was attempted so shortlist adherence and hot-path progress are visible.
        /// </summary>
        /// <param name="capabilityId">The capability identifier about to be executed.</param>
        public void RecordCapabilityExecution(string capabilityId)
        {
            lock (_gate)
            {
                if (_taskPrepared && !string.IsNullOrWhiteSpace(capabilityId))
                {
                    _executedCapabilities.Add(capabilityId);
                }
            }
        }

        /// <summary>
        /// Adds, removes or replaces capabilities in the binding tool shortlist. Adds automatically include
        /// required capability dependencies so amended work can execute safely.
        /// </summary>
        /// <param name="add">Capability ids to add.</param>
        /// <param name="remove">Capability ids to remove.</param>
        /// <param name="set">Optional replacement tool shortlist.</param>
        /// <param name="reason">Why the shortlist changed.</param>
        /// <returns>A JSON summary of the shortlist amendment.</returns>
        public JsonObject AmendToolShortlist(
            IReadOnlyList<string>? add,
            IReadOnlyList<string>? remove,
            IReadOnlyList<string>? set,
            string? reason)
        {
            lock (_gate)
            {
                if (!_taskPrepared)
                {
                    throw new AioToolException(
                        "workflow_task_required",
                        "Call prepare_task before amending the tool shortlist.");
                }

                var added = new List<string>();
                var addedDependencies = new List<string>();
                var removed = new List<string>();

                if (set is not null)
                {
                    if (set.Count == 0)
                    {
                        throw new AioToolException(
                            "invalid_arguments",
                            "toolShortlistSet must contain at least one capability id; omit it to add or remove selectively.");
                    }

                    _toolShortlist.Clear();
                    foreach (var raw in set)
                    {
                        AddToShortlistLocked(raw, added, addedDependencies);
                    }
                }

                if (remove is not null)
                {
                    foreach (var raw in remove)
                    {
                        if (string.IsNullOrWhiteSpace(raw))
                        {
                            continue;
                        }

                        var id = raw.Trim();
                        if (_toolShortlist.RemoveAll(existing => string.Equals(existing, id, StringComparison.OrdinalIgnoreCase)) > 0)
                        {
                            removed.Add(id);
                        }
                    }
                }

                if (add is not null)
                {
                    foreach (var raw in add)
                    {
                        AddToShortlistLocked(raw, added, addedDependencies);
                    }
                }

                var note = string.IsNullOrWhiteSpace(reason) ? "no reason supplied" : reason.Trim();
                if (added.Count > 0 || removed.Count > 0 || set is not null)
                {
                    _shortlistAmendments.Add(
                        $"added=[{string.Join(", ", added)}], removed=[{string.Join(", ", removed)}], reason={note}");
                    if (_shortlistAmendments.Count > 20)
                    {
                        _shortlistAmendments.RemoveRange(0, _shortlistAmendments.Count - 20);
                    }
                }

                return new JsonObject
                {
                    ["changed"] = added.Count > 0 || removed.Count > 0 || set is not null,
                    ["added"] = ToJsonArray(added),
                    ["addedDependencies"] = ToJsonArray(addedDependencies),
                    ["removed"] = ToJsonArray(removed),
                    ["toolShortlist"] = ToJsonArray(_toolShortlist),
                    ["reason"] = note
                };
            }
        }

        private void AddToShortlistLocked(string? raw, List<string> added, List<string> addedDependencies)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var id = raw.Trim();
            var capability = _runtime.Registries.Capabilities.Get(id);
            if (capability is null)
            {
                var suggestions = TextSearch.Suggest(
                    id,
                    _runtime.Registries.Capabilities.All()
                        .Select(candidate => (candidate.Descriptor.Id, (string?)candidate.Descriptor.Name)),
                    3);
                var message = $"Capability '{id}' in the tool shortlist amendment is not registered. " +
                              "Use search_capabilities to discover valid capability ids.";
                if (suggestions.Count > 0)
                {
                    message += $" Did you mean {string.Join(", ", suggestions.Select(s => $"'{s}'"))}?";
                }

                throw new AioToolException("capability_not_found", message, suggestions);
            }

            if (!_toolShortlist.Contains(capability.Descriptor.Id, StringComparer.OrdinalIgnoreCase))
            {
                _toolShortlist.Add(capability.Descriptor.Id);
                added.Add(capability.Descriptor.Id);
            }

            AddRequiredDependenciesLocked(capability, addedDependencies, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }

        private void AddRequiredDependenciesLocked(
            RegisteredCapability capability,
            List<string> addedDependencies,
            HashSet<string> visited)
        {
            foreach (var dependencyId in capability.Descriptor.Requires)
            {
                if (!visited.Add(dependencyId))
                {
                    continue;
                }

                var dependency = _runtime.Registries.Capabilities.Get(dependencyId);
                if (dependency is null)
                {
                    continue;
                }

                if (!_toolShortlist.Contains(dependency.Descriptor.Id, StringComparer.OrdinalIgnoreCase))
                {
                    _toolShortlist.Add(dependency.Descriptor.Id);
                    addedDependencies.Add(dependency.Descriptor.Id);
                }

                AddRequiredDependenciesLocked(dependency, addedDependencies, visited);
            }
        }

        private bool IsRequiredDependencyOfShortlistLocked(string capabilityId)
        {
            foreach (var shortlistedId in _toolShortlist)
            {
                if (DependsOnLocked(shortlistedId, capabilityId, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            return false;
        }

        private bool DependsOnLocked(string ancestorId, string targetId, HashSet<string> visited)
        {
            if (!visited.Add(ancestorId))
            {
                return false;
            }

            var capability = _runtime.Registries.Capabilities.Get(ancestorId);
            if (capability is null)
            {
                return false;
            }

            foreach (var dependency in capability.Descriptor.Requires)
            {
                if (string.Equals(dependency, targetId, StringComparison.OrdinalIgnoreCase) ||
                    DependsOnLocked(dependency, targetId, visited))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Returns the current mandatory workflow state and gate requirements as JSON.</summary>
        /// <returns>A detailed workflow status object for instructions, tools and resources.</returns>
        public JsonObject ToJson()
        {
            lock (_gate)
            {
                LoadSkillRequirementsLocked();
                var loadedSkills = _runtime.Session.SnapshotLoadedSkills();
                var loadedPool = _requiredSkillPool.Count(id =>
                    loadedSkills.Contains(id, StringComparer.OrdinalIgnoreCase));
                var minimum = Math.Min(2, _requiredSkillPool.Count);
                var languageCoverage = BuildLanguageCoverageLocked(loadedSkills);
                var current = _runtime.Stages.Current;
                var missing = GetMissingRequirementsLocked();
                var checkIns = new JsonArray();
                foreach (var checkIn in _checkIns.TakeLast(20))
                {
                    checkIns.Add(new JsonObject
                    {
                        ["event"] = checkIn.Event,
                        ["stageName"] = checkIn.StageName,
                        ["stageIndex"] = checkIn.StageIndex,
                        ["summary"] = checkIn.Summary,
                        ["recordedAt"] = checkIn.RecordedAt.ToString("O")
                    });
                }

                var executedShortlisted = _toolShortlist.Count(id =>
                    _executedCapabilities.Contains(id));
                var unexecutedShortlist = _toolShortlist
                    .Where(id => !_executedCapabilities.Contains(id))
                    .ToList();
                return new JsonObject
                {
                    ["authority"] = "AIO-MCP coordinates the software development lifecycle; CodeIntelligence owns coding-project analysis and code changes; skills supply specialist guidance; the LLM reasons and executes within this workflow.",
                    ["taskId"] = _taskId,
                    ["taskDescription"] = _taskDescription,
                    ["goalSummary"] = _goalSummary,
                    ["taskTypes"] = ToJsonArray(_taskTypes),
                    ["toolShortlist"] = ToJsonArray(_toolShortlist),
                    ["shortlistBinding"] = _toolShortlist.Count > 0,
                    ["executedCapabilities"] = ToJsonArray(_executedCapabilities),
                    ["unexecutedShortlist"] = ToJsonArray(unexecutedShortlist),
                    ["shortlistAmendments"] = ToJsonArray(_shortlistAmendments),
                    ["shortlistAdherence"] = new JsonObject
                    {
                        ["shortlisted"] = _toolShortlist.Count,
                        ["executed"] = executedShortlisted,
                        ["totalExecuted"] = _executedCapabilities.Count
                    },
                    ["codingTask"] = _codingTask,
                    ["taskPrepared"] = _taskPrepared,
                    ["projectContextInspected"] = _projectContextInspected,
                    ["stackIdentified"] = _stackIdentified,
                    ["skillsDiscovered"] = _skillsDiscovered,
                    ["skillsRequiredToLoad"] = minimum,
                    ["requiredSkillPool"] = ToJsonArray(_requiredSkillPool.Take(30)),
                    ["loadedSkills"] = ToJsonArray(loadedSkills),
                    ["loadedRequiredSkillCount"] = loadedPool,
                    ["languageSkillCoverage"] = languageCoverage,
                    ["technologyStack"] = _technologyStack?.DeepClone(),
                    ["stage"] = new JsonObject
                    {
                        ["name"] = current.StageName,
                        ["index"] = _runtime.Stages.CurrentIndex,
                        ["total"] = _runtime.Stages.Count,
                        ["instruction"] = current.Instruction,
                        ["considerations"] = ToJsonArray(current.Considerations)
                    },
                    ["checkInRecordedForCurrentStage"] = _checkInForCurrentStage,
                    ["checkIns"] = checkIns,
                    ["missingRequirements"] = ToJsonArray(missing),
                    ["canAdvance"] = missing.Count == 0,
                    ["knowledgeGuidance"] = BuildKnowledgeGuidance()
                };
            }
        }

        /// <summary>Builds a compact workflow summary for status/operation responses.</summary>
        public JsonObject ToSummaryJson()
        {
            lock (_gate)
            {
                LoadSkillRequirementsLocked();
                var missing = GetMissingRequirementsLocked();
                return new JsonObject
                {
                    ["stage"] = _runtime.Stages.Current.StageName,
                    ["stageIndex"] = _runtime.Stages.CurrentIndex,
                    ["taskId"] = _taskId,
                    ["goalSummary"] = _goalSummary,
                    ["taskTypes"] = ToJsonArray(_taskTypes),
                    ["toolShortlist"] = ToJsonArray(_toolShortlist),
                    ["executedCapabilities"] = ToJsonArray(_executedCapabilities),
                    ["taskPrepared"] = _taskPrepared,
                    ["codingTask"] = _codingTask,
                    ["stackIdentified"] = _stackIdentified,
                    ["skillsDiscovered"] = _skillsDiscovered,
                    ["checkInRecordedForCurrentStage"] = _checkInForCurrentStage,
                    ["canAdvance"] = missing.Count == 0,
                    ["missingRequirements"] = ToJsonArray(missing),
                    ["knowledgeReminder"] =
                        "After this stage, check related skills and guides (aio.guide.explain, search_skills/load_skill) " +
                        "that could help the next stage before asking the user; when asking, present concrete options."
                };
            }
        }

        private static JsonObject BuildKnowledgeGuidance() => new()
        {
            ["plentyOfKnowledge"] =
                "AIO MCP ships extensive built-in knowledge via the aio.core plugin. Pull from it before asking the user.",
            ["beforeAskingUser"] =
                "Call aio.guide.explain for any AIO MCP how-to, use search_skills/load_skill for related specialist " +
                "skills (check by category, capability, file_type or query), and inspect get_project_context.",
            ["afterEachStage"] =
                "After each stage (research, plan, implement, validate, deliver), reassess which related skills and " +
                "guide topics could help the next stage; load more when requirements emerge.",
            ["whenAskingUser"] =
                "Only ask the user when knowledge, skills and project context cannot resolve the point; when you ask, " +
                "present concrete options with trade-offs and a recommended default."
        };

        private void ApplyStackEvidenceLocked(JsonObject? stack)
        {
            _stackLanguageIds.Clear();
            _projectExtensions.Clear();
            if (stack is null)
            {
                return;
            }

            if (stack["languages"] is JsonArray languages)
            {
                foreach (var item in languages.OfType<JsonObject>())
                {
                    if (item["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var id) && !string.IsNullOrWhiteSpace(id))
                    {
                        _stackLanguageIds.Add(id);
                    }

                    if (item["extensions"] is JsonArray extensions)
                    {
                        foreach (var extension in extensions)
                        {
                            if (extension is JsonValue extValue && extValue.TryGetValue<string>(out var ext) && !string.IsNullOrWhiteSpace(ext))
                            {
                                _projectExtensions.Add(ext.StartsWith('.') ? ext : "." + ext);
                            }
                        }
                    }
                }
            }

            _stackIdentified = _stackLanguageIds.Count > 0;
        }

        private void LoadSkillRequirementsLocked()
        {
            _requiredSkillPool.Clear();
            var allSkills = _runtime.Registries.Skills.All();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var recommended in _recommendedSkillIds)
            {
                if (allSkills.Any(skill => skill.Descriptor.Id.Equals(recommended, StringComparison.OrdinalIgnoreCase)))
                {
                    if (ids.Add(recommended))
                    {
                        _requiredSkillPool.Add(recommended);
                    }
                }
            }

            foreach (var skill in allSkills)
            {
                if (SkillMatchesStack(skill.Descriptor) && ids.Add(skill.Descriptor.Id))
                {
                    _requiredSkillPool.Add(skill.Descriptor.Id);
                }
            }
        }

        private bool SkillMatchesStack(SkillDescriptor descriptor)
        {
            foreach (var category in descriptor.Categories)
            {
                if (_stackLanguageIds.Contains(category))
                {
                    return true;
                }
            }

            foreach (var fileType in descriptor.FileTypes)
            {
                var normalized = fileType.StartsWith('.') ? fileType : "." + fileType;
                if (_projectExtensions.Contains(normalized))
                {
                    return true;
                }

                var extensionLanguage = LanguageIdForExtension(normalized);
                if (extensionLanguage is not null && _stackLanguageIds.Contains(extensionLanguage))
                {
                    return true;
                }
            }

            return false;
        }

        private JsonObject BuildLanguageCoverageLocked(IReadOnlyList<string> loadedSkills)
        {
            var allSkills = _runtime.Registries.Skills.All();
            var coverage = new JsonObject();
            foreach (var languageId in _stackLanguageIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
            {
                var matching = allSkills
                    .Where(skill => SkillMatchesLanguage(skill.Descriptor, languageId))
                    .Select(skill => skill.Descriptor.Id)
                    .ToList();
                if (matching.Count == 0)
                {
                    continue;
                }

                var loadedCount = matching.Count(id => loadedSkills.Contains(id, StringComparer.OrdinalIgnoreCase));
                coverage[languageId] = new JsonObject
                {
                    ["availableSkillCount"] = matching.Count,
                    ["loadedSkillCount"] = loadedCount,
                    ["satisfied"] = loadedCount > 0
                };
            }

            return coverage;
        }

        private List<string> GetMissingRequirementsLocked()
        {
            var missing = new List<string>();
            var currentStageIndex = _runtime.Stages.CurrentIndex;
            var currentStageName = _runtime.Stages.Current.StageName;
            var isResearchStage = currentStageIndex == 0;
            var loadedSkills = _runtime.Session.SnapshotLoadedSkills();

            if (isResearchStage || currentStageIndex == 1)
            {
                if (!_taskPrepared)
                {
                    missing.Add("Call prepare_task to begin the task, identify the technology stack and rank skills.");
                }

                if (!_projectContextInspected)
                {
                    missing.Add("Call get_project_context to establish the project languages, frameworks, runtimes/SDKs, build systems and conventions.");
                }

                if (!_stackIdentified)
                {
                    missing.Add("Establish the technology stack using get_project_context; for a new/empty project provide the explicit stack to prepare_task.");
                }

                if (!_skillsDiscovered)
                {
                    missing.Add("Discover relevant skills with search_skills.");
                }

                if (_requiredSkillPool.Count > 0)
                {
                    LoadSkillRequirementsLocked();
                    var minimum = Math.Min(2, _requiredSkillPool.Count);
                    var loadedRelevant = _requiredSkillPool.Count(id =>
                        loadedSkills.Contains(id, StringComparer.OrdinalIgnoreCase));
                    if (loadedRelevant < minimum)
                    {
                        missing.Add($"Load at least {minimum} relevant skills with load_skill (loaded {loadedRelevant}); suggested skills: {string.Join(", ", _requiredSkillPool.Take(8))}.");
                    }

                    foreach (var (languageId, coverageNode) in BuildLanguageCoverageLocked(loadedSkills))
                    {
                        if (coverageNode is JsonObject coverage &&
                            coverage["satisfied"] is JsonValue satisfiedValue &&
                            satisfiedValue.TryGetValue<bool>(out var satisfied) && !satisfied)
                        {
                            missing.Add($"Load at least one skill covering detected language '{languageId}'.");
                        }
                    }
                }

                if (!_checkInForCurrentStage)
                {
                    missing.Add($"Call check_in with a non-empty summary for the current stage '{currentStageName}'.");
                }
            }
            else if (!_checkInForCurrentStage)
            {
                missing.Add($"Call check_in with a non-empty summary for the current stage '{currentStageName}' before advancing.");
            }

            return missing;
        }

        private JsonObject BuildTechnologyStack(JsonObject? context, JsonObject? explicitStack)
        {
            var sourceFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var languages = new List<JsonObject>();
            var frameworks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var buildSystems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var runtimeAndSdk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var projectFiles = new List<string>();
            var conventions = new JsonObject();

            if (context is not null)
            {
                sourceFlags.Add("project-context");
                if (context["languages"] is JsonArray contextLanguages)
                {
                    foreach (var item in contextLanguages.OfType<JsonObject>())
                    {
                        var name = item["name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var n) ? n : "";
                        if (string.IsNullOrWhiteSpace(name))
                        {
                            continue;
                        }

                        var id = ToLanguageId(name);
                        var extensions = new List<string>();
                        if (item["extensions"] is JsonArray extArray)
                        {
                            foreach (var ext in extArray)
                            {
                                if (ext is JsonValue ev && ev.TryGetValue<string>(out var e))
                                {
                                    extensions.Add(e);
                                }
                            }
                        }

                        var language = new JsonObject
                        {
                            ["id"] = id,
                            ["name"] = name,
                            ["fileCount"] = item["fileCount"]?.DeepClone() ?? 0,
                            ["extensions"] = ToJsonArray(extensions)
                        };
                        languages.Add(language);
                    }
                }

                foreach (var field in new[] { "frameworks", "buildSystems", "projects", "testProjects" })
                {
                    if (context[field] is JsonArray array)
                    {
                        foreach (var value in array)
                        {
                            if (value is JsonValue v && v.TryGetValue<string>(out var text))
                            {
                                if (field == "frameworks") frameworks.Add(text);
                                else if (field == "buildSystems") buildSystems.Add(text);
                                else projectFiles.Add(text);
                            }
                        }
                    }
                }

                if (context["summary"] is JsonObject summary)
                {
                    conventions["sourceFileCount"] = summary["sourceFileCount"]?.DeepClone() ?? 0;
                    conventions["testFileCount"] = summary["testFileCount"]?.DeepClone() ?? 0;
                    conventions["languageCount"] = summary["languageCount"]?.DeepClone() ?? 0;
                    conventions["frameworkCount"] = summary["frameworkCount"]?.DeepClone() ?? 0;
                }

                if (context["configFiles"] is JsonArray configFiles)
                {
                    conventions["configFiles"] = configFiles.DeepClone();
                }

                if (context["vcs"] is JsonObject vcs)
                {
                    conventions["vcs"] = vcs.DeepClone();
                }

                // Merge CodeIntelligence's authoritative project profile contribution when present.
                if (context["contextProviders"] is JsonObject providers &&
                    providers["codeintelligence.project.profile"] is JsonObject profile &&
                    profile["languageStack"] is JsonObject codeStack)
                {
                    sourceFlags.Add("codeintelligence.project.profile");
                    MergeStackField(codeStack, "frameworks", frameworks);
                    MergeStackField(codeStack, "buildSystems", buildSystems);
                    MergeStackField(codeStack, "runtimeAndSdk", runtimeAndSdk);
                    MergeStackArray(codeStack, "projectFiles", projectFiles);
                    if (codeStack["conventions"] is JsonObject codeConventions)
                    {
                        conventions["codeIntelligence"] = codeConventions.DeepClone();
                    }

                    if (codeStack["languages"] is JsonArray codeLanguages)
                    {
                        foreach (var item in codeLanguages.OfType<JsonObject>())
                        {
                            var id = item["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var langId) ? langId : null;
                            if (string.IsNullOrWhiteSpace(id) ||
                                languages.Any(existing => string.Equals((string?)existing["id"], id, StringComparison.OrdinalIgnoreCase)))
                            {
                                continue;
                            }

                            languages.Add((JsonObject)item.DeepClone());
                        }
                    }
                }
            }

            if (explicitStack is not null)
            {
                sourceFlags.Add("explicit-stack");
                if (languages.Count == 0 && explicitStack["languages"] is JsonArray stackLanguages)
                {
                    foreach (var item in stackLanguages)
                    {
                        var raw = item is JsonValue value && value.TryGetValue<string>(out var text)
                            ? text
                            : item is JsonObject obj && obj["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var objectId)
                                ? objectId
                                : null;
                        if (string.IsNullOrWhiteSpace(raw))
                        {
                            continue;
                        }

                        var id = ToLanguageId(raw);
                        if (!languages.Any(existing => string.Equals((string?)existing["id"], id, StringComparison.OrdinalIgnoreCase)))
                        {
                            languages.Add(new JsonObject
                            {
                                ["id"] = id,
                                ["name"] = raw,
                                ["fileCount"] = 0,
                                ["extensions"] = new JsonArray(),
                                ["declared"] = true
                            });
                        }
                    }
                }

                MergeStackField(explicitStack, "frameworks", frameworks);
                MergeStackField(explicitStack, "buildSystems", buildSystems);
                MergeStackField(explicitStack, "runtimeAndSdk", runtimeAndSdk);
            }

            languages.Sort((left, right) =>
            {
                var leftCount = left["fileCount"] is JsonValue lv && lv.TryGetValue<int>(out var lc) ? lc : 0;
                var rightCount = right["fileCount"] is JsonValue rv && rv.TryGetValue<int>(out var rc) ? rc : 0;
                var countCompare = rightCount.CompareTo(leftCount);
                return countCompare != 0
                    ? countCompare
                    : string.CompareOrdinal((string?)left["id"], (string?)right["id"]);
            });

            var primary = languages.FirstOrDefault()?["id"]?.GetValue<string>();
            var secondary = languages.Skip(1)
                .Select(language => language["id"]?.GetValue<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Cast<string>()
                .ToList();
            for (var i = 0; i < languages.Count; i++)
            {
                languages[i]["role"] = i == 0 ? "primary" : "secondary";
            }

            return new JsonObject
            {
                ["primaryLanguage"] = primary,
                ["secondaryLanguages"] = ToJsonArray(secondary),
                ["languages"] = new JsonArray(languages.Select(language => (JsonNode?)language).ToArray()),
                ["frameworks"] = ToJsonArray(frameworks),
                ["buildSystems"] = ToJsonArray(buildSystems),
                ["runtimeAndSdk"] = ToJsonArray(runtimeAndSdk),
                ["projectFiles"] = ToJsonArray(projectFiles),
                ["conventions"] = conventions,
                ["sources"] = ToJsonArray(sourceFlags),
                ["explicitStack"] = explicitStack?.DeepClone()
            };
        }

        private static bool IsCodingTask(string description, JsonObject? context, JsonObject? explicitStack)
        {
            if (explicitStack is not null || context is not null && context["languages"] is JsonArray languages && languages.Count > 0)
            {
                return true;
            }

            var lowered = description.ToLowerInvariant();
            string[] terms =
            [
                "code", "implement", "fix", "bug", "refactor", "feature", "function", "method", "class",
                "project", "build", "test", "script", "compile", "diagnostic", "error", "api", "module",
                "package", "library", "python", "c#", "typescript", "javascript", ".net", "dotnet"
            ];
            return terms.Any(term => lowered.Contains(term, StringComparison.Ordinal));
        }

        private static void MergeStackField(JsonObject source, string property, HashSet<string> target)
        {
            if (source[property] is JsonArray array)
            {
                foreach (var item in array)
                {
                    if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                    {
                        target.Add(text);
                    }
                }
            }
        }

        private static void MergeStackArray(JsonObject source, string property, List<string> target)
        {
            if (source[property] is JsonArray array)
            {
                foreach (var item in array)
                {
                    if (item is JsonValue value && value.TryGetValue<string>(out var text) &&
                        !string.IsNullOrWhiteSpace(text) &&
                        !target.Contains(text, StringComparer.OrdinalIgnoreCase))
                    {
                        target.Add(text);
                    }
                }
            }
        }

        private static bool SkillMatchesLanguage(SkillDescriptor descriptor, string languageId)
        {
            if (descriptor.Categories.Any(category => string.Equals(category, languageId, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            foreach (var fileType in descriptor.FileTypes)
            {
                var ext = fileType.StartsWith('.') ? fileType : "." + fileType;
                if (string.Equals(LanguageIdForExtension(ext), languageId, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static string? LanguageIdForExtension(string extension)
        {
            return extension.ToLowerInvariant() switch
            {
                ".cs" or ".csx" => "csharp",
                ".fs" or ".fsx" => "fsharp",
                ".vb" => "vb",
                ".ts" or ".tsx" or ".mts" or ".cts" => "typescript",
                ".js" or ".jsx" or ".mjs" or ".cjs" => "javascript",
                ".py" or ".pyi" or ".pyw" => "python",
                ".java" => "java",
                ".kt" or ".kts" => "kotlin",
                ".go" => "go",
                ".rs" => "rust",
                ".rb" => "ruby",
                ".php" => "php",
                ".c" or ".h" => "c",
                ".cc" or ".cpp" or ".cxx" or ".hpp" or ".hh" => "cpp",
                ".swift" => "swift",
                ".scala" => "scala",
                _ => null
            };
        }

        private static string ToLanguageId(string value)
        {
            var normalized = new string(value.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            return normalized switch
            {
                "csharp" or "c" => value.Trim().Equals("C", StringComparison.OrdinalIgnoreCase) ? "c" : "csharp",
                "cpp" or "cplusplus" => "cpp",
                "fsharp" => "fsharp",
                "typescript" or "ts" => "typescript",
                "javascript" or "js" => "javascript",
                "python" or "py" => "python",
                "dotnet" => "csharp",
                _ => normalized.Length == 0 ? "unknown" : normalized
            };
        }

        private static JsonArray ToJsonArray(IEnumerable<string> values) =>
            new(values.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.OrdinalIgnoreCase).Select(v => (JsonNode?)v).ToArray());

        private sealed record WorkflowCheckIn(
            string Event,
            string StageName,
            int StageIndex,
            string Summary,
            DateTimeOffset RecordedAt,
            JsonNode? Details);
    }
}

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Core.Logging;
using AIO.Sdk;

namespace AIO.Core.Stages
{
    /// <summary>
    /// One ordered workflow stage loaded from stage configuration. A stage tells the model what to do
    /// in the current phase and which considerations it must address before advancing.
    /// </summary>
    /// <param name="StageName">The stable, human-readable stage name used to select the stage.</param>
    /// <param name="Instruction">The primary instruction the model must follow during this stage.</param>
    /// <param name="Considerations">Ordered checks and prompts the model should consider in this stage.</param>
    /// <example>
    /// <code>
    /// var stage = new StageDefinition("research", "Gather facts first.", ["Inspect project context"]);
    /// </code>
    /// </example>
    public sealed record StageDefinition(
        string StageName,
        string Instruction,
        IReadOnlyList<string> Considerations);

    /// <summary>
    /// Outcome of selecting or moving to a stage.
    /// </summary>
    /// <param name="Stage">The active stage after the operation.</param>
    /// <param name="PreviousStageName">The stage name that was active before the operation.</param>
    /// <param name="Changed">Whether the active stage changed.</param>
    /// <param name="Index">Zero-based index of the active stage.</param>
    /// <param name="TotalStages">Total number of configured stages.</param>
    public sealed record StageSelection(
        StageDefinition Stage,
        string PreviousStageName,
        bool Changed,
        int Index,
        int TotalStages);

    /// <summary>
    /// Loads and manages user-defined workflow stages for the runtime. Global stage configuration
    /// lives in <c>~/.aio-mcp/stages.json</c> (or <c>AIO_MCP_STAGE_HOME/stages.json</c>) and project
    /// overrides live in <c>.aio-mcp.json</c> at the project root.
    /// </summary>
    /// <remarks>
    /// A stage file may contain a single stage object, an array of stage objects, or an object with a
    /// <c>stages</c> array. Each stage uses the shape
    /// <c>{ "stageName": "...", "instruction": "...", "considerations": [ ... ] }</c>.
    /// Project entries merge by <c>stageName</c>: matching stages replace the fields they provide and
    /// new stage names are appended. When no global file exists, the elite-tier engineering defaults
    /// (research, plan, implement, validate, deliver) are used and materialized so the user can edit
    /// them. Comments and trailing commas are accepted in either file.
    /// </remarks>
    /// <example>
    /// <code>
    /// var stages = StageManager.Load(storage, logger, projectRoot);
    /// var current = stages.Current;
    /// var next = stages.MoveNext();
    /// </code>
    /// </example>
    public sealed class StageManager
    {
        /// <summary>The directory name used under the user's home directory for global stage config.</summary>
        public const string GlobalDirectoryName = ".aio-mcp";

        /// <summary>The file name holding global stage configuration.</summary>
        public const string GlobalStagesFileName = "stages.json";

        /// <summary>The file name holding project-specific stage overrides.</summary>
        public const string ProjectOverrideFileName = ".aio-mcp.json";

        /// <summary>Optional environment override for the global stage configuration directory.</summary>
        public const string StageHomeEnvironmentVariable = "AIO_MCP_STAGE_HOME";

        private readonly object _gate = new();
        private readonly List<StageDefinition> _stages;
        private readonly List<string> _warnings;
        private int _currentIndex;

        private StageManager(
            List<StageDefinition> stages,
            List<string> warnings,
            string globalConfigPath,
            string projectOverridePath,
            bool globalConfigLoaded,
            bool projectOverrideLoaded,
            bool usingBuiltInDefaults)
        {
            _stages = stages;
            _warnings = warnings;
            GlobalConfigPath = globalConfigPath;
            ProjectOverridePath = projectOverridePath;
            GlobalConfigLoaded = globalConfigLoaded;
            ProjectOverrideLoaded = projectOverrideLoaded;
            UsingBuiltInDefaults = usingBuiltInDefaults;
        }

        /// <summary>Gets the path of the global stage configuration file in use or expected.</summary>
        public string GlobalConfigPath { get; }

        /// <summary>Gets the path of the project-specific override file.</summary>
        public string ProjectOverridePath { get; }

        /// <summary>Gets whether the global stage file was successfully loaded.</summary>
        public bool GlobalConfigLoaded { get; }

        /// <summary>Gets whether project-specific overrides were loaded.</summary>
        public bool ProjectOverrideLoaded { get; }

        /// <summary>Gets whether the built-in default stages were used because no valid global file existed.</summary>
        public bool UsingBuiltInDefaults { get; }

        /// <summary>Gets non-fatal warnings encountered while loading stage configuration.</summary>
        public IReadOnlyList<string> Warnings
        {
            get
            {
                lock (_gate)
                {
                    return _warnings.ToList();
                }
            }
        }

        /// <summary>Gets a snapshot of all configured stages in order.</summary>
        public IReadOnlyList<StageDefinition> Stages
        {
            get
            {
                lock (_gate)
                {
                    return _stages.ToList();
                }
            }
        }

        /// <summary>Gets the zero-based index of the active stage.</summary>
        public int CurrentIndex
        {
            get
            {
                lock (_gate)
                {
                    return _currentIndex;
                }
            }
        }

        /// <summary>Gets the number of configured stages.</summary>
        public int Count => _stages.Count;

        /// <summary>Attempts to resolve a stage name to its zero-based index.</summary>
        /// <param name="stageName">The stage name to look up case-insensitively.</param>
        /// <param name="index">Receives the stage index when found; otherwise -1.</param>
        /// <returns><see langword="true"/> when the stage exists; otherwise <see langword="false"/>.</returns>
        public bool TryGetStageIndex(string stageName, out int index)
        {
            if (string.IsNullOrWhiteSpace(stageName))
            {
                index = -1;
                return false;
            }

            lock (_gate)
            {
                index = _stages.FindIndex(stage =>
                    string.Equals(stage.StageName, stageName.Trim(), StringComparison.OrdinalIgnoreCase));
                return index >= 0;
            }
        }

        /// <summary>Gets the currently active stage.</summary>
        public StageDefinition Current
        {
            get
            {
                lock (_gate)
                {
                    return _stages[_currentIndex];
                }
            }
        }

        /// <summary>
        /// Loads global and project stage configuration and returns a ready stage manager.
        /// </summary>
        /// <param name="storage">Global storage used to locate the legacy/config home.</param>
        /// <param name="logger">Optional runtime logger for non-fatal configuration warnings.</param>
        /// <param name="projectRoot">Project root where <c>.aio-mcp.json</c> is discovered.</param>
        /// <returns>A loaded stage manager with at least one stage.</returns>
        public static StageManager Load(GlobalStorage storage, AioLogger? logger, string projectRoot)
        {
            ArgumentNullException.ThrowIfNull(storage);
            if (string.IsNullOrWhiteSpace(projectRoot))
            {
                throw new ArgumentException("A project root is required.", nameof(projectRoot));
            }

            var warnings = new List<string>();
            var globalDirectory = ResolveGlobalDirectory();
            var globalPath = Path.Combine(globalDirectory, GlobalStagesFileName);
            var legacyPath = Path.Combine(storage.RootPath, GlobalStagesFileName);
            var projectOverridePath = Path.Combine(Path.GetFullPath(projectRoot), ProjectOverrideFileName);

            var globalPatches = new List<StagePatch>();
            var globalLoaded = false;
            var effectiveGlobalPath = globalPath;
            var globalFileExists = File.Exists(globalPath);

            if (globalFileExists)
            {
                globalPatches = ReadPatches(globalPath, "Global stage config", warnings);
                globalLoaded = globalPatches.Count > 0;
            }
            else if (File.Exists(legacyPath) &&
                     !string.Equals(legacyPath, globalPath, StringComparison.OrdinalIgnoreCase))
            {
                globalPatches = ReadPatches(legacyPath, "Global stage config", warnings);
                if (globalPatches.Count > 0)
                {
                    globalLoaded = true;
                    effectiveGlobalPath = legacyPath;
                }
            }

            var usingDefaults = false;
            List<StageDefinition> stages;
            if (globalPatches.Count > 0)
            {
                stages = ApplyPatches([], globalPatches);
            }
            else
            {
                usingDefaults = true;
                stages = CreateDefaultStages();
                if (!globalFileExists)
                {
                    if (TryWriteDefaultGlobal(globalPath, stages, logger, warnings))
                    {
                        globalLoaded = true;
                        effectiveGlobalPath = globalPath;
                    }
                }
                else
                {
                    Warn(warnings,
                        $"Global stage config '{globalPath}' contained no usable stages; using built-in engineering stages.");
                }
            }

            var projectLoaded = false;
            if (File.Exists(projectOverridePath))
            {
                var projectPatches = ReadPatches(projectOverridePath, "Project stage override", warnings);
                if (projectPatches.Count > 0)
                {
                    stages = ApplyPatches(stages, projectPatches);
                    projectLoaded = true;
                }
                else
                {
                    Warn(warnings,
                        $"Project stage override '{projectOverridePath}' contained no usable stages; ignoring override.");
                }
            }

            // Defensive guarantee: never construct a manager without an active stage.
            if (stages.Count == 0)
            {
                stages = CreateDefaultStages();
                usingDefaults = true;
            }

            foreach (var warning in warnings)
            {
                logger?.Log(AioLogLevel.Warning, warning);
            }

            return new StageManager(
                stages,
                warnings,
                effectiveGlobalPath,
                projectOverridePath,
                globalLoaded,
                projectLoaded,
                usingDefaults);
        }

        /// <summary>
        /// Selects a stage by name (case-insensitive) and makes it active.
        /// </summary>
        /// <param name="stageName">The stage name to select.</param>
        /// <returns>The selection outcome including whether the active stage changed.</returns>
        /// <exception cref="KeyNotFoundException">Thrown when no stage with the supplied name exists.</exception>
        public StageSelection SelectStage(string stageName)
        {
            if (string.IsNullOrWhiteSpace(stageName))
            {
                throw new ArgumentException("A stage name is required.", nameof(stageName));
            }

            lock (_gate)
            {
                var index = _stages.FindIndex(stage =>
                    string.Equals(stage.StageName, stageName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                {
                    throw new KeyNotFoundException(
                        $"Stage '{stageName}' was not found. Available stages: {string.Join(", ", _stages.Select(stage => stage.StageName))}.");
                }

                return SelectIndexLocked(index);
            }
        }

        /// <summary>Moves to the next stage, stopping at the final stage.</summary>
        /// <returns>The selection outcome including whether the active stage changed.</returns>
        public StageSelection MoveNext()
        {
            lock (_gate)
            {
                return SelectIndexLocked(Math.Min(_currentIndex + 1, _stages.Count - 1));
            }
        }

        /// <summary>Moves to the previous stage, stopping at the first stage.</summary>
        /// <returns>The selection outcome including whether the active stage changed.</returns>
        public StageSelection MovePrevious()
        {
            lock (_gate)
            {
                return SelectIndexLocked(Math.Max(_currentIndex - 1, 0));
            }
        }

        /// <summary>Resets the active stage to the first configured stage.</summary>
        /// <returns>The selection outcome including whether the active stage changed.</returns>
        public StageSelection Reset()
        {
            lock (_gate)
            {
                return SelectIndexLocked(0);
            }
        }

        /// <summary>
        /// Builds the complete model-facing JSON payload for the current stage and configuration.
        /// </summary>
        /// <returns>
        /// A JSON object whose root has <c>stageName</c>, <c>instruction</c> and <c>considerations</c>
        /// for the active stage plus navigation metadata, all stages and config load details.
        /// </returns>
        public JsonObject ToJson()
        {
            lock (_gate)
            {
                var current = _stages[_currentIndex];
                var json = StageJson(current);
                json["index"] = _currentIndex;
                json["totalStages"] = _stages.Count;
                json["nextStage"] = _currentIndex + 1 < _stages.Count ? _stages[_currentIndex + 1].StageName : null;
                json["previousStage"] = _currentIndex > 0 ? _stages[_currentIndex - 1].StageName : null;

                var stages = new JsonArray();
                for (var i = 0; i < _stages.Count; i++)
                {
                    var item = StageJson(_stages[i]);
                    item["index"] = i;
                    stages.Add(item);
                }

                json["stages"] = stages;
                json["config"] = BuildConfigJsonLocked();
                return json;
            }
        }

        /// <summary>
        /// Builds a compact summary of stage state for platform status payloads.
        /// </summary>
        /// <returns>A JSON object with the active stage name, index, stage order and config paths.</returns>
        public JsonObject ToSummaryJson()
        {
            lock (_gate)
            {
                var current = _stages[_currentIndex];
                return new JsonObject
                {
                    ["stageName"] = current.StageName,
                    ["index"] = _currentIndex,
                    ["totalStages"] = _stages.Count,
                    ["stages"] = new JsonArray(_stages.Select(stage => (JsonNode?)stage.StageName).ToArray()),
                    ["config"] = BuildConfigJsonLocked()
                };
            }
        }

        private StageSelection SelectIndexLocked(int index)
        {
            var previous = _stages[_currentIndex];
            _currentIndex = index;
            var current = _stages[_currentIndex];
            var changed = !string.Equals(previous.StageName, current.StageName, StringComparison.OrdinalIgnoreCase);
            return new StageSelection(current, previous.StageName, changed, _currentIndex, _stages.Count);
        }

        private JsonObject BuildConfigJsonLocked()
        {
            return new JsonObject
            {
                ["globalDirectory"] = Path.GetDirectoryName(GlobalConfigPath),
                ["globalPath"] = GlobalConfigPath,
                ["globalLoaded"] = GlobalConfigLoaded,
                ["projectOverridePath"] = ProjectOverridePath,
                ["projectOverrideLoaded"] = ProjectOverrideLoaded,
                ["usingBuiltInDefaults"] = UsingBuiltInDefaults,
                ["warnings"] = new JsonArray(_warnings.Select(warning => (JsonNode?)warning).ToArray())
            };
        }

        private static string ResolveGlobalDirectory()
        {
            var overrideDirectory = Environment.GetEnvironmentVariable(StageHomeEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(overrideDirectory))
            {
                return Path.GetFullPath(overrideDirectory);
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
            {
                home = Environment.GetEnvironmentVariable("HOME");
            }

            if (string.IsNullOrWhiteSpace(home))
            {
                home = Directory.GetCurrentDirectory();
            }

            return Path.Combine(home, GlobalDirectoryName);
        }

        private static List<StagePatch> ReadPatches(string path, string label, List<string> warnings)
        {
            try
            {
                var text = File.ReadAllText(path);
                var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                return ParsePatches(root, label, path, warnings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Warn(warnings, $"Could not read {label.ToLowerInvariant()} '{path}': {ex.Message}");
                return [];
            }
        }

        private static List<StagePatch> ParsePatches(
            JsonNode? root,
            string label,
            string path,
            List<string> warnings)
        {
            var patches = new List<StagePatch>();
            if (root is JsonArray array)
            {
                foreach (var item in array)
                {
                    ParseStageObject(item, label, path, patches, warnings);
                }

                return patches;
            }

            if (root is JsonObject obj)
            {
                if (obj["stages"] is JsonArray stagesArray)
                {
                    foreach (var item in stagesArray)
                    {
                        ParseStageObject(item, label, path, patches, warnings);
                    }

                    return patches;
                }

                if (obj["stages"] is not null)
                {
                    Warn(warnings, $"{label} '{path}': 'stages' must be a JSON array.");
                    return patches;
                }

                if (obj["stageName"] is not null)
                {
                    ParseStageObject(obj, label, path, patches, warnings);
                    return patches;
                }
            }

            Warn(warnings,
                $"{label} '{path}': expected a stage object, an array of stage objects or an object with a 'stages' array.");
            return patches;
        }

        private static void ParseStageObject(
            JsonNode? node,
            string label,
            string path,
            List<StagePatch> patches,
            List<string> warnings)
        {
            if (node is not JsonObject obj)
            {
                Warn(warnings, $"{label} '{path}': stage entries must be JSON objects.");
                return;
            }

            var stageName = obj["stageName"] is JsonValue nameValue &&
                            nameValue.TryGetValue<string>(out var rawName)
                ? rawName.Trim()
                : "";
            if (string.IsNullOrWhiteSpace(stageName))
            {
                Warn(warnings, $"{label} '{path}': each stage requires a non-empty 'stageName' string.");
                return;
            }

            var hasInstruction = false;
            string? instruction = null;
            if (obj.TryGetPropertyValue("instruction", out var instructionNode) && instructionNode is not null)
            {
                if (instructionNode is JsonValue instructionValue &&
                    instructionValue.TryGetValue<string>(out var instructionText))
                {
                    hasInstruction = true;
                    instruction = instructionText;
                }
                else
                {
                    Warn(warnings, $"{label} '{path}': stage '{stageName}' has a non-string 'instruction'; ignored.");
                }
            }

            var hasConsiderations = false;
            IReadOnlyList<string>? considerations = null;
            if (obj.TryGetPropertyValue("considerations", out var considerationsNode) && considerationsNode is not null)
            {
                if (considerationsNode is JsonArray array)
                {
                    var items = new List<string>();
                    foreach (var item in array)
                    {
                        if (item is JsonValue itemValue &&
                            itemValue.TryGetValue<string>(out var text) &&
                            !string.IsNullOrWhiteSpace(text))
                        {
                            items.Add(text.Trim());
                        }
                    }

                    hasConsiderations = true;
                    considerations = items;
                }
                else
                {
                    Warn(warnings,
                        $"{label} '{path}': stage '{stageName}' has non-array 'considerations'; ignored.");
                }
            }

            patches.Add(new StagePatch(stageName, hasInstruction, instruction, hasConsiderations, considerations));
        }

        private static List<StageDefinition> ApplyPatches(
            IReadOnlyList<StageDefinition> baseline,
            IReadOnlyList<StagePatch> patches)
        {
            var stages = baseline.ToList();
            foreach (var patch in patches)
            {
                var index = stages.FindIndex(stage =>
                    string.Equals(stage.StageName, patch.StageName, StringComparison.OrdinalIgnoreCase));
                if (index >= 0)
                {
                    var existing = stages[index];
                    stages[index] = new StageDefinition(
                        existing.StageName,
                        patch.HasInstruction ? patch.Instruction ?? "" : existing.Instruction,
                        patch.HasConsiderations ? patch.Considerations ?? [] : existing.Considerations);
                }
                else
                {
                    stages.Add(new StageDefinition(
                        patch.StageName,
                        patch.Instruction ?? "",
                        patch.Considerations ?? []));
                }
            }

            return stages;
        }

        private static List<StageDefinition> CreateDefaultStages() =>
        [
            new StageDefinition(
                "research",
                "Research the task before acting. Understand the user's goal and success criteria, ask what installed plugins/capabilities could help solve the task, consult AIO-MCP for project context, capabilities, skills and tools, and inspect the codebase facts needed to act safely. Identify required and useful optional tools, skills and unknown dependencies. Do not implement or edit yet.",
                [
                    "Restate the concrete user goal, inferred task type, scope and success criteria; state assumptions and note only genuinely missing information.",
                    "Ask: what installed plugins/capabilities could solve this task (useful helpers, not only strict dependencies)? Search task categories, capabilities, skills and plugins organically; use AIO-MCP first, then get_project_context for real stack and dependencies, then prepare_task with task_type + a conservative tool_shortlist/shortlist_skills. If installed plugins do not cover a useful need, load the internal aio-official-plugins skill / use aio.plugin.official.search to find official aio-mcp plugins and ask the user whether they want to use any (host-only feature; never third-party).",
                    "Research required tools, skills and dependency closure (capability Requires/OptionalRequires, skill RequiredCapabilities, plugin manifest dependencies, matched project dependencies) and verify they are actually available; prefer AIO MCP capabilities over generic tools.",
                    "Abide by the prepared binding toolShortlist and hotPath; inspect relevant code, files and constraints with CodeIntelligence, capture facts, risks and assumptions, and amend the shortlist via check_in only when scope genuinely requires it."
                ]),
            new StageDefinition(
                "plan",
                "Create a concrete, ordered plan of action and tell the user the plan before implementation. Explain the approach, files or areas affected, AIO-MCP capabilities and tools to use, validation steps, risks, and every option or decision that needs capturing from the user. Recommend sensible defaults and wait for confirmation when choices materially affect the outcome.",
                [
                    "List ordered steps, dependencies and the expected outcome of each step.",
                    "Identify decisions or options to capture from the user and state your recommendation for each.",
                    "Define validation criteria and the commands or checks that will prove success.",
                    "Call out assumptions, risks and what is intentionally out of scope."
                ]),
            new StageDefinition(
                "implement",
                "Execute the approved plan. Use AIO-MCP capabilities, tools, skills and file handlers first; make focused, reversible changes that follow project conventions. Keep the user informed of meaningful deviations, blockers or scope changes.",
                [
                    "Consult AIO-MCP before using fallback or built-in functionality; fall back only when the needed functionality does not exist there.",
                    "Make small coherent changes and preserve existing behaviour unless change is requested.",
                    "Update the plan and user when discoveries require scope or design changes.",
                    "Record decisions made during implementation so the delivery accurately reflects them."
                ]),
            new StageDefinition(
                "validate",
                "Validate the implementation against the plan and requirements. Run the relevant type checks, tests, lint, builds, diagnostics and reviews through AIO-MCP where available, inspect failures and fix them before concluding.",
                [
                    "Run all planned validation commands and relevant regression checks.",
                    "Review diffs for unintended changes, missing edge cases, security and maintainability issues.",
                    "Confirm documentation, configuration and cleanup are complete.",
                    "Report only evidence-backed success and explain remaining limitations."
                ]),
            new StageDefinition(
                "deliver",
                "Deliver a concise, accurate summary to the user: what changed, why, the validation evidence, remaining risks or follow-ups and next actions. Clearly surface any options or decisions still needed from the user.",
                [
                    "Summarise changes with exact file paths and key outcomes.",
                    "Include validation commands and their results.",
                    "List anything not done, deferred or requiring user action.",
                    "Propose clear next steps without starting new out-of-scope work."
                ])
        ];

        private static bool TryWriteDefaultGlobal(
            string path,
            IReadOnlyList<StageDefinition> stages,
            AioLogger? logger,
            List<string> warnings)
        {
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var array = new JsonArray(stages.Select(stage => (JsonNode?)StageJson(stage)).ToArray());
                var options = new JsonSerializerOptions(AioJson.IndentedOptions)
                {
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                };
                GlobalConfigStore.WriteAtomic(
                    path,
                    array.ToJsonString(options) + Environment.NewLine);
                logger?.Log(AioLogLevel.Info, $"Created default stage configuration at '{path}'.");
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Warn(warnings, $"Could not write default stage configuration '{path}': {ex.Message}");
                return false;
            }
        }

        private static JsonObject StageJson(StageDefinition stage)
        {
            return new JsonObject
            {
                ["stageName"] = stage.StageName,
                ["instruction"] = stage.Instruction,
                ["considerations"] = new JsonArray(stage.Considerations.Select(item => (JsonNode?)item).ToArray())
            };
        }

        private static void Warn(List<string> warnings, string message)
        {
            warnings.Add(message);
        }

        private sealed record StagePatch(
            string StageName,
            bool HasInstruction,
            string? Instruction,
            bool HasConsiderations,
            IReadOnlyList<string>? Considerations);
    }
}

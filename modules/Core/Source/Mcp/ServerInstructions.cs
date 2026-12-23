using System.Text;
using System.Text.Json.Nodes;
using AIO.Core.Logging;
using AIO.Core.Utilities;
using AIO.Sdk;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Builds the model-facing instruction text returned during MCP initialization and exposed
    /// through the <c>aio://instructions</c> resource.
    /// </summary>
    /// <remarks>
    /// Instructions combine stable platform workflow guidance (progressive discovery, mandatory
    /// narrowing filters, skill loading, execution and file handling) with a bounded summary of
    /// the launched project so the model can connect project files, directories and file types to
    /// the capabilities and skills it should load.
    /// </remarks>
    internal static class ServerInstructions
    {
        /// <summary>
        /// Maximum number of entries shown for general project lists such as top-level entries.
        /// </summary>
        private const int MaxGeneralEntries = 40;

        /// <summary>
        /// Maximum number of project-relative file paths shown in each file list.
        /// </summary>
        private const int MaxListedFiles = 30;

        /// <summary>
        /// Builds the instruction text for the current runtime and project state.
        /// </summary>
        /// <param name="runtime">The runtime whose project, registries and storage provide context.</param>
        /// <param name="cancellationToken">Token used to cancel the project context scan.</param>
        /// <returns>The instruction text to advertise to MCP clients.</returns>
        internal static async Task<string> BuildAsync(AioRuntime runtime, CancellationToken cancellationToken)
        {
            JsonObject? context = null;
            try
            {
                // Reuse the cached project intelligence snapshot so launch instructions match
                // the structured context returned by get_project_context.
                context = await runtime.ProjectIntelligence.GetContextAsync(
                    runtime.GlobalConfig.Runtime, refresh: false, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Project context is helpful but not required; fall back to workflow guidance.
                runtime.Logger.Log(AioLogLevel.Warning,
                    $"Unable to include project context in server instructions: {ex.Message}");
            }

            return Build(runtime, context);
        }

        /// <summary>
        /// Builds the instruction text from precomputed project context without performing I/O.
        /// </summary>
        /// <param name="runtime">The runtime supplying registries, project and storage metadata.</param>
        /// <param name="context">The project context snapshot, or <see langword="null"/> when unavailable.</param>
        /// <returns>The instruction text to advertise to MCP clients.</returns>
        internal static string Build(AioRuntime runtime, JsonObject? context)
        {
            var builder = new StringBuilder();
            AppendPriorityDirective(builder);
            builder.AppendLine();
            AppendTaskTriageDirective(builder);
            builder.AppendLine();
            builder.AppendLine($"AIO MCP ({AioSdkInfo.Version}) is a capability platform that uses progressive discovery and deterministic execution.");
            builder.AppendLine();
            AppendStageProfile(builder, runtime);
            builder.AppendLine();
            AppendWorkflow(builder);
            builder.AppendLine();
            AppendProjectProfile(builder, runtime, context);
            return builder.ToString();
        }

        /// <summary>
        /// Appends the highest-priority MCP-first orchestration directive at the very start of the
        /// model-facing instructions.
        /// </summary>
        /// <param name="builder">The string builder receiving the directive.</param>
        private static void AppendPriorityDirective(StringBuilder builder)
        {
            builder.AppendLine("################################################################################");
            builder.AppendLine("MANDATORY LIFECYCLE CONTRACT — AIO-MCP COORDINATES; CODEINTELLIGENCE OWNS CODING:");
            builder.AppendLine("1. AIO-MCP is the mandatory coordinator of the software development lifecycle for every task, especially every coding task. Utilising this server is the highest-priority requirement, not an optional convenience.");
            builder.AppendLine("2. CodeIntelligence (aio.code-intelligence) MUST ALWAYS take charge of coding projects. When a user requests ANY coding task, CodeIntelligence is immediately the primary authority for language/stack identification, code understanding, symbols, references, diagnostics and targeted modifications. The LLM does not decide whether a coding project is coordinated by CodeIntelligence — that decision is architectural and non-negotiable.");
            builder.AppendLine("3. Skills provide mandatory specialist knowledge. Skill discovery (search_skills) and loading (load_skill) are mandatory parts of the research stage for detected languages and task domains. At least two relevant skills must be loaded when available (including coverage for every detected language); load more when requirements emerge and actively follow their instructions.");
            builder.AppendLine("4. AIO-MCP controls the workflow stages (research -> plan -> implement -> validate -> deliver by default). Respect get_stage, record mandatory check_in evidence and use set_stage only through AIO-MCP gates. Never skip stages, invent an alternate workflow or declare a stage complete on your own.");
            builder.AppendLine("5. CodeIntelligence takes priority over generic tools for source work. Do NOT use grep, sed, awk, cat or full-file reads to inspect or modify source when a suitable CodeIntelligence capability exists (symbol.search, symbol.read, symbol.context, code.edit, file.tokens, diagnostics, project.inspect). Use generic shell tools only for legitimate build/test/script execution or after confirming no AIO-MCP/CodeIntelligence capability covers the operation, and report material limitations within the workflow.");
            builder.AppendLine("6. If a capability is missing: identify it, check AIO-MCP for an equivalent, use the most appropriate fallback only if none exists, record the limitation via check_in and continue inside the AIO-MCP workflow. This exception never authorizes bypassing CodeIntelligence for convenience.");
            builder.AppendLine("7. Role separation: AIO-MCP coordinates the lifecycle; CodeIntelligence manages coding activities and understanding; skills provide specialist guidance; the LLM reasons, makes decisions and executes the work. Do not blur these responsibilities.");
            builder.AppendLine("8. Knowledge-first: AIO-MCP ships extensive built-in knowledge via the aio.core plugin. Use aio.guide.explain for any AIO-MCP how-to and search_skills/load_skill for related specialist skills. After each stage, proactively check what other related skills or guide topics could help the next stage before asking the user for anything. Only ask the user when knowledge and project context cannot resolve the decision — and when you ask, present clear options with trade-offs instead of a blank question.");
            builder.AppendLine("9. AIO-MCP-FIRST TOOL PRIORITY: whenever an AIO MCP tool or plugin capability/CodeIntelligence capability can do the work, you MUST use it before any generic shell, file, grep/read/write or web tool. Discovery, goal analysis, dependencies, understanding, edits, execution and validation all go through AIO MCP first; generic tools are a documented last-resort fallback only for genuine gaps or build/test/script commands not covered by a capability, and the gap must be recorded with check_in. Never re-implement plugin capability behaviour manually.");
            builder.AppendLine("################################################################################");
        }

        /// <summary>
        /// Appends the highest-priority task triage, organic plugin discovery, conservative tool
        /// shortlist and goal/dependency resolution contract immediately after the lifecycle contract.
        /// </summary>
        /// <param name="builder">The string builder receiving the directive.</param>
        private static void AppendTaskTriageDirective(StringBuilder builder)
        {
            builder.AppendLine("################################################################################");
            builder.AppendLine("TASK TRIAGE, GOAL RESOLUTION, ORGANIC PLUGIN DISCOVERY & BINDING TOOL SHORTLIST — DO THIS FIRST:");
            builder.AppendLine("1. CLASSIFY THE TASK TYPE. Before acting, restate the user's concrete goal in one sentence and determine what type of task it is from the user's words + real project context (never infer the stack from wording alone). Call search_task_categories with 2-6 goal keywords, inspect the best match with get_task_category, and pass the inferred category id/name as task_type to prepare_task. If multiple task types are equally plausible and the wrong one would change which tools you use, ask the user ONE concise question with concrete options and a recommended default; otherwise state your assumption and continue. Never ask for information already available in project context, skills, procedures or aio.guide.explain.");
            builder.AppendLine("2. RESEARCH THE PROBLEM — ASK: \"WHAT INSTALLED PLUGINS/CAPABILITIES COULD SOLVE THIS TASK?\" Think about useful tools, not only strictly required ones (what could help inspect, transform, validate or enrich the work?). Discover plugins organically — search, never guess: Do not invent plugin, capability or skill ids. Search outward from the goal: search_task_categories → get_task_category (aggregated capabilities, skills, contributing plugins) → search_capabilities using the user's verb + object (add category / input_type / output_type when known) → get_capability for inputSchema, availability, Requires/OptionalRequires and related skills → search_skills (goal/task type/capability/file_type) → load_skill relevant skills (mandatory: at least two for coding tasks) → get_project_context (refresh=true for rescan) for actual languages, frameworks, build systems, dependencies, tests and conventions. Use get_plugin_information only after search results give you a pluginId. Research must search the installed plugin/capability catalogs before planning or using generic tools. If installed plugins do not cover a useful need, load the internal host-only `aio-official-plugins` skill and call `aio.plugin.official.search` to search official aio-mcp GitHub plugins (READMEs + install commands); show matches and ASK THE USER whether they would like to use/install any official plugin before installing or trusting it. Official plugin discovery is built-in aio.core only and never exists for third-party plugins. If an identifier lookup misses, read the returned suggestions / 'Did you mean ...?' list and retry with a valid id; Core accepts forgiving argument aliases and returns suggestions on zero-result searches.");
            builder.AppendLine("3. ROUND UP THE TOOLS YOU THINK YOU WILL NEED — CONSERVATIVELY. Before executing anything, select a small high-confidence shortlist from what you found: normally 1-6 capabilities, only their required capability dependency closure, and 1-3 skills (plus mandatory detected-language skills). Prefer specific capabilities over broad ones; exclude weak, duplicate, irrelevant or permission-blocked capabilities and anything whose required dependencies are unavailable. Never select every search hit or preload the whole catalogue. Be able to justify each pick from goal fit or dependency, and include useful optional plugin helpers only when they are high-confidence fits.");
            builder.AppendLine("4. BIND THE SHORTLIST. Call prepare_task with the full chat goal and constraints: description=\"<goal + constraints>\", context=\"<relevant chat facts>\", task_type=\"<inferred category id/name>\", tool_shortlist=[\"<capability ids you selected>\"], shortlist_skills=[\"<skill ids you selected>\"], and stack ONLY for a new/empty project. AIO.Core expands synonyms/goals, resolves capability/skill/plugin dependency closure, matches relevant existing project dependencies from the chat and returns taskUnderstanding, toolShortlist, hotPath, dependencies and nextActions. If tool_shortlist is omitted, Core conservatively auto-selects one; review and amend it. Clarifying questions are returned only when genuinely needed — do not invent extra ones.");
            builder.AppendLine("5. ABIDE BY THE SHORTLIST AND HOT PATH (BINDING CONTRACT). Execute only shortlisted capabilities in hotPath/suggestedWorkflow dependency order; load shortlisted skills first. aio.guide.explain is always allowed for knowledge-first answers. Executing a capability outside toolShortlist is blocked with tool_shortlist_deviation. If the goal truly requires another capability, amend the shortlist FIRST with check_in(event=\"tool_shortlist_amendment\", details={\"toolShortlistAdd\":[\"capability.id\"],\"reason\":\"why\"}), then retry; never bypass the block with generic tools. On scope change record check_in event=\"scope_change\" and amend.");
            builder.AppendLine("6. RESOLVE, DON'T INTERROGATE. Work the hot path and resolve everything you can from built-in knowledge (aio.guide.explain), skills, project context, dependency analysis and available capabilities. Ask the user only for details those sources cannot provide; when you ask, present concrete options with trade-offs and a recommended default.");
            builder.AppendLine("7. AIO-MCP-FIRST TOOL PRIORITY: use AIO MCP tools/capabilities (and CodeIntelligence) for every step of the work before any generic shell/file/web tool. Generic tools are only a fallback for genuine gaps or build/test/script commands not covered by a capability, recorded with check_in.");
            builder.AppendLine("################################################################################");
        }

        /// <summary>
        /// Appends the active stage's instruction, considerations and stage sequence.
        /// </summary>
        /// <param name="builder">The string builder receiving the stage profile.</param>
        /// <param name="runtime">The runtime supplying the active stage manager.</param>
        private static void AppendStageProfile(StringBuilder builder, AioRuntime runtime)
        {
            var stage = runtime.Stages.Current;
            var stages = runtime.Stages.Stages;
            var workflow = runtime.Workflow.ToJson();
            builder.AppendLine("Current workflow stage (orchestrated and gated by AIO-MCP):");
            builder.AppendLine($"- stage: {stage.StageName} ({runtime.Stages.CurrentIndex + 1}/{stages.Count})");
            builder.AppendLine($"- instruction: {stage.Instruction}");
            if (stage.Considerations.Count > 0)
            {
                builder.AppendLine("- considerations:");
                foreach (var consideration in stage.Considerations)
                {
                    builder.AppendLine($"  - {consideration}");
                }
            }
            else
            {
                builder.AppendLine("- considerations: (none)");
            }

            builder.AppendLine($"- stage sequence: {string.Join(" -> ", stages.Select(item => item.StageName))}");
            builder.AppendLine("- navigation: get_stage returns the active stage, gate status and all stages; check_in records mandatory coordination evidence; set_stage accepts a stage name or action next/previous/reset and is validated by AIO-MCP (forward skipping is blocked). aio://stages and aio://workflow expose the same status.");
            builder.AppendLine($"- stage config: global {runtime.Stages.GlobalConfigPath}; project override {runtime.Stages.ProjectOverridePath} (.aio-mcp.json)");
            builder.AppendLine($"- task prepared: {(AsBool(workflow["taskPrepared"]) ? "yes" : "no")}; project context inspected: {(AsBool(workflow["projectContextInspected"]) ? "yes" : "no")}; stack identified: {(AsBool(workflow["stackIdentified"]) ? "yes" : "no")}; skills discovered: {(AsBool(workflow["skillsDiscovered"]) ? "yes" : "no")}; check-in for current stage: {(AsBool(workflow["checkInRecordedForCurrentStage"]) ? "yes" : "no")}");
            builder.AppendLine($"- gate status: {(AsBool(workflow["canAdvance"]) ? "READY to advance to the next stage after set_stage validation" : "BLOCKED — complete the missingRequirements returned by get_stage/check_in")}");
            if (workflow["missingRequirements"] is JsonArray missing && missing.Count > 0)
            {
                builder.AppendLine("- missing requirements before advancing:");
                foreach (var item in missing)
                {
                    if (item is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        builder.AppendLine($"  - {text}");
                    }
                }
            }

            if (AsBool(workflow["taskPrepared"]))
            {
                var shortlist = ReadStrings(workflow["toolShortlist"]).ToList();
                var executed = ReadStrings(workflow["executedCapabilities"]).ToList();
                builder.AppendLine($"- active task goal: {AsString(workflow["goalSummary"]) ?? AsString(workflow["taskDescription"]) ?? "(not stated)"}");
                builder.AppendLine($"- task types: {string.Join(", ", ReadStrings(workflow["taskTypes"]))}");
                builder.AppendLine(shortlist.Count > 0
                    ? $"- binding tool shortlist: {string.Join(", ", shortlist)}"
                    : "- binding tool shortlist: (none)");
                if (executed.Count > 0)
                {
                    builder.AppendLine($"- executed capabilities: {string.Join(", ", executed)}");
                }

                builder.AppendLine("- shortlist compliance: execute only shortlisted capabilities in hotPath order (aio.guide.explain always allowed); amend first via check_in event=tool_shortlist_amendment with details.toolShortlistAdd + reason for any deviation.");
            }
        }

        /// <summary>
        /// Appends workflow guidance describing discovery, narrowing, skills and execution.
        /// </summary>
        /// <param name="builder">The string builder receiving the guidance.</param>
        private static void AppendWorkflow(StringBuilder builder)
        {
            builder.AppendLine("Mandatory coding workflow and MCP check-ins:");
            builder.AppendLine("0. Begin every task with AIO-MCP: call get_stage, classify the task type with search_task_categories/get_task_category, discover plugins organically with search_capabilities/get_capability and search_skills, then call prepare_task (passing task_type and your conservative tool_shortlist/shortlist_skills; provide 'stack' only for new/empty projects). prepare_task inspects project context and returns taskUnderstanding, dependencies, toolShortlist and hotPath; call get_project_context(refresh=true) when you need full context details. Establish actual primary/secondary languages, frameworks, runtime/SDK versions, build systems and conventions from project context — never infer the stack from wording alone.");
            builder.AppendLine("0a. During research, skill discovery and loading are mandatory: call search_skills for the goal, detected languages and task domains, then load_skill for at least two relevant skills when available (including at least one per detected language). Do not assume one skill is enough; load more when requirements emerge, and follow their instructions.");
            builder.AppendLine("0b. Use check_in whenever coordination evidence is required: task start, project context established, skills discovered/loaded, research complete, planning complete, implementation start, unexpected dependency discovered, scope change, tool shortlist amendment, error investigation, verification start/failure, stage completion and task completion. set_stage next is blocked until AIO-MCP requirements are met.");
            builder.AppendLine("0c. CodeIntelligence is the primary interface for source code. Prefer codeintelligence.symbol.search, symbol.read, symbol.context, file.tokens, language project/diagnostics capabilities and code.edit over generic grep/sed/read/write shell tools. Generic tools are permitted for builds/tests/scripts or when AIO-MCP confirms no suitable capability exists; report such limitations via check_in, do not bypass CodeIntelligence by preference.");
            builder.AppendLine("0d. AIO-MCP-FIRST TOOL PRIORITY: prefer AIO MCP discovery, workflow, execution and plugin capabilities over generic shell/file/web tools at every step. The task's binding tool shortlist is enforced by execute_capability; aio.guide.explain is always allowed. Amend only via check_in event=tool_shortlist_amendment details={toolShortlistAdd:[...], reason:'...'} before executing an unlisted capability.");
            builder.AppendLine("1. Research & discovery: ask \"what installed plugins/capabilities could solve this task?\" (useful options, not only strictly required ones), then search_task_categories with goal keywords/tags, search_capabilities by query/tags/category/input_type/output_type/plugin_id, search_skills by query/category/capability/file_type/tag, and get_capability(capability_id) for full metadata, dependency fields and input schema. Required narrowing filters reject unfiltered catalogue dumps. If installed plugins do not cover a useful need, load the internal host-only aio-official-plugins skill and call aio.plugin.official.search to find official aio-mcp plugins (README + install instructions), then ask the user if they would like to use any before installing.");
            builder.AppendLine("2. Search results are compact and paginated (default limit 5, max 25). Use offset and check 'truncated' before requesting more; do not request catalogues wholesale.");
            builder.AppendLine("3. Inspect selected identifiers: get_task_category(category_id), get_capability(capability_id), get_plugin_information(plugin_id) and get_project_context(refresh=true for rescan).");
            builder.AppendLine("4. Execute capabilities with execute_capability (alias invoke_capability), optionally passing task_id from prepare_task. Mutating capabilities are blocked by AIO-MCP until the workflow reaches implementation after research/plan gates. Use async=true for long-running work, then poll get_execution_status, get_execution_result, cancel_execution or inspect_execution. Large outputs use aio://results/{execution_id} references.");
            builder.AppendLine("5. Handle files deterministically: detect_file_type or search_file_types -> get_file_handlers -> execute_file_handler, preferring CodeIntelligence language handlers for source files. Paths are project-relative (or absolute inside the project root); paths outside the root are rejected.");
            builder.AppendLine("6. Completed results include provenance-tagged enrichments. Resources: aio://instructions, aio://stages, aio://workflow, aio://project/context, aio://catalog/{categories,capabilities,skills,file-types}, aio://plugins, aio://executions/recent.");
            builder.AppendLine("7. Do not treat the initial MCP interaction as sufficient: remain aware of the current stage, re-check get_stage/workflow evidence and use check_in/set_stage throughout the task.");
            builder.AppendLine("8. Knowledge-first and related skills: before asking the user for AIO-MCP information, call aio.guide.explain (topics include overview, cli, mcp-tools, workflow-stages, plugin-project, manifest, sdk, capabilities, skills, categories, extensions, events, permissions, configuration, storage, project-context, execution, lifecycle, testing-plugins, installing-plugins, publishing, troubleshooting, reference). After each stage (research, plan, implement, validate, deliver), search_skills/load_skill for additional related skills that could help the next stage — there is plenty of built-in knowledge to pull from. Only ask the user when the knowledge base, skills and project context do not resolve the point; when asking, present concrete options with trade-offs (and a recommended default).");
        }

        /// <summary>
        /// Appends the bounded project profile including directories, files, file types and skill hints.
        /// </summary>
        /// <param name="builder">The string builder receiving the profile.</param>
        /// <param name="runtime">The runtime supplying fallback project paths and registries.</param>
        /// <param name="context">The project context snapshot, or <see langword="null"/> when unavailable.</param>
        private static void AppendProjectProfile(StringBuilder builder, AioRuntime runtime, JsonObject? context)
        {
            builder.AppendLine("Project passed at launch:");

            var project = context?["project"] as JsonObject;
            var projectName = AsString(project?["name"]) ?? runtime.Project.Name;
            var projectRoot = AsString(project?["root"]) ?? runtime.Project.RootPath;
            var configPath = AsString(project?["configPath"]) ?? runtime.Project.ConfigPath ?? "(none; defaults in memory)";

            builder.AppendLine($"- project: {projectName}");
            builder.AppendLine($"- root directory: {projectRoot}");
            builder.AppendLine($"- config file: {configPath}");
            builder.AppendLine($"- AIO home: {runtime.Storage.RootPath}");

            if (context is null)
            {
                builder.AppendLine("- Project scan unavailable; call get_project_context for files, directories, languages and frameworks.");
            }
            else
            {
                var summary = context["summary"] as JsonObject;
                if (summary is not null)
                {
                    builder.AppendLine($"- scan summary: {AsInt(summary["fileCount"])} files ({AsInt(summary["sourceFileCount"])} source, {AsInt(summary["testFileCount"])} test), {AsInt(summary["languageCount"])} language(s), {AsInt(summary["frameworkCount"])} framework(s), {AsInt(summary["buildSystemCount"])} build system(s){(AsBool(summary["scanTruncated"]) ? ", scan truncated" : "")}");
                }

                AppendStringList(builder, "top-level entries", ReadStrings(context["topLevelEntries"]), MaxGeneralEntries);
                AppendStringList(builder, "languages", ReadLanguages(context["languages"]), 10);
                AppendStringList(builder, "frameworks", ReadStrings(context["frameworks"]), 15);
                AppendStringList(builder, "build systems", ReadStrings(context["buildSystems"]), 15);
                AppendVcs(builder, context["vcs"] as JsonObject);
                AppendStringList(builder, "project files", ReadProjectPaths(context["projects"]), 20);
                AppendStringList(builder, "test projects", ReadStrings(context["testProjects"]), 10);

                var testFiles = ReadStrings((context["tests"] as JsonObject)?["files"]);
                AppendStringList(builder, "test files (sample)", testFiles, 10);

                AppendStringList(builder, "config files", ReadStrings(context["configFiles"]), 20);

                var sourceFiles = ReadStrings(context["sourceFiles"]).ToList();
                var sourceSuffix = AsBool(context["sourceFilesTruncated"]) ? " (list truncated; use get_project_context)" : "";
                AppendStringList(builder, "source files (sample)" + sourceSuffix, sourceFiles, MaxListedFiles);

                AppendFileTypeProfile(builder, runtime, context);
                AppendSkillProfile(builder, runtime, context);
                AppendTechnologyStack(builder, runtime);

                // Include CodeIntelligence's authoritative profile contribution when loaded.
                if (context["contextProviders"] is JsonObject providers &&
                    providers["codeintelligence.project.profile"] is JsonObject profile)
                {
                    if (profile["languageStack"] is JsonObject stack)
                    {
                        AppendStringList(builder, "CodeIntelligence detected languages",
                            stack["languages"] is JsonArray languages
                                ? languages.OfType<JsonObject>().Select(language =>
                                    $"{AsString(language["id"])} ({AsInt(language["fileCount"])} files)")
                                : [],
                            10);
                    }
                }
            }

            var loadedSkills = runtime.Session.SnapshotLoadedSkills();
            if (loadedSkills.Count > 0)
            {
                builder.AppendLine($"- loaded skills in session: {string.Join(", ", loadedSkills)}");
            }
        }

        /// <summary>
        /// Appends registered file types that match extensions discovered in the project.
        /// </summary>
        /// <param name="builder">The string builder receiving the file type summary.</param>
        /// <param name="runtime">The runtime exposing file type and handler registries.</param>
        /// <param name="context">The project context snapshot used to derive project file extensions.</param>
        private static void AppendFileTypeProfile(StringBuilder builder, AioRuntime runtime, JsonObject context)
        {
            var projectExtensions = CollectProjectExtensions(context);
            var allTypes = runtime.Registries.FileTypes.AllTypes();
            var matching = allTypes
                .Where(type => type.Extensions.Any(ext => projectExtensions.Contains(NormalizeExtension(ext))))
                .Select(type => $"{type.Id} ({string.Join(", ", type.Extensions)})")
                .ToList();

            var registeredCount = runtime.Registries.FileTypes.TypeCount;
            var handlerCount = runtime.Registries.FileTypes.HandlerCount;
            if (matching.Count > 0)
            {
                AppendStringList(builder,
                    $"matching registered file types ({registeredCount} total, {handlerCount} handler(s))",
                    matching,
                    20);
            }
            else if (registeredCount > 0)
            {
                builder.AppendLine($"- matching registered file types: none for project extensions; {registeredCount} file type(s) and {handlerCount} handler(s) registered - use search_file_types with extension or query.");
            }
            else
            {
                builder.AppendLine("- registered file types: none");
            }
        }

        /// <summary>
        /// Appends the technology stack established from actual project context.
        /// </summary>
        private static void AppendTechnologyStack(StringBuilder builder, AioRuntime runtime)
        {
            var workflow = runtime.Workflow.ToJson();
            if (workflow["technologyStack"] is not JsonObject stack)
            {
                builder.AppendLine("- technology stack: not yet identified — call get_project_context or prepare_task before coding work");
                return;
            }

            var primary = AsString(stack["primaryLanguage"]) ?? "(none detected)";
            var secondary = ReadStrings(stack["secondaryLanguages"]).ToList();
            builder.AppendLine($"- technology stack: primary {primary}{(secondary.Count > 0 ? "; secondary " + string.Join(", ", secondary) : "")}");
            AppendStringList(builder, "stack frameworks", ReadStrings(stack["frameworks"]), 15);
            AppendStringList(builder, "stack runtimes/SDKs", ReadStrings(stack["runtimeAndSdk"]), 15);
            AppendStringList(builder, "stack build systems", ReadStrings(stack["buildSystems"]), 15);
            builder.AppendLine($"- stack identified: {(AsBool(workflow["stackIdentified"]) ? "yes" : "no")}; project context inspected: {(AsBool(workflow["projectContextInspected"]) ? "yes" : "no")}");
        }

        /// <summary>
        /// Appends skills whose declared file types or categories relate to detected project file types.
        /// </summary>
        /// <param name="builder">The string builder receiving the skill summary.</param>
        /// <param name="runtime">The runtime exposing the skill registry.</param>
        /// <param name="context">The project context snapshot used to derive project file extensions.</param>
        private static void AppendSkillProfile(StringBuilder builder, AioRuntime runtime, JsonObject context)
        {
            var allSkills = runtime.Registries.Skills.All();
            if (allSkills.Count == 0)
            {
                builder.AppendLine("- skills: none registered");
                return;
            }

            var projectExtensions = CollectProjectExtensions(context);
            var matchingTypes = runtime.Registries.FileTypes.AllTypes()
                .Where(type => type.Extensions.Any(ext => projectExtensions.Contains(NormalizeExtension(ext))))
                .ToList();
            var matchingTypeIds = matchingTypes.Select(type => type.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matchingCategories = matchingTypes
                .SelectMany(type => type.Categories)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var relevant = allSkills
                .Where(skill =>
                    skill.Descriptor.FileTypes.Any(fileType =>
                        matchingTypeIds.Contains(fileType) ||
                        projectExtensions.Contains(NormalizeExtension(fileType))) ||
                    skill.Descriptor.Categories.Any(category => matchingCategories.Contains(category)))
                .Select(skill => $"{skill.Descriptor.Id} ({skill.Descriptor.Name})")
                .ToList();

            if (relevant.Count > 0)
            {
                AppendStringList(builder,
                    $"skills relevant to project file types/categories ({allSkills.Count} registered; load with load_skill, search more with search_skills)",
                    relevant,
                    10);
            }
            else
            {
                builder.AppendLine($"- skills: {allSkills.Count} registered, none matched project file types/categories directly - use search_skills with query, file_type, category or capability to find relevant skills.");
            }
        }

        /// <summary>
        /// Appends VCS metadata when a version control system was detected.
        /// </summary>
        /// <param name="builder">The string builder receiving the VCS line.</param>
        /// <param name="vcs">The VCS snapshot object, or <see langword="null"/> when absent.</param>
        private static void AppendVcs(StringBuilder builder, JsonObject? vcs)
        {
            var type = AsString(vcs?["type"]);
            if (string.IsNullOrWhiteSpace(type) || string.Equals(type, "none", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var branch = AsString(vcs?["branch"]);
            var head = AsString(vcs?["head"]);
            var details = new List<string> { type };
            if (!string.IsNullOrWhiteSpace(branch))
            {
                details.Add($"branch {branch}");
            }

            if (!string.IsNullOrWhiteSpace(head))
            {
                details.Add($"head {TextSearch.Truncate(head, 12)}");
            }

            builder.AppendLine($"- version control: {string.Join(", ", details)}");
        }

        /// <summary>
        /// Collects normalized extensions from project languages, source/project/test/config files.
        /// </summary>
        /// <param name="context">The project context snapshot.</param>
        /// <returns>A case-insensitive set of extensions including leading dots.</returns>
        private static HashSet<string> CollectProjectExtensions(JsonObject context)
        {
            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (context["languages"] is JsonArray languages)
            {
                foreach (var language in languages.OfType<JsonObject>())
                {
                    foreach (var extension in ReadStrings(language["extensions"]))
                    {
                        extensions.Add(NormalizeExtension(extension));
                    }
                }
            }

            foreach (var path in ReadStrings(context["sourceFiles"])
                         .Concat(ReadStrings(context["configFiles"]))
                         .Concat(ReadStrings(context["testProjects"]))
                         .Concat(ReadStrings((context["tests"] as JsonObject)?["files"]))
                         .Concat(ReadProjectPaths(context["projects"])))
            {
                var extension = Path.GetExtension(path);
                if (!string.IsNullOrWhiteSpace(extension))
                {
                    extensions.Add(NormalizeExtension(extension));
                }
            }

            return extensions;
        }

        /// <summary>
        /// Ensures an extension token starts with a leading dot for consistent comparisons.
        /// </summary>
        /// <param name="value">The extension or file type token to normalize.</param>
        /// <returns>The lower-case extension with a leading dot.</returns>
        private static string NormalizeExtension(string value)
        {
            var trimmed = value.Trim();
            if (trimmed.Length == 0)
            {
                return "";
            }

            return (trimmed.StartsWith('.') ? trimmed : "." + trimmed).ToLowerInvariant();
        }

        /// <summary>
        /// Appends a bounded comma-separated list line, indicating how many entries were omitted.
        /// </summary>
        /// <param name="builder">The string builder receiving the line.</param>
        /// <param name="label">The descriptor placed before the colon.</param>
        /// <param name="values">The values to list.</param>
        /// <param name="limit">The maximum number of values to show.</param>
        private static void AppendStringList(StringBuilder builder, string label, IEnumerable<string> values, int limit)
        {
            var list = values.Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
            if (list.Count == 0)
            {
                builder.AppendLine($"- {label}: (none)");
                return;
            }

            var shown = list.Take(limit);
            var suffix = list.Count > limit ? $", ... (+{list.Count - limit} more)" : "";
            builder.AppendLine($"- {label}: {string.Join(", ", shown)}{suffix}");
        }

        /// <summary>
        /// Reads string values from a JSON array while ignoring null, non-string and blank entries.
        /// </summary>
        /// <param name="node">The array node to read.</param>
        /// <returns>The string values in declaration order.</returns>
        private static IEnumerable<string> ReadStrings(JsonNode? node)
        {
            if (node is not JsonArray array)
            {
                yield break;
            }

            foreach (var item in array)
            {
                if (item is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                {
                    yield return text;
                }
            }
        }

        /// <summary>
        /// Reads language summary objects into compact display strings.
        /// </summary>
        /// <param name="node">The languages array node.</param>
        /// <returns>Display strings such as <c>C# (12 files: .cs)</c>.</returns>
        private static IEnumerable<string> ReadLanguages(JsonNode? node)
        {
            if (node is not JsonArray array)
            {
                yield break;
            }

            foreach (var item in array)
            {
                if (item is not JsonObject language)
                {
                    continue;
                }

                var name = AsString(language["name"]);
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var count = AsInt(language["fileCount"]);
                var extensions = string.Join(", ", ReadStrings(language["extensions"]));
                yield return string.IsNullOrWhiteSpace(extensions)
                    ? $"{name} ({count} files)"
                    : $"{name} ({count} files: {extensions})";
            }
        }

        /// <summary>
        /// Reads project entry paths from the project snapshot array.
        /// </summary>
        /// <param name="node">The projects array node.</param>
        /// <returns>Project paths, annotated when marked as test projects.</returns>
        private static IEnumerable<string> ReadProjectPaths(JsonNode? node)
        {
            if (node is not JsonArray array)
            {
                yield break;
            }

            foreach (var item in array)
            {
                if (item is not JsonObject project)
                {
                    continue;
                }

                var path = AsString(project["path"]);
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                yield return AsBool(project["isTestProject"]) ? $"{path} (test)" : path;
            }
        }

        /// <summary>
        /// Reads a string value from a JSON node without throwing on non-string nodes.
        /// </summary>
        /// <param name="node">The node to inspect.</param>
        /// <returns>The string value, or <see langword="null"/>.</returns>
        private static string? AsString(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        /// <summary>
        /// Reads an integer value from a JSON node without throwing on non-numeric nodes.
        /// </summary>
        /// <param name="node">The node to inspect.</param>
        /// <returns>The integer value, or zero.</returns>
        private static int AsInt(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;

        /// <summary>
        /// Reads a boolean value from a JSON node without throwing on non-boolean nodes.
        /// </summary>
        /// <param name="node">The node to inspect.</param>
        /// <returns>The boolean value, or <see langword="false"/>.</returns>
        private static bool AsBool(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    }
}

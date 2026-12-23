namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// A single entry in the built-in AIO MCP knowledge base returned by the
    /// <c>aio.guide.explain</c> capability.
    /// </summary>
    internal sealed record GuideTopic(
        string Id,
        string Title,
        string Summary,
        IReadOnlyList<string> Aliases,
        IReadOnlyList<string> Tags,
        IReadOnlyList<string> RelatedTopics,
        IReadOnlyList<string> RelatedCapabilities,
        IReadOnlyList<string> RelatedSkills,
        string Content);

    /// <summary>
    /// Built-in explanations covering every part of AIO MCP: CLI, MCP tools, workflow,
    /// plugin authoring, SDK entry points, installation, publishing and troubleshooting.
    /// </summary>
    internal static class BuiltInKnowledge
    {
        /// <summary>
        /// All topics in stable display order.
        /// </summary>
        public static readonly IReadOnlyList<GuideTopic> Topics = CreateTopics();

        /// <summary>
        /// Finds a topic by exact identifier or alias (case-insensitive).
        /// </summary>
        public static GuideTopic? Find(string? topic)
        {
            if (string.IsNullOrWhiteSpace(topic))
            {
                return null;
            }

            var normalized = topic.Trim();
            return Topics.FirstOrDefault(t =>
                string.Equals(t.Id, normalized, StringComparison.OrdinalIgnoreCase) ||
                t.Aliases.Any(alias => string.Equals(alias, normalized, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>
        /// Ranks topics against free text using simple token overlap across identifiers, aliases,
        /// titles, summaries, tags and full content.
        /// </summary>
        public static IReadOnlyList<(GuideTopic Topic, double Score, IReadOnlyList<string> Reasons)> Search(string? query, int limit = 5)
        {
            var tokens = Tokenize(query);
            if (tokens.Count == 0)
            {
                return [];
            }

            var results = new List<(GuideTopic Topic, double Score, IReadOnlyList<string> Reasons)>();
            foreach (var topic in Topics)
            {
                var reasons = new List<string>();
                var score = 0.0;

                var id = topic.Id.ToLowerInvariant();
                var title = topic.Title.ToLowerInvariant();
                var summary = topic.Summary.ToLowerInvariant();
                var aliases = topic.Aliases.Select(a => a.ToLowerInvariant()).ToList();
                var tags = topic.Tags.Select(t => t.ToLowerInvariant()).ToList();
                var content = topic.Content.ToLowerInvariant();

                foreach (var token in tokens)
                {
                    if (string.Equals(id, token, StringComparison.Ordinal))
                    {
                        score += 100;
                        reasons.Add($"{token}: exact topic id");
                        continue;
                    }

                    var matched = false;
                    if (aliases.Any(alias => string.Equals(alias, token, StringComparison.Ordinal)))
                    {
                        score += 60;
                        reasons.Add($"{token}: exact alias");
                        matched = true;
                    }

                    if (title.Contains(token, StringComparison.Ordinal))
                    {
                        score += 12;
                        reasons.Add($"{token}: title");
                        matched = true;
                    }

                    if (id.Contains(token, StringComparison.Ordinal))
                    {
                        score += 8;
                        reasons.Add($"{token}: id");
                        matched = true;
                    }

                    if (aliases.Any(alias => alias.Contains(token, StringComparison.Ordinal)))
                    {
                        score += 8;
                        reasons.Add($"{token}: alias");
                        matched = true;
                    }

                    if (summary.Contains(token, StringComparison.Ordinal))
                    {
                        score += 4;
                        reasons.Add($"{token}: summary");
                        matched = true;
                    }

                    if (tags.Any(tag => tag.Contains(token, StringComparison.Ordinal)))
                    {
                        score += 5;
                        reasons.Add($"{token}: tag");
                        matched = true;
                    }

                    if (!matched && content.Contains(token, StringComparison.Ordinal))
                    {
                        score += 1;
                        reasons.Add($"{token}: content");
                    }
                }

                if (score > 0)
                {
                    results.Add((topic, score, reasons.Distinct(StringComparer.Ordinal).Take(8).ToList()));
                }
            }

            return results
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Topic.Id, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Clamp(limit, 1, 25))
                .ToList();
        }

        /// <summary>
        /// Splits text into lowercase search tokens, ignoring short stop words.
        /// </summary>
        public static IReadOnlyList<string> Tokenize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            var tokens = new List<string>();
            var current = new System.Text.StringBuilder();
            foreach (var ch in text)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    current.Append(char.ToLowerInvariant(ch));
                }
                else if (current.Length > 0)
                {
                    AddToken(current.ToString(), tokens);
                    current.Clear();
                }
            }

            if (current.Length > 0)
            {
                AddToken(current.ToString(), tokens);
            }

            return tokens.Distinct(StringComparer.Ordinal).ToList();
        }

        private static void AddToken(string token, List<string> tokens)
        {
            if (token.Length <= 2 || token is "the" or "and" or "for" or "how" or "can" or "you" or "with" or "what" or "into" or "from" or "this" or "that" or "aio" or "mcp")
            {
                return;
            }

            tokens.Add(token);
        }

        private static IReadOnlyList<GuideTopic> CreateTopics() =>
        [
            new GuideTopic(
                Id: "overview",
                Title: "AIO MCP Overview & Architecture",
                Summary: "What AIO MCP is, how the CLI, runtime, plugins, registries, execution engine and built-in authoring plugin fit together.",
                Aliases: ["index", "architecture", "about", "what-is-aio-mcp"],
                Tags: ["overview", "architecture", "platform", "plugins", "runtime"],
                RelatedTopics: ["task-discovery", "official-plugins", "cli", "mcp-tools", "sdk", "plugin-project"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-platform-guide", "aio-plugin-authoring"],
                Content: """
                # AIO MCP Overview & Architecture

                AIO MCP is an all-in-one Model Context Protocol platform distributed as two NuGet packages:

                | Package | Type | Purpose |
                |---|---|---|
                | `AIO.Core` | .NET tool (`aio-mcp`) | Runs the MCP server over stdio and hosts plugins. |
                | `AIO.Sdk` | Library | Contracts plugins implement (`IAioPlugin`, capabilities, skills, etc.). |

                The CLI (`AIO.Core`) composes a runtime (`AioRuntime`) from:
                - `GlobalStorage` at `~/.aiomcp` (or `--home <dir>` / `AIO_MCP_HOME`).
                - `GlobalConfig` (`config.json`), project `aio.config` and workflow stages.
                - `PluginManager`, which discovers/loads plugins from `~/.aiomcp/extensions/{plugin-id}/{version}/` and development `--plugin` paths.
                - `PlatformRegistries`: capabilities, skills, categories, file types/handlers, enrichers, context providers, tools and resources.
                - `ProjectIntelligence` for cached project structure, languages, frameworks, build systems, tests and VCS.
                - `ExecutionEngine` for deterministic capability execution, child invocations, async polling, timeouts, traces and enrichments.
                - `CoreTools`, a compact fixed MCP tool surface for progressive discovery and execution.
                - `WorkflowCoordinator` and `StageManager` for gated research -> plan -> implement -> validate -> deliver workflows.

                ## How a request flows
                1. The MCP client connects over stdio and receives dynamic `instructions` plus the project profile.
                2. The model discovers work using `search_task_categories`, `search_capabilities`, `search_skills`, `search_file_types` and `prepare_task`.
                3. The model loads skills with `load_skill`, inspects the project with `get_project_context`, and records evidence with `check_in` / `set_stage`.
                4. The model runs capabilities with `execute_capability` (alias `invoke_capability`), optionally asynchronously, and polls `get_execution_status` / `get_execution_result`.
                5. Enrichers may attach provenance-tagged findings to results; plugins communicate through `IPluginContext.Events`.

                ## Built-in plugin
                AIO.Core automatically loads the built-in plugin `aio.core`. It is trusted and contributes:
                - Capability `aio.guide.explain` - explains any AIO MCP topic or answers how-to questions.
                - Capability `aio.plugin.create` - scaffolds a new (optionally empty) AIO MCP plugin project.
                - Capability `aio.plugin.test` - builds and smoke-tests a plugin locally in dev mode.
                - Capability `aio.plugin.official.search` - internal host-only search of the official
                  `aio-mcp` GitHub organisation plugin repositories; pulls READMEs, extracts installation
                  commands and prompts the model to ask the user whether they want to use any official plugins.
                - Skills: `aio-plugin-authoring`, `aio-plugin-capabilities`, `aio-plugin-extensions`,
                  `aio-plugin-testing`, `aio-plugin-publishing`, `aio-platform-guide`, and internal
                  `aio-official-plugins` (official plugin discovery, consent and install flow).
                - Categories: `aio.plugin-development`, `aio.platform-help`, and `aio.official-plugins`.

                ## Quick start for a new plugin
                Call `aio.plugin.create` with `{ "path": "plugins/my-plugin", "template": "empty" }`, then
                `aio.plugin.test` with `{ "path": "plugins/my-plugin" }`. Or read topic `plugin-project` for
                the manual steps.
                """),
            new GuideTopic(
                Id: "task-discovery",
                Title: "Task Triage, Plugin Discovery & Binding Tool Shortlist",
                Summary: "How to classify the user's task type, discover plugins organically from the goal, build a conservative binding tool shortlist, resolve capability/skill/plugin/project dependencies, follow the hotPath and amend the shortlist explicitly.",
                Aliases: ["task-triage", "goal-analysis", "plugin-discovery", "tool-shortlist", "shortlist", "dependencies", "dependency-discovery", "hot-path", "hotpath"],
                Tags: ["task", "goal", "triage", "discovery", "plugins", "shortlist", "dependencies", "hotpath", "workflow"],
                RelatedTopics: ["overview", "mcp-tools", "workflow-stages", "capabilities", "skills"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-platform-guide", "aio-plugin-authoring", "aio-plugin-capabilities"],
                Content: """
                # Task Triage, Plugin Discovery & Binding Tool Shortlist

                AIO MCP is designed so the model discovers plugins organically from the user's goal, then
                commits to a small, relevant, dependency-aware set of tools before doing the work.

                ## 1. Classify goal and task type first
                1. Restate the user's concrete goal in one sentence using the chat plus real project context.
                2. Call `search_task_categories` with 2-6 goal keywords and inspect the best matches with
                   `get_task_category`. Pass the chosen category id/name as `task_type` to `prepare_task`.
                3. If two task types are genuinely ambiguous and the choice changes which tools you use, ask
                   the user one concise question with concrete options and a recommended default. Otherwise
                   state your assumption and proceed. Ask only for details not covered by project context,
                   skills, procedures or `aio.guide.explain`.

                ## 2. Research the problem and discover plugins organically (never guess ids)
                Before planning, explicitly ask: **"What installed plugins/capabilities could solve this
                task?"** Think about useful helpers (inspect, transform, validate, enrich), not only
                strict must-have dependencies. Then search outward:
                - `search_task_categories` -> `get_task_category` shows aggregated capabilities, skills and
                  contributing plugins for a task type.
                - `search_capabilities` with the user's verb + object (plus `category`, `input_type` or
                  `output_type` when known) -> `get_capability` for input schema, availability and
                  `Requires` / `OptionalRequires` dependency metadata.
                - `search_skills` with the goal/task type/capability/file type -> `load_skill` relevant skills.
                - `get_project_context(refresh=true)` for actual languages, frameworks, build systems,
                  dependencies, tests and conventions.
                - `get_plugin_information` only after search results give you a `pluginId`.
                - If installed plugins do not cover a useful capability, load the internal host-only skill
                  `aio-official-plugins` and call `aio.plugin.official.search` to search official `aio-mcp`
                  GitHub plugins (READMEs + install commands); ask the user whether they would like to use
                  any official plugin before installing or trusting it. Official plugin discovery exists
                  only in built-in `aio.core`, never for third-party plugins.
                Core's deterministic scorer expands goal synonyms (for example bug -> fix/error/debug) and
                splits camelCase/identifier tokens, so natural-language queries match plugin metadata that
                uses different wording.

                ## 3. Round up tools conservatively
                Select a small, high-confidence shortlist before executing anything:
                - normally 1-6 capabilities, only their required dependency closure, and 1-3 skills
                  (coding tasks still require at least two relevant skills, including detected languages);
                - prefer specific capabilities; exclude weak, duplicate, irrelevant or permission-blocked
                  capabilities and anything whose required dependencies are unavailable;
                - never select every search hit or preload the whole catalogue.

                ## 4. Bind the shortlist with prepare_task
                ```json
                {
                  "description": "<full goal + key constraints from the user>",
                  "context": "<relevant chat facts/constraints>",
                  "task_type": "<category id or name>",
                  "tool_shortlist": ["plugin.capability.a", "plugin.capability.b"],
                  "shortlist_skills": ["skill-id"]
                }
                ```
                - `tool_shortlist` is optional; when omitted, Core auto-selects conservatively from the
                  chat. Explicit shortlists are still validated and expanded with required dependencies.
                - `prepare_task` returns:
                  - `taskUnderstanding`: goal, inferred/requested task types, confidence, keywords,
                    expanded synonyms, assumptions, stack signals and clarification (only when needed);
                  - `toolShortlist`: the binding capabilities/skills/plugins and policy text;
                  - `hotPath`: ordered steps (`load_skill`, `execute_capability`, `verify`, optional
                    `clarify`) with dependencies and mutating stage requirements;
                  - `dependencies`: capability dependencies, skill load order, plugin dependencies,
                    missing capabilities/plugins, unavailable capabilities with missing permissions,
                    and relevant existing project dependencies matched from the chat;
                  - `categories`, `capabilities`, `skills`, `suggestedWorkflow`, `nextActions`.

                ## 5. Abide by the shortlist (binding contract)
                - Execute only capabilities in `toolShortlist`, in `hotPath`/`suggestedWorkflow` dependency
                  order; load shortlisted skills first.
                - `aio.guide.explain` is always allowed for knowledge-first answers.
                - Executing any other capability is blocked with `tool_shortlist_deviation`.
                - If the goal truly requires another capability, amend first:
                  ```json
                  {
                    "summary": "Need capability X because ...",
                    "event": "tool_shortlist_amendment",
                    "details": {
                      "toolShortlistAdd": ["capability.id"],
                      "reason": "why it is required"
                    }
                  }
                  ```
                  `toolShortlistRemove` and `toolShortlistSet` also work. Added capabilities
                  automatically bring their required `Requires` dependency closure.
                - On scope change, record `check_in` with `event="scope_change"` and amend the shortlist.

                ## 6. AIO-MCP-first tool priority
                Use AIO MCP tools/capabilities (and CodeIntelligence) before generic shell/file/web tools
                for discovery, goal analysis, dependencies, source understanding, edits, execution and
                validation. Generic tools are only for genuine gaps or build/test/script commands not
                covered by a capability; record the gap via `check_in`.

                ## 7. Forgiving API and "Did you mean"
                - Argument names are forgiving: snake_case, camelCase, kebab-case and common aliases are
                  accepted (for example `capability_id` / `capabilityId` / `capability` / `id`; `description`
                  / `goal` / `message`; `arguments` / `args` / `parameters`).
                - `execute_capability` accepts `arguments` as a JSON object or a JSON object string.
                - Unknown identifiers return `suggestions` plus a `"Did you mean ...?"` message; zero-result
                  searches include suggestions. Use those suggestions instead of guessing new ids.
                """),
            new GuideTopic(
                Id: "official-plugins",
                Title: "Official AIO MCP Plugin Discovery (Host-Only)",
                Summary: "How the internal aio.core capability and skill search the official aio-mcp GitHub organisation for plugins, pull READMEs and installation instructions, and ask the user whether they want to use/install any official plugins.",
                Aliases: ["official-plugin-search", "official-plugins", "plugin-catalog", "aio-plugins", "install-official-plugin", "aio-official-plugins"],
                Tags: ["official", "plugins", "github", "readme", "install", "catalog", "discovery", "internal", "host-only"],
                RelatedTopics: ["task-discovery", "mcp-tools", "plugin-project", "installing-plugins"],
                RelatedCapabilities: ["aio.plugin.official.search", "aio.guide.explain", "aio.plugin.test"],
                RelatedSkills: ["aio-official-plugins", "aio-platform-guide", "aio-plugin-publishing"],
                Content: """
                # Official AIO MCP Plugin Discovery (Host-Only)

                AIO MCP's built-in `aio.core` plugin ships an internal capability
                `aio.plugin.official.search` and internal skill `aio-official-plugins` that search only the
                official `aio-mcp` GitHub organisation for plugin repositories, pull each README and extract
                installation instructions (for example `aio-mcp install nuget:... --grant --trust`).

                ## Host-only guarantee
                - The capability and skill are contributed only by built-in `aio.core`; they are not an SDK
                  extension point and never exist for third-party plugins.
                - Third-party plugins cannot register capability ids under `aio.plugin.official.*`, skill ids
                  with the `aio-official-` prefix, or the reserved `aio.official-plugins` category; validation
                  rejects such contributions (`plugin_contribution_invalid`).
                - The search is hard-wired to `https://api.github.com/orgs/aio-mcp/...`; arbitrary URLs/owners
                  are rejected. READMEs/cache live in aio.core plugin storage and GitHub tokens are never returned.

                ## How to use during research
                1. Ask: "What installed plugins/capabilities could solve this task?"
                2. If installed plugins do not cover a useful need, load the internal skill with
                   `load_skill` (`skill_id: "aio-official-plugins"`) and/or execute:
                   ```json
                   {
                     "capability_id": "aio.plugin.official.search",
                     "arguments": { "query": "C# code intelligence symbols diagnostics", "limit": 5 }
                   }
                   ```
                   Or inspect one official repository and its README:
                   ```json
                   { "repo": "code-intelligence", "include_readme": true }
                   ```
                3. Show the best matches (repo, purpose, why it fits, README install commands, docs link).
                4. **Ask the user:** "Would you like to use/install any of these official aio-mcp plugins?"
                   Present concrete options with install commands. Never run an install or `--grant`/`--trust`
                   without explicit consent.
                5. On confirmation, run/show the README install command, ask the user to restart/reconnect the
                   MCP client, verify with `get_plugin_information`/`search_capabilities`/`search_skills`, then
                   amend the prepared tool shortlist (`check_in` event `tool_shortlist_amendment`) if needed.

                ## Capability arguments and result
                - `query`: goal/task keywords; `topic`/`tag`: optional topic filter; `repo`: exact official
                  repo name or `aio-mcp/<name>`; `limit` (default 5), `offset`, `include_readme`, `refresh`,
                  `timeout_ms`.
                - Results include `owner: "aio-mcp"`, `officialOnly: true`, `candidates` with repo metadata,
                  `summary`, `readmeExcerpt`, `installCommands`, `nugetPackages`, `docsLinks`, `score`,
                  `reasons`; `include_readme` adds the full README. `guidance` includes the user-consent prompt,
                  install rules and post-install verification steps.
                - Caching: default 6 hours via `officialPluginCacheMinutes`; optional `githubToken` plugin
                  setting or `GITHUB_TOKEN`/`GH_TOKEN` environment variable raises GitHub API limits.

                ## Safety and consent
                - Only present official `aio-mcp` repositories; never claim a third-party repo is official.
                - Ask before installing, granting permissions or trusting plugin skills; explain `--grant` and
                  `--trust` implications.
                - After install, verify plugin state/capabilities before using new capabilities in the task.
                """),
            new GuideTopic(
                Id: "cli",
                Title: "CLI Commands & Options",
                Summary: "Every aio-mcp command: serve, dev/--dev/--this development commands, install references, version and help.",
                Aliases: ["command-line", "commands", "options", "serve", "dev-commands"],
                Tags: ["cli", "commands", "install", "dev", "serve", "options"],
                RelatedTopics: ["mcp-tools", "testing-plugins", "installing-plugins"],
                RelatedCapabilities: ["aio.plugin.test", "aio.plugin.create"],
                RelatedSkills: ["aio-platform-guide", "aio-plugin-testing"],
                Content: """
                # CLI Commands & Options

                ## Start the MCP server (default)
                ```bash
                aio-mcp                         # stdio MCP server, current directory is project root
                aio-mcp serve --project ./my-app --home /tmp/aio-home --plugin ./my-plugin/Source
                aio-mcp --project ./my-app      # flags alone imply serve
                ```
                Flags: `--project <dir>` (project root), `--home <dir>` (override `~/.aiomcp`, also `AIO_MCP_HOME`), `--plugin <path>` (repeatable local development plugin path; takes precedence over installed plugins with same id).

                ## Version and help
                ```bash
                aio-mcp --version               # or -v / version
                aio-mcp --help                  # or -h / help
                ```

                ## Development mode (load a local plugin without installing it)
                `--dev` (alias `--this`) loads the current directory as a plugin and runs a dev command. `dev <plugin-path>` loads an explicit plugin path. With no dev command, it starts the MCP server with that plugin loaded.

                ```bash
                aio-mcp --dev list-actions [--tag <tag>] [--full]
                aio-mcp --dev list-capabilities [--tag <tag>] [--full]
                aio-mcp --dev call-action <capability-id-or-mcp-tool> '<json-arguments>'
                aio-mcp --dev call-capability <capability-id> '<json-arguments>'
                aio-mcp --dev serve

                aio-mcp dev ./plugins/my-plugin list-actions --project ./sample-app
                aio-mcp dev ./plugins/my-plugin call-capability my.plugin.echo '{"text":"hi"}'
                ```
                Dev commands accept `--project`, `--home`, repeatable `--plugin`, `--tag`, `--full`.
                `list-actions` / `list-capabilities` print JSON (plugins, actions/capabilities, diagnostics).
                `call-action` invokes a capability or an MCP tool through the server pipeline; `call-capability` runs through the execution pipeline.

                ## Install plugins
                ```bash
                aio-mcp install ./plugins/my-plugin/bin/Release/net10.0 --grant --trust
                aio-mcp install ./path/aio.plugin.json --grant --trust
                aio-mcp install local:/abs/path/to/output --grant --trust
                aio-mcp install nuget:Acme.Tools@1.2.0 --grant --trust
                aio-mcp install github:acme/aio-tools@v1.2.0 --grant --trust
                aio-mcp install git:https://github.com/acme/aio-tools.git@main --grant --trust
                aio-mcp install github:acme/aio-plugins@main#plugins/code-intelligence --grant --trust
                ```
                Options: `--grant` grants declared manifest permissions; `--trust` marks plugin/skills trusted; `--home <dir>` targets another home. Installing the same plugin id replaces the previous install.

                ## Environment variables
                - `AIO_MCP_HOME` - override `~/.aiomcp` storage root when `--home` is not passed.
                - `AIO_MCP_STAGE_HOME` - override the `~/.aio-mcp` directory used for `stages.json`.
                """),
            new GuideTopic(
                Id: "mcp-tools",
                Title: "Core MCP Tools & Resources",
                Summary: "The 24 built-in MCP tools, discovery narrowing rules, resources aio://..., and how the model should call them.",
                Aliases: ["tools", "core-tools", "resources", "mcp-api", "protocol"],
                Tags: ["mcp", "tools", "resources", "discovery", "execution"],
                RelatedTopics: ["workflow-stages", "execution", "overview"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.test"],
                RelatedSkills: ["aio-platform-guide"],
                Content: """
                # Core MCP Tools & Resources

                AIO MCP exposes a small fixed set of core MCP tools. Plugin capabilities are invoked generically, so the tool list does not grow with plugins.

                ## Discovery tools
                - `search_task_categories` - requires `query` or `tags`; returns compact categories with capability/skill counts.
                - `get_task_category` - `category_id`; expands a category's capabilities, skills, related categories and plugins.
                - `search_capabilities` - requires at least one of `query`, `tags`, `category`, `input_type`, `output_type`, `plugin_id`; supports `limit` (1..25, default 5) and `offset`.
                - `get_capability` - `capability_id`; returns full descriptor, inputSchema, permission evaluation, plugin info and matching enrichers.
                - `search_skills` - requires `query`, `category`, `capability`, `file_type` or `tag`; compact ranked results.
                - `load_skill` - `skill_id`; resolves dependencies, returns full instructions, examples, workflow guidance and trust warnings.
                - `unload_skill` - `skill_id`; removes from session.
                - `get_plugin_information` - `plugin_id`; manifest, state, permissions, contribution counts, diagnostics.
                - `get_project_context` - optional `refresh: true`; returns cached project snapshot plus workflow state.
                - `search_file_types` - requires `query`, `extension`, `category` or `plugin_id`.
                - `detect_file_type` - `path`; detects by content signature then extension.
                - `get_file_handlers` - `file_type_id` or `path`; optional `operation`.
                - `execute_file_handler` - `path`, optional `handler_id`, `operation` (default `inspect`), `options`, `timeout_ms`.

                ## Planning & workflow tools
                - `prepare_task` - `description`, optional `context`, `stack` (new/empty projects), `task_type`/`task_types`, explicit `tool_shortlist` and `shortlist_skills`, `max_capabilities` (default 8), `max_skills` (default 3); starts a task lifecycle, runs goal/task-type/dependency analysis and returns `taskUnderstanding`, `toolShortlist`, `hotPath`, `dependencies`, `categories`, `capabilities`, `skills` and `suggestedWorkflow`. The shortlist is binding for `execute_capability` (except `aio.guide.explain`) until amended with `check_in`.
                - `get_stage` - returns active stage instruction/considerations, all stages, gate status, missing requirements and evidence.
                - `set_stage` - `{"stage":"plan"}` or `{"action":"next"|"previous"|"reset"}`; forward skipping and unmet gates are blocked.
                - `check_in` - required `summary`, optional `event`, `details`; records coordination evidence for the current stage. Shortlist amendments use event `tool_shortlist_amendment` with `details`: `toolShortlistAdd`, `toolShortlistRemove`, `toolShortlistSet`, `reason`.

                ## Execution tools
                - `execute_capability` (alias `invoke_capability`) - `capability_id`, optional `arguments`, `task_id`, `async`, `wait_ms`, `timeout_ms`.
                - `get_execution_status` - `execution_id`; compact status/progress/timing/result reference.
                - `get_execution_result` - `execution_id`, optional `inline`.
                - `cancel_execution` - `execution_id`.
                - `inspect_execution` - `execution_id`; full trace, timeline, shared state, enrichments and snapshots.
                - `get_platform_status` - runtime/storage/project/plugins/registries/loaded skills/stage/workflow/recent executions/diagnostics.

                ## Built-in resources (`resources/list`, `resources/read`)
                - `aio://instructions` - dynamic model instructions (lifecycle contract, active stage, project profile, skills).
                - `aio://stages` - full stage definitions and current stage.
                - `aio://workflow` - authoritative workflow gate state and evidence.
                - `aio://project/context` - cached project intelligence and plugin contributions.
                - `aio://catalog/categories`, `aio://catalog/capabilities`, `aio://catalog/skills`, `aio://catalog/file-types`.
                - `aio://plugins` - plugin manifests, states, trust and diagnostics.
                - `aio://executions/recent`, `aio://executions/{id}`, `aio://executions/{id}/result`, `aio://results/{id}`.

                ## Rules
                - Unfiltered catalogue listings are rejected with `narrowing_required`; always pass at least one narrowing filter.
                - Tool failures use stable error codes such as `invalid_arguments`, `capability_not_found`, `permission_denied`, `workflow_stage_blocked`.
                """),
            new GuideTopic(
                Id: "workflow-stages",
                Title: "Mandatory Workflow Stages & Gates",
                Summary: "How research -> plan -> implement -> validate -> deliver works, what prepare_task/get_project_context/check_in/set_stage require, and mutation blocking.",
                Aliases: ["workflow", "stages", "gates", "lifecycle-gates", "check-in"],
                Tags: ["workflow", "stages", "gates", "research", "plan", "implement", "validate", "deliver"],
                RelatedTopics: ["mcp-tools", "project-context", "skills"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-platform-guide"],
                Content: """
                # Mandatory Workflow Stages & Gates

                AIO MCP coordinates coding work through gated stages. The default sequence is:
                `research -> plan -> implement -> validate -> deliver`.

                Stage definitions live in `~/.aio-mcp/stages.json` (or `AIO_MCP_STAGE_HOME/stages.json`) and can be overridden per project by `.aio-mcp.json` at the project root. JSON with comments and trailing commas is accepted. Project overrides merge by `stageName`: matching stages replace only supplied fields; new stage names append.

                Each stage has `stageName`, `instruction`, and `considerations`.

                ## Required sequence for coding tasks
                1. Call `get_stage` to see the active stage, instruction, workflow gates and missing requirements.
                2. Classify the goal/task type and discover plugins organically: `search_task_categories` -> `get_task_category`, `search_capabilities` -> `get_capability`, `search_skills` -> `load_skill`. Think about which small conservative set of tools you need (plus required dependencies).
                3. Start every task with `prepare_task`:
                   - `description` (required, full goal + constraints from the chat)
                   - `task_type` (inferred category id/name; strongly recommended)
                   - `tool_shortlist` and `shortlist_skills` (your selected conservative shortlist; Core validates and expands dependencies)
                   - `stack` only for new/empty projects, e.g. `{"languages":["csharp"],"frameworks":[".NET 10"],"buildSystems":["dotnet"],"runtimeAndSdk":["SDK 10"]}`
                   - optional `context`, `max_capabilities` (default 8), `max_skills` (default 3)
                4. Call `get_project_context` (optionally `refresh: true`) to establish actual languages, frameworks, SDK/runtime versions, build systems and conventions. Never infer language from wording alone.
                5. Run `search_skills` for detected languages/task domains if not already done, then `load_skill` at least two relevant skills when available (including at least one for every detected language).
                6. Record `check_in` for the current stage (`summary` required, optional `event` and `details`).
                7. Advance with `set_stage` (`{"action":"next"}` or `{"stage":"plan"}`) once requirements are met.
                8. Execute only the binding `toolShortlist` capabilities in `hotPath`/`suggestedWorkflow` order; amend via `check_in` event `tool_shortlist_amendment` before using an unlisted capability (except `aio.guide.explain`).
                9. Repeat discovery/check-in for the next stage. Before planning completion, record a plan check-in; before validation/implementation completion record verification evidence.

                ## Gate rules
                - `set_stage next` is blocked if any current-stage requirement is unmet (`stage_requirements_unmet`), the task was not prepared, context wasn't inspected, stack wasn't identified, skills weren't discovered/loaded, or no check-in exists for the current stage.
                - Forward skipping stages is blocked (`stage_skip_blocked`).
                - Executing a capability outside the prepared `toolShortlist` is blocked (`tool_shortlist_deviation`) unless it is required by a shortlisted capability or is `aio.guide.explain`. Amend first through `check_in` with `details.toolShortlistAdd` and a reason.
                - Capabilities tagged `file.write` or `code.edit` (and `codeintelligence.code.edit`) are blocked during research/plan (`workflow_stage_blocked`) and require a prepared task (`workflow_task_required`). `aio.plugin.create` is tagged `file.write`, so it runs only once the workflow reaches implementation (or another stage that allows mutation: implement, implementation, development, develop, validate, validation, verification, deliver, delivery, completion).
                - `prepare_task` always resets the lifecycle to the first stage, so a new task cannot inherit earlier implementation authority.
                - Fallback to generic shell/file tools only for builds/tests/scripts or when no AIO MCP capability exists; record the limitation with `check_in`.

                ## Configuration format
                ```json
                {
                  "stages": [
                    {
                      "stageName": "research",
                      "instruction": "Understand the goal and inspect project context before acting.",
                      "considerations": ["Restate the goal and success criteria.", "Discover capabilities and skills."]
                    }
                  ]
                }
                ```
                A file may also contain a single stage object or a bare array of stage objects.
                """),
            new GuideTopic(
                Id: "plugin-project",
                Title: "Create an Empty Plugin Project",
                Summary: "Step-by-step creation of a new AIO MCP plugin project, using aio.plugin.create or manual dotnet commands, including csproj, manifest and plugin class.",
                Aliases: ["plugin-creation", "new-plugin", "scaffold", "empty-project", "create-project", "project-create"],
                Tags: ["plugin", "create", "scaffold", "empty", "project", "dotnet", "getting-started"],
                RelatedTopics: ["manifest", "sdk", "capabilities", "testing-plugins"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test", "aio.guide.explain"],
                RelatedSkills: ["aio-plugin-authoring", "aio-plugin-testing"],
                Content: """
                # Create an Empty Plugin Project

                ## Fast path with the built-in capability
                Once in an implementation-capable workflow stage, call `aio.plugin.create`:
                ```json
                {
                  "path": "plugins/acme.tools",
                  "name": "Acme.Tools",
                  "plugin_id": "acme.tools",
                  "template": "empty"
                }
                ```
                `template` accepts `empty` (default: manifest, csproj, plugin class, README) or `sample`
                (also adds a working capability, skill and category). Optional arguments: `namespace`,
                `plugin_class`, `description`, `publisher`, `version`, `permissions` (e.g.
                `["FileSystemRead"]`), `overwrite` (default false).

                The capability writes files under the project root and returns the file list and next
                commands. Then call `aio.plugin.test` with `{"path":"plugins/acme.tools"}`.

                ## Manual creation
                ```bash
                mkdir -p plugins/acme.tools && cd plugins/acme.tools
                dotnet new classlib -n Acme.Tools
                # or create Acme.Tools.csproj manually
                dotnet add package AIO.Sdk
                ```

                `Acme.Tools.csproj`:
                ```xml
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <RootNamespace>Acme.Tools</RootNamespace>
                    <AssemblyName>Acme.Tools</AssemblyName>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="AIO.Sdk" Version="1.0.0" />
                  </ItemGroup>
                  <ItemGroup>
                    <None Include="aio.plugin.json" CopyToOutputDirectory="PreserveNewest" />
                  </ItemGroup>
                </Project>
                ```
                Use the current `AIO.Sdk` package version from NuGet (the SDK contract version is `1.0.0`).

                `aio.plugin.json`:
                ```json
                {
                  "id": "acme.tools",
                  "name": "Acme Tools",
                  "version": "1.0.0",
                  "description": "Example AIO MCP plugin.",
                  "publisher": "Acme",
                  "sdkVersion": "1.0.0",
                  "entryAssembly": "Acme.Tools.dll",
                  "entryType": "Acme.Tools.AcmePlugin",
                  "permissions": []
                }
                ```

                `AcmePlugin.cs`:
                ```csharp
                using AIO.Sdk;

                namespace Acme.Tools;

                public sealed class AcmePlugin : IAioPlugin
                {
                    public void Configure(IPluginBuilder builder)
                    {
                        // Register capabilities, skills, categories, handlers, enrichers, tools, resources.
                    }
                }
                ```

                ## Build and test locally without installing
                ```bash
                dotnet build -c Release
                aio-mcp dev ./bin/Release/net10.0 list-actions --project /path/to/sample-app
                aio-mcp --dev list-actions --home /tmp/aio-test-home
                ```
                `--dev` inside the plugin directory loads `bin/*/net10.0` automatically. See topic
                `testing-plugins`.

                ## Install
                ```bash
                aio-mcp install ./bin/Release/net10.0 --grant --trust
                ```
                Restart the MCP client or reconnect the server. Plugin files live in
                `~/.aiomcp/extensions/{plugin-id}/{version}/`.
                """),
            new GuideTopic(
                Id: "manifest",
                Title: "aio.plugin.json Manifest Reference",
                Summary: "Every manifest field, identifier rules, SDK compatibility, entry assembly/type resolution, permissions, dependencies and contributions.",
                Aliases: ["plugin-manifest", "manifest-reference", "aio.plugin.json"],
                Tags: ["manifest", "configuration", "json", "plugin", "sdk"],
                RelatedTopics: ["plugin-project", "permissions", "installing-plugins", "sdk"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-plugin-authoring", "aio-plugin-publishing"],
                Content: """
                # aio.plugin.json Manifest Reference

                The manifest sits next to the compiled entry assembly (copy it to build output with
                `<None Include="aio.plugin.json" CopyToOutputDirectory="PreserveNewest" />`).

                ```json
                {
                  "id": "acme.tools",
                  "name": "Acme Tools",
                  "version": "1.0.0",
                  "description": "Short description.",
                  "publisher": "Acme",
                  "sdkVersion": "1.0.0",
                  "entryAssembly": "Acme.Tools.dll",
                  "entryType": "Acme.Tools.AcmePlugin",
                  "dependencies": [
                    { "id": "other.plugin", "version": ">=1.0.0", "optional": false }
                  ],
                  "permissions": ["FileSystemRead", "FileSystemWrite"],
                  "contributions": {
                    "capabilities": ["acme.tools.echo"],
                    "skills": ["acme-tools-guide"],
                    "categories": ["acme.tools"],
                    "fileTypes": [],
                    "fileHandlers": [],
                    "enrichers": [],
                    "contextProviders": [],
                    "tools": [],
                    "resources": []
                  },
                  "configurationSchema": { "type": "object", "properties": {} },
                  "homepage": "https://example.com"
                }
                ```

                ## Fields
                - `id` (required): unique plugin id. Only ASCII letters, digits, `.`, `-`, `_`; `..` is rejected. Used as a directory name and permission key. `aio.core` is reserved by the host.
                - `name`: display name (falls back to id).
                - `version`: plugin semantic version (default `1.0.0`).
                - `description`, `publisher`, `homepage`.
                - `sdkVersion`: minimum AIO SDK contract version. Must share the host SDK major version (currently `1.x`) and not be newer than host `1.0.0`.
                - `entryAssembly`: DLL filename or relative path inside the manifest directory. If omitted, inferred from the manifest filename (`foo.plugin.json` -> `foo.dll`) unless the stem is `aio` or `plugin`, in which case the directory must contain exactly one non-SDK DLL.
                - `entryType`: full type name of the `IAioPlugin` implementation. Optional if assembly contains a discoverable implementation.
                - `dependencies`: ordered list of `{ id, version, optional }`. Version constraints accept wildcards or minimum bounds such as `*`, `>=1.2.0`, `^2.0.0`. Required dependencies must be installed, enabled and loaded first; missing/disabled/failed dependencies mark the plugin failed (`dependency_missing`, `dependency_disabled`, `dependency_failed`, `dependency_version`).
                - `permissions`: list of permission names from `AioPermission`: `FileSystemRead`, `FileSystemWrite`, `GitRead`, `GitWrite`, `NetworkAccess`, `ProcessExecution`, `ProjectConfigurationWrite`, `ModelExecution`, `RemoteCompute`. Unknown names produce `unknown_permission` warnings.
                - `contributions`: documentation/diagnostic counts only; actual registration happens in `Configure`. Keep it in sync for clarity.
                - `configurationSchema`: optional JSON schema describing plugin settings shown in plugin info.
                - Extra unknown top-level fields are preserved in extension data.

                ## Validation and compatibility
                - Invalid JSON or missing entry assembly -> `manifest_invalid`.
                - SDK major mismatch or newer than host -> `sdk_incompatible`.
                - Duplicate ids: highest version is kept and shadowed entries produce `duplicate_plugin`.
                - The manifest must be next to the DLL in the installed/dev payload directory.
                """),
            new GuideTopic(
                Id: "sdk",
                Title: "AIO.Sdk API Reference",
                Summary: "Every SDK contract: IAioPlugin, lifecycle, builder, plugin context/storage/logger, capabilities, skills, categories, files, enrichers, context providers, tools, resources and events.",
                Aliases: ["api", "sdk-reference", "contracts", "IPluginBuilder", "IPluginContext"],
                Tags: ["sdk", "api", "reference", "csharp", "dotnet", "contracts"],
                RelatedTopics: ["capabilities", "skills", "extensions", "events", "lifecycle"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.create"],
                RelatedSkills: ["aio-plugin-authoring", "aio-plugin-capabilities", "aio-plugin-extensions"],
                Content: """
                # AIO.Sdk API Reference

                Namespaces:
                - `AIO.Sdk` - `IAioPlugin`, `IAioPluginLifecycle`, `IPluginBuilder`, `IPluginContext`, `IPluginStorage`, `IPluginLogger`, `AioJson`, `AioPermission`, `AioSdkInfo`.
                - `AIO.Sdk.Capabilities` - `ICapability`, `CapabilityDescriptor`, `CapabilityInvocation`, `CapabilityHandler`, `CapabilityResult`.
                - `AIO.Sdk.Skills` - `ISkillProvider`, `SkillDescriptor`, `SkillReference`.
                - `AIO.Sdk.Categories` - `ITaskCategoryProvider`, `TaskCategoryDescriptor`.
                - `AIO.Sdk.Files` - `IFileTypeProvider`, `FileTypeDescriptor`, `FileSignature`, `IFileHandler`, `FileHandlerDescriptor`, `FileHandlerRequest`, `FileHandlerResult`.
                - `AIO.Sdk.Enrichment` - `IEnricher`, `EnrichmentProviderDescriptor`, `EnrichmentContext`, `EnrichmentContribution`, `EnrichmentFinding`.
                - `AIO.Sdk.Context` - `IContextProvider`, `ContextProviderDescriptor`, `ProjectContextRequest`.
                - `AIO.Sdk.Tools` - `IToolProvider`, `ToolDescriptor`, `ToolCallContext`, `IResourceProvider`, `ResourceDescriptor`, `ResourceContent`.
                - `AIO.Sdk.Execution` - `IProjectContext`, `IExecutionContext`.
                - `AIO.Sdk.Eventing` - `AioEvent`, `IEventBus`, `AioEventBus`, `InMemoryEventBus`, `PluginLifecycleEvent`, `CodeGenerationEvent` is in a plugin SDK.
                - `AIO.Sdk.Installation` - plugin install result models.

                ## Entry point
                ```csharp
                public interface IAioPlugin
                {
                    void Configure(IPluginBuilder builder);
                }
                ```
                Optional lifecycle:
                ```csharp
                public interface IAioPluginLifecycle
                {
                    Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken);
                    Task ActivateAsync(CancellationToken cancellationToken);
                    Task DeactivateAsync(CancellationToken cancellationToken);
                }
                ```

                ## IPluginBuilder registration methods
                - `AddCategory(TaskCategoryDescriptor)` / `AddCategory<T>()`
                - `AddCapability(CapabilityDescriptor, CapabilityHandler)` / `AddCapability<T>()`
                - `AddFileType(FileTypeDescriptor)` / `AddFileType<T>()`
                - `AddFileHandler(FileHandlerDescriptor, FileHandler)` / `AddFileHandler<T>()`
                - `AddSkill(SkillDescriptor)` / `AddSkill<T>()`
                - `AddEnricher(EnrichmentProviderDescriptor, EnrichmentHandler)` / `AddEnricher<T>()`
                - `AddContextProvider(ContextProviderDescriptor, ContextProviderHandler)` / `AddContextProvider<T>()`
                - `AddTool(ToolDescriptor, ToolHandler)` / `AddTool<T>()`
                - `AddResource(ResourceDescriptor, ResourceHandler)` / `AddResource<T>()`

                Generic overloads require a public parameterless constructor.

                ## IPluginContext
                ```csharp
                public interface IPluginContext
                {
                    string PluginId { get; }
                    IPluginStorage Storage { get; }
                    IPluginLogger Logger { get; }
                    IProjectContext Project { get; }
                    JsonElement Configuration { get; }
                    IEventBus Events { get; }
                    bool HasPermission(AioPermission permission);
                }
                ```
                - `Storage`: isolated under `~/.aiomcp/plugins/{plugin-id}/`; `GetPath` and methods reject paths escaping root. Async read/write text/bytes/JSON, `Exists`, `EnumerateFiles`, `Delete`.
                - `Project`: `RootPath`, `Name`, `ConfigPath`, `ResolvePath(path)` (project-confined), `IsPathWithinProject(path)`.
                - `Configuration`: global plugin settings deep-merged with project settings (fresh clone per access).
                - `Events`: shared process-wide event bus. See topic `events`.
                - `HasPermission`: checks effective granted permissions.

                ## JSON helpers
                `AioJson.Options` (camelCase, case-insensitive, omit nulls, string enums), `AioJson.IndentedOptions`,
                `AioJson.EmptyObject()`, `AioJson.FromObject(object)` to convert objects to `JsonElement`.
                """),
            new GuideTopic(
                Id: "capabilities",
                Title: "Authoring Capabilities",
                Summary: "How to write, register, expose, test and compose deterministic capabilities with descriptors, JSON schemas, handlers, permissions, results and child invocations.",
                Aliases: ["capability", "capability-authoring", "ICapability", "execute-capability"],
                Tags: ["capability", "authoring", "handler", "schema", "composition", "csharp"],
                RelatedTopics: ["sdk", "skills", "categories", "permissions", "execution"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test", "aio.guide.explain"],
                RelatedSkills: ["aio-plugin-capabilities", "aio-plugin-authoring"],
                Content: """
                # Authoring Capabilities

                A capability describes *what* the platform can do and executes deterministically.

                ## Interface
                ```csharp
                public interface ICapability
                {
                    CapabilityDescriptor Describe();
                    Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken);
                }
                ```

                ## Descriptor
                ```csharp
                public sealed record CapabilityDescriptor
                {
                    public required string Id { get; init; }
                    public required string Name { get; init; }
                    public string Description { get; init; }
                    public IReadOnlyList<string> Tags { get; init; }
                    public IReadOnlyList<string> Categories { get; init; }
                    public IReadOnlyList<string> Inputs { get; init; }
                    public IReadOnlyList<string> Outputs { get; init; }
                    public IReadOnlyList<string> Requires { get; init; }
                    public IReadOnlyList<string> OptionalRequires { get; init; }
                    public IReadOnlyList<string> Skills { get; init; }
                    public IReadOnlyList<string> ExecutionModes { get; init; }
                    public IReadOnlyList<AioPermission> Permissions { get; init; }
                    public JsonObject? ResourceRequirements { get; init; }
                    public string Version { get; init; }
                    public JsonNode? InputSchema { get; init; }
                    public JsonNode? OutputSchema { get; init; }
                }
                ```
                Guidelines:
                - Use a namespaced id such as `acme.text.word-count`.
                - Give concrete tags (e.g. `file.parse`, `text.analyze`); tags `file.write` or `code.edit` cause workflow mutation gating.
                - `Categories` must match registered/contributed task categories so discovery connects them.
                - `InputSchema` is a JSON Schema object; the MCP client sees it when `get_capability` is called.
                - Declare every permission in `Permissions` AND in the manifest `permissions`; both must be granted by policy.

                ## Handler example
                ```csharp
                public sealed class WordCountCapability : ICapability
                {
                    public CapabilityDescriptor Describe() => new()
                    {
                        Id = "acme.words.count",
                        Name = "Count Words",
                        Description = "Counts words and lines in a project text file.",
                        Tags = ["text.analyze", "file.read"],
                        Categories = ["acme.text"],
                        Inputs = ["file"],
                        Outputs = ["text-stats"],
                        Permissions = [AioPermission.FileSystemRead],
                        InputSchema = JsonNode.Parse("{\"type\":\"object\",\"required\":[\"path\"],\"properties\":{\"path\":{\"type\":\"string\",\"description\":\"Project-relative path.\"}}}")
                    };

                    public async Task<CapabilityResult> ExecuteAsync(
                        CapabilityInvocation invocation,
                        CancellationToken cancellationToken)
                    {
                        var path = invocation.GetStringArgument("path");
                        if (string.IsNullOrWhiteSpace(path))
                        {
                            return CapabilityResult.Fail("The 'path' argument is required.", "invalid_arguments");
                        }

                        try
                        {
                            var absolute = invocation.Services.Project.ResolvePath(path);
                            if (!File.Exists(absolute))
                            {
                                return CapabilityResult.Fail($"File '{path}' was not found.", "file_not_found");
                            }

                            var text = await File.ReadAllTextAsync(absolute, cancellationToken);
                            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                            return CapabilityResult.Ok(new { path, words });
                        }
                        catch (UnauthorizedAccessException ex)
                        {
                            return CapabilityResult.Fail(ex.Message, "path_outside_project");
                        }
                    }
                }
                ```

                ## Invocation helpers
                - `invocation.CapabilityId`, `invocation.ExecutionId`, `invocation.Arguments` (JsonElement)
                - `invocation.GetStringArgument("path")`
                - `invocation.TryGetArgument("options", out var value)`
                - `invocation.GetArguments<T>()` or `invocation.GetArguments<T>(options)`
                - `invocation.Services` (`IPluginContext`), `invocation.Execution` (`IExecutionContext`)

                ## Results
                - `CapabilityResult.Ok(output)` or `CapabilityResult.Ok(object)` with optional warnings.
                - `CapabilityResult.Fail(message, errorCode)` (default code `capability_failed`).
                - Use a stable `errorCode` like `invalid_arguments`, `file_not_found`, `path_outside_project`, `permission_denied`.

                ## Composition & shared state
                ```csharp
                var child = await invocation.Execution.InvokeAsync(
                    "acme.words.count",
                    AioJson.FromObject(new { path }),
                    cancellationToken);
                if (!child.Success) return CapabilityResult.Fail(child.Error ?? "Child failed", child.ErrorCode);

                invocation.Execution.SetValue("acme.words.last", child.Output?.DeepClone());
                invocation.Execution.ReportProgress(100, "Summary ready.");
                return CapabilityResult.Ok(new JsonObject { ["path"] = path, ["stats"] = child.Output?.DeepClone() });
                ```
                `TryGetValue`, `SnapshotValues`, `ReportProgress(percent, message)` are also available.

                ## Configuration, storage, events, logging
                - `invocation.Services.Configuration` for merged plugin settings.
                - `invocation.Services.Storage` for plugin data files.
                - `invocation.Services.Logger` (`Debug`, `Info`, `Warn`, `Error`).
                - `invocation.Services.Events.PublishAsync(new MyEvent { SourcePluginId = invocation.Services.PluginId, ... }, ct)`.

                ## Register and test
                ```csharp
                builder.AddCapability<WordCountCapability>();
                ```
                ```bash
                dotnet build -c Release
                aio-mcp dev ./bin/Release/net10.0 call-capability acme.words.count '{"path":"README.md"}'
                ```
                Capabilities become available over MCP through `execute_capability` / `invoke_capability`.
                """),
            new GuideTopic(
                Id: "skills",
                Title: "Authoring Skills",
                Summary: "How to write skill descriptors, instructions, dependencies, categories/file types, trust and load behavior for procedural model knowledge.",
                Aliases: ["skill", "skill-authoring", "ISkillProvider", "SkillDescriptor", "load-skill"],
                Tags: ["skill", "authoring", "instructions", "procedural", "discovery"],
                RelatedTopics: ["capabilities", "categories", "workflow-stages", "sdk"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.create"],
                RelatedSkills: ["aio-plugin-authoring", "aio-platform-guide"],
                Content: """
                # Authoring Skills

                Capabilities describe *what* the platform can do; skills describe *how and when* to use
                it. Skill instructions are loaded on demand via `load_skill` to keep context small.

                ## Interface and descriptor
                ```csharp
                public interface ISkillProvider { SkillDescriptor Describe(); }

                public sealed record SkillDescriptor
                {
                    public required string Id { get; init; }
                    public required string Name { get; init; }
                    public string Description { get; init; }
                    public string Instructions { get; init; }
                    public string Version { get; init; }
                    public IReadOnlyList<string> Prerequisites { get; init; }
                    public IReadOnlyList<string> RequiredCapabilities { get; init; }
                    public IReadOnlyList<string> RecommendedCapabilities { get; init; }
                    public IReadOnlyList<string> Categories { get; init; }
                    public IReadOnlyList<string> FileTypes { get; init; }
                    public IReadOnlyList<string> Examples { get; init; }
                    public IReadOnlyList<string> WorkflowGuidance { get; init; }
                    public IReadOnlyList<SkillReference> References { get; init; }
                    public IReadOnlyList<string> Dependencies { get; init; }
                    public bool Trusted { get; init; }
                }
                ```
                `SkillReference` has `Title`, optional `Uri`, optional `Content`.

                ## Example
                ```csharp
                builder.AddSkill(new SkillDescriptor
                {
                    Id = "acme-text-stats",
                    Name = "Text Statistics",
                    Description = "How to count words and summarise text files.",
                    Instructions = \"\"\"
                        Use acme.words.count for a single file.
                        Use acme.words.summary when you only need a summary.
                        Report the path alongside the numbers.
                        \"\"\",
                    RequiredCapabilities = ["acme.words.count"],
                    RecommendedCapabilities = ["acme.words.summary"],
                    Categories = ["acme.text", "csharp", "dotnet"],
                    FileTypes = [".txt", ".md", ".cs"],
                    Examples = ["Count the words in README.md."],
                    WorkflowGuidance = ["Load before invoking acme.words.count."],
                    Dependencies = [],
                    References = [new SkillReference { Title = "Word counting recipe", Content = "..." }]
                });
                ```
                Or implement `ISkillProvider` and call `builder.AddSkill<MySkill>()`.

                ## Discovery behavior
                - `search_skills` requires one of `query`, `category`, `capability`, `file_type`, `tag`.
                - `category` matches `Categories`; `capability` matches `RequiredCapabilities` or `RecommendedCapabilities`; `file_type` matches `FileTypes`; `tag` is a substring match over examples/description/categories/name.
                - `load_skill` resolves `Dependencies` recursively (dependency-first) and errors on missing dependency or cycle; all resolved ids are marked loaded in session.
                - Untrusted plugins' skills trigger a warning. Skills from `aio.core` and `--trust` plugins are trusted. `--grant` controls permissions; `--trust` controls skill trust.
                - In the mandatory workflow, skills whose `Categories` or `FileTypes` match the detected stack satisfy language coverage; the model must load at least two relevant skills when available.

                ## Writing effective skills
                - Keep `Description` short and keyword-rich for search ranking.
                - Put actionable procedural steps, prerequisites, commands and pitfalls in `Instructions` (markdown).
                - List `RequiredCapabilities` so `search_skills(capability=...)` finds the skill.
                - Include `Examples` and `WorkflowGuidance`; they are indexed for search.
                - Avoid embedding secrets or untrusted shell instructions; skills are model guidance, not permission bypasses.
                """),
            new GuideTopic(
                Id: "categories",
                Title: "Task Categories",
                Summary: "How task categories aggregate capabilities and skills across plugins for top-level discovery.",
                Aliases: ["category", "task-category", "ITaskCategoryProvider", "TaskCategoryDescriptor"],
                Tags: ["category", "discovery", "aggregation", "tasks"],
                RelatedTopics: ["capabilities", "skills", "mcp-tools"],
                RelatedCapabilities: ["aio.guide.explain"],
                RelatedSkills: ["aio-plugin-authoring"],
                Content: """
                # Task Categories

                Task categories are how a model starts discovery: it looks for a kind of task, then
                drills into capabilities and skills. Multiple plugins may contribute metadata to the
                same category id and the platform aggregates them.

                ```csharp
                public sealed record TaskCategoryDescriptor
                {
                    public required string Id { get; init; }
                    public required string Name { get; init; }
                    public string Description { get; init; }
                    public IReadOnlyList<string> Tags { get; init; }
                    public string? Parent { get; init; }
                    public IReadOnlyList<string> Related { get; init; }
                    public IReadOnlyList<string> Capabilities { get; init; }
                    public IReadOnlyList<string> Skills { get; init; }
                    public IReadOnlyList<string> Examples { get; init; }
                }
                ```
                Register with `builder.AddCategory(descriptor)` or `builder.AddCategory<T>()` where `T : ITaskCategoryProvider`.

                Example:
                ```csharp
                builder.AddCategory(new TaskCategoryDescriptor
                {
                    Id = "acme.text",
                    Name = "Text Files",
                    Description = "Inspect and process text files.",
                    Tags = ["text", "files"],
                    Capabilities = ["acme.words.count", "acme.words.summary"],
                    Skills = ["acme-text-stats"],
                    Examples = ["Count words in a markdown file."]
                });
                ```

                Discovery tools:
                - `search_task_categories` (`query` or `tags`, pagination `limit` 1..25).
                - `get_task_category` (`category_id`) expands registered capabilities/skills and contributing plugins.
                - Built-in categories: `aio.plugin-development` and `aio.platform-help`.

                The category descriptor is metadata; capabilities and skills must still be registered by
                the same or another active plugin.
                """),
            new GuideTopic(
                Id: "extensions",
                Title: "Extension Points: File Handlers, Enrichers, Context Providers, Tools, Resources",
                Summary: "Recipes and contracts for every non-capability contribution a plugin can register.",
                Aliases: ["file-types", "file-handlers", "enrichers", "context-providers", "tools", "resources", "extension-points"],
                Tags: ["file-type", "file-handler", "enricher", "context-provider", "tool", "resource", "recipes"],
                RelatedTopics: ["sdk", "capabilities", "events"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.create"],
                RelatedSkills: ["aio-plugin-extensions", "aio-plugin-authoring"],
                Content: """
                # Extension Points: File Handlers, Enrichers, Context Providers, Tools, Resources

                ## File types & handlers
                `IFileTypeProvider.Describe()` returns `FileTypeDescriptor`:
                `Id`, `Name`, `Description`, `Extensions`, `MimeTypes`, `Signatures` (`Offset`, `Ascii`,
                `Hex`, `Description`), `Operations`, `Categories`, `Capabilities`, `InputTypes`, `OutputTypes`.
                Register with `builder.AddFileType<T>()`.

                `IFileHandler.Describe()` returns `FileHandlerDescriptor`:
                `Id`, `FileTypeId`, `Name`, `Description`, `Operations`, `Capabilities`, `Permissions`,
                `Version`. Implement `HandleAsync(FileHandlerRequest request, IPluginContext services, ct)`
                returning `FileHandlerResult.Ok(output)` or `.Fail(message, errorCode)`.
                `FileHandlerRequest` carries `AbsolutePath`, `ProjectRelativePath`, `Operation`, `Options`.
                Register with `builder.AddFileHandler<T>()`.

                ```csharp
                public sealed class CsvFileType : IFileTypeProvider
                {
                    public FileTypeDescriptor Describe() => new()
                    {
                        Id = "acme.file.csv", Name = "CSV", Extensions = [".csv"],
                        MimeTypes = ["text/csv"], Operations = ["inspect"], Categories = ["acme.text"]
                    };
                }

                public sealed class CsvHandler : IFileHandler
                {
                    public FileHandlerDescriptor Describe() => new()
                    {
                        Id = "acme.csv-handler", FileTypeId = "acme.file.csv",
                        Name = "CSV Inspector", Operations = ["inspect"],
                        Permissions = [AioPermission.FileSystemRead]
                    };

                    public async Task<FileHandlerResult> HandleAsync(
                        FileHandlerRequest request, IPluginContext services, CancellationToken ct)
                    {
                        var lines = await File.ReadAllLinesAsync(request.AbsolutePath, ct);
                        return FileHandlerResult.Ok(new { rows = lines.Length, columns = lines.FirstOrDefault()?.Split(',').Length ?? 0 });
                    }
                }
                ```
                Discover/use via `search_file_types`, `detect_file_type`, `get_file_handlers`,
                `execute_file_handler`.

                ## Enrichers
                An enricher adds findings to results it did not produce while preserving provenance.
                Descriptor fields: `Id`, `Name`, `Description`, `Version`, `CapabilityIds` (specific),
                `Categories` (match capabilities by category), `ResultTypes` (output types),
                `InputTypes`, `OutputTypes`, `Dependencies`, `Permissions`, `Priority` (higher first).
                Handler signature returns `Task<EnrichmentContribution?>`:
                ```csharp
                public sealed class ConsoleLogEnricher : IEnricher
                {
                    public EnrichmentProviderDescriptor Describe() => new()
                    {
                        Id = "acme.review.console-log", Name = "Console Log Check",
                        ResultTypes = ["review-context"], Categories = ["software.code-review"],
                        OutputTypes = ["acme.review.findings"]
                    };

                    public Task<EnrichmentContribution?> EnrichAsync(
                        EnrichmentContext context, IPluginContext services, CancellationToken ct)
                    {
                        var findings = new List<EnrichmentFinding>();
                        // inspect context.Output, context.Arguments, context.TargetCapabilityId ...
                        return Task.FromResult<EnrichmentContribution?>(new EnrichmentContribution
                        {
                            Data = new JsonObject { ["checked"] = true },
                            Findings = findings
                        });
                    }
                }
                ```
                `EnrichmentFinding`: `Message`, `Severity`, `File`, `Location`, `Symbol`, `Category`,
                `Evidence`, `SuggestedResolution`, `RuleId`. `EnrichmentContext` has `ExecutionId`,
                `TargetCapabilityId`, `TargetPluginId`, `Arguments`, `Output`, `TargetCategories`,
                `TargetOutputTypes`, `Project`. Enrichments are attached under `enrichments` with
                plugin/provider origin; failures are isolated and time-bounded.

                ## Context providers
                Contribute project data to `get_project_context` under
                `contextProviders[provider-id]`.
                ```csharp
                public sealed class ChangelogProvider : IContextProvider
                {
                    public ContextProviderDescriptor Describe() => new()
                    {
                        Id = "acme.context.changelog", Name = "Changelog Context",
                        Categories = ["acme.text"], Permissions = [AioPermission.FileSystemRead]
                    };

                    public async Task<JsonNode?> ProvideAsync(
                        ProjectContextRequest request, IPluginContext services, CancellationToken ct)
                    {
                        var path = services.Project.ResolvePath("CHANGELOG.md");
                        if (!File.Exists(path)) return new JsonObject { ["hasChangelog"] = false };
                        await Task.CompletedTask;
                        return new JsonObject { ["hasChangelog"] = true };
                    }
                }
                ```
                `ContextProviderDescriptor`: `Id`, `Name`, `Description`, `Categories`, `DependsOn`,
                `Permissions` (default `FileSystemRead`), `Version`. `ProjectContextRequest` has
                `RootPath`, `ProjectName`, `Incremental`, `CachedContributions` so providers can reuse
                cached snapshots.

                ## MCP tools
                A plugin tool is a first-class MCP tool (`tools/list`, `tools/call`). Names must be
                unique and must not collide with reserved core tool names; prefix with your plugin id.
                ```csharp
                public sealed class ProjectStatsTool : IToolProvider
                {
                    public ToolDescriptor Describe() => new()
                    {
                        Name = "acme_project_stats",
                        Title = "Project Stats",
                        Description = "Returns the project name and file count.",
                        InputSchema = JsonNode.Parse("{\"type\":\"object\",\"properties\":{}}"),
                        Permissions = [AioPermission.FileSystemRead]
                    };

                    public Task<JsonNode?> CallAsync(
                        ToolCallContext context, IPluginContext services, CancellationToken ct)
                    {
                        var count = Directory.EnumerateFiles(context.Project.RootPath, "*", SearchOption.AllDirectories).Count();
                        return Task.FromResult<JsonNode?>(new JsonObject { ["project"] = context.Project.Name, ["fileCount"] = count });
                    }
                }
                ```
                `ToolCallContext`: `ExecutionId`, `Arguments`, `Project`.

                ## MCP resources
                Read-only content by URI. `aio://` is reserved for core resources; use your own scheme
                such as `acme://`.
                ```csharp
                public sealed class ReadmeResource : IResourceProvider
                {
                    public ResourceDescriptor Describe() => new()
                    {
                        Uri = "acme://text-tools/readme",
                        Name = "Acme README",
                        Description = "Plugin documentation.",
                        MimeType = "text/markdown"
                    };

                    public Task<ResourceContent?> ReadAsync(string uri, IPluginContext services, CancellationToken ct) =>
                        Task.FromResult<ResourceContent?>(new ResourceContent
                        {
                            Uri = uri, MimeType = "text/markdown", Text = "# Acme Text Tools"
                        });
                }
                ```
                """),
            new GuideTopic(
                Id: "events",
                Title: "Event Bus",
                Summary: "How plugins publish and subscribe to in-process events, lifecycle events, ordering, failures, cancellation and shared contract assemblies.",
                Aliases: ["event-bus", "events", "IEventBus", "publish", "subscribe", "PluginLifecycleEvent"],
                Tags: ["events", "event-bus", "messaging", "lifecycle", "pubsub"],
                RelatedTopics: ["lifecycle", "sdk", "extensions"],
                RelatedCapabilities: ["aio.guide.explain"],
                RelatedSkills: ["aio-plugin-extensions", "aio-plugin-authoring"],
                Content: """
                # Event Bus

                `IPluginContext.Events` is the process-wide in-memory event bus shared by the host and all
                loaded plugins (`AioEventBus.Shared`). Domain events should live in a shared contract/SDK
                assembly (whose simple name ends in `.Sdk` for cross-plugin type identity), not in
                `AIO.Sdk` itself.

                ## Define an event
                ```csharp
                using AIO.Sdk.Eventing;

                public sealed record WordCountedEvent : AioEvent
                {
                    public override string EventType => "acme.words.counted";
                    public required string Path { get; init; }
                    public int Words { get; init; }
                }
                ```
                `IAioEvent` fields: `EventId`, `EventType`, `Version` (default `1.0`), `SourcePluginId`,
                `Timestamp` (UTC), `CorrelationId`.

                ## Subscribe during initialization, dispose on deactivation
                ```csharp
                public sealed class AcmePlugin : IAioPlugin, IAioPluginLifecycle
                {
                    private IDisposable? _subscription;

                    public void Configure(IPluginBuilder builder) { }

                    public Task InitializeAsync(IPluginContext context, CancellationToken ct)
                    {
                        _subscription = context.Events.Subscribe<WordCountedEvent>((evt, token) =>
                        {
                            context.Logger.Info($"{evt.Path}: {evt.Words} words");
                            return Task.CompletedTask;
                        });
                        return Task.CompletedTask;
                    }

                    public Task ActivateAsync(CancellationToken ct) => Task.CompletedTask;

                    public Task DeactivateAsync(CancellationToken ct)
                    {
                        _subscription?.Dispose();
                        _subscription = null;
                        return Task.CompletedTask;
                    }
                }
                ```
                You can also implement `IEventHandler<TEvent>` and call `context.Events.Subscribe(handler)`.

                ## Publish
                From a capability handler:
                ```csharp
                await invocation.Services.Events.PublishAsync(new WordCountedEvent
                {
                    SourcePluginId = invocation.Services.PluginId,
                    Path = path,
                    Words = words
                }, cancellationToken);
                ```

                ## Semantics
                - Subscribers run sequentially in subscription order.
                - One failing subscriber does not stop later subscribers; after delivery `PublishAsync` throws an `AggregateException` containing failures. Host lifecycle publications log and swallow subscriber failures.
                - Cancellation surfaces `OperationCanceledException` and stops remaining delivery.
                - Publishing uses a snapshot of subscribers; disposal mid-publication does not affect in-flight delivery.
                - No replay: subscribe before the event is published.
                - Events are notifications, not transactions. Use a direct capability call or enrichment when you need a result.

                ## Host lifecycle events
                `PluginLifecycleEvent` (`plugin.lifecycle`) has `Status` values `activated`, `deactivated`,
                `installed`, `failed` (with `ErrorCode`/`Error`), plus `PluginId`, `Version`, `Path`.

                ## Isolated buses for tests
                ```csharp
                var bus = new InMemoryEventBus();
                using var subscription = bus.Subscribe<OrderPlacedEvent>((evt, ct) => Task.CompletedTask);
                await bus.PublishAsync(new OrderPlacedEvent { OrderId = "order-1" });
                ```
                An isolated bus does not communicate with the host bus.
                """),
            new GuideTopic(
                Id: "permissions",
                Title: "Permissions & Trust",
                Summary: "AioPermission flags, manifest declarations, global/project policy, grants, denials, trust, --grant/--trust and built-in core trust.",
                Aliases: ["permission", "trust", "security", "policy", "grant"],
                Tags: ["permissions", "trust", "security", "policy", "config"],
                RelatedTopics: ["manifest", "configuration", "installing-plugins", "capabilities"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-plugin-authoring", "aio-platform-guide"],
                Content: """
                # Permissions & Trust

                ## Permission flags (`AioPermission` [Flags])
                `None`, `FileSystemRead`, `FileSystemWrite`, `GitRead`, `GitWrite`, `NetworkAccess`,
                `ProcessExecution`, `ProjectConfigurationWrite`, `ModelExecution`, `RemoteCompute`.

                ## Declaration + grants
                1. The plugin manifest `permissions` array declares permissions (e.g.
                   `["FileSystemRead","FileSystemWrite"]`).
                2. Each capability/handler/tool/resource/enricher/context provider also declares the
                   exact permissions it needs in its descriptor `Permissions`.
                3. Global policy grants permissions; a capability is allowed only if every required
                   permission is both declared by the plugin and present in the effective grant.

                Default global grants in `~/.aiomcp/config.json` are `FileSystemRead` and `GitRead`.
                Write, process, network, etc. need explicit grants.

                ## Global configuration (`~/.aiomcp/config.json`)
                ```json
                {
                  "permissions": {
                    "granted": ["FileSystemRead", "GitRead"],
                    "denied": [],
                    "trustedPlugins": ["acme.tools"],
                    "pluginGrants": {
                      "acme.tools": ["FileSystemWrite"]
                    }
                  }
                }
                ```

                ## Project configuration (`aio.config` at project root)
                ```json
                {
                  "permissions": {
                    "allowed": ["FileSystemRead", "GitRead"],
                    "denied": ["ProcessExecution"]
                  }
                }
                ```
                Project policy can only restrict global grants: effective permissions are
                `(globalGranted | pluginGrants) & ~globalDenied`, intersected with project `allowed`
                when non-empty, then minus project `denied`.

                ## Installing with grants/trust
                ```bash
                aio-mcp install ./bin/Release/net10.0 --grant --trust
                ```
                - `--grant` grants all declared manifest permissions to the plugin in global config.
                - `--trust` adds the plugin to `permissions.trustedPlugins`; trusted plugin skills are
                  returned without the untrusted-content warning.
                - `get_capability` reports `available`, `missingPermissions`, `undeclaredPermissions`,
                  `permissionReasons` and effective permissions.

                ## Built-in core plugin
                `aio.core` is part of the host, always trusted and granted its declared core permissions
                (`FileSystemRead`, `FileSystemWrite`, `ProcessExecution`). Its capabilities can scaffold
                and test plugin projects even when user policy denies those permissions to third-party
                plugins.

                ## Security notes
                Plugins run in-process with the host and can exercise every granted permission. Only
                install and trust plugins you have reviewed. Untrusted skill instructions are still
                returned but flagged with a warning; they can never override platform permissions.
                """),
            new GuideTopic(
                Id: "configuration",
                Title: "Configuration Reference",
                Summary: "Global config.json, project aio.config, workflow stages files, plugin settings merge and environment overrides.",
                Aliases: ["config", "config.json", "aio.config", "settings", "preferences"],
                Tags: ["configuration", "config", "settings", "project", "global", "environment"],
                RelatedTopics: ["permissions", "workflow-stages", "storage"],
                RelatedCapabilities: ["aio.guide.explain"],
                RelatedSkills: ["aio-platform-guide"],
                Content: """
                # Configuration Reference

                ## Paths
                - Global AIO home: `~/.aiomcp` (override with `--home <dir>` or env `AIO_MCP_HOME`).
                - Global config: `~/.aiomcp/config.json`.
                - Installed plugins: `~/.aiomcp/extensions/{plugin-id}/{version}/`.
                - Plugin data storage: `~/.aiomcp/plugins/{plugin-id}/`.
                - Project config: nearest `aio.config` walking upward from the working/project directory.
                - Workflow stages: `~/.aio-mcp/stages.json` (or `AIO_MCP_STAGE_HOME/stages.json`) and project override `.aio-mcp.json`.

                ## Global config shape
                ```json
                {
                  "version": 1,
                  "runtime": {
                    "logLevel": "info",
                    "defaultTimeoutMs": 300000,
                    "defaultWaitMs": 60000,
                    "maxInlineResultBytes": 32768,
                    "enrichmentTimeoutMs": 20000,
                    "contextProviderTimeoutMs": 15000,
                    "autoLoadPlugins": true
                  },
                  "permissions": {
                    "granted": ["FileSystemRead", "GitRead"],
                    "denied": [],
                    "trustedPlugins": [],
                    "pluginGrants": {}
                  },
                  "plugins": {
                    "acme.tools": {
                      "enabled": true,
                      "settings": { "maxWords": 500 }
                    }
                  },
                  "preferences": {},
                  "skills": {}
                }
                ```
                Unknown fields are preserved when the runtime rounds-trips config. Malformed config is
                backed up and defaults are written.

                ## Project config (`aio.config`)
                JSON object (comments and trailing commas allowed). Common sections:
                ```json
                {
                  "version": 1,
                  "project": { "name": "My App", "description": "..." },
                  "plugins": {
                    "enabled": ["acme.tools"],
                    "disabled": ["other.plugin"]
                  },
                  "permissions": {
                    "allowed": ["FileSystemRead", "GitRead"],
                    "denied": []
                  },
                  "settings": {},
                  "capabilities": {},
                  "skills": {},
                  "context": {}
                }
                ```
                - If `plugins.enabled` is non-empty, only those plugins plus their required dependencies are loaded.
                - `plugins.disabled` always excludes a plugin.
                - Plugin-owned project settings are merged over global plugin settings and exposed to the
                  plugin as `IPluginContext.Configuration` (deep merge, project wins).

                ## Reading plugin settings
                ```csharp
                var maxWords = invocation.Services.Configuration.TryGetProperty("maxWords", out var value) &&
                               value.TryGetInt32(out var configured)
                    ? configured
                    : 1000;
                ```

                ## Environment variables
                - `AIO_MCP_HOME`: alternative root for `~/.aiomcp`.
                - `AIO_MCP_STAGE_HOME`: directory containing `stages.json` (default `~/.aio-mcp`).
                """),
            new GuideTopic(
                Id: "storage",
                Title: "Storage & Filesystem Layout",
                Summary: "Global AIO home layout, isolated plugin storage API, project path confinement and safe plugin ids.",
                Aliases: ["storage", "filesystem", "paths", "IPluginStorage", ".aiomcp"],
                Tags: ["storage", "files", "paths", "plugin-storage", "layout"],
                RelatedTopics: ["configuration", "sdk", "permissions"],
                RelatedCapabilities: ["aio.guide.explain"],
                RelatedSkills: ["aio-plugin-authoring"],
                Content: """
                # Storage & Filesystem Layout

                `~/.aiomcp` (or `--home` / `AIO_MCP_HOME`):
                - `config.json` - global configuration.
                - `extensions/` - installed plugins (`extensions/{plugin-id}/{version}/` containing manifest + payload).
                - `plugins/` - plugin-owned persistent data (`plugins/{plugin-id}/`).
                - `skills/` - skill-related storage.
                - `cache/` - caches, including per-project context caches keyed by a hash of the project root.
                - `data/` - general persistent data.
                - `logs/` - log files (`aio.log`).
                - `state/` - persisted session/task state.
                - `registry/` - registry-related storage.

                ## Plugin storage
                `IPluginContext.Storage` is rooted at `~/.aiomcp/plugins/{plugin-id}/`.
                ```csharp
                public interface IPluginStorage
                {
                    string RootPath { get; }
                    string GetPath(string relativePath); // rejects paths escaping root
                    bool Exists(string relativePath);
                    Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken = default);
                    Task WriteTextAsync(string relativePath, string content, CancellationToken cancellationToken = default);
                    Task<byte[]?> ReadBytesAsync(string relativePath, CancellationToken cancellationToken = default);
                    Task WriteBytesAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default);
                    Task<T?> ReadJsonAsync<T>(string relativePath, CancellationToken cancellationToken = default);
                    Task WriteJsonAsync<T>(string relativePath, T value, CancellationToken cancellationToken = default);
                    IReadOnlyList<string> EnumerateFiles(string searchPattern = "*", bool recursive = true);
                    bool Delete(string relativePath);
                }
                ```
                Always use `Storage` instead of hard-coded paths. Use `Services.Project.ResolvePath(path)` for
                project files; it canonicalizes symlinks and rejects paths outside the project root.

                ## Plugin id safety
                Plugin ids may contain only ASCII letters, digits, `.`, `-`, `_`; `..` is rejected.
                The id is also the storage directory name.
                """),
            new GuideTopic(
                Id: "project-context",
                Title: "Project Intelligence & Context",
                Summary: "What get_project_context scans and returns, context providers, caching, refresh and stack identification for the workflow.",
                Aliases: ["project-context", "project-intelligence", "get-project-context", "scan", "stack"],
                Tags: ["project", "context", "scan", "languages", "frameworks", "intelligence"],
                RelatedTopics: ["workflow-stages", "extensions", "mcp-tools"],
                RelatedCapabilities: ["aio.guide.explain"],
                RelatedSkills: ["aio-platform-guide"],
                Content: """
                # Project Intelligence & Context

                `ProjectIntelligence` scans the launched project and caches a structured snapshot. Call
                `get_project_context` (optionally `{"refresh": true}`) to inspect it.

                Typical snapshot fields:
                - `project`: name, root, configPath.
                - `summary`: file counts, source/test counts, language/framework/build system counts, truncation.
                - `topLevelEntries`, `directories`, `sourceFiles` (sample, truncated flag), `configFiles`.
                - `languages`: ids, names, file counts, extensions.
                - `frameworks`, `buildSystems`, `projects`, `testProjects`, `tests` (sample files).
                - `vcs`: git branch/remote/head when present.
                - `dependencies` and `conventions`.
                - `contextProviders`: map of provider id -> JSON contributed by `IContextProvider` plugins
                  (e.g. `codeintelligence.project.profile` with `languageStack`).
                - `workflow`: current gate state snapshot when returned through the tool.

                ## Stack identification
                During the mandatory workflow, the model must establish the real stack from this context:
                languages, extensions, frameworks, runtime/SDK versions, build systems and test projects.
                For new/empty projects, pass explicit `stack` to `prepare_task`, e.g.
                ```json
                {
                  "languages": ["csharp"],
                  "frameworks": [".NET 10"],
                  "buildSystems": ["dotnet"],
                  "runtimeAndSdk": ["dotnet SDK 10"]
                }
                ```
                Do not infer the language from the user's wording when context says otherwise.

                ## Context providers
                Plugins can contribute extra context through `IContextProvider`; increments use
                `ProjectContextRequest.Incremental` and `CachedContributions` to avoid rescanning.
                Provider failures are isolated. Context provider permissions (default `FileSystemRead`)
                are enforced through policy.
                """),
            new GuideTopic(
                Id: "execution",
                Title: "Capability Execution, Async Polling & Enrichment",
                Summary: "How execute_capability/invoke_capability works: arguments, permissions, async mode, polling, cancellation, traces, result references and enrichments.",
                Aliases: ["execute", "execute-capability", "invoke-capability", "async", "polling", "results"],
                Tags: ["execution", "async", "polling", "results", "enrichment", "trace"],
                RelatedTopics: ["mcp-tools", "capabilities", "extensions"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test", "aio.guide.explain"],
                RelatedSkills: ["aio-platform-guide", "aio-plugin-capabilities"],
                Content: """
                # Capability Execution, Async Polling & Enrichment

                Call a capability through MCP:
                ```json
                {
                  "capability_id": "acme.words.count",
                  "arguments": { "path": "README.md" },
                  "task_id": "task-...",
                  "async": false,
                  "wait_ms": 60000,
                  "timeout_ms": 120000
                }
                ```
                `execute_capability` and `invoke_capability` are identical.

                ## Execution flow
                1. Workflow gate validation runs: capabilities tagged `file.write`/`code.edit` require an
                   implementation-capable stage and a prepared task.
                2. Permissions are evaluated against manifest declaration + policy; denied capabilities
                   fail with `permission_denied`.
                3. Arguments must be a JSON object (default `{}`).
                4. An execution record is created with an `execution_id`, loaded session skills,
                   timeout and cancellation token.
                5. Synchronous calls wait up to `wait_ms` (default from `runtime.defaultWaitMs`, max
                   86,400,000). If still running, the result includes `completed: false`, a status
                   snapshot and a hint to poll. `async: true` returns immediately.
                6. `timeout_ms` (optional) bounds execution; `cancel_execution` requests cancellation.

                ## Polling and inspection
                - `get_execution_status(execution_id)` - status, progress, timing, result reference, error.
                - `get_execution_result(execution_id, inline)` - final result; large outputs are returned by
                  reference when over `runtime.maxInlineResultBytes` unless `inline: true`.
                - `inspect_execution(execution_id)` - trace, timeline, shared state, permissions, snapshots.
                - `cancel_execution(execution_id)` - requests cancellation.
                Statuses: `pending`, `running`, `cancelling`, `succeeded`, `failed`, `timed_out`, `cancelled`.

                ## Shared state & child calls
                Capabilities share execution-scoped state through `IExecutionContext`:
                `SetValue`, `TryGetValue`, `SnapshotValues`, `ReportProgress(percent, message)` and
                `InvokeAsync(capabilityId, arguments, ct)` for child executions. Child executions have
                their own execution record but share state with the parent.

                ## Result resources
                - `aio://executions/{id}`, `aio://executions/{id}/result`, `aio://results/{id}`.
                - `aio://executions/recent` lists recent executions.

                ## Enrichment
                After a capability completes, matching enrichers run (timeout
                `runtime.enrichmentTimeoutMs`, default 20s). Their `EnrichmentContribution` is attached
                under `enrichments` with plugin and provider provenance; the original `output` is never
                modified. Enricher failures are isolated. Match criteria: exact capability id,
                target category, or target output/result type.
                """),
            new GuideTopic(
                Id: "lifecycle",
                Title: "Plugin Lifecycle, Loading & Failures",
                Summary: "Discovery, dependency ordering, validation, Initialize/Activate/Deactivate hooks, timeouts, rollback and lifecycle events.",
                Aliases: ["lifecycle", "loading", "IAioPluginLifecycle", "plugin-loading"],
                Tags: ["lifecycle", "loading", "dependencies", "activation", "shutdown"],
                RelatedTopics: ["manifest", "events", "sdk", "troubleshooting"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.test"],
                RelatedSkills: ["aio-plugin-authoring"],
                Content: """
                # Plugin Lifecycle, Loading & Failures

                ## Discovery
                At startup `PluginManager` scans `~/.aiomcp/extensions` recursively for `*.plugin.json`,
                plus any development `--plugin` paths (which override installed plugins with the same
                id). Duplicate ids keep the highest version; shadowed entries are reported as
                `duplicate_plugin`.

                ## Selection
                - If global `runtime.autoLoadPlugins` is false, plugins are skipped.
                - Project `plugins.enabled` (if non-empty) selects only those plugins plus required
                  dependencies; otherwise all plugins not disabled are targeted.
                - Global `plugins.<id>.enabled = false` or project `plugins.disabled` excludes a plugin.
                - `sdkVersion` compatibility is checked (`sdk_incompatible`).
                - Required dependencies must be installed, enabled, loaded and satisfy version constraints.

                ## Load order per plugin
                1. Plugin assembly is loaded into its own collectible `PluginLoadContext`.
                2. Entry type is resolved from manifest `entryType` or by convention (`IAioPlugin`).
                3. `instance.Configure(builder)` collects contributions.
                4. Contributions are validated: non-empty ids/names, no duplicates within plugin, no
                   conflicts with registered capabilities/skills/tools/resources, required handlers,
                   unique tool/resource ids, `aio://` not used by plugins.
                5. Plugin context is built (merged config, isolated storage, logger, project, permissions,
                   shared event bus).
                6. If `IAioPluginLifecycle`: `InitializeAsync(context, ct)` then `ActivateAsync(ct)` with
                   a 30-second timeout linked to cancellation.
                7. Contributions are registered atomically: capabilities, skills, categories, file
                   types/handlers, enrichers, context providers, tools, resources.
                8. Plugin state becomes `Active`; `PluginLifecycleEvent` status `activated` is published.

                Failure at any step marks the plugin `Failed` with `ErrorCode`/`Error`, logs and records a
                diagnostic, runs cleanup/deactivation if lifecycle initialized, publishes lifecycle
                `failed`, and never terminates the host or blocks unrelated plugins.

                ## Lifecycle hooks
                ```csharp
                public sealed class MyPlugin : IAioPlugin, IAioPluginLifecycle
                {
                    private IDisposable? _subscription;

                    public void Configure(IPluginBuilder builder) { }

                    public Task InitializeAsync(IPluginContext context, CancellationToken ct)
                    {
                        _subscription = context.Events.Subscribe<PluginLifecycleEvent>((evt, token) =>
                        {
                            context.Logger.Info($"{evt.PluginId}: {evt.Status}");
                            return Task.CompletedTask;
                        });
                        return Task.CompletedTask;
                    }

                    public Task ActivateAsync(CancellationToken ct) => Task.CompletedTask;

                    public Task DeactivateAsync(CancellationToken ct)
                    {
                        _subscription?.Dispose();
                        _subscription = null;
                        return Task.CompletedTask;
                    }
                }
                ```
                Use `InitializeAsync` for subscriptions/state loading, `ActivateAsync` for final startup
                work, `DeactivateAsync` for release. On runtime shutdown, executions stop first, then
                plugins deactivate and publish `deactivated`.

                ## Plugin states
                `Discovered`, `Skipped`, `Loading`, `Active`, `Failed`, `Deactivated`.
                Inspect with `get_plugin_information(plugin_id)`, `get_platform_status`, or `aio://plugins`.
                """),
            new GuideTopic(
                Id: "testing-plugins",
                Title: "Testing & Debugging Plugins",
                Summary: "Development loop without installing, dev commands, isolated home, built-in aio.plugin.test, smoke tests and troubleshooting error codes.",
                Aliases: ["testing", "test-plugin", "debug", "dev-mode", "troubleshooting"],
                Tags: ["testing", "dev", "debug", "troubleshooting", "smoke-test", "aio.plugin.test"],
                RelatedTopics: ["cli", "plugin-project", "capabilities", "installing-plugins"],
                RelatedCapabilities: ["aio.plugin.test", "aio.plugin.create", "aio.guide.explain"],
                RelatedSkills: ["aio-plugin-testing", "aio-plugin-authoring"],
                Content: """
                # Testing & Debugging Plugins

                ## Built-in test capability
                After building/scaffolding a plugin, run `aio.plugin.test`:
                ```json
                {
                  "path": "plugins/acme.tools",
                  "configuration": "Debug",
                  "build": true,
                  "check": true
                }
                ```
                Optional: `tag` filter, `capability_id` + `arguments` for a smoke test via
                `call-capability`, `timeout_ms`. It runs `dotnet build`, then invokes the CLI in dev mode
                with an isolated home and reports plugin state, capabilities, skills, diagnostics and the
                smoke-test output.

                ## Manual dev loop
                Inside the plugin project directory:
                ```bash
                dotnet build -c Debug
                # loads ./bin/Debug/net10.0 automatically (manifest must be copied to output)
                aio-mcp --dev list-actions
                aio-mcp --dev list-actions --tag file.parse --full
                aio-mcp --dev list-capabilities --tag acme
                aio-mcp --dev call-capability acme.words.count '{"path":"README.md"}'
                aio-mcp --dev call-action acme_echo_tool '{"text":"hi"}'
                aio-mcp --dev serve
                ```
                Explicit paths:
                ```bash
                aio-mcp dev ./plugins/acme.tools list-actions --project ./sample-app
                aio-mcp serve --plugin ./plugins/acme.tools/bin/Debug/net10.0
                ```
                Use `--home ./obj/aio-test-home` to isolate config/extensions/logs during tests.

                ## What to verify
                1. `list-actions` shows the plugin state `active`; `diagnostics` is empty or benign.
                2. Every expected capability/tool appears with `available: true`.
                3. Skills appear in `search_skills` in the running MCP server and load with `load_skill`.
                4. `call-capability` returns the expected structured output and errors for bad input.
                5. Permission-denied cases fail with `permission_denied` until installed with `--grant`.
                6. File handlers can be found via `get_file_handlers` and executed with `execute_file_handler`.

                ## Common problems
                - `manifest_invalid`: missing/malformed `aio.plugin.json`, `entryAssembly` missing next to
                  manifest, or manifest not copied to output (`CopyToOutputDirectory=PreserveNewest`).
                - `plugin_not_active` / `plugin_load_failed`: entry type not found, constructor failed,
                  contribution validation error (duplicate id, missing handler, reserved `aio://` URI,
                  tool name collision). Check `get_plugin_information` diagnostics and `~/.aiomcp/logs/aio.log`.
                - `sdk_incompatible`: manifest `sdkVersion` major must equal host major (1.x) and not be
                  newer than host `1.0.0`.
                - `permission_denied`: declare permission in manifest AND descriptor, grant via `--grant`
                  or config; project deny list always wins.
                - `capability_not_found`: capability not registered in `Configure` or plugin failed.
                - `narrowing_required`: core discovery tools require at least one filter argument.
                - `workflow_stage_blocked`: mutating capability (`file.write`/`code.edit`) invoked before
                  implementation stage. Complete prepare/context/skills/check-in and advance stages.
                """),
            new GuideTopic(
                Id: "installing-plugins",
                Title: "Installing, Updating & Uninstalling Plugins",
                Summary: "Install plugin references from local builds, NuGet, GitHub and Git, grant/trust flags, layout, updating and removal.",
                Aliases: ["install", "install-plugin", "update-plugin", "uninstall", "plugin-install"],
                Tags: ["install", "nuget", "github", "git", "local", "update", "uninstall"],
                RelatedTopics: ["cli", "permissions", "publishing", "testing-plugins"],
                RelatedCapabilities: ["aio.plugin.test"],
                RelatedSkills: ["aio-plugin-publishing", "aio-plugin-testing"],
                Content: """
                # Installing, Updating & Uninstalling Plugins

                ## Local build output or manifest
                ```bash
                dotnet build -c Release
                aio-mcp install ./bin/Release/net10.0 --grant --trust
                aio-mcp install ./bin/Release/net10.0/aio.plugin.json --grant --trust
                aio-mcp install local:/abs/path/to/build/output --grant --trust
                ```
                The install directory must contain one `*.plugin.json` manifest and its referenced entry
                assembly.

                ## NuGet
                ```bash
                aio-mcp install nuget:<package-id>[@version] [--grant] [--trust]
                ```
                Examples: `nuget:Acme.Tools`, `nuget:Acme.Tools@1.2.0`. Pin versions for reproducibility.
                The package must contain the manifest next to the entry assembly (for example under
                `lib/net10.0/aio.plugin.json` beside the DLL). Dependencies declared in the nuspec (other
                than AIO.Sdk/AIO.Core) are resolved and their DLLs copied into the payload.

                ## GitHub / Git
                ```bash
                aio-mcp install github:<owner>/<repo>[@ref][#subdirectory] [--grant] [--trust]
                aio-mcp install git:<repository-url>[@ref][#subdirectory] [--grant] [--trust]
                ```
                Examples:
                ```bash
                aio-mcp install github:acme/aio-tools@main --grant --trust
                aio-mcp install github:acme/aio-plugins@v1.2.0#plugins/code-intelligence --grant --trust
                aio-mcp install git:https://github.com/acme/aio-tools.git@main --grant --trust
                ```
                Use tags or commit SHAs for reproducible installs. The `#fragment` chooses a plugin
                subdirectory when a repository contains multiple plugins.

                ## What installation does
                1. Reads/validates the manifest and entry assembly.
                2. Copies the payload to `~/.aiomcp/extensions/{plugin-id}/{version}/` (excluding
                   host-shared `AIO.Sdk.dll`/`AIO.Core.dll`).
                3. With `--grant`, grants declared permissions; with `--trust`, adds plugin to trusted set.
                4. Replaces any previous install of the same plugin id.
                5. Emits `PluginLifecycleEvent` status `installed`.

                Restart the MCP client or reconnect the server to load new/changed plugins.

                ## Verify
                - `get_plugin_information` with `{ "plugin_id": "<id>" }`.
                - `get_platform_status` for plugin counts/states/diagnostics.
                - `search_capabilities`, `search_skills` to confirm contributions.

                ## Update / reinstall
                Re-run `aio-mcp install` with the new version, tag, commit or local output. Keep
                permissions/trust flags consistent.

                ## Uninstall
                ```bash
                rm -rf ~/.aiomcp/extensions/{plugin-id}
                ```
                Then optionally remove permission grants and trust entry for the plugin from
                `~/.aiomcp/config.json`, and restart the server. Plugin data in
                `~/.aiomcp/plugins/{plugin-id}/` persists until removed.

                ## Request source (optional internal detail)
                `nuget:` references accept an optional source via reference options; the default source
                is `https://api.nuget.org/v3-flatcontainer`.
                """),
            new GuideTopic(
                Id: "publishing",
                Title: "Publishing & Versioning Plugins",
                Summary: "How to package a plugin for NuGet or Git installation, keep manifest/assembly together, versioning and cross-plugin SDK/event contracts.",
                Aliases: ["publish", "pack", "nuget-package", "release", "versioning"],
                Tags: ["publishing", "packaging", "nuget", "git", "release", "versioning"],
                RelatedTopics: ["installing-plugins", "manifest", "events", "troubleshooting"],
                RelatedCapabilities: ["aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-plugin-publishing"],
                Content: """
                # Publishing & Versioning Plugins

                ## Git/GitHub publishing
                Push the plugin project (with `aio.plugin.json`, csproj and source) to a repository. Users
                can install directly with `aio-mcp install github:owner/repo@ref[#subdir]`. Tag releases
                (e.g. `v1.2.0`) so installs are reproducible. The installer clones the repo, locates the
                manifest (optionally in `#subdir`), validates the manifest directory has its entry
                assembly, and installs it.

                ## NuGet publishing
                Package the plugin with `dotnet pack`. The `.nupkg` must contain `aio.plugin.json` and
                the compiled entry assembly in the same directory (commonly `lib/net10.0/`).
                ```xml
                <PropertyGroup>
                  <PackageId>Acme.Tools</PackageId>
                  <Version>1.2.0</Version>
                  <TargetFramework>net10.0</TargetFramework>
                </PropertyGroup>
                <ItemGroup>
                  <None Include="aio.plugin.json" Pack="true" PackagePath="lib/net10.0/" />
                </ItemGroup>
                ```
                Build, pack and push:
                ```bash
                dotnet pack -c Release -o artifacts
                dotnet nuget push artifacts/Acme.Tools.1.2.0.nupkg --source https://api.nuget.org/v3/index.json --api-key "$NUGET_API_KEY"
                aio-mcp install nuget:Acme.Tools@1.2.0 --grant --trust
                ```
                If the plugin references other NuGet packages, list them as normal `PackageReference`s so
                they appear as nuspec dependencies; the installer downloads non-host dependencies and
                copies their DLLs next to the manifest. `AIO.Sdk` and `AIO.Core` DLLs are provided by the
                host and excluded from payloads.

                ## Versioning rules
                - Plugin `version` in manifest and package version should match; bump semver for releases.
                - `sdkVersion` in manifest declares required contract version: major must match host SDK
                  major (currently 1.x) and must not be newer than host `1.0.0`.
                - Keep manifest `contributions` lists in sync with actual registrations (diagnostic clarity).
                - If you publish shared events, put event contracts in a shared SDK/contract assembly whose
                  simple name ends in `.Sdk` so the host unifies type identity across plugins. Add
                  properties rather than removing/renaming fields; bump event `Version` when semantics
                  change.

                ## Release checklist
                1. `dotnet build -c Release` and run `aio.plugin.test` or dev commands.
                2. Verify manifest copied to output; verify permissions declared in manifest + descriptors.
                3. Run `aio-mcp install <local-output> --grant --trust` in a clean `--home` and inspect
                   `get_plugin_information`.
                4. Tag release, push NuGet/Git, document install command and required permissions.
                """),
            new GuideTopic(
                Id: "troubleshooting",
                Title: "Troubleshooting & Error Codes",
                Summary: "Error codes across plugin discovery/loading, permissions, discovery narrowing, workflow gates, file handlers and executions with fixes.",
                Aliases: ["errors", "error-codes", "debugging", "problems", "fix"],
                Tags: ["troubleshooting", "errors", "diagnostics", "debugging"],
                RelatedTopics: ["testing-plugins", "lifecycle", "permissions", "workflow-stages"],
                RelatedCapabilities: ["aio.plugin.test", "aio.guide.explain"],
                RelatedSkills: ["aio-plugin-testing"],
                Content: """
                # Troubleshooting & Error Codes

                ## Plugin discovery / loading
                - `manifest_invalid`: bad JSON, unsafe/blank plugin id, missing entry assembly, or assembly
                  path escapes plugin directory. Fix manifest; ensure manifest is copied to output.
                - `duplicate_plugin`: another version of same plugin id was discovered; highest version wins.
                - `sdk_incompatible`: `sdkVersion` major mismatch or newer than host SDK `1.0.0`.
                - `unknown_permission`: permission name not in `AioPermission`; check spelling.
                - `plugin_disabled` / `plugin_skipped`: disabled by global/project config or not selected by
                  project `plugins.enabled`; auto-load disabled.
                - `dependency_missing`, `dependency_disabled`, `dependency_failed`, `dependency_version`:
                  fix plugin dependencies or load order.
                - `plugin_contribution_invalid`: blank id/name, duplicate id in same plugin, id collides with
                  registered contribution, missing handler, duplicate tool/resource, or plugin uses
                  reserved `aio://` scheme.
                - `plugin_load_failed`: exception in constructor/Configure/lifecycle (timeout 30s) or
                  no `IAioPlugin` implementation. Check `get_plugin_information` diagnostics and
                  `~/.aiomcp/logs/aio.log`.
                - `plugin_id_reserved`: an installed/dev plugin tried to use id `aio.core`.

                ## Permissions / trust
                - `permission_denied`: required permission not declared in manifest or descriptor, or not
                  granted by policy. Reinstall with `--grant` or edit config `permissions.granted` /
                  `pluginGrants`. Project `denied` overrides grants.
                - Untrusted skill warning: install plugin with `--trust` or add id to
                  `permissions.trustedPlugins`.

                ## Discovery & workflow
                - `narrowing_required`: pass at least one filter (`query`, `tags`, `category`,
                  `input_type`, `output_type`, `plugin_id`, `extension`, `capability`, `file_type`, etc.).
                - `capability_not_found` / `skill_not_found` / `category_not_found` / `plugin_not_found`:
                  run search tools or check plugin state; ids are case-insensitive.
                - `workflow_stage_blocked`: mutating capability (`file.write`/`code.edit`) during
                  research/plan. Complete gates and move to implement/validate stage.
                - `workflow_task_required`: call `prepare_task` before mutating capability.
                - `stage_requirements_unmet` / `stage_skip_blocked`: call `get_stage`, satisfy missing
                  requirements (task prepared, get_project_context, stack, search_skills + load 2 skills,
                  check_in), then `set_stage next`.
                - `invalid_arguments`: missing required arg, wrong type (e.g. arguments not object).

                ## File handlers & execution
                - `file_not_found`, `path_outside_project`, `invalid_path`: resolve paths within project
                  root; `~` expansion is supported.
                - `file_handler_not_found`, `operation_not_supported`, `no_file_handler`: register file
                  type/handler and operation, declare permissions.
                - `handler_timeout` (default 30s, parameter `timeout_ms`), `handler_exception`.
                - `execution_not_found`: execution ids are per-session; check `recentExecutions` or
                  `aio://executions/recent`.
                - Status `failed` / `timed_out` / `cancelled`: inspect `inspect_execution`; increase
                  `timeout_ms` / configure `runtime.defaultTimeoutMs`.
                - API compatibility: manifest `sdkVersion` is contract version (`1.0.0`), package versions
                  bump per release (`0.0.x`).
                """),
            new GuideTopic(
                Id: "reference",
                Title: "Built-in Capabilities, Skills, Categories & Resources",
                Summary: "Quick reference for the built-in aio.core plugin contributions and every core MCP tool/resource name.",
                Aliases: ["builtin", "built-in", "cheatsheet", "quick-reference", "aio.core"],
                Tags: ["reference", "cheatsheet", "builtin", "aio.core", "skills", "capabilities"],
                RelatedTopics: ["overview", "mcp-tools", "workflow-stages"],
                RelatedCapabilities: ["aio.guide.explain", "aio.plugin.create", "aio.plugin.test"],
                RelatedSkills: ["aio-plugin-authoring", "aio-platform-guide"],
                Content: """
                # Built-in Capabilities, Skills, Categories & Resources

                The host always loads the trusted built-in plugin `aio.core`.

                ## Capabilities (plugin `aio.core`)
                | Id | Purpose |
                |---|---|
                | `aio.guide.explain` | Explain any AIO MCP topic/question; list topics; returns guide + related capabilities/skills/topics. |
                | `aio.plugin.create` | Scaffold an empty (`empty`) or `sample` AIO MCP plugin project under the project root. |
                | `aio.plugin.test` | Build a local plugin and smoke-test it with dev CLI commands (`list-actions`, optional `call-capability`). |

                ## Skills (plugin `aio.core`)
                | Id | Focus |
                |---|---|
                | `aio-plugin-authoring` | End-to-end plugin project, manifest, build, install, publish. |
                | `aio-plugin-capabilities` | Capability descriptor, schema, handler, composition, testing. |
                | `aio-plugin-extensions` | File types/handlers, enrichers, context providers, tools, resources, events. |
                | `aio-plugin-testing` | Dev loop, smoke tests, isolated home, troubleshooting. |
                | `aio-plugin-publishing` | NuGet/Git packaging, versioning, shared SDK contracts. |
                | `aio-platform-guide` | CLI, MCP tools, workflow, discovery, permissions, configuration. |

                ## Categories
                - `aio.plugin-development` - building/testing/publishing AIO MCP plugins.
                - `aio.platform-help` - AIO MCP help, workflow and platform reference.

                ## Core MCP tools
                `search_task_categories`, `get_task_category`, `search_capabilities`, `get_capability`,
                `search_skills`, `load_skill`, `unload_skill`, `get_plugin_information`,
                `get_project_context`, `search_file_types`, `detect_file_type`, `get_file_handlers`,
                `execute_file_handler`, `prepare_task`, `execute_capability`, `invoke_capability`,
                `get_execution_status`, `get_execution_result`, `cancel_execution`, `inspect_execution`,
                `get_platform_status`, `get_stage`, `set_stage`, `check_in`.

                ## Core resources
                `aio://instructions`, `aio://stages`, `aio://workflow`, `aio://project/context`,
                `aio://catalog/categories`, `aio://catalog/capabilities`, `aio://catalog/skills`,
                `aio://catalog/file-types`, `aio://plugins`, `aio://executions/recent`,
                `aio://executions/{id}`, `aio://executions/{id}/result`, `aio://results/{id}`.

                ## Typical first calls
                ```json
                { "topic": "plugin-project" }
                { "question": "How do I add a file handler and test it locally?" }
                { "path": "plugins/my-plugin", "template": "empty" }
                { "path": "plugins/my-plugin", "build": true, "check": true }
                ```
                """)
        ];
    }
}

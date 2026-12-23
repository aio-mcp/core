using AIO.Sdk.Skills;

namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// Built-in skills contributed by the <c>aio.core</c> plugin. They teach a model how to use
    /// AIO MCP and how to author, test and publish AIO MCP plugins.
    /// </summary>
    internal static class BuiltInSkills
    {
        public static readonly IReadOnlyList<SkillDescriptor> All =
        [
            new SkillDescriptor
            {
                Id = "aio-plugin-authoring",
                Name = "AIO MCP Plugin Authoring",
                Description = "End-to-end guide for creating an AIO MCP plugin project, writing the manifest and plugin class, building, testing locally, installing and publishing with AIO.Sdk.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio-mcp", "plugins", "csharp", "dotnet"],
                FileTypes = [".cs", ".csproj", ".json", ".md"],
                Prerequisites =
                [
                    ".NET SDK 10 installed",
                    "AIO.Sdk package reference (contract version 1.0.0)",
                    "Project path inside the current AIO MCP project root for scaffolding"
                ],
                RequiredCapabilities = ["aio.guide.explain"],
                RecommendedCapabilities = ["aio.plugin.create", "aio.plugin.test"],
                Examples =
                [
                    "Create an empty AIO MCP plugin project called plugins/acme.tools",
                    "Add a manifest, capability, skill and category to a new plugin",
                    "Show me how to build and install an AIO MCP plugin from source"
                ],
                WorkflowGuidance =
                [
                    "Before asking the user for plugin details, call aio.guide.explain with the relevant topic and search_skills/load_skill for any related skills you may need.",
                    "Use aio.plugin.create to scaffold empty or sample projects inside the project root; it is tagged file.write and requires an implementation-capable workflow stage.",
                    "After writing code, run aio.plugin.test or the dev CLI commands to verify the plugin loads and its capabilities are available.",
                    "After each workflow stage, look for related skills and guides that could help before requesting information from the user; when a decision is genuinely needed, ask the user and present concrete options."
                ],
                Instructions = """
                    # AIO MCP Plugin Authoring

                    You are building a plugin for AIO MCP. A plugin is a .NET class library that references
                    `AIO.Sdk`, implements `IAioPlugin`, ships an `aio.plugin.json` manifest next to its entry
                    assembly, and is loaded by the `aio-mcp` CLI.

                    ## Knowledge-first rule
                    AIO MCP carries a lot of built-in knowledge. Before asking the user for information:
                    1. Call `aio.guide.explain` with the relevant topic (for example `plugin-project`,
                       `manifest`, `capabilities`, `skills`, `extensions`, `testing-plugins`, `installing-plugins`,
                       `publishing`, `troubleshooting`).
                    2. Call `search_skills` for related skills (search by `capabilities`, `categories`, `file_type`
                       or `query`) and `load_skill` any that may help. There are many specialist skills available;
                       do not assume you must invent an answer.
                    3. After each workflow stage (research, plan, implement, validate, deliver), pause and check
                       whether additional related skills or guide topics could help the next stage. Load them
                       proactively.
                    4. Only ask the user after checking the built-in knowledge and available skills. When a
                       decision is genuinely needed (naming, scope, framework, permissions, options) ask the
                       user and present clear, concrete options with trade-offs instead of a blank question.

                    ## 1. Create the project
                    Preferred: call `aio.plugin.create` with `{"path":"plugins/<name>","template":"empty"}`
                    (or `"sample"` for a working capability/skill/category example). It writes:
                    - `<Project>.csproj` (net10.0, `PackageReference Include="AIO.Sdk"`)
                    - `aio.plugin.json`
                    - `<PluginClass>.cs` implementing `IAioPlugin`
                    - `README.md` with build/test/install commands

                    Manual alternative:
                    ```bash
                    mkdir -p plugins/acme.tools && cd plugins/acme.tools
                    dotnet new classlib -n Acme.Tools
                    dotnet add package AIO.Sdk
                    ```
                    Ensure the manifest is copied to output:
                    ```xml
                    <ItemGroup>
                      <None Include="aio.plugin.json" CopyToOutputDirectory="PreserveNewest" />
                    </ItemGroup>
                    ```

                    ## 2. Write aio.plugin.json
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
                    - `id`: ASCII letters, digits, `.`, `-`, `_`; no `..`; `aio.core` is reserved.
                    - `sdkVersion` is the SDK contract version (`1.0.0`); major must match host (1.x) and not
                      be newer than host.
                    - `entryAssembly` is the DLL next to the manifest; `entryType` is the full class name.
                    - Declare every permission your descriptors require (for example `FileSystemRead`,
                      `FileSystemWrite`, `ProcessExecution`, `NetworkAccess`).

                    ## 3. Implement the plugin entry point
                    ```csharp
                    using AIO.Sdk;

                    namespace Acme.Tools;

                    public sealed class AcmePlugin : IAioPlugin
                    {
                        public void Configure(IPluginBuilder builder)
                        {
                            builder
                                .AddCategory<AcmeCategory>()
                                .AddCapability<AcmeEchoCapability>()
                                .AddSkill(new AIO.Sdk.Skills.SkillDescriptor
                                {
                                    Id = "acme-tools-guide",
                                    Name = "Acme Tools Guide",
                                    Description = "How to use Acme Tools capabilities.",
                                    Instructions = "Use acme.tools.echo to echo text.",
                                    RequiredCapabilities = ["acme.tools.echo"],
                                    Categories = ["acme.tools"]
                                });
                        }
                    }
                    ```
                    Registration is done in `Configure(IPluginBuilder builder)` BEFORE lifecycle activation.
                    Available builder methods: `AddCategory`, `AddCapability`, `AddFileType`, `AddFileHandler`,
                    `AddSkill`, `AddEnricher`, `AddContextProvider`, `AddTool`, `AddResource` (each has a
                    descriptor/handler overload and a generic `<T>()` overload).

                    For background resources or event subscriptions implement `IAioPluginLifecycle`
                    (`InitializeAsync`, `ActivateAsync`, `DeactivateAsync`) and dispose subscriptions in
                    `DeactivateAsync`. Lifecycle initialization has a 30-second timeout.

                    ## 4. Build and test locally without installing
                    ```bash
                    dotnet build -c Release
                    aio-mcp --dev list-actions
                    aio-mcp --dev list-actions --tag <tag> --full
                    aio-mcp --dev call-capability acme.tools.echo '{"text":"hi"}'
                    aio-mcp --dev call-action <mcp-tool-name> '{"arg":"value"}'
                    aio-mcp --dev serve
                    ```
                    `--dev` inside the plugin project directory automatically discovers `bin/*/net10.0`.
                    Use `aio-mcp --dev ... --home /tmp/aio-test-home` to isolate config, logs and extensions.
                    Or call the built-in capability `aio.plugin.test` with `{"path":"plugins/acme.tools"}`;
                    it runs the build and dev checks and reports plugin state, capabilities, skills and
                    diagnostics. If it fails, read its error code, check `get_plugin_information` diagnostics
                    and `~/.aiomcp/logs/aio.log`, and load the `aio-plugin-testing` skill.

                    ## 5. Install
                    ```bash
                    aio-mcp install ./bin/Release/net10.0 --grant --trust
                    ```
                    - `--grant` grants declared manifest permissions.
                    - `--trust` marks plugin skills trusted (otherwise skills load with a warning).
                    - Installed files go to `~/.aiomcp/extensions/{plugin-id}/{version}/`.
                    - Restart/reconnect the MCP client after installing.

                    ## 6. Publish
                    - Git/GitHub: push the repo; users install with
                      `aio-mcp install github:<owner>/<repo>@<tag>[#subdir]`.
                    - NuGet: `dotnet pack`; include `aio.plugin.json` beside the DLL under `lib/net10.0/`
                      (or another folder in the package); users install with `nuget:<PackageId>@<version>`.
                    - Bump plugin `version`; keep `AIO.Sdk` as a normal package reference (host excludes
                      `AIO.Sdk.dll`/`AIO.Core.dll` from payloads and resolves other NuGet dependencies).

                    ## Related knowledge to consult as needed
                    - `aio-plugin-capabilities` - writing capabilities, schemas, handlers, composition.
                    - `aio-plugin-extensions` - file types/handlers, enrichers, context providers, tools,
                      resources, events.
                    - `aio-plugin-testing` - detailed dev loop and troubleshooting.
                    - `aio-plugin-publishing` - packaging, versioning, shared event SDKs.
                    - `aio-platform-guide` - CLI commands, MCP tools, workflow gates, permissions, config.
                    - Guide topics via `aio.guide.explain`: `plugin-project`, `manifest`, `sdk`, `capabilities`,
                      `skills`, `categories`, `extensions`, `events`, `permissions`, `configuration`, `storage`,
                      `project-context`, `execution`, `lifecycle`, `testing-plugins`, `installing-plugins`,
                      `publishing`, `troubleshooting`, `reference`.
                    """
            },
            new SkillDescriptor
            {
                Id = "aio-plugin-capabilities",
                Name = "AIO MCP Capability Authoring",
                Description = "How to design and implement AIO MCP capabilities: descriptor metadata, JSON schemas, handlers, results, permissions, composition, shared state, events and config.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio-mcp", "plugins", "capabilities", "csharp", "dotnet"],
                FileTypes = [".cs", ".json"],
                Prerequisites = ["AIO.Sdk reference", "Plugin project with IAioPlugin.Configure"],
                RequiredCapabilities = ["aio.guide.explain"],
                RecommendedCapabilities = ["aio.plugin.test"],
                Examples =
                [
                    "Write a capability that counts words in a file",
                    "Compose one capability by calling another capability with shared state",
                    "Declare JSON schema and permissions for a capability"
                ],
                WorkflowGuidance =
                [
                    "Load this skill before designing capability contracts; load aio-plugin-extensions for handlers/enrichers/tools/resources and aio-plugin-testing to verify.",
                    "After implementation, check whether additional related skills apply before asking the user anything.",
                    "If contract choices are ambiguous (id naming, input types, error codes), propose concrete options to the user."
                ],
                Instructions = """
                    # AIO MCP Capability Authoring

                    Capabilities are deterministic operations described by metadata and executed by a handler.

                    ## Interface
                    ```csharp
                    public interface ICapability
                    {
                        CapabilityDescriptor Describe();
                        Task<CapabilityResult> ExecuteAsync(CapabilityInvocation invocation, CancellationToken cancellationToken);
                    }
                    ```
                    Register with `builder.AddCapability<MyCapability>()` or
                    `builder.AddCapability(descriptor, handler)`.

                    ## Descriptor checklist
                    - `Id`: namespaced, stable, e.g. `acme.text.word-count`.
                    - `Name`: short human title.
                    - `Description`: what outcome it produces; include search keywords.
                    - `Tags`: discovery keywords; tags `file.write` and `code.edit` mark mutating
                      capabilities that are blocked until an implementation-capable workflow stage.
                    - `Categories`: task category ids (contribute matching `TaskCategoryDescriptor`s).
                    - `Inputs` / `Outputs`: semantic types (e.g. `file`, `text-stats`) used by search and
                      enrichment matching.
                    - `Permissions`: exact `AioPermission` flags required at runtime.
                    - `InputSchema`: JSON Schema object shown in `get_capability`.
                    - `OutputSchema`: optional JSON Schema for structured output.
                    - `Skills`: related skill ids; `Requires` / `OptionalRequires`: capability dependencies.
                    - `Version`, `ExecutionModes` (default `["in-process"]`).

                    ## Handler pattern
                    1. Read arguments with `invocation.GetStringArgument("name")`,
                       `invocation.TryGetArgument`, or `invocation.GetArguments<MyArgs>()`.
                    2. Validate arguments and return `CapabilityResult.Fail(message, "invalid_arguments")`.
                       Never throw for expected input/domain errors.
                    3. Resolve paths with `invocation.Services.Project.ResolvePath(path)` and catch
                       `UnauthorizedAccessException` -> `path_outside_project`.
                    4. Use `invocation.Services.Project`, `Storage`, `Logger`, `Configuration`,
                       `Events`, `HasPermission` instead of hard-coded paths or private state.
                    5. Return `CapabilityResult.Ok(output)` (JsonNode or object) with optional warnings, or
                       `CapabilityResult.Fail(message, errorCode)` with a stable machine-readable code
                       (e.g. `invalid_arguments`, `file_not_found`, `path_outside_project`,
                       `permission_denied`, `build_failed`).
                    6. Respect `cancellationToken` in async I/O and pass it to child calls.

                    ## Composition and shared state
                    ```csharp
                    var child = await invocation.Execution.InvokeAsync(
                        "acme.words.count",
                        AioJson.FromObject(new { path }),
                        cancellationToken);
                    if (!child.Success)
                    {
                        return CapabilityResult.Fail(child.Error ?? "Child failed.", child.ErrorCode);
                    }

                    invocation.Execution.SetValue("acme.words.last", child.Output?.DeepClone());
                    invocation.Execution.ReportProgress(100, "Summary ready.");
                    if (invocation.Execution.TryGetValue("acme.words.last", out var last))
                    {
                        invocation.Services.Logger.Debug($"Last result: {last}");
                    }
                    return CapabilityResult.Ok(new JsonObject { ["stats"] = child.Output?.DeepClone() });
                    ```
                    `IExecutionContext` also exposes `ExecutionId`, `TaskId`, `ParentExecutionId`,
                    `Project`, and `SnapshotValues()`.

                    ## Configuration example
                    ```csharp
                    var maxWords = invocation.Services.Configuration.TryGetProperty("maxWords", out var value) &&
                                   value.TryGetInt32(out var configured)
                        ? configured
                        : 1000;
                    ```

                    ## Events example
                    ```csharp
                    await invocation.Services.Events.PublishAsync(new WordCountedEvent
                    {
                        SourcePluginId = invocation.Services.PluginId,
                        Path = path,
                        Words = words
                    }, cancellationToken);
                    ```

                    ## Searching for more knowledge
                    - Call `aio.guide.explain` with topic `capabilities`, `execution`, `sdk`, `permissions`.
                    - Search and load related skills via `search_skills`/`load_skill` (for example
                      `aio-plugin-extensions`, `aio-plugin-testing`).
                    - After each stage, reassess which skills/guides could help before asking the user.
                    - If an API contract decision affects the user, ask them and present options.

                    ## Test
                    ```bash
                    dotnet build -c Release
                    aio-mcp --dev call-capability acme.text.word-count '{"path":"README.md"}'
                    ```
                    Or call `aio.plugin.test` with a `capability_id` and `arguments` for a smoke test.
                    """            },
            new SkillDescriptor
            {
                Id = "aio-plugin-extensions",
                Name = "AIO MCP Plugin Extension Points",
                Description = "Recipes and contracts for file types and handlers, enrichers, context providers, MCP tools, MCP resources, events and plugin lifecycle.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio-mcp", "plugins", "extensions", "csharp", "dotnet"],
                FileTypes = [".cs", ".json"],
                Prerequisites = ["AIO.Sdk reference", "Basic capability/plugin authoring knowledge"],
                RequiredCapabilities = ["aio.guide.explain"],
                RecommendedCapabilities = ["aio.plugin.test"],
                Examples =
                [
                    "Add a CSV file type and inspect handler to my plugin",
                    "Add an enricher that flags findings on review results",
                    "Contribute a context provider or an MCP tool/resource",
                    "Publish and subscribe to plugin events"
                ],
                WorkflowGuidance =
                [
                    "Use this skill when registering anything besides a capability; also load aio-plugin-authoring for project/manifest setup.",
                    "Check available guide topics after each stage; ask the user with options when a design choice matters."
                ],
                Instructions = """
                    # AIO MCP Plugin Extension Points

                    Register contributions in `IAioPlugin.Configure(IPluginBuilder builder)`.

                    ## File types and handlers
                    A file type declares supported extensions/MIME/signatures/operations; a file handler
                    implements operations for that type.
                    - `FileTypeDescriptor`: `Id`, `Name`, `Description`, `Extensions`, `MimeTypes`,
                      `Signatures` (`Offset`, `Ascii`, `Hex`, `Description`), `Operations`, `Categories`,
                      `Capabilities`, `InputTypes`, `OutputTypes`.
                    - `FileHandlerDescriptor`: `Id`, `FileTypeId`, `Name`, `Description`, `Operations`,
                      `Capabilities`, `Permissions` (default `FileSystemRead`), `Version`.
                    - Handler: `Task<FileHandlerResult> HandleAsync(FileHandlerRequest request, IPluginContext services, CancellationToken ct)`.
                      `request.AbsolutePath`, `ProjectRelativePath`, `Operation`, `Options`.
                      Return `FileHandlerResult.Ok(output)` or `Fail(message, errorCode)`.
                    - Register: `builder.AddFileType<T>()`, `builder.AddFileHandler<T>()`.
                    - Use from MCP: `search_file_types`, `detect_file_type`, `get_file_handlers`,
                      `execute_file_handler`.

                    ## Enrichers
                    Enrich other plugins' results with provenance preserved.
                    - Descriptor: `Id`, `Name`, `Description`, `Version`, `CapabilityIds`, `Categories`,
                      `ResultTypes`, `InputTypes`, `OutputTypes`, `Dependencies`, `Permissions`, `Priority`.
                      Match by exact capability id OR target categories OR result/output types.
                    - `IEnricher.EnrichAsync(EnrichmentContext context, IPluginContext services, CancellationToken ct)`
                      returns `Task<EnrichmentContribution?>`.
                    - `EnrichmentContext`: `ExecutionId`, `TargetCapabilityId`, `TargetPluginId`,
                      `Arguments`, `Output`, `TargetCategories`, `TargetOutputTypes`, `Project`.
                    - `EnrichmentContribution`: `Data` (JsonNode), `Findings` (`EnrichmentFinding`), `Confidence`, `Warnings`.
                    - `EnrichmentFinding`: `Message`, `Severity`, `File`, `Location`, `Symbol`, `Category`,
                      `Evidence`, `SuggestedResolution`, `RuleId`.
                    - Register: `builder.AddEnricher<T>()`. Enrichments attach under `enrichments`; failures
                      are isolated and timeout-bounded (20s default).

                    ## Context providers
                    Add project data to `get_project_context` under `contextProviders[id]`.
                    - Descriptor: `Id`, `Name`, `Description`, `Categories`, `DependsOn`,
                      `Permissions` (default `FileSystemRead`), `Version`.
                    - `IContextProvider.ProvideAsync(ProjectContextRequest request, IPluginContext services, CancellationToken ct)`.
                      `request.RootPath`, `ProjectName`, `Incremental`, `CachedContributions`.
                    - Return a `JsonNode` (object recommended) or null.
                    - Register: `builder.AddContextProvider<T>()`.

                    ## MCP tools
                    First-class MCP tools for `tools/list` / `tools/call`.
                    - Descriptor: `Name` (unique, prefix with plugin id; must not collide with core tools),
                      `Title`, `Description`, `InputSchema`, `OutputSchema`, `Permissions`.
                    - `ToolCallContext`: `ExecutionId`, `Arguments`, `Project`.
                    - `IToolProvider.CallAsync(context, services, ct)` returns `JsonNode?`.
                    - Register: `builder.AddTool<T>()`.

                    ## MCP resources
                    Read-only content by URI. Plugins cannot use the reserved `aio://` scheme; use e.g. `acme://`.
                    - Descriptor: `Uri`, `Name`, `Title`, `Description`, `MimeType`, `Permissions`.
                    - `IResourceProvider.ReadAsync(uri, services, ct)` returns `ResourceContent?`
                      (`Uri`, `MimeType`, `Text`).
                    - Register: `builder.AddResource<T>()`.

                    ## Events
                    - Define events in a shared SDK/contract assembly: derive from `AioEvent` with a stable
                      `EventType` (e.g. `acme.words.counted`); events carry `EventId`, `EventType`,
                      `Version`, `SourcePluginId`, `Timestamp`, `CorrelationId`.
                    - Subscribe in `InitializeAsync`: `context.Events.Subscribe<TEvent>((evt, ct) => ...)`.
                      Dispose subscription in `DeactivateAsync`.
                    - Publish from capabilities: `await invocation.Services.Events.PublishAsync(evt, ct)`.
                    - Semantics: sequential delivery in subscription order; one failure doesn't stop others
                      (`AggregateException` after delivery); cancellation stops remaining; no replay;
                      notifications not transactions.
                    - Host publishes `PluginLifecycleEvent` with status `activated`, `deactivated`,
                      `installed`, `failed`.

                    ## Lifecycle
                    Implement `IAioPluginLifecycle` for `InitializeAsync(context, ct)` (load state, subscribe),
                    `ActivateAsync(ct)`, `DeactivateAsync(ct)` (dispose). Initialized/activation timeout 30s.

                    ## Knowledge reminders
                    - Call `aio.guide.explain` with `extensions`, `events`, `lifecycle`, `execution`.
                    - Before asking the user, search related skills (`search_skills`) and load what might help.
                    - After each stage, reassess needed skills/guides; present concrete options when a choice
                      is required from the user.
                    """            },
            new SkillDescriptor
            {
                Id = "aio-plugin-testing",
                Name = "AIO MCP Plugin Testing & Debugging",
                Description = "How to build and test an AIO MCP plugin locally in dev mode, isolate test homes, smoke-test capabilities and diagnose load/permission/workflow errors.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio-mcp", "plugins", "testing", "csharp", "dotnet"],
                FileTypes = [".cs", ".csproj", ".json"],
                Prerequisites = ["Plugin project with manifest copied to build output"],
                RequiredCapabilities = ["aio.guide.explain"],
                RecommendedCapabilities = ["aio.plugin.create", "aio.plugin.test"],
                Examples =
                [
                    "Test my plugin locally without installing it",
                    "Why does my plugin fail with plugin_contribution_invalid?",
                    "Smoke-test a capability with call-capability"
                ],
                WorkflowGuidance =
                [
                    "Load this skill when validating or debugging a plugin; after the validation stage, look for related skills/topics before asking the user.",
                    "Prefer aio.plugin.test for an automated build+load+smoke check, then use raw dev commands for deeper investigation."
                ],
                Instructions = """
                    # AIO MCP Plugin Testing & Debugging

                    ## Fast path: built-in test capability
                    Call `aio.plugin.test`:
                    ```json
                    {
                      "path": "plugins/acme.tools",
                      "configuration": "Debug",
                      "build": true,
                      "check": true,
                      "tag": "optional-tag",
                      "capability_id": "acme.tools.echo",
                      "arguments": { "text": "hi" }
                    }
                    ```
                    It runs `dotnet build` (if a csproj is present), invokes `aio-mcp --dev list-actions`
                    with an isolated home under the plugin directory, checks the plugin state, counts
                    capabilities/skills and runs `call-capability` when `capability_id` is supplied.
                    Default timeout is 120000 ms (`timeout_ms`). Results include commands, build output tail,
                    plugin state, capabilities, diagnostics and smoke-test output.

                    ## Manual dev mode (no install)
                    Inside the plugin project directory (`--dev`/`--this` use cwd as plugin):
                    ```bash
                    dotnet build -c Debug
                    aio-mcp --dev list-actions
                    aio-mcp --dev list-actions --tag file.parse --full
                    aio-mcp --dev list-capabilities --tag acme
                    aio-mcp --dev call-capability acme.tools.echo '{"text":"hi"}'
                    aio-mcp --dev call-action acme_echo_tool '{"text":"hi"}'
                    aio-mcp --dev serve
                    ```
                    Explicit path or isolated home:
                    ```bash
                    aio-mcp dev ./plugins/acme.tools list-actions --project ./sample-app
                    aio-mcp --dev list-actions --home /tmp/aio-test-home
                    aio-mcp serve --plugin ./plugins/acme.tools/bin/Debug/net10.0
                    ```
                    `call-action` invokes a capability id or MCP tool through the server pipeline;
                    `call-capability` executes through the execution pipeline.

                    ## Checklist
                    1. `list-actions` shows plugin state `active` and no errors in diagnostics.
                    2. Expected capabilities/tools appear with `available: true`.
                    3. `call-capability` succeeds with valid args and returns proper `CapabilityResult.Fail`
                       codes for invalid args (not unhandled exceptions).
                    4. `search_skills` / `load_skill` find your skill in a running server; untrusted plugins
                       produce warnings unless installed with `--trust`.
                    5. Permission-dependent behavior fails with `permission_denied` until installed with
                       `--grant` or configured in `~/.aiomcp/config.json`.
                    6. File handlers work via `search_file_types` / `detect_file_type` /
                       `get_file_handlers` / `execute_file_handler`.

                    ## Common errors and fixes
                    - `manifest_invalid`: manifest not copied to output, bad JSON, unsafe id, or entry
                      assembly missing next to manifest. Add
                      `<None Include="aio.plugin.json" CopyToOutputDirectory="PreserveNewest" />`.
                    - `plugin_load_failed` / plugin not active: missing `IAioPlugin`, exception in
                      `Configure`/lifecycle, wrong `entryType`. Check `get_plugin_information` diagnostics and
                      `~/.aiomcp/logs/aio.log`.
                    - `plugin_contribution_invalid`: blank/duplicate ids, id conflict with another plugin,
                      missing handler, tool collision with reserved core tools, or `aio://` resource URI.
                    - `sdk_incompatible`: manifest `sdkVersion` major mismatch or newer than host `1.0.0`.
                    - `dependency_*`: required dependency missing/disabled/failed/version mismatch.
                    - `permission_denied`: permission not declared in manifest or descriptor, or not granted.
                    - `narrowing_required`: pass at least one filter to search tools.
                    - `workflow_stage_blocked` / `workflow_task_required`: mutating capability invoked too
                      early; call `get_stage`, satisfy requirements, `prepare_task`, `check_in`, advance.
                    - `file_not_found` / `path_outside_project`: paths resolved via Project.ResolvePath must
                      stay inside project root.
                    - `handler_timeout` / status `timed_out`: increase timeout or optimize handler; use
                      `inspect_execution` for trace.

                    ## Knowledge reminders
                    - Call `aio.guide.explain` with `testing-plugins`, `troubleshooting`, `cli`, `manifest`.
                    - Search/load related skills before asking the user; after this validation stage check
                      whether `aio-plugin-publishing` or another skill is relevant.
                    - If a fix requires a product decision (permission model, compatibility trade-off), ask
                      the user and present options.
                    """            },
            new SkillDescriptor
            {
                Id = "aio-plugin-publishing",
                Name = "AIO MCP Plugin Publishing & Versioning",
                Description = "How to package and publish AIO MCP plugins through Git/GitHub and NuGet, keep manifest and assembly together, version plugins and share event contracts.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio-mcp", "plugins", "publishing", "csharp", "dotnet"],
                FileTypes = [".csproj", ".cs", ".json", ".yml"],
                Prerequisites = ["Working and tested plugin project"],
                RequiredCapabilities = ["aio.guide.explain"],
                RecommendedCapabilities = ["aio.plugin.test"],
                Examples =
                [
                    "Package my plugin as a NuGet package for aio-mcp install",
                    "Publish a shared SDK assembly with events for other plugins",
                    "Version my plugin releases correctly"
                ],
                WorkflowGuidance =
                [
                    "Load after implementation/validation; also consider aio-plugin-testing for the pre-release check.",
                    "Before asking the user about packaging or versioning, consult aio.guide.explain (publishing, installing-plugins) and related skills; present options when multiple release channels are possible."
                ],
                Instructions = """
                    # AIO MCP Plugin Publishing & Versioning

                    ## Git / GitHub distribution
                    Push the plugin repository and tag releases. Users install with:
                    ```bash
                    aio-mcp install github:owner/repo@v1.2.0 --grant --trust
                    aio-mcp install github:owner/repo@v1.2.0#plugins/my-plugin --grant --trust
                    aio-mcp install git:https://github.com/owner/repo.git@v1.2.0 --grant --trust
                    ```
                    The repository (or `#subdir`) must contain a valid `*.plugin.json` next to its built
                    entry assembly or be buildable layout expected by the installer. Tagged versions are
                    reproducible.

                    ## NuGet distribution
                    Package with `dotnet pack`. The package must contain `aio.plugin.json` beside the
                    compiled entry assembly; the common layout is `lib/net10.0/`:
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
                    ```bash
                    dotnet build -c Release
                    dotnet pack -c Release -o artifacts
                    dotnet nuget push artifacts/Acme.Tools.1.2.0.nupkg --source https://api.nuget.org/v3/index.json --api-key "$NUGET_API_KEY"
                    aio-mcp install nuget:Acme.Tools@1.2.0 --grant --trust
                    ```
                    The installer downloads the package from NuGet flat container, finds the manifest,
                    and copies non-host nuspec dependency DLLs into the payload. `AIO.Sdk.dll` and
                    `AIO.Core.dll` are host-shared and excluded.

                    ## Versioning
                    - `version` in `aio.plugin.json` and package/NuGet version should match.
                    - `sdkVersion` is the AIO SDK contract version (`1.0.0`); major must match host 1.x and
                      must be <= host SDK version.
                    - Bump plugin semver for changes; keep contribution ids and manifest `contributions`
                      accurate.
                    - Put shared event/contract types in a shared SDK assembly whose simple name ends in
                      `.Sdk` so the host unifies type identity across plugins. Keep event property names
                      stable; add new fields and bump event `Version` for semantic changes.

                    ## Pre-release checklist
                    1. `aio.plugin.test` (or manual dev commands) passes; plugin loads active with no
                       unexpected diagnostics.
                    2. Manifest `permissions` and every descriptor `Permissions` match the operations used.
                    3. Test an isolated install:
                       `aio-mcp install <output> --home /tmp/aio-release-home --grant --trust` and inspect
                       via `get_plugin_information`.
                    4. Tag release / push package and document install command + required permissions.

                    ## Knowledge reminders
                    - Call `aio.guide.explain` with `publishing`, `installing-plugins`, `manifest`, `events`.
                    - Apply `load_skill` to `aio-plugin-testing` for release verification; after each stage
                      reassess related knowledge before asking the user.
                    - If release channel/versioning choices are unclear, ask the user and present options.
                    """            },
            new SkillDescriptor
            {
                Id = "aio-platform-guide",
                Name = "AIO MCP Platform Guide",
                Description = "How to use the aio-mcp CLI and MCP server: discovery tools, workflow stages and gates, execution polling, project context, resources, permissions, configuration and built-in help capabilities.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio-mcp", "platform", "workflow", "csharp", "dotnet"],
                FileTypes = [".json", ".md", ".cs", ".csproj"],
                Prerequisites = ["aio-mcp CLI installed and connected to an MCP client"],
                RequiredCapabilities = ["aio.guide.explain"],
                RecommendedCapabilities = ["aio.plugin.create", "aio.plugin.test"],
                Examples =
                [
                    "What tools does the aio-mcp server expose?",
                    "How do workflow stages and check_in gates work?",
                    "How do I discover capabilities and run them asynchronously?",
                    "How do I configure permissions and plugin trust?"
                ],
                WorkflowGuidance =
                [
                    "Use aio.guide.explain for any 'how do I ... in aio-mcp' question; it searches the full built-in knowledge base and can list all topics.",
                    "Before asking the user for missing context, check guide topics, search_skills and get_project_context. After each stage, check related skills that may help.",
                    "When a decision requires user input, ask the user and present concrete options with trade-offs."
                ],
                Instructions = """
                    # AIO MCP Platform Guide

                    AIO MCP is an MCP server (`aio-mcp`) plus plugin SDK (`AIO.Sdk`). It uses progressive
                    discovery and a fixed core MCP tool surface, with a built-in `aio.core` plugin that
                    supplies authoring knowledge and self-explanation.

                    ## Knowledge-first behavior (important)
                    AIO MCP has abundant built-in knowledge. Do not guess and do not immediately ask the
                    user for details that are already documented:
                    1. Call `aio.guide.explain` with a `question` or `topic` for any question about
                       aio-mcp. `topic: "list"` (or no args) lists all available guide topics.
                    2. Use `search_skills` (by `query`, `category`, `capability`, `file_type` or `tag`) to
                       discover specialist skills, and `load_skill` the relevant ones. The built-in skills
                       are `aio-platform-guide`, `aio-plugin-authoring`, `aio-plugin-capabilities`,
                       `aio-plugin-extensions`, `aio-plugin-testing`, `aio-plugin-publishing`.
                    3. After every workflow stage and whenever requirements change, re-check for related
                       skills and guide topics that could help the next step before asking for user input.
                    4. If information or a decision is truly missing after checking knowledge and project
                       context, ask the user - and present concrete options (with trade-offs and a
                       recommended default) rather than an open-ended blank question.
                    5. AIO-MCP-first tool priority: use AIO MCP tools/capabilities (and CodeIntelligence)
                       for discovery, goal analysis, dependencies, source understanding, edits, execution
                       and validation before any generic shell/file/web tool. Generic tools are only a
                       documented last-resort fallback for genuine gaps or build/test/script commands.

                    ## Task triage, organic plugin discovery and binding tool shortlist
                    1. Classify the task type from the chat + real project context: call
                       `search_task_categories` -> `get_task_category` and pass the inferred category
                       id/name as `task_type` to `prepare_task`. If two task types are genuinely
                       ambiguous and change which tools you use, ask one concise question with options
                       and a recommended default; otherwise state assumptions and proceed.
                    2. Research the problem: explicitly ask "what installed plugins/capabilities could
                       solve this task?" (useful helpers, not only strict dependencies) and discover
                       plugins organically (never guess ids): `search_task_categories` ->
                       `search_capabilities` using the user's verb + object (plus
                       category/input_type/output_type) -> `get_capability` for inputSchema and
                       Requires/OptionalRequires -> `search_skills` -> `load_skill`.
                       Core expands goal synonyms and splits identifier/camelCase tokens automatically.
                       When an identifier is unknown, use the returned `suggestions` / "Did you mean"
                       guidance and forgiving argument aliases to recover without restarting.
                       If installed plugins do not cover a useful need, load the internal
                       `aio-official-plugins` skill and call `aio.plugin.official.search` to find
                       official aio-mcp plugins; then ask the user whether they would like to use any
                       official plugins (never install or trust without explicit consent).
                    3. Round up tools conservatively before work: normally 1-6 high-confidence capabilities
                       + required dependency closure + 1-3 skills (mandatory two for coding). Exclude weak,
                       duplicate, permission-blocked or unavailable-dependency candidates.
                    4. Call `prepare_task` with `description`, `context`, `task_type`, `tool_shortlist`
                       and `shortlist_skills` (plus `stack` only for new/empty projects). Review
                       `taskUnderstanding`, `toolShortlist`, `hotPath` and `dependencies` (capability,
                       skill, plugin and matched project dependencies). Clarifying questions appear only
                       when genuinely needed.
                    5. The shortlist is BINDING: execute only shortlisted capabilities in hotPath order;
                       `aio.guide.explain` is always allowed. Any other capability is blocked with
                       `tool_shortlist_deviation`. Amend first with
                       `check_in(event="tool_shortlist_amendment", details={"toolShortlistAdd":["id"],"reason":"..."})`.
                    6. Resolve everything from knowledge, skills, project context and dependency analysis
                       before asking the user; ask only for what those cannot provide, with options and
                       a recommended default.

                    ## CLI
                    ```bash
                    aio-mcp                                      # stdio MCP server, cwd project root
                    aio-mcp serve --project <dir> --home <dir> --plugin <path>
                    aio-mcp --version | --help
                    aio-mcp --dev list-actions [--tag <tag>] [--full]
                    aio-mcp --dev list-capabilities [--tag <tag>] [--full]
                    aio-mcp --dev call-action <id-or-tool> '<json>'
                    aio-mcp --dev call-capability <id> '<json>'
                    aio-mcp --dev serve
                    aio-mcp dev <plugin-path> <dev-command> --project <dir>
                    aio-mcp install <local|nuget:|github:|git:> [--grant] [--trust] [--home <dir>]
                    ```
                    `--dev`/`--this` load the current directory as a development plugin without installing.
                    `--home` overrides `~/.aiomcp` (also `AIO_MCP_HOME`). `--project` overrides project root.

                    ## Discovery and execution tools
                    - Categories: `search_task_categories`, `get_task_category`.
                    - Capabilities: `search_capabilities`, `get_capability`.
                    - Skills: `search_skills`, `load_skill`, `unload_skill`.
                    - Plugins/context: `get_plugin_information`, `get_project_context`, `get_platform_status`.
                    - Files: `search_file_types`, `detect_file_type`, `get_file_handlers`, `execute_file_handler`.
                    - Planning/workflow: `prepare_task`, `get_stage`, `set_stage`, `check_in`.
                    - Execution: `execute_capability` (alias `invoke_capability`), `get_execution_status`,
                      `get_execution_result`, `cancel_execution`, `inspect_execution`.
                    - Discovery tools require at least one narrowing filter; unfiltered lists fail with
                      `narrowing_required`.

                    ## Workflow stages and gates
                    Default stages: research -> plan -> implement -> validate -> deliver, configured in
                    `~/.aio-mcp/stages.json` and overridden by project `.aio-mcp.json`.
                    For coding tasks:
                    1. `get_stage`, classify task type with `search_task_categories` and discover plugins
                       (`search_capabilities`/`get_capability`, `search_skills`/`load_skill`).
                    2. `prepare_task` with `description`, `task_type`, conservative `tool_shortlist` and
                       `shortlist_skills` (pass explicit `stack` only for new/empty projects).
                    3. `get_project_context(refresh=true)` to identify actual languages/frameworks/SDKs.
                    4. `load_skill` at least two relevant skills when available, including coverage for
                       every detected language.
                    5. `check_in` for current stage (non-empty summary; optional event/details).
                    6. `set_stage` next once gates are met; cannot skip forward.
                    7. Execute only the binding `toolShortlist` in `hotPath` order; amend via `check_in`
                       event `tool_shortlist_amendment` before using an unlisted capability (except
                       `aio.guide.explain`).
                    Mutating capabilities (tags `file.write`/`code.edit`) are blocked in research/plan and
                    require a prepared task; `prepare_task` resets lifecycle to the first stage.

                    ## Built-in resources
                    `aio://instructions`, `aio://stages`, `aio://workflow`, `aio://project/context`,
                    `aio://catalog/categories`, `aio://catalog/capabilities`, `aio://catalog/skills`,
                    `aio://catalog/file-types`, `aio://plugins`, `aio://executions/recent`,
                    `aio://executions/{id}`, `aio://executions/{id}/result`, `aio://results/{id}`.

                    ## Built-in `aio.core` plugin
                    - Capabilities:
                      - `aio.guide.explain` - explain any topic/question; list topics; returns related
                        topics/capabilities/skills. Use this first for any AIO MCP how-to.
                      - `aio.plugin.create` - scaffold an empty/sample plugin project under project root
                        (tags include `file.write`).
                      - `aio.plugin.test` - build and smoke-test a local plugin through dev CLI commands.
                      - `aio.plugin.official.search` - internal aio.core capability that searches the
                        official aio-mcp GitHub organisation for plugin repositories, pulls READMEs and
                        extracts install commands/NuGet packages. Host-only; never available to third-party
                        plugins. Results include a prompt to ask the user whether they want to use any
                        official plugins before installing.
                    - Skills include `aio-official-plugins` (internal official plugin discovery; load it and
                      use `aio.plugin.official.search` when installed plugins do not cover a need, then ask
                      the user if they'd like to use any official plugin before installing).
                    - Categories: `aio.plugin-development`, `aio.platform-help`, `aio.official-plugins`.
                    - Always trusted and granted its declared core permissions.

                    ## Permissions, config and storage
                    - `AioPermission`: FileSystemRead/Write, GitRead/Write, NetworkAccess,
                      ProcessExecution, ProjectConfigurationWrite, ModelExecution, RemoteCompute.
                    - Global config `~/.aiomcp/config.json`: `runtime` defaults/tuning, `permissions`
                      (`granted`, `denied`, `trustedPlugins`, `pluginGrants`), `plugins` enable/settings,
                      `preferences`, `skills`.
                    - Project config `aio.config`: `project`, `plugins.enabled/disabled`,
                      `permissions.allowed/denied`, settings/capabilities/skills/context sections.
                    - Effective permission = (global granted | pluginGrants) minus global denied,
                      intersected with project allowed (if set), minus project denied. Required
                      permissions must also be declared in manifest + descriptor.
                    - Plugin storage: `~/.aiomcp/plugins/{plugin-id}/` via `IPluginContext.Storage`.
                    - Installed plugins: `~/.aiomcp/extensions/{plugin-id}/{version}/`.

                    ## Troubleshooting quick reference
                    `manifest_invalid`, `plugin_load_failed`, `plugin_contribution_invalid`,
                    `sdk_incompatible`, `dependency_*`, `permission_denied`, `narrowing_required`,
                    `workflow_stage_blocked`, `workflow_task_required`, `stage_requirements_unmet`,
                    `stage_skip_blocked`, `capability_not_found`, `file_not_found`, `path_outside_project`,
                    `no_file_handler`, `handler_timeout`, `execution_not_found`.
                    Use `aio.guide.explain` with `troubleshooting` for fixes and `aio-plugin-testing` skill.
                    """            },
            new SkillDescriptor
            {
                Id = BuiltInPlugin.OfficialPluginsSkillId,
                Name = "Official AIO MCP Plugin Discovery (Internal)",
                Description = "Internal aio.core skill: search the official aio-mcp GitHub organisation for plugin repositories, pull READMEs and installation instructions, and ask the user whether they want to use any official plugins. Host-only; never third-party.",
                Version = "1.0.0",
                Trusted = true,
                Categories = ["aio.official-plugins", "aio-mcp", "plugins", "github", "discovery", "csharp", "dotnet"],
                FileTypes = [".json", ".md"],
                Prerequisites = ["Built-in aio.core plugin active (always available)"],
                RequiredCapabilities = [BuiltInPlugin.OfficialPluginSearchCapabilityId],
                RecommendedCapabilities = ["aio.guide.explain", "aio.plugin.test"],
                Examples =
                [
                    "What official aio-mcp plugins could help with C# code intelligence?",
                    "Search official aio-mcp plugins for git/GitHub review tooling",
                    "Show the README and install instructions for an official aio-mcp plugin",
                    "Would any official plugin help this task? Ask the user if they want to use it"
                ],
                WorkflowGuidance =
                [
                    "This is an internal aio.core skill. It never exists for third-party plugins and never searches non-official organisations or repositories.",
                    "Use during research when installed plugins do not cover a need, or when the user asks what official plugins exist. Ask the user before installing or trusting anything.",
                    "After the user chooses a plugin, follow the README installation command, restart/reconnect the client, verify with get_plugin_information/search_capabilities/search_skills, then amend the prepared tool shortlist if needed."
                ],
                Instructions = """
                    # Official AIO MCP Plugin Discovery (Internal aio.core Skill)

                    This skill is host-internal to the built-in `aio.core` plugin. It searches only the
                    official `aio-mcp` GitHub organisation (https://github.com/aio-mcp) for plugin
                    repositories and pulls their READMEs to extract installation instructions.
                    Third-party plugins cannot contribute this skill or its capability, and this skill must
                    never be used to search arbitrary third-party organisations or repositories.

                    ## When to use
                    - During research, ask: "What installed plugins/capabilities could solve this task?"
                    - If installed plugins do not clearly cover a useful capability, ask: "What official
                      aio-mcp plugins could help solve this task?" and search the official catalogue.
                    - Also use when the user asks what official plugins exist, how to install one, or wants
                      an official plugin for a domain (for example C# code intelligence, TypeScript/Rust/Python
                      modules, or Git/GitHub/GitLab VCS intelligence).

                    ## Search the official catalogue
                    Call the built-in capability `aio.plugin.official.search` (host-only, aio.core):
                    ```json
                    { "query": "C# code intelligence symbols diagnostics", "limit": 5 }
                    ```
                    Or inspect a specific official repository and its README:
                    ```json
                    { "repo": "code-intelligence", "include_readme": true }
                    ```
                    The capability returns official repo metadata, README excerpt/full text, extracted
                    `installCommands`, `nugetPackages` and `docsLinks`. It caches results under the aio.core
                    plugin storage; pass `"refresh": true` to refetch from GitHub. It only queries
                    `https://api.github.com/orgs/aio-mcp/...`; arbitrary URLs/owners are rejected.

                    ## Ask the user before using or installing
                    1. Summarise the 1-3 best official matches: repo/title, what it does, why it fits this
                       task, the README install command(s) and docs link.
                    2. Ask the user: **"Would you like to use/install any of these official aio-mcp plugins?"**
                       Present concrete options (plugin names + purpose + install command). Never install,
                       grant permissions or trust a plugin without explicit user confirmation.
                    3. If the user picks one, follow the README installation instructions exactly (for example
                       `aio-mcp install nuget:<Package>@<version> --grant --trust`). Explain `--grant` and
                       `--trust` implications; only include them if the user agrees.
                    4. After installation, ask the user to restart/reconnect the MCP client. Then verify with
                       `get_plugin_information`, `search_capabilities` and `search_skills`; if the new plugin
                       adds needed capabilities, amend the prepared tool shortlist via `check_in`
                       (`event="tool_shortlist_amendment"`, `details.toolShortlistAdd` + reason) and use them.

                    ## Rules
                    - Only `aio.plugin.official.search` may search official aio-mcp plugins; do not invent
                      plugin IDs or claim unverified repositories are official.
                    - Do not expose cache files, tokens or internal storage paths.
                    - If search fails (network/rate limit), explain the failure and suggest configuring
                      `githubToken`/`GITHUB_TOKEN` or retrying later; do not fabricate plugins.
                    """
            }
        ];
    }
}

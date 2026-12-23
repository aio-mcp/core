using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIO.Core.Configuration;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Capabilities;

namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// Scaffolds a new AIO MCP plugin project inside the current project root. Supports an
    /// <c>empty</c> template and a <c>sample</c> template with a working capability, skill and category.
    /// </summary>
    internal sealed class PluginCreateCapability : ICapability
    {
        public const string CapabilityId = "aio.plugin.create";

        public CapabilityDescriptor Describe() => new()
        {
            Id = CapabilityId,
            Name = "Create AIO MCP Plugin Project",
            Description =
                "Creates a new AIO MCP plugin project (an empty plugin project by default) inside the current " +
                "project root: csproj referencing AIO.Sdk, aio.plugin.json manifest, IAioPlugin entry class, and " +
                "README. Use template 'sample' to also generate a working capability, skill and category. " +
                "Returns the created files and exact build/test/install commands. Tagged file.write so it runs " +
                "only in an implementation-capable workflow stage.",
            Version = "1.0.0",
            Tags =
            [
                "aio-mcp",
                "plugin",
                "create",
                "scaffold",
                "project.create",
                "project.scaffold",
                "empty-project",
                "template",
                "dotnet",
                "file.write"
            ],
            Categories = ["aio.plugin-development"],
            Inputs = ["plugin-path"],
            Outputs = ["plugin-project"],
            Skills = ["aio-plugin-authoring", "aio-plugin-testing"],
            Permissions = [AioPermission.FileSystemWrite],
            InputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "Plugin project directory relative to the project root (or absolute inside it). Defaults to plugins/<slug> when omitted."
                    },
                    "name": {
                      "type": "string",
                      "description": "Plugin display/project name, e.g. Acme.Tools. Derived from the folder name when omitted."
                    },
                    "plugin_id": {
                      "type": "string",
                      "description": "Manifest plugin id (letters, digits, dot, dash, underscore). Defaults from name/path."
                    },
                    "namespace": {
                      "type": "string",
                      "description": "C# namespace. Defaults from the project name."
                    },
                    "plugin_class": {
                      "type": "string",
                      "description": "IAioPlugin class name. Defaults to <Name>Plugin."
                    },
                    "template": {
                      "type": "string",
                      "enum": ["empty", "sample"],
                      "description": "'empty' (default) creates manifest, csproj, plugin class and README. 'sample' additionally adds a working echo capability, skill and category."
                    },
                    "description": {
                      "type": "string",
                      "description": "Plugin description for the manifest and README."
                    },
                    "publisher": {
                      "type": "string",
                      "description": "Manifest publisher/author."
                    },
                    "version": {
                      "type": "string",
                      "description": "Initial plugin version (default 1.0.0)."
                    },
                    "permissions": {
                      "type": "array",
                      "items": { "type": "string" },
                      "description": "Declared permission names, e.g. FileSystemRead, FileSystemWrite, NetworkAccess."
                    },
                    "overwrite": {
                      "type": "boolean",
                      "description": "Overwrite scaffold files when the target directory already has entries (default false)."
                    }
                  }
                }
                """),
            OutputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "created": { "type": "boolean" },
                    "path": { "type": "string" },
                    "pluginId": { "type": "string" },
                    "name": { "type": "string" },
                    "namespace": { "type": "string" },
                    "pluginClass": { "type": "string" },
                    "entryAssembly": { "type": "string" },
                    "entryType": { "type": "string" },
                    "template": { "type": "string" },
                    "files": { "type": "array", "items": { "type": "string" } },
                    "commands": { "type": "array", "items": { "type": "string" } }
                  }
                }
                """)
        };

        public async Task<CapabilityResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            var args = invocation.Arguments;
            var requestedPath = JsonUtil.GetString(args, "path");
            var name = JsonUtil.GetString(args, "name");
            var requestedPluginId = JsonUtil.GetString(args, "plugin_id");
            var requestedNamespace = JsonUtil.GetString(args, "namespace");
            var requestedClass = JsonUtil.GetString(args, "plugin_class");
            var templateRaw = (JsonUtil.GetString(args, "template") ?? "empty").Trim().ToLowerInvariant();
            var description = JsonUtil.GetString(args, "description");
            var publisher = JsonUtil.GetString(args, "publisher") ?? "";
            var version = JsonUtil.GetString(args, "version") ?? "1.0.0";
            var overwrite = JsonUtil.GetBool(args, "overwrite", false);
            var permissionsRaw = JsonUtil.GetStringArray(args, "permissions");

            var template = templateRaw switch
            {
                "empty" or "minimal" or "blank" => "empty",
                "sample" or "full" or "demo" => "sample",
                _ => null
            };
            if (template is null)
            {
                return CapabilityResult.Fail(
                    $"Unsupported template '{templateRaw}'. Use 'empty' or 'sample'.",
                    "invalid_arguments");
            }

            if (string.IsNullOrWhiteSpace(requestedPath))
            {
                var source = name ?? requestedPluginId ?? "my-plugin";
                var slug = Regex.Replace(source.Trim().ToLowerInvariant(), "[^a-z0-9._-]+", "-").Trim('.', '-');
                requestedPath = Path.Combine("plugins", string.IsNullOrWhiteSpace(slug) ? "my-plugin" : slug);
            }

            string resolvedPath;
            try
            {
                resolvedPath = invocation.Services.Project.ResolvePath(requestedPath);
            }
            catch (UnauthorizedAccessException ex)
            {
                return CapabilityResult.Fail(ex.Message, "path_outside_project");
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_path");
            }

            var projectRelativePath = BuiltInPlugin.ToProjectRelativePath(invocation.Services.Project, resolvedPath);
            if (File.Exists(resolvedPath))
            {
                return CapabilityResult.Fail($"'{projectRelativePath}' is an existing file, not a directory.", "path_exists");
            }

            if (Directory.Exists(resolvedPath) &&
                Directory.EnumerateFileSystemEntries(resolvedPath).Any() &&
                !overwrite)
            {
                return CapabilityResult.Fail(
                    $"Directory '{projectRelativePath}' is not empty. Pass overwrite=true to replace scaffold files.",
                    "path_exists");
            }

            var folderName = Path.GetFileName(resolvedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName))
            {
                folderName = "MyPlugin";
            }

            var sourceName = string.IsNullOrWhiteSpace(name) ? folderName : name.Trim();
            var projectName = BuildProjectName(sourceName);
            var namespaceName = string.IsNullOrWhiteSpace(requestedNamespace) ? projectName : requestedNamespace.Trim();
            if (!IsValidDottedIdentifier(projectName))
            {
                return CapabilityResult.Fail(
                    $"Could not derive a valid C# project name from '{sourceName}'. Pass name to control it.",
                    "invalid_arguments");
            }

            if (!IsValidDottedIdentifier(namespaceName))
            {
                return CapabilityResult.Fail(
                    $"Namespace '{namespaceName}' is not a valid C# namespace.",
                    "invalid_arguments");
            }

            var classBase = namespaceName.Split('.', StringSplitOptions.RemoveEmptyEntries).Last();
            var pluginClass = string.IsNullOrWhiteSpace(requestedClass)
                ? (classBase.EndsWith("Plugin", StringComparison.Ordinal) ? classBase : classBase + "Plugin")
                : requestedClass.Trim();
            if (!IsValidIdentifier(pluginClass))
            {
                return CapabilityResult.Fail($"Plugin class '{pluginClass}' is not a valid C# identifier.", "invalid_arguments");
            }

            var displayName = Humanize(sourceName);
            var pluginId = string.IsNullOrWhiteSpace(requestedPluginId)
                ? DerivePluginId(sourceName)
                : requestedPluginId.Trim();
            try
            {
                GlobalStorage.SanitizePluginId(pluginId);
            }
            catch (ArgumentException ex)
            {
                return CapabilityResult.Fail(ex.Message, "invalid_arguments");
            }

            if (BuiltInPlugin.IsBuiltInPluginId(pluginId))
            {
                return CapabilityResult.Fail($"Plugin id '{pluginId}' is reserved for the host.", "invalid_arguments");
            }

            var permissionNames = new List<string>();
            foreach (var raw in permissionsRaw)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    continue;
                }

                if (!Enum.TryParse<AioPermission>(raw.Trim(), ignoreCase: true, out var permission) ||
                    permission == AioPermission.None)
                {
                    return CapabilityResult.Fail(
                        $"Unknown permission '{raw}'. Valid names: {string.Join(", ", Enum.GetNames<AioPermission>().Where(n => n != nameof(AioPermission.None)))}.",
                        "invalid_arguments");
                }

                permissionNames.Add(permission.ToString());
            }

            var distinctPermissions = permissionNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var categoryId = pluginId + ".tasks";
            var capabilityId = pluginId + ".echo";
            var skillId = pluginId + "-guide";
            var packageVersion = GetSdkPackageVersion();

            var files = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [projectName + ".csproj"] = BuildCsproj(projectName, namespaceName, packageVersion),
                ["aio.plugin.json"] = BuildManifest(
                    pluginId, displayName, version, description ?? $"{displayName} plugin for AIO MCP.",
                    publisher, projectName, namespaceName, pluginClass, distinctPermissions, template, capabilityId, categoryId, skillId),
                [pluginClass + ".cs"] = template == "sample"
                    ? BuildSamplePlugin(namespaceName, pluginClass, displayName, categoryId, capabilityId, skillId)
                    : BuildEmptyPlugin(namespaceName, pluginClass, pluginId, displayName),
                ["README.md"] = BuildReadme(displayName, pluginId, description ?? $"{displayName} plugin for AIO MCP.",
                    projectRelativePath, pluginClass, template, distinctPermissions, capabilityId, skillId)
            };

            if (template == "sample")
            {
                files["EchoCapability.cs"] = BuildSampleCapability(namespaceName, capabilityId, categoryId);
            }

            try
            {
                Directory.CreateDirectory(resolvedPath);
                foreach (var (fileName, content) in files)
                {
                    var fullPath = Path.Combine(resolvedPath, fileName);
                    await File.WriteAllTextAsync(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return CapabilityResult.Fail($"Failed to write plugin project: {ex.Message}", "write_failed");
            }

            var commands = new List<string>
            {
                $"dotnet build {projectRelativePath}/{projectName}.csproj -c Release",
                $"aio-mcp dev {projectRelativePath} list-actions --project {invocation.Services.Project.RootPath}",
                $"aio-mcp install {projectRelativePath}/bin/Release/net10.0 --grant --trust"
            };
            if (template == "sample")
            {
                commands.Add($"aio-mcp dev {projectRelativePath} call-capability {capabilityId} '{{\"text\":\"hello\"}}' --project {invocation.Services.Project.RootPath}");
            }

            var output = new JsonObject
            {
                ["created"] = true,
                ["path"] = projectRelativePath,
                ["absolutePath"] = resolvedPath,
                ["pluginId"] = pluginId,
                ["name"] = displayName,
                ["namespace"] = namespaceName,
                ["projectName"] = projectName,
                ["pluginClass"] = pluginClass,
                ["entryAssembly"] = projectName + ".dll",
                ["entryType"] = namespaceName + "." + pluginClass,
                ["template"] = template,
                ["permissions"] = ToJsonArray(distinctPermissions),
                ["sdkVersion"] = AioSdkInfo.Version,
                ["sdkPackageVersion"] = packageVersion,
                ["files"] = ToJsonArray(files.Keys),
                ["commands"] = ToJsonArray(commands),
                ["nextSteps"] = new JsonArray
                {
                    "Run aio.plugin.test with {\"path\":\"" + projectRelativePath + "\"} or execute the commands above.",
                    "Add capabilities, skills, categories, file handlers, enrichers, tools and resources in Configure(IPluginBuilder).",
                    "Call aio.guide.explain (topic 'plugin-project', 'manifest', 'capabilities', 'skills') and load related skills as needed before asking the user."
                }
            };

            return CapabilityResult.Ok(output);
        }

        private static string BuildProjectName(string source)
        {
            var trimmed = source.Trim();
            var useDots = trimmed.Contains('.');
            var parts = Regex.Split(trimmed, "[^A-Za-z0-9]+")
                .Where(part => part.Length > 0)
                .Select(ToPascalIdentifier)
                .Where(part => part.Length > 0)
                .ToList();
            if (parts.Count == 0)
            {
                return "";
            }

            var joined = useDots ? string.Join('.', parts) : string.Concat(parts);
            if (char.IsDigit(joined[0]))
            {
                joined = "Plugin" + joined;
            }

            return joined;
        }

        private static string ToPascalIdentifier(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }

            var builder = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                if (char.IsAsciiLetterOrDigit(ch))
                {
                    builder.Append(ch);
                }
            }

            if (builder.Length == 0)
            {
                return "";
            }

            builder[0] = char.ToUpperInvariant(builder[0]);
            return builder.ToString();
        }

        private static string Humanize(string value)
        {
            var words = Regex.Split(value.Trim(), "[^A-Za-z0-9]+|[._-]+")
                .Where(part => part.Length > 0)
                .Select(part => char.ToUpperInvariant(part[0]) + part[1..]);
            var result = string.Join(' ', words);
            return string.IsNullOrWhiteSpace(result) ? value : result;
        }

        private static string DerivePluginId(string value)
        {
            var id = value.Trim().ToLowerInvariant();
            id = Regex.Replace(id, "[^a-z0-9._-]+", ".");
            id = Regex.Replace(id, "\\.{2,}", ".");
            id = id.Trim('.', '-', '_');
            return string.IsNullOrWhiteSpace(id) ? "my.plugin" : id;
        }

        private static bool IsValidDottedIdentifier(string value) =>
            !string.IsNullOrWhiteSpace(value) &&
            value.Split('.').All(IsValidIdentifier);

        private static bool IsValidIdentifier(string value) =>
            !string.IsNullOrWhiteSpace(value) &&
            (char.IsAsciiLetter(value[0]) || value[0] == '_') &&
            value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

        private static string GetSdkPackageVersion()
        {
            var assembly = typeof(AioSdkInfo).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational.IndexOf('+');
                return plus >= 0 ? informational[..plus] : informational;
            }

            var version = assembly.GetName().Version;
            return version is null ? AioSdkInfo.Version : version.ToString(3);
        }

        private static string BuildCsproj(string projectName, string namespaceName, string sdkPackageVersion) =>
            $$"""
            <Project Sdk="Microsoft.NET.Sdk">

              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <RootNamespace>{{namespaceName}}</RootNamespace>
                <AssemblyName>{{projectName}}</AssemblyName>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="AIO.Sdk" Version="{{sdkPackageVersion}}" />
              </ItemGroup>

              <ItemGroup>
                <None Include="aio.plugin.json" CopyToOutputDirectory="PreserveNewest" />
              </ItemGroup>

            </Project>
            """;

        private static string BuildManifest(
            string pluginId,
            string displayName,
            string version,
            string description,
            string publisher,
            string projectName,
            string namespaceName,
            string pluginClass,
            IReadOnlyList<string> permissions,
            string template,
            string capabilityId,
            string categoryId,
            string skillId)
        {
            var manifest = new JsonObject
            {
                ["id"] = pluginId,
                ["name"] = displayName,
                ["version"] = version,
                ["description"] = description,
                ["publisher"] = publisher,
                ["sdkVersion"] = AioSdkInfo.Version,
                ["entryAssembly"] = projectName + ".dll",
                ["entryType"] = namespaceName + "." + pluginClass,
                ["permissions"] = new JsonArray(permissions.Select(p => (JsonNode?)JsonValue.Create(p)).ToArray())
            };

            if (template == "sample")
            {
                manifest["contributions"] = new JsonObject
                {
                    ["capabilities"] = new JsonArray(capabilityId),
                    ["skills"] = new JsonArray(skillId),
                    ["categories"] = new JsonArray(categoryId)
                };
            }

            return manifest.ToJsonString(AioJson.IndentedOptions);
        }

        private static string BuildEmptyPlugin(string namespaceName, string pluginClass, string pluginId, string displayName) =>
            $$"""
            using AIO.Sdk;

            namespace {{namespaceName}};

            /// <summary>
            /// Entry point for the {{displayName}} AIO MCP plugin.
            /// </summary>
            public sealed class {{pluginClass}} : IAioPlugin
            {
                public void Configure(IPluginBuilder builder)
                {
                    // Register capabilities, skills, categories, file handlers, enrichers,
                    // context providers, tools and resources here. Examples:
                    //
                    // builder.AddCategory(new AIO.Sdk.Categories.TaskCategoryDescriptor
                    // {
                    //     Id = "{{pluginId}}.tasks",
                    //     Name = "{{displayName}} Tasks",
                    //     Description = "Tasks provided by {{displayName}}."
                    // });
                    //
                    // builder.AddCapability<MyCapability>();
                    // builder.AddSkill(new AIO.Sdk.Skills.SkillDescriptor { ... });
                }
            }
            """;

        private static string BuildSamplePlugin(
            string namespaceName,
            string pluginClass,
            string displayName,
            string categoryId,
            string capabilityId,
            string skillId) =>
            $$"""
            using AIO.Sdk;
            using AIO.Sdk.Categories;
            using AIO.Sdk.Skills;

            namespace {{namespaceName}};

            /// <summary>
            /// Entry point for the {{displayName}} AIO MCP plugin.
            /// </summary>
            public sealed class {{pluginClass}} : IAioPlugin
            {
                public void Configure(IPluginBuilder builder)
                {
                    builder
                        .AddCategory(new TaskCategoryDescriptor
                        {
                            Id = "{{categoryId}}",
                            Name = "{{displayName}}",
                            Description = "Tasks provided by {{displayName}}.",
                            Tags = ["{{categoryId}}"],
                            Capabilities = ["{{capabilityId}}"],
                            Skills = ["{{skillId}}"]
                        })
                        .AddCapability<EchoCapability>()
                        .AddSkill(new SkillDescriptor
                        {
                            Id = "{{skillId}}",
                            Name = "{{displayName}} Guide",
                            Description = "How to use {{displayName}} capabilities.",
                            Instructions = "Use {{capabilityId}} with a 'text' argument to echo text.",
                            RequiredCapabilities = ["{{capabilityId}}"],
                            Categories = ["{{categoryId}}"]
                        });
                }
            }
            """;

        private static string BuildSampleCapability(string namespaceName, string capabilityId, string categoryId) =>
            $$"""
            using System.Text.Json.Nodes;
            using AIO.Sdk;
            using AIO.Sdk.Capabilities;

            namespace {{namespaceName}};

            public sealed class EchoCapability : ICapability
            {
                public CapabilityDescriptor Describe() => new()
                {
                    Id = "{{capabilityId}}",
                    Name = "Echo",
                    Description = "Echoes supplied text and reports the active project name.",
                    Tags = ["sample", "echo"],
                    Categories = ["{{categoryId}}"],
                    Inputs = ["text"],
                    Outputs = ["text"],
                    InputSchema = JsonNode.Parse("{\"type\":\"object\",\"required\":[\"text\"],\"properties\":{\"text\":{\"type\":\"string\"} } }")
                };

                public Task<CapabilityResult> ExecuteAsync(
                    CapabilityInvocation invocation,
                    CancellationToken cancellationToken)
                {
                    var text = invocation.GetStringArgument("text");
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        return Task.FromResult(CapabilityResult.Fail("The 'text' argument is required.", "invalid_arguments"));
                    }

                    return Task.FromResult(CapabilityResult.Ok(new JsonObject
                    {
                        ["text"] = text,
                        ["project"] = invocation.Services.Project.Name
                    }));
                }
            }
            """;

        private static string BuildReadme(
            string displayName,
            string pluginId,
            string description,
            string projectRelativePath,
            string pluginClass,
            string template,
            IReadOnlyList<string> permissions,
            string capabilityId,
            string skillId)
        {
            var permissionsText = permissions.Count == 0 ? "(none)" : string.Join(", ", permissions);
            var sampleCommand = template == "sample"
                ? "aio-mcp dev ./bin/Release/net10.0 call-capability " + capabilityId + " '{\"text\":\"hello\"}'"
                : "# aio-mcp dev ./bin/Release/net10.0 call-capability <capability-id> '{}'";

            return $$"""
            # {{displayName}}

            {{description}}

            - Plugin id: `{{pluginId}}`
            - Entry class: `{{pluginClass}}`
            - Template: `{{template}}`
            - Declared permissions: {{permissionsText}}

            ## Build and test locally (no install)

            ```bash
            dotnet build -c Release
            aio-mcp dev ./bin/Release/net10.0 list-actions
            {{sampleCommand}}
            ```

            Or from the project root run the built-in capability:

            ```json
            { "path": "{{projectRelativePath}}", "build": true, "check": true }
            ```

            using `aio.plugin.test`. The sample skill id is `{{skillId}}`.

            ## Install

            ```bash
            aio-mcp install ./bin/Release/net10.0 --grant --trust
            ```

            Restart your MCP client after installing. See `aio.guide.explain` for API, testing,
            publishing and troubleshooting guides, and load the `aio-plugin-authoring` skill.
            """;
        }

        private static JsonArray ToJsonArray(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                array.Add(value);
            }

            return array;
        }
    }
}

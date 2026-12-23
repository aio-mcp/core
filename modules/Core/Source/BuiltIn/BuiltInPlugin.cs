using System.Reflection;
using AIO.Core.Plugins;
using AIO.Sdk;
using AIO.Sdk.Categories;
using AIO.Sdk.Skills;

namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// The built-in <c>aio.core</c> plugin. It ships with AIO.Core, is always loaded and trusted,
    /// and contributes self-documenting knowledge: the guide/explain capability, plugin project
    /// scaffolding and plugin test capabilities plus authoring skills and task categories.
    /// </summary>
    internal sealed class BuiltInPlugin : IAioPlugin
    {
        public const string PluginId = "aio.core";
        public const string DisplayName = "AIO Core";
        public const string OfficialPluginSearchCapabilityId = "aio.plugin.official.search";
        public const string OfficialPluginsSkillId = "aio-official-plugins";

        public static bool IsHostReservedCapabilityId(string? capabilityId) =>
            !string.IsNullOrWhiteSpace(capabilityId) &&
            capabilityId.StartsWith("aio.plugin.official.", StringComparison.OrdinalIgnoreCase);

        public static bool IsHostReservedSkillId(string? skillId) =>
            !string.IsNullOrWhiteSpace(skillId) &&
            (string.Equals(skillId, OfficialPluginsSkillId, StringComparison.OrdinalIgnoreCase) ||
             skillId.StartsWith("aio-official-", StringComparison.OrdinalIgnoreCase));

        public static string ToProjectRelativePath(AIO.Sdk.Execution.IProjectContext project, string absolutePath)
        {
            return Path.GetRelativePath(project.RootPath, absolutePath).Replace('\\', '/');
        }

        public static bool IsBuiltInPluginId(string? pluginId) =>
            string.Equals(pluginId, PluginId, StringComparison.OrdinalIgnoreCase);

        public static AioPermission DeclaredPermissions =>
            AioPermission.FileSystemRead | AioPermission.FileSystemWrite |
            AioPermission.ProcessExecution | AioPermission.NetworkAccess;

        public void Configure(IPluginBuilder builder)
        {
            builder
                .AddCategory(new TaskCategoryDescriptor
                {
                    Id = "aio.plugin-development",
                    Name = "Build an AIO MCP Plugin",
                    Description =
                        "Create, scaffold, author, test, install and publish AIO MCP plugins with AIO.Sdk. " +
                        "Includes empty project creation, capability/skill authoring guides, local dev testing " +
                        "and NuGet/Git distribution.",
                    Tags = ["aio-mcp", "plugin", "sdk", "development", "dotnet", "csharp", "scaffold", "test", "publish"],
                    Capabilities = ["aio.guide.explain", "aio.plugin.create", "aio.plugin.test"],
                    Skills =
                    [
                        "aio-plugin-authoring",
                        "aio-plugin-capabilities",
                        "aio-plugin-extensions",
                        "aio-plugin-testing",
                        "aio-plugin-publishing"
                    ],
                    Examples =
                    [
                        "Create an empty AIO MCP plugin project",
                        "Add a capability, skill, file handler or enricher to an AIO MCP plugin",
                        "Test an AIO MCP plugin locally in dev mode",
                        "Publish an AIO MCP plugin to NuGet or GitHub"
                    ]
                })
                .AddCategory(new TaskCategoryDescriptor
                {
                    Id = "aio.platform-help",
                    Name = "AIO MCP Help & Reference",
                    Description =
                        "Explain how anything in AIO MCP works: CLI commands, MCP tools and resources, workflow " +
                        "stages and gates, permissions, configuration, project context, execution, events and " +
                        "plugin authoring. Use before asking the user for AIO MCP information.",
                    Tags = ["aio-mcp", "help", "guide", "documentation", "workflow", "mcp", "tools", "reference"],
                    Related = ["aio.plugin-development"],
                    Capabilities = ["aio.guide.explain", "aio.plugin.create", "aio.plugin.test"],
                    Skills = ["aio-platform-guide", "aio-plugin-authoring", "aio-plugin-testing"],
                    Examples =
                    [
                        "Explain how AIO MCP workflow stages and check-in gates work",
                        "How do I run a capability asynchronously?",
                        "How do I configure plugin permissions and trust?",
                        "What built-in skills and capabilities are available?"
                    ]
                })
                .AddCategory(new TaskCategoryDescriptor
                {
                    Id = "aio.official-plugins",
                    Name = "Official AIO MCP Plugins",
                    Description =
                        "Search the official aio-mcp GitHub organisation for plugin repositories, pull their " +
                        "READMEs and installation instructions, and ask the user whether they want to use any " +
                        "official plugins. Host-only internal feature of the built-in aio.core plugin.",
                    Tags =
                    [
                        "aio-mcp", "official", "plugin", "plugins", "github", "repository", "readme",
                        "install", "discovery", "catalog", "internal"
                    ],
                    Related = ["aio.plugin-development"],
                    Capabilities = [OfficialPluginSearchCapabilityId],
                    Skills = [OfficialPluginsSkillId],
                    Examples =
                    [
                        "Search official aio-mcp plugins for C# code intelligence or git tooling",
                        "What official aio-mcp plugins can help with this task?",
                        "Show the README and install command for an official aio-mcp plugin"
                    ]
                });

            var explain = new ExplainCapability();
            var create = new PluginCreateCapability();
            var test = new PluginTestCapability();
            var official = new OfficialPluginSearchCapability();
            builder
                .AddCapability(explain.Describe(), explain.ExecuteAsync)
                .AddCapability(create.Describe(), create.ExecuteAsync)
                .AddCapability(test.Describe(), test.ExecuteAsync)
                .AddCapability(official.Describe(), official.ExecuteAsync);

            foreach (var skill in BuiltInSkills.All)
            {
                builder.AddSkill(skill);
            }
        }

        public static PluginBuilder BuildContributions()
        {
            var builder = new PluginBuilder();
            new BuiltInPlugin().Configure(builder);
            return builder;
        }

        public static PluginManifest CreateManifest(PluginBuilder builder) => new()
        {
            Id = PluginId,
            Name = DisplayName,
            Version = GetVersion(),
            Description =
                "Built-in AIO Core plugin providing self-documenting AIO MCP guides, official plugin catalogue " +
                "search, plugin project scaffolding, plugin test tooling, authoring skills and help task categories.",
            Publisher = "aio-mcp",
            SdkVersion = AioSdkInfo.Version,
            EntryAssembly = "AIO.Core.dll",
            EntryType = typeof(BuiltInPlugin).FullName,
            Permissions =
            [
                nameof(AioPermission.FileSystemRead),
                nameof(AioPermission.FileSystemWrite),
                nameof(AioPermission.ProcessExecution),
                nameof(AioPermission.NetworkAccess)
            ],
            Contributions = new ContributionsInfo
            {
                Capabilities = builder.Capabilities.Select(c => c.Descriptor.Id).ToList(),
                Skills = builder.Skills.Select(s => s.Descriptor.Id).ToList(),
                Categories = builder.Categories.Select(c => c.Descriptor.Id).ToList()
            }
        };

        public static string GetVersion()
        {
            var assembly = typeof(BuiltInPlugin).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                var plus = informational.IndexOf('+');
                return plus >= 0 ? informational[..plus] : informational;
            }

            var version = assembly.GetName().Version;
            return version is null ? AioSdkInfo.Version : version.ToString(3);
        }
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Sdk;

namespace AIO.Core.Configuration;

/// <summary>
/// Project-level configuration loaded from the nearest aio.config file. The raw JSON object is
/// retained so plugin-owned sections and unknown future fields are preserved.
/// </summary>
public sealed class ProjectConfig
{
    public const string FileName = "aio.config";

    private ProjectConfig(string rootDirectory, string? configPath, JsonObject root)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        ConfigPath = configPath;
        Root = root;
    }

    public string RootDirectory { get; }
    public string? ConfigPath { get; }
    public JsonObject Root { get; }
    public bool Exists => ConfigPath is not null;

    public int Version => Root["version"]?.GetValue<int>() ?? 1;

    public string ProjectName
    {
        get
        {
            var name = Root["project"]?["name"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(name) ? Path.GetFileName(RootDirectory) : name;
        }
    }

    public string ProjectDescription => Root["project"]?["description"]?.GetValue<string>() ?? "";

    public IReadOnlyList<string> EnabledPlugins => ReadStringArray(Root["plugins"]?["enabled"]);
    public IReadOnlyList<string> DisabledPlugins => ReadStringArray(Root["plugins"]?["disabled"]);

    public IReadOnlyList<string> ProjectAllowedPermissions => ReadStringArray(Root["permissions"]?["allowed"]);
    public IReadOnlyList<string> ProjectDeniedPermissions => ReadStringArray(Root["permissions"]?["denied"]);

    public static ProjectConfig LoadOrCreate(string startDirectory)
    {
        var cwd = Path.GetFullPath(startDirectory);
        if (!Directory.Exists(cwd))
        {
            throw new DirectoryNotFoundException($"Working directory does not exist: {cwd}");
        }

        var dir = new DirectoryInfo(cwd);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, FileName);
            if (File.Exists(candidate))
            {
                var text = File.ReadAllText(candidate);
                var root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                }) as JsonObject ?? throw new JsonException($"'{candidate}' must contain a JSON object.");
                return new ProjectConfig(dir.FullName, candidate, root);
            }

            dir = dir.Parent;
        }

        var defaultRoot = new JsonObject
        {
            ["version"] = 1,
            ["project"] = new JsonObject
            {
                ["name"] = Path.GetFileName(cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                ["description"] = ""
            },
            ["plugins"] = new JsonObject
            {
                ["enabled"] = new JsonArray(),
                ["disabled"] = new JsonArray()
            },
            ["settings"] = new JsonObject(),
            ["capabilities"] = new JsonObject(),
            ["skills"] = new JsonObject(),
            ["context"] = new JsonObject()
        };

        return new ProjectConfig(cwd, null, defaultRoot);
    }

    /// <summary>Project policy controls plugin filtering. An empty enabled list means all installed plugins are eligible.</summary>
    public bool IsPluginEnabled(string pluginId)
    {
        if (DisabledPlugins.Contains(pluginId, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var enabled = EnabledPlugins;
        return enabled.Count == 0 || enabled.Contains(pluginId, StringComparer.OrdinalIgnoreCase);
    }

    public JsonObject? GetPluginSection(string pluginId)
    {
        if (Root["plugins"] is not JsonObject plugins)
        {
            return null;
        }

        return plugins[pluginId] as JsonObject;
    }

    public JsonObject? GetPluginSettings(string pluginId)
    {
        return GetPluginSection(pluginId)?["settings"] as JsonObject;
    }

    public JsonNode? GetSection(string name) => Root[name]?.DeepClone();

    public string ToJson(bool indented = true)
    {
        return Root.ToJsonString(indented ? AioJson.IndentedOptions : AioJson.Options);
    }

    public static IReadOnlyList<string> ReadStringArray(JsonNode? node)
    {
        if (node is not JsonArray array)
        {
            return [];
        }

        return array
            .Select(item => item?.GetValue<string>())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Select(item => item!)
            .ToList();
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AIO.Sdk;

namespace AIO.Core.Configuration;

public sealed class GlobalConfig
{
    public int Version { get; set; } = 1;
    public RuntimeConfig Runtime { get; set; } = new();
    public PermissionsConfig Permissions { get; set; } = new();
    public Dictionary<string, PluginGlobalConfig> Plugins { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, JsonElement> Preferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, JsonElement> Skills { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    public PluginGlobalConfig? GetPlugin(string pluginId)
    {
        return Plugins.TryGetValue(pluginId, out var value) ? value : null;
    }

    public bool TryGetPluginSettings(string pluginId, out JsonElement settings)
    {
        if (Plugins.TryGetValue(pluginId, out var plugin) && plugin.Settings is not null)
        {
            settings = JsonSerializer.SerializeToElement(plugin.Settings, AioJson.Options);
            return true;
        }

        settings = default;
        return false;
    }
}

public sealed class RuntimeConfig
{
    public string LogLevel { get; set; } = "info";
    public int DefaultTimeoutMs { get; set; } = 300_000;
    public int DefaultWaitMs { get; set; } = 60_000;
    public int MaxInlineResultBytes { get; set; } = 32_768;
    public int EnrichmentTimeoutMs { get; set; } = 20_000;
    public int ContextProviderTimeoutMs { get; set; } = 15_000;
    public bool AutoLoadPlugins { get; set; } = true;
}

public sealed class PermissionsConfig
{
    public List<string> Granted { get; set; } = ["FileSystemRead", "GitRead"];
    public List<string> Denied { get; set; } = [];
    public List<string> TrustedPlugins { get; set; } = [];
    public Dictionary<string, List<string>> PluginGrants { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PluginGlobalConfig
{
    public bool? Enabled { get; set; }
    public JsonObject? Settings { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public static class GlobalConfigStore
{
    public static GlobalConfig LoadOrCreate(GlobalStorage storage, out bool created)
    {
        if (File.Exists(storage.ConfigPath))
        {
            created = false;
            try
            {
                var json = File.ReadAllText(storage.ConfigPath);
                var config = JsonSerializer.Deserialize<GlobalConfig>(json, AioJson.Options) ?? new GlobalConfig();
                config.Plugins = new Dictionary<string, PluginGlobalConfig>(config.Plugins ?? [], StringComparer.OrdinalIgnoreCase);
                config.Permissions.PluginGrants = new Dictionary<string, List<string>>(
                    config.Permissions.PluginGrants ?? [], StringComparer.OrdinalIgnoreCase);
                return config;
            }
            catch (JsonException)
            {
                // Preserve the broken file for diagnostics and start from defaults.
                var backup = storage.ConfigPath + $".invalid-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
                try
                {
                    File.Copy(storage.ConfigPath, backup, overwrite: true);
                }
                catch
                {
                    // Ignore backup failures; defaults will still be written.
                }
            }
        }

        created = true;
        var defaults = new GlobalConfig();
        Save(storage, defaults);
        return defaults;
    }

    public static void Save(GlobalStorage storage, GlobalConfig config)
    {
        Directory.CreateDirectory(storage.RootPath);
        var json = JsonSerializer.Serialize(config, AioJson.IndentedOptions);
        WriteAtomic(storage.ConfigPath, json);
    }

    public static void GrantPlugin(
        GlobalStorage storage,
        GlobalConfig config,
        string pluginId,
        IEnumerable<string> permissions,
        bool trust)
    {
        if (!config.Permissions.PluginGrants.TryGetValue(pluginId, out var grants))
        {
            grants = [];
            config.Permissions.PluginGrants[pluginId] = grants;
        }

        foreach (var permission in permissions)
        {
            if (!grants.Contains(permission, StringComparer.OrdinalIgnoreCase))
            {
                grants.Add(permission);
            }
        }

        if (trust && !config.Permissions.TrustedPlugins.Contains(pluginId, StringComparer.OrdinalIgnoreCase))
        {
            config.Permissions.TrustedPlugins.Add(pluginId);
        }

        Save(storage, config);
    }

    public static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}

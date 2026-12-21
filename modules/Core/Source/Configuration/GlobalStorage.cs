using System.Security.Cryptography;
using System.Text;

namespace AIO.Core.Configuration;

/// <summary>
/// Central storage layout rooted at $HOME/.aiomcp/ (or an override supplied by the host/tests).
/// </summary>
public sealed class GlobalStorage
{
    public const string DefaultDirectoryName = ".aiomcp";

    public GlobalStorage(string? rootPath = null)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            var envRoot = Environment.GetEnvironmentVariable("AIO_MCP_HOME");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            rootPath = !string.IsNullOrWhiteSpace(envRoot)
                ? envRoot
                : Path.Combine(home, DefaultDirectoryName);
        }

        RootPath = Path.GetFullPath(rootPath);
    }

    public string RootPath { get; }
    public string ExtensionsPath => Path.Combine(RootPath, "extensions");
    public string PluginsPath => Path.Combine(RootPath, "plugins");
    public string SkillsPath => Path.Combine(RootPath, "skills");
    public string CachePath => Path.Combine(RootPath, "cache");
    public string DataPath => Path.Combine(RootPath, "data");
    public string LogsPath => Path.Combine(RootPath, "logs");
    public string StatePath => Path.Combine(RootPath, "state");
    public string RegistryPath => Path.Combine(RootPath, "registry");
    public string ConfigPath => Path.Combine(RootPath, "config.json");
    public string LogFilePath => Path.Combine(LogsPath, "aio.log");
    public string ExecutionsStatePath => Path.Combine(StatePath, "executions");
    public string TasksStatePath => Path.Combine(StatePath, "tasks");
    public string ResultsCachePath => Path.Combine(CachePath, "results");
    public string ProjectCachePath => Path.Combine(CachePath, "projects");

    public void Initialize()
    {
        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(ExtensionsPath);
        Directory.CreateDirectory(PluginsPath);
        Directory.CreateDirectory(SkillsPath);
        Directory.CreateDirectory(CachePath);
        Directory.CreateDirectory(DataPath);
        Directory.CreateDirectory(LogsPath);
        Directory.CreateDirectory(StatePath);
        Directory.CreateDirectory(RegistryPath);
        Directory.CreateDirectory(ExecutionsStatePath);
        Directory.CreateDirectory(TasksStatePath);
        Directory.CreateDirectory(ResultsCachePath);
        Directory.CreateDirectory(ProjectCachePath);
    }

    public string GetPluginStoragePath(string pluginId)
    {
        var safe = SanitizePluginId(pluginId);
        var path = Path.Combine(PluginsPath, safe);
        Directory.CreateDirectory(path);
        return path;
    }

    public string GetProjectCachePath(string projectRoot)
    {
        var normalized = Path.GetFullPath(projectRoot);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16].ToLowerInvariant();
        var path = Path.Combine(ProjectCachePath, hash);
        Directory.CreateDirectory(path);
        return path;
    }

    public static string SanitizePluginId(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            throw new ArgumentException("Plugin id is required.", nameof(pluginId));
        }

        foreach (var ch in pluginId)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_'))
            {
                throw new ArgumentException($"Plugin id '{pluginId}' contains unsupported characters.", nameof(pluginId));
            }
        }

        if (pluginId.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Plugin id '{pluginId}' is invalid.", nameof(pluginId));
        }

        return pluginId;
    }
}

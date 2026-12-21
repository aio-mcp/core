using System.Text;
using System.Text.Json;
using AIO.Sdk;

namespace AIO.Core.Plugins;

/// <summary>
/// Isolated plugin storage rooted at ~/.aiomcp/plugins/{plugin-id}/.
/// </summary>
public sealed class PluginStorage : IPluginStorage
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public PluginStorage(string rootPath)
    {
        RootPath = Path.GetFullPath(rootPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Directory.CreateDirectory(RootPath);
    }

    public string RootPath { get; }

    public string GetPath(string relativePath)
    {
        if (relativePath is null)
        {
            throw new ArgumentNullException(nameof(relativePath));
        }

        var full = Path.GetFullPath(Path.Combine(RootPath, relativePath));
        if (!string.Equals(full, RootPath, PathComparison) &&
            !full.StartsWith(RootPath + Path.DirectorySeparatorChar, PathComparison))
        {
            throw new UnauthorizedAccessException(
                $"Path '{relativePath}' escapes plugin storage root.");
        }

        return full;
    }

    public bool Exists(string relativePath) => File.Exists(GetPath(relativePath)) || Directory.Exists(GetPath(relativePath));

    public async Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var path = GetPath(relativePath);
        return File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken) : null;
    }

    public async Task WriteTextAsync(string relativePath, string content, CancellationToken cancellationToken = default)
    {
        var path = GetPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), cancellationToken);
        File.Move(temp, path, overwrite: true);
    }

    public async Task<byte[]?> ReadBytesAsync(string relativePath, CancellationToken cancellationToken = default)
    {
        var path = GetPath(relativePath);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken) : null;
    }

    public async Task WriteBytesAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default)
    {
        var path = GetPath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temp, content, cancellationToken);
        File.Move(temp, path, overwrite: true);
    }

    public async Task<T?> ReadJsonAsync<T>(string relativePath, CancellationToken cancellationToken = default)
    {
        var text = await ReadTextAsync(relativePath, cancellationToken);
        return text is null ? default : JsonSerializer.Deserialize<T>(text, AioJson.Options);
    }

    public Task WriteJsonAsync<T>(string relativePath, T value, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(value, AioJson.IndentedOptions);
        return WriteTextAsync(relativePath, json, cancellationToken);
    }

    public IReadOnlyList<string> EnumerateFiles(string searchPattern = "*", bool recursive = true)
    {
        if (!Directory.Exists(RootPath))
        {
            return [];
        }

        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        return Directory.EnumerateFiles(RootPath, searchPattern, option)
            .Select(path => Path.GetRelativePath(RootPath, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    public bool Delete(string relativePath)
    {
        var path = GetPath(relativePath);
        if (File.Exists(path))
        {
            File.Delete(path);
            return true;
        }

        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
            return true;
        }

        return false;
    }
}

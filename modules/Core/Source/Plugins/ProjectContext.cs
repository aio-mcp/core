using System.Runtime.InteropServices;
using AIO.Core.Configuration;
using AIO.Sdk.Execution;

namespace AIO.Core.Plugins;

/// <summary>
/// Project context shared by core services and plugins. All path resolution is confined to the
/// project root discovered from aio.config.
/// </summary>
public sealed class ProjectContext : IProjectContext
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public ProjectContext(ProjectConfig config)
    {
        RootPath = Canonicalize(config.RootDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Name = config.ProjectName;
        ConfigPath = config.ConfigPath;
    }

    public string RootPath { get; }
    public string Name { get; }
    public string? ConfigPath { get; }

    public string ResolvePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A path is required.", nameof(path));
        }

        var expanded = path.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
            : path;

        var full = Path.IsPathRooted(expanded)
            ? Canonicalize(expanded)
            : Canonicalize(Path.Combine(RootPath, expanded));

        if (!IsPathWithinProject(full))
        {
            throw new UnauthorizedAccessException(
                $"Path '{path}' resolves outside the project root '{RootPath}'.");
        }

        return full;
    }

    public bool IsPathWithinProject(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var full = Canonicalize(path)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, RootPath, PathComparison))
        {
            return true;
        }

        var rootWithSeparator = RootPath + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSeparator, PathComparison);
    }

    public string ToProjectRelativePath(string absolutePath)
    {
        return Path.GetRelativePath(RootPath, Canonicalize(absolutePath)).Replace('\\', '/');
    }

    /// <summary>
    /// Resolve symlinks in existing path components (for example /var -> /private/var on macOS)
    /// so containment checks are consistent with canonical paths returned by external tools.
    /// Non-existent trailing components are preserved.
    /// </summary>
    private static string Canonicalize(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            return full;
        }

        var suffix = new Stack<string>();
        var current = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (current.Length == 0)
        {
            current = Path.DirectorySeparatorChar.ToString();
        }

        while (!File.Exists(current) && !Directory.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
            {
                return full;
            }

            suffix.Push(Path.GetFileName(current));
            current = parent;
        }

        var resolved = TryRealPath(current) ?? current;
        while (suffix.Count > 0)
        {
            resolved = Path.Combine(resolved, suffix.Pop());
        }

        return Path.GetFullPath(resolved);
    }

    private static string? TryRealPath(string path)
    {
        try
        {
            var pointer = realpath(path, IntPtr.Zero);
            if (pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUTF8(pointer);
            }
            finally
            {
                free(pointer);
            }
        }
        catch
        {
            return null;
        }
    }

    [DllImport("libc", SetLastError = true)]
    private static extern IntPtr realpath(string path, IntPtr resolvedPath);

    [DllImport("libc")]
    private static extern void free(IntPtr pointer);
}

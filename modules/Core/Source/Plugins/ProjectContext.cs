using System.Runtime.InteropServices;
using AIO.Core.Configuration;
using AIO.Sdk.Execution;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Project context shared by core services and plugins. All path resolution is confined to the
    /// project root discovered from aio.config.
    /// </summary>
    /// <remarks>
    /// Paths are canonicalized by resolving symlinks in existing components before containment checks.
    /// This guarantees that paths returned by external tools and by the context compare consistently.
    /// </remarks>
    /// <example>
    /// <code>
    /// var context = new ProjectContext(projectConfig);
    /// string file = context.ResolvePath("docs/readme.md");
    /// bool inside = context.IsPathWithinProject(file);
    /// </code>
    /// </example>
    public sealed class ProjectContext : IProjectContext
    {
        /// <summary>
        /// The string comparison used for path prefix checks, case-insensitive on Windows and ordinal elsewhere.
        /// </summary>
        private static readonly StringComparison PathComparison =
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Initializes a new project context from the loaded project configuration.
        /// </summary>
        /// <param name="config">The project configuration providing the root directory, name and config path.</param>
        /// <remarks>The configured root directory is canonicalized and stripped of trailing separators.</remarks>
        /// <example>
        /// <code>
        /// var context = new ProjectContext(config);
        /// </code>
        /// </example>
        public ProjectContext(ProjectConfig config)
        {
            // Canonicalize the root once so all containment checks use the same normalized form.
            RootPath = Canonicalize(config.RootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Name = config.ProjectName;
            ConfigPath = config.ConfigPath;
        }

        /// <summary>
        /// Gets the canonical project root directory.
        /// </summary>
        public string RootPath { get; }

        /// <summary>
        /// Gets the display name of the project.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the path to the project configuration file, if known.
        /// </summary>
        public string? ConfigPath { get; }

        /// <summary>
        /// Resolves a user-supplied path against the project root and ensures it stays inside the project.
        /// </summary>
        /// <param name="path">An absolute path, a <c>~/</c>-prefixed path, or a path relative to the project root.</param>
        /// <returns>The canonical full path confined to the project root.</returns>
        /// <remarks>
        /// Existing symlinked components are resolved before the containment check, so a symlink
        /// pointing outside the project is rejected.
        /// </remarks>
        /// <exception cref="ArgumentException">Thrown when <paramref name="path"/> is null or whitespace.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the resolved path lies outside the project root.</exception>
        /// <example>
        /// <code>
        /// string resolved = context.ResolvePath("src/Program.cs");
        /// Console.WriteLine(resolved);
        /// </code>
        /// </example>
        public string ResolvePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A path is required.", nameof(path));
            }

            // Expand a leading ~/ to the current user's profile directory before resolution.
            var expanded = path.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..])
                : path;

            // Absolute paths are canonicalized directly; relative paths are anchored at the project root.
            var full = Path.IsPathRooted(expanded)
                ? Canonicalize(expanded)
                : Canonicalize(Path.Combine(RootPath, expanded));

            // Reject any path that escapes the project root after symlink-aware canonicalization.
            if (!IsPathWithinProject(full))
            {
                throw new UnauthorizedAccessException(
                    $"Path '{path}' resolves outside the project root '{RootPath}'.");
            }

            return full;
        }

        /// <summary>
        /// Determines whether a path is the project root or resides beneath it.
        /// </summary>
        /// <param name="path">The path to test; may be relative or absolute.</param>
        /// <returns><see langword="true"/> when the canonical path is within the project root; otherwise <see langword="false"/>.</returns>
        /// <remarks>Symlinked path components are resolved before comparison.</remarks>
        /// <example>
        /// <code>
        /// bool inside = context.IsPathWithinProject("docs/readme.md");
        /// </code>
        /// </example>
        public bool IsPathWithinProject(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            // Canonicalize before comparing so symlinked roots and paths match consistently.
            var full = Canonicalize(path)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // The project root itself is always considered within the project.
            if (string.Equals(full, RootPath, PathComparison))
            {
                return true;
            }

            // Require a separator boundary so sibling directories with a shared prefix are rejected.
            var rootWithSeparator = RootPath + Path.DirectorySeparatorChar;
            return full.StartsWith(rootWithSeparator, PathComparison);
        }

        /// <summary>
        /// Converts an absolute path into a forward-slash path relative to the project root.
        /// </summary>
        /// <param name="absolutePath">The absolute path to relativize; canonicalized before conversion.</param>
        /// <returns>The project-relative path using <c>/</c> separators.</returns>
        /// <example>
        /// <code>
        /// string relative = context.ToProjectRelativePath("/repo/docs/a.md");
        /// </code>
        /// </example>
        public string ToProjectRelativePath(string absolutePath)
        {
            // Canonicalize first so relative output matches the canonical project root.
            return Path.GetRelativePath(RootPath, Canonicalize(absolutePath)).Replace('\\', '/');
        }

        /// <summary>
        /// Resolve symlinks in existing path components (for example /var -> /private/var on macOS)
        /// so containment checks are consistent with canonical paths returned by external tools.
        /// Non-existent trailing components are preserved.
        /// </summary>
        /// <param name="path">The path to canonicalize; may contain non-existent trailing components.</param>
        /// <returns>The canonical full path with existing symlinked components resolved.</returns>
        /// <remarks>
        /// On Windows the method returns <see cref="Path.GetFullPath(string)"/> unchanged because native
        /// symlink resolution is not performed there. On Unix-like systems it walks upward until it finds
        /// an existing ancestor, resolves it with <c>realpath</c>, then re-appends the missing suffix.
        /// </remarks>
        /// <example>
        /// <code>
        /// string canonical = Canonicalize("/var/folders/new-file.txt");
        /// // On macOS: /private/var/folders/new-file.txt
        /// </code>
        /// </example>
        private static string Canonicalize(string path)
        {
            var full = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows())
            {
                return full;
            }

            // Collect trailing components that do not yet exist so they can be appended after resolving the ancestor.
            var suffix = new Stack<string>();
            var current = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            // A root-only path trims to empty; restore the single separator so the upward walk can terminate.
            if (current.Length == 0)
            {
                current = Path.DirectorySeparatorChar.ToString();
            }

            // Walk up until an existing ancestor is found.
            while (!File.Exists(current) && !Directory.Exists(current))
            {
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.Ordinal))
                {
                    // Reached the file system root without finding an existing component; keep the original path.
                    return full;
                }

                suffix.Push(Path.GetFileName(current));
                current = parent;
            }

            // Resolve the existing ancestor, falling back to the ancestor itself if realpath fails.
            var resolved = TryRealPath(current) ?? current;

            // Re-attach the non-existent trailing components in original order.
            while (suffix.Count > 0)
            {
                resolved = Path.Combine(resolved, suffix.Pop());
            }

            return Path.GetFullPath(resolved);
        }

        /// <summary>
        /// Attempts to resolve a path to its canonical form using the native <c>realpath</c> function.
        /// </summary>
        /// <param name="path">An existing file system path to resolve.</param>
        /// <returns>The canonical path, or <see langword="null"/> when resolution fails.</returns>
        /// <remarks>The returned native buffer is copied to a managed string and freed before returning.</remarks>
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
                    // Copy the UTF-8 native string before freeing the buffer in the finally block.
                    return Marshal.PtrToStringUTF8(pointer);
                }
                finally
                {
                    free(pointer);
                }
            }
            catch
            {
                // Native interop failures degrade gracefully to the caller's fallback path.
                return null;
            }
        }

        /// <summary>
        /// Native POSIX <c>realpath</c> entry point used to resolve symlinks in existing paths.
        /// </summary>
        /// <param name="path">The path to resolve.</param>
        /// <param name="resolvedPath">A preallocated buffer pointer, or <see cref="IntPtr.Zero"/> to allocate one.</param>
        /// <returns>A pointer to the resolved path string, or <see cref="IntPtr.Zero"/> on failure.</returns>
        /// <remarks>The returned pointer must be released with <c>free</c> when <paramref name="resolvedPath"/> is <see cref="IntPtr.Zero"/>.</remarks>
        [DllImport("libc", SetLastError = true)]
        private static extern IntPtr realpath(string path, IntPtr resolvedPath);

        /// <summary>
        /// Native C runtime <c>free</c> entry point used to release buffers returned by <c>realpath</c>.
        /// </summary>
        /// <param name="pointer">The unmanaged memory pointer to release.</param>
        /// <remarks>Only called for pointers allocated by <see cref="realpath"/>.</remarks>
        [DllImport("libc")]
        private static extern void free(IntPtr pointer);
    }
}

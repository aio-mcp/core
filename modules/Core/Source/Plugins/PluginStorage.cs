using System.Text;
using System.Text.Json;
using AIO.Sdk;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Isolated plugin storage rooted at ~/.aiomcp/plugins/{plugin-id}/.
    /// </summary>
    /// <remarks>
    /// All relative paths are resolved against <see cref="RootPath"/> and rejected when canonicalization
    /// would escape that directory. Writes are performed through a temporary file followed by an
    /// overwrite move so readers never observe partially written content.
    /// </remarks>
    /// <example>
    /// <code>
    /// var storage = new PluginStorage("/home/user/.aiomcp/plugins/demo.plugin");
    /// await storage.WriteJsonAsync("state.json", new { Count = 1 });
    /// string? text = await storage.ReadTextAsync("state.json");
    /// </code>
    /// </example>
    public sealed class PluginStorage : IPluginStorage
    {
        /// <summary>
        /// The string comparison used for path prefix checks, case-insensitive on Windows and ordinal elsewhere.
        /// </summary>
        private static readonly StringComparison PathComparison =
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Initializes a new plugin storage rooted at the specified directory.
        /// </summary>
        /// <param name="rootPath">The directory path used as the storage root; created if it does not exist.</param>
        /// <remarks>The path is canonicalized and trailing directory separators are removed.</remarks>
        /// <exception cref="IOException">Thrown when the root directory cannot be created.</exception>
        /// <example>
        /// <code>
        /// var storage = new PluginStorage("/home/user/.aiomcp/plugins/demo.plugin");
        /// </code>
        /// </example>
        public PluginStorage(string rootPath)
        {
            // Canonicalize once so all confinement checks compare fully qualified paths.
            RootPath = Path.GetFullPath(rootPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            Directory.CreateDirectory(RootPath);
        }

        /// <summary>
        /// Gets the canonical root directory that bounds all storage operations.
        /// </summary>
        public string RootPath { get; }

        /// <summary>
        /// Resolves a relative path to a full path confined within the plugin storage root.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <returns>The canonical full path within the storage root.</returns>
        /// <remarks>
        /// Traversal segments such as <c>..</c> are resolved before the containment check, so any path
        /// that would leave the root is rejected.
        /// </remarks>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the resolved path escapes <see cref="RootPath"/>.</exception>
        /// <example>
        /// <code>
        /// string path = storage.GetPath("cache/index.json");
        /// // GetPath(\"../secret\") throws UnauthorizedAccessException.
        /// </code>
        /// </example>
        public string GetPath(string relativePath)
        {
            if (relativePath is null)
            {
                throw new ArgumentNullException(nameof(relativePath));
            }

            // Combine and canonicalize first so traversal segments cannot survive the containment check.
            var full = Path.GetFullPath(Path.Combine(RootPath, relativePath));

            // Allow the root itself or any descendant; the separator check prevents sibling-prefix bypasses.
            if (!string.Equals(full, RootPath, PathComparison) &&
                !full.StartsWith(RootPath + Path.DirectorySeparatorChar, PathComparison))
            {
                throw new UnauthorizedAccessException(
                    $"Path '{relativePath}' escapes plugin storage root.");
            }

            return full;
        }

        /// <summary>
        /// Determines whether a file or directory exists at the specified relative path.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <returns><see langword="true"/> if a file or directory exists; otherwise <see langword="false"/>.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// bool exists = storage.Exists("state.json");
        /// </code>
        /// </example>
        public bool Exists(string relativePath) => File.Exists(GetPath(relativePath)) || Directory.Exists(GetPath(relativePath));

        /// <summary>
        /// Reads the contents of a text file relative to the storage root.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <param name="cancellationToken">A token used to cancel the asynchronous read.</param>
        /// <returns>The file contents, or <see langword="null"/> when the file does not exist.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// string? text = await storage.ReadTextAsync("notes.txt", cancellationToken);
        /// </code>
        /// </example>
        public async Task<string?> ReadTextAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            var path = GetPath(relativePath);
            // Return null rather than throwing for missing files so callers can implement defaults.
            return File.Exists(path) ? await File.ReadAllTextAsync(path, cancellationToken) : null;
        }

        /// <summary>
        /// Atomically writes UTF-8 text to a file relative to the storage root.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <param name="content">The text content to write.</param>
        /// <param name="cancellationToken">A token used to cancel the asynchronous write.</param>
        /// <remarks>Parent directories are created automatically and the file is written without a UTF-8 BOM.</remarks>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// await storage.WriteTextAsync("notes.txt", "hello", cancellationToken);
        /// </code>
        /// </example>
        public async Task WriteTextAsync(string relativePath, string content, CancellationToken cancellationToken = default)
        {
            var path = GetPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            // Write to a sibling temp file first, then replace the target to avoid partial writes.
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), cancellationToken);
            File.Move(temp, path, overwrite: true);
        }

        /// <summary>
        /// Reads the contents of a binary file relative to the storage root.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <param name="cancellationToken">A token used to cancel the asynchronous read.</param>
        /// <returns>The file bytes, or <see langword="null"/> when the file does not exist.</returns>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// byte[]? data = await storage.ReadBytesAsync("blob.bin", cancellationToken);
        /// </code>
        /// </example>
        public async Task<byte[]?> ReadBytesAsync(string relativePath, CancellationToken cancellationToken = default)
        {
            var path = GetPath(relativePath);
            // Missing files map to null rather than an exception.
            return File.Exists(path) ? await File.ReadAllBytesAsync(path, cancellationToken) : null;
        }

        /// <summary>
        /// Atomically writes binary data to a file relative to the storage root.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <param name="content">The bytes to write.</param>
        /// <param name="cancellationToken">A token used to cancel the asynchronous write.</param>
        /// <remarks>Parent directories are created automatically.</remarks>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// await storage.WriteBytesAsync("blob.bin", new byte[] { 1, 2, 3 }, cancellationToken);
        /// </code>
        /// </example>
        public async Task WriteBytesAsync(string relativePath, byte[] content, CancellationToken cancellationToken = default)
        {
            var path = GetPath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            // Stage writes in a unique temp file, then swap it into place for atomic replacement.
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(temp, content, cancellationToken);
            File.Move(temp, path, overwrite: true);
        }

        /// <summary>
        /// Reads and deserializes a JSON document relative to the storage root.
        /// </summary>
        /// <typeparam name="T">The type to deserialize the JSON document into.</typeparam>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <param name="cancellationToken">A token used to cancel the asynchronous read.</param>
        /// <returns>The deserialized value, or <see langword="default"/> when the file does not exist.</returns>
        /// <exception cref="JsonException">Thrown when the file contains invalid JSON.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// var settings = await storage.ReadJsonAsync&lt;PluginSettings&gt;("settings.json");
        /// </code>
        /// </example>
        public async Task<T?> ReadJsonAsync<T>(string relativePath, CancellationToken cancellationToken = default)
        {
            var text = await ReadTextAsync(relativePath, cancellationToken);
            // A missing file yields default so callers can apply fallback configuration.
            return text is null ? default : JsonSerializer.Deserialize<T>(text, AioJson.Options);
        }

        /// <summary>
        /// Serializes a value as indented JSON and writes it relative to the storage root.
        /// </summary>
        /// <typeparam name="T">The type of the value to serialize.</typeparam>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <param name="value">The value to serialize.</param>
        /// <param name="cancellationToken">A token used to cancel the asynchronous write.</param>
        /// <returns>A task representing the asynchronous write operation.</returns>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// await storage.WriteJsonAsync("settings.json", settings);
        /// </code>
        /// </example>
        public Task WriteJsonAsync<T>(string relativePath, T value, CancellationToken cancellationToken = default)
        {
            var json = JsonSerializer.Serialize(value, AioJson.IndentedOptions);
            return WriteTextAsync(relativePath, json, cancellationToken);
        }

        /// <summary>
        /// Enumerates files under the storage root with normalized forward-slash relative paths.
        /// </summary>
        /// <param name="searchPattern">The glob pattern used to filter file names.</param>
        /// <param name="recursive">When <see langword="true"/>, searches all subdirectories; otherwise only the root.</param>
        /// <returns>An ordinally sorted list of storage-relative file paths, or an empty list if the root is missing.</returns>
        /// <remarks>Relative paths always use <c>/</c> separators regardless of platform.</remarks>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; files = storage.EnumerateFiles("*.json", recursive: true);
        /// </code>
        /// </example>
        public IReadOnlyList<string> EnumerateFiles(string searchPattern = "*", bool recursive = true)
        {
            if (!Directory.Exists(RootPath))
            {
                return [];
            }

            var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
            return Directory.EnumerateFiles(RootPath, searchPattern, option)
                // Normalize separators so stored/returned paths are platform independent.
                .Select(path => Path.GetRelativePath(RootPath, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Deletes a file or directory relative to the storage root.
        /// </summary>
        /// <param name="relativePath">The path relative to the storage root.</param>
        /// <returns><see langword="true"/> if the target existed and was deleted; otherwise <see langword="false"/>.</returns>
        /// <remarks>Directories are deleted recursively.</remarks>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="relativePath"/> is <see langword="null"/>.</exception>
        /// <exception cref="UnauthorizedAccessException">Thrown when the path escapes the storage root.</exception>
        /// <example>
        /// <code>
        /// bool removed = storage.Delete("cache/old.json");
        /// </code>
        /// </example>
        public bool Delete(string relativePath)
        {
            var path = GetPath(relativePath);

            // Prefer file deletion when a file exists at the path.
            if (File.Exists(path))
            {
                File.Delete(path);
                return true;
            }

            // Directories are removed with all contained content.
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
                return true;
            }

            return false;
        }
    }
}

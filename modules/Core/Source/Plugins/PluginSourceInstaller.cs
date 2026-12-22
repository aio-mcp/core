using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using AIO.Core.Configuration;
using AIO.Sdk.Installation;

namespace AIO.Core.Plugins
{
    /// <summary>
    /// Resolves plugin references such as NuGet packages, Git repositories and local paths,
    /// then installs the resolved payload through <see cref="PluginInstaller"/>.
    /// </summary>
    internal static class PluginSourceInstaller
    {
        private static readonly HttpClient Http = new()
        {
            Timeout = TimeSpan.FromMinutes(5)
        };

        /// <summary>
        /// Installs a plugin from a local path or a plugin reference.
        /// </summary>
        public static async Task<PluginInstallResult> InstallAsync(
            GlobalStorage storage,
            GlobalConfig config,
            string source,
            bool grantPermissions,
            bool trust,
            CancellationToken cancellationToken = default)
        {
            if (File.Exists(source) || Directory.Exists(source))
            {
                return PluginInstaller.Install(storage, config, source, grantPermissions, trust);
            }

            if (!HasPluginReferencePrefix(source))
            {
                // Preserve the local-path error for a missing directory or manifest path.
                return PluginInstaller.Install(storage, config, source, grantPermissions, trust);
            }

            if (!PluginReference.TryParse(source, out var reference))
            {
                throw new ArgumentException($"Invalid plugin reference '{source}'.");
            }

            if (reference.SourceType == "local")
            {
                var localPath = ExpandHome(reference.Identifier);
                return PluginInstaller.Install(storage, config, localPath, grantPermissions, trust);
            }

            using var resolved = await ResolveAsync(reference, cancellationToken);
            return PluginInstaller.Install(storage, config, resolved.ManifestPath, grantPermissions, trust);
        }

        private static bool HasPluginReferencePrefix(string source)
        {
            return source.StartsWith("nuget:", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("github:", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("git:", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("local:", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) ||
                   source.StartsWith("git@", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task<ResolvedPluginSource> ResolveAsync(
            PluginReference reference,
            CancellationToken cancellationToken)
        {
            return reference.SourceType switch
            {
                "nuget" => await ResolveNuGetAsync(reference, cancellationToken),
                "github" or "git" => await ResolveGitAsync(reference, cancellationToken),
                _ => throw new ArgumentException($"Unsupported plugin source type '{reference.SourceType}'.")
            };
        }

        private static async Task<ResolvedPluginSource> ResolveNuGetAsync(
            PluginReference reference,
            CancellationToken cancellationToken)
        {
            var packageId = reference.Identifier;
            var packageLower = packageId.ToLowerInvariant();
            var baseUrl = reference.Options.TryGetValue("source", out var customSource) &&
                          !string.IsNullOrWhiteSpace(customSource)
                ? customSource.TrimEnd('/')
                : "https://api.nuget.org/v3-flatcontainer";

            var version = reference.Version;
            if (string.IsNullOrWhiteSpace(version))
            {
                version = await ResolveLatestStableNuGetVersionAsync(baseUrl, packageLower, packageId, cancellationToken);
            }

            var packageUrl = $"{baseUrl}/{Uri.EscapeDataString(packageLower)}/{Uri.EscapeDataString(version)}/{Uri.EscapeDataString(packageLower)}.{Uri.EscapeDataString(version)}.nupkg";
            var tempDirectory = CreateTempDirectory("nuget");
            try
            {
                var packagePath = Path.Combine(tempDirectory, $"{packageLower}.{version}.nupkg");
                await DownloadAsync(packageUrl, packagePath, $"NuGet package '{packageId}' {version}", cancellationToken);

                var extractDirectory = Path.Combine(tempDirectory, "package");
                try
                {
                    ZipFile.ExtractToDirectory(packagePath, extractDirectory);
                }
                catch (InvalidDataException ex)
                {
                    throw new InvalidOperationException(
                        $"NuGet package '{packageId}' {version} could not be extracted: {ex.Message}", ex);
                }

                var manifestPath = FindAndValidatePluginManifest(
                    extractDirectory,
                    reference.Subpath,
                    $"NuGet package '{packageId}' {version}",
                    out var issue);
                if (manifestPath is null)
                {
                    throw new InvalidOperationException(issue);
                }

                var payloadDirectory = Path.GetDirectoryName(manifestPath)!;
                await CopyNuGetDependenciesAsync(
                    extractDirectory,
                    payloadDirectory,
                    baseUrl,
                    tempDirectory,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { packageId },
                    cancellationToken);

                // Validate again after dependency assemblies have been copied into the payload.
                if (!ValidateManifestDirectory(payloadDirectory, manifestPath, out var dependencyIssue))
                {
                    throw new InvalidOperationException(
                        $"NuGet package '{packageId}' {version} dependencies could not be installed: {dependencyIssue}");
                }

                return new ResolvedPluginSource(manifestPath, tempDirectory);
            }
            catch
            {
                TryDeleteDirectory(tempDirectory);
                throw;
            }
        }

        private static async Task CopyNuGetDependenciesAsync(
            string packageRoot,
            string payloadDirectory,
            string baseUrl,
            string tempDirectory,
            HashSet<string> visitedPackageIds,
            CancellationToken cancellationToken)
        {
            foreach (var (dependencyId, dependencyVersion) in ReadNuGetDependencies(packageRoot))
            {
                if (string.Equals(dependencyId, "AIO.Sdk", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dependencyId, "AIO.Core", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!visitedPackageIds.Add(dependencyId))
                {
                    continue;
                }

                var resolvedVersion = await ResolveDependencyVersionAsync(
                    baseUrl,
                    dependencyId,
                    dependencyVersion,
                    cancellationToken);
                var dependencyLower = dependencyId.ToLowerInvariant();
                var packageDirectory = Path.Combine(tempDirectory, "dependencies", dependencyLower, resolvedVersion);
                Directory.CreateDirectory(packageDirectory);
                var packagePath = Path.Combine(packageDirectory, $"{dependencyLower}.{resolvedVersion}.nupkg");
                if (!File.Exists(packagePath))
                {
                    var packageUrl = $"{baseUrl}/{Uri.EscapeDataString(dependencyLower)}/{Uri.EscapeDataString(resolvedVersion)}/{Uri.EscapeDataString(dependencyLower)}.{Uri.EscapeDataString(resolvedVersion)}.nupkg";
                    await DownloadAsync(
                        packageUrl,
                        packagePath,
                        $"NuGet dependency '{dependencyId}' {resolvedVersion}",
                        cancellationToken);
                    var extractDirectory = Path.Combine(packageDirectory, "package");
                    ZipFile.ExtractToDirectory(packagePath, extractDirectory);
                }

                var dependencyExtract = Path.Combine(packageDirectory, "package");
                await CopyNuGetDependenciesAsync(
                    dependencyExtract,
                    payloadDirectory,
                    baseUrl,
                    tempDirectory,
                    visitedPackageIds,
                    cancellationToken);

                var libDirectory = SelectLibDirectory(dependencyExtract);
                if (libDirectory is null)
                {
                    continue;
                }

                foreach (var dll in Directory.EnumerateFiles(libDirectory, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    var fileName = Path.GetFileName(dll);
                    if (string.Equals(fileName, "AIO.Sdk.dll", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fileName, "AIO.Core.dll", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    File.Copy(dll, Path.Combine(payloadDirectory, fileName), overwrite: true);
                }
            }
        }

        private static IReadOnlyList<(string Id, string? Version)> ReadNuGetDependencies(string packageRoot)
        {
            var nuspec = Directory.EnumerateFiles(packageRoot, "*.nuspec", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
            if (nuspec is null)
            {
                return [];
            }

            var document = XDocument.Load(nuspec);
            return document.Descendants()
                .Where(element => string.Equals(element.Name.LocalName, "dependency", StringComparison.OrdinalIgnoreCase))
                .Select(element => (
                    Id: element.Attribute("id")?.Value,
                    Version: element.Attribute("version")?.Value))
                .Where(item => !string.IsNullOrWhiteSpace(item.Id))
                .Select(item => (item.Id!, item.Version))
                .ToList();
        }

        private static string? SelectLibDirectory(string packageRoot)
        {
            var libRoot = Path.Combine(packageRoot, "lib");
            if (!Directory.Exists(libRoot))
            {
                return null;
            }

            var candidates = Directory.EnumerateDirectories(libRoot, "*", SearchOption.TopDirectoryOnly)
                .Where(directory => Directory.EnumerateFiles(directory, "*.dll", SearchOption.TopDirectoryOnly).Any())
                .OrderByDescending(directory => Path.GetFileName(directory), StringComparer.OrdinalIgnoreCase)
                .ToList();
            return candidates.FirstOrDefault();
        }

        private static async Task<string> ResolveDependencyVersionAsync(
            string baseUrl,
            string packageId,
            string? versionSpec,
            CancellationToken cancellationToken)
        {
            var versions = await GetNuGetVersionsAsync(baseUrl, packageId, cancellationToken);
            if (!string.IsNullOrWhiteSpace(versionSpec))
            {
                var exactOrMin = versionSpec.Trim();
                if (versions.Contains(exactOrMin, StringComparer.OrdinalIgnoreCase))
                {
                    return versions.First(version => string.Equals(version, exactOrMin, StringComparison.OrdinalIgnoreCase));
                }

                var cleaned = exactOrMin.Trim('[', ']', '(', ')');
                var lower = cleaned.Split(',')[0].Trim();
                if (Version.TryParse(lower, out var minimum))
                {
                    var candidate = versions
                        .Where(version => TryParseSemanticVersion(version, out var parsed) && parsed >= minimum)
                        .OrderByDescending(version => !version.Contains('-'))
                        .ThenByDescending(version => version, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (candidate is not null)
                    {
                        return candidate;
                    }
                }
            }

            return versions.LastOrDefault(version => !version.Contains('-')) ?? versions.Last();
        }

        private static bool TryParseSemanticVersion(string value, out Version version)
        {
            var core = value.Split('-', 2)[0];
            if (Version.TryParse(core, out var parsed))
            {
                version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
                return true;
            }

            version = new Version(0, 0);
            return false;
        }

        private static async Task<string> ResolveLatestStableNuGetVersionAsync(
            string baseUrl,
            string packageLower,
            string packageId,
            CancellationToken cancellationToken)
        {
            var versions = await GetNuGetVersionsAsync(baseUrl, packageId, cancellationToken);
            return versions.LastOrDefault(value => !value.Contains('-')) ?? versions.Last();
        }

        private static async Task<List<string>> GetNuGetVersionsAsync(
            string baseUrl,
            string packageId,
            CancellationToken cancellationToken)
        {
            var packageLower = packageId.ToLowerInvariant();
            var indexUrl = $"{baseUrl}/{Uri.EscapeDataString(packageLower)}/index.json";
            string json;
            try
            {
                using var response = await Http.GetAsync(indexUrl, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"NuGet package '{packageId}' was not found at '{indexUrl}' (HTTP {(int)response.StatusCode}).");
                }

                json = await response.Content.ReadAsStringAsync(cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"Could not reach NuGet while resolving '{packageId}': {ex.Message}", ex);
            }

            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("versions", out var versionsElement) ||
                versionsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"NuGet version index for '{packageId}' did not contain any versions.");
            }

            var versions = versionsElement.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToList();
            if (versions.Count == 0)
            {
                throw new InvalidOperationException($"NuGet package '{packageId}' has no published versions.");
            }

            return versions;
        }

        private static async Task<ResolvedPluginSource> ResolveGitAsync(
            PluginReference reference,
            CancellationToken cancellationToken)
        {
            var tempDirectory = CreateTempDirectory("git");
            try
            {
                var cloneDirectory = Path.Combine(tempDirectory, "repo");
                var url = reference.SourceType == "github"
                    ? $"https://github.com/{reference.Identifier}.git"
                    : reference.Identifier;
                var gitRef = reference.Version;
                var isCommit = !string.IsNullOrWhiteSpace(gitRef) && gitRef.Length >= 7 && gitRef.All(Uri.IsHexDigit);

                var cloneArgs = new List<string> { "clone", "--quiet" };
                if (!string.IsNullOrWhiteSpace(gitRef) && !isCommit)
                {
                    cloneArgs.Add("--depth");
                    cloneArgs.Add("1");
                    cloneArgs.Add("--branch");
                    cloneArgs.Add(gitRef);
                }

                cloneArgs.Add(url);
                cloneArgs.Add(cloneDirectory);
                await RunProcessAsync("git", cloneArgs, workingDirectory: null, cancellationToken);

                if (isCommit)
                {
                    await RunProcessAsync("git", ["checkout", "--quiet", gitRef!], cloneDirectory, cancellationToken);
                }

                var searchRoot = cloneDirectory;
                if (!string.IsNullOrWhiteSpace(reference.Subpath))
                {
                    searchRoot = Path.GetFullPath(Path.Combine(cloneDirectory, reference.Subpath));
                    if (!IsUnderDirectory(searchRoot, cloneDirectory))
                    {
                        throw new InvalidOperationException($"Subpath '{reference.Subpath}' escapes the cloned repository.");
                    }
                }

                var sourceLabel = reference.SourceType == "github"
                    ? $"GitHub repository '{reference.Identifier}'"
                    : $"Git repository '{reference.Identifier}'";
                var manifestPath = FindAndValidatePluginManifest(searchRoot, null, sourceLabel, out var issue);
                if (manifestPath is not null)
                {
                    return new ResolvedPluginSource(manifestPath, tempDirectory);
                }

                // Repositories may contain a plugin project that needs to be built before its payload exists.
                var buildManifest = await TryBuildGitPluginAsync(searchRoot, sourceLabel, issue, cancellationToken);
                if (buildManifest is not null)
                {
                    return new ResolvedPluginSource(buildManifest, tempDirectory);
                }

                throw new InvalidOperationException(
                    $"No installable plugin manifest was found in {sourceLabel}." +
                    (string.IsNullOrWhiteSpace(issue) ? string.Empty : " " + issue));
            }
            catch
            {
                TryDeleteDirectory(tempDirectory);
                throw;
            }
        }

        private static async Task<string?> TryBuildGitPluginAsync(
            string searchRoot,
            string sourceLabel,
            string? previousIssue,
            CancellationToken cancellationToken)
        {
            var manifests = Directory.EnumerateFiles(searchRoot, "*.plugin.json", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
            if (manifests.Count == 0)
            {
                return null;
            }

            foreach (var manifest in manifests)
            {
                var directory = Path.GetDirectoryName(manifest)!;
                var project = Directory.EnumerateFiles(directory, "*.csproj", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (project is null)
                {
                    continue;
                }

                await RunProcessAsync(
                    "dotnet",
                    ["build", project, "--configuration", "Release", "--nologo"],
                    directory,
                    cancellationToken);

                var binDirectory = Path.Combine(directory, "bin", "Release");
                if (!Directory.Exists(binDirectory))
                {
                    continue;
                }

                var builtManifest = Directory.EnumerateFiles(binDirectory, "*.plugin.json", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ThenBy(path => path, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (builtManifest is null)
                {
                    continue;
                }

                var validated = ValidateManifestDirectory(Path.GetDirectoryName(builtManifest)!, builtManifest, out _);
                if (validated)
                {
                    return builtManifest;
                }
            }

            return null;
        }

        private static string? FindAndValidatePluginManifest(
            string searchRoot,
            string? subpath,
            string sourceLabel,
            out string? issue)
        {
            issue = null;
            var root = searchRoot;
            if (!string.IsNullOrWhiteSpace(subpath))
            {
                root = Path.GetFullPath(Path.Combine(searchRoot, subpath));
                if (!IsUnderDirectory(root, searchRoot))
                {
                    issue = $"{sourceLabel} subpath '{subpath}' escapes the package or repository.";
                    return null;
                }
            }

            if (!Directory.Exists(root))
            {
                issue = $"{sourceLabel} does not contain subpath '{subpath}'.";
                return null;
            }

            var candidates = Directory.EnumerateFiles(root, "*.plugin.json", SearchOption.AllDirectories)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
            if (candidates.Count == 0)
            {
                issue = $"{sourceLabel} does not contain a plugin manifest (*.plugin.json).";
                return null;
            }

            foreach (var candidate in candidates)
            {
                var directory = Path.GetDirectoryName(candidate)!;
                if (ValidateManifestDirectory(directory, candidate, out issue))
                {
                    return candidate;
                }
            }

            issue ??= $"{sourceLabel} contains a manifest, but it could not be validated.";
            return null;
        }

        private static bool ValidateManifestDirectory(string directory, string manifestPath, out string? issue)
        {
            issue = null;
            var discovery = PluginManager.DiscoverExtensions(directory);
            var extension = discovery.Extensions.FirstOrDefault(item =>
                string.Equals(Path.GetFullPath(item.ManifestPath), Path.GetFullPath(manifestPath), StringComparison.OrdinalIgnoreCase));
            if (extension is not null)
            {
                return true;
            }

            issue = discovery.Issues.FirstOrDefault()?.Message;
            return false;
        }

        private static async Task DownloadAsync(
            string url,
            string destinationPath,
            string description,
            CancellationToken cancellationToken)
        {
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    throw new InvalidOperationException(
                        $"{description} was not found at '{url}' (HTTP {(int)response.StatusCode}).");
                }

                await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var output = File.Create(destinationPath);
                await input.CopyToAsync(output, cancellationToken);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException($"Could not download {description}: {ex.Message}", ex);
            }
        }

        private static async Task RunProcessAsync(
            string fileName,
            IReadOnlyList<string> arguments,
            string? workingDirectory,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            if (!string.IsNullOrWhiteSpace(workingDirectory))
            {
                startInfo.WorkingDirectory = workingDirectory;
            }

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            try
            {
                using var process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException($"Could not start '{fileName}'.");
                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                var stdout = await stdoutTask;
                var stderr = await stderrTask;
                if (process.ExitCode != 0)
                {
                    var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                    throw new InvalidOperationException(
                        $"'{fileName} {string.Join(' ', arguments)}' failed with exit code {process.ExitCode}: {detail.Trim()}");
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new InvalidOperationException($"Could not run '{fileName}': {ex.Message}", ex);
            }
        }

        private static string CreateTempDirectory(string kind)
        {
            var path = Path.Combine(Path.GetTempPath(), $"aio-{kind}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);
            return path;
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        private static bool IsUnderDirectory(string path, string directory)
        {
            var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            return full.StartsWith(root, OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
        }

        private static string ExpandHome(string path)
        {
            if (path == "~")
            {
                return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }

            if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[2..]);
            }

            return path;
        }

        private sealed class ResolvedPluginSource : IDisposable
        {
            public ResolvedPluginSource(string manifestPath, string temporaryDirectory)
            {
                ManifestPath = manifestPath;
                TemporaryDirectory = temporaryDirectory;
            }

            public string ManifestPath { get; }

            public string TemporaryDirectory { get; }

            public void Dispose() => TryDeleteDirectory(TemporaryDirectory);
        }
    }

}

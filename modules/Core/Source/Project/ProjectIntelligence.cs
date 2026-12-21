using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using AIO.Core.Configuration;
using AIO.Core.Logging;
using AIO.Core.Plugins;
using AIO.Core.Registries;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Context;

namespace AIO.Core.Project;

public sealed record ProjectScanFile(string RelativePath, string Extension, long Length, DateTime LastWriteUtc);

public sealed class ProjectScanResult
{
    public List<ProjectScanFile> Files { get; init; } = [];
    public List<string> TopLevelEntries { get; init; } = [];
    public bool Truncated { get; init; }
    public string Fingerprint { get; init; } = "";
}

/// <summary>
/// Discovers reusable project intelligence, aggregates plugin context providers and caches
/// snapshots under ~/.aiomcp/cache/projects/. The cache is never authoritative project data.
/// </summary>
public sealed class ProjectIntelligence
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", "node_modules", "bin", "obj", ".idea", ".vs", ".venv", "venv", "env",
        "__pycache__", ".pytest_cache", ".mypy_cache", ".next", ".nuxt", "dist", "build", "target",
        "vendor", "packages", "coverage", ".tox", ".gradle", ".cache", "tmp", "temp"
    };

    private static readonly Dictionary<string, (string Language, bool Source)> ExtensionLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = ("C#", true), [".csx"] = ("C#", true), [".fs"] = ("F#", true), [".fsx"] = ("F#", true),
        [".vb"] = ("VB.NET", true), [".ts"] = ("TypeScript", true), [".tsx"] = ("TypeScript", true),
        [".js"] = ("JavaScript", true), [".jsx"] = ("JavaScript", true), [".mjs"] = ("JavaScript", true),
        [".cjs"] = ("JavaScript", true), [".py"] = ("Python", true), [".java"] = ("Java", true),
        [".kt"] = ("Kotlin", true), [".kts"] = ("Kotlin", true), [".go"] = ("Go", true),
        [".rs"] = ("Rust", true), [".c"] = ("C", true), [".h"] = ("C", true), [".cpp"] = ("C++", true),
        [".cc"] = ("C++", true), [".cxx"] = ("C++", true), [".hpp"] = ("C++", true), [".rb"] = ("Ruby", true),
        [".php"] = ("PHP", true), [".swift"] = ("Swift", true), [".scala"] = ("Scala", true),
        [".dart"] = ("Dart", true), [".lua"] = ("Lua", true), [".r"] = ("R", true), [".jl"] = ("Julia", true),
        [".sh"] = ("Shell", true), [".bash"] = ("Shell", true), [".ps1"] = ("PowerShell", true),
        [".sql"] = ("SQL", true), [".html"] = ("HTML", true), [".css"] = ("CSS", true),
        [".scss"] = ("SCSS", true), [".less"] = ("Less", true), [".vue"] = ("Vue", true),
        [".svelte"] = ("Svelte", true), [".md"] = ("Markdown", false), [".json"] = ("JSON", false),
        [".yaml"] = ("YAML", false), [".yml"] = ("YAML", false), [".toml"] = ("TOML", false),
        [".xml"] = ("XML", false), [".csproj"] = ("XML", false), [".fsproj"] = ("XML", false),
        [".vbproj"] = ("XML", false), [".sln"] = ("Solution", false), [".slnx"] = ("Solution", false)
    };

    private static readonly HashSet<string> ConfigFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "aio.config", "package.json", "package-lock.json", "pnpm-lock.yaml", "yarn.lock", "bun.lockb",
        "tsconfig.json", "jsconfig.json", "pyproject.toml", "requirements.txt", "setup.py", "setup.cfg",
        "Pipfile", "poetry.lock", "Cargo.toml", "Cargo.lock", "go.mod", "go.sum", "pom.xml",
        "build.gradle", "build.gradle.kts", "settings.gradle", "CMakeLists.txt", "Makefile",
        "Dockerfile", "docker-compose.yml", "docker-compose.yaml", "compose.yml", "compose.yaml",
        ".editorconfig", ".gitignore", ".dockerignore", "global.json", "Directory.Build.props",
        "Directory.Packages.props", "NuGet.config", "nuget.config", "composer.json", "Gemfile",
        "vite.config.ts", "vite.config.js", "next.config.js", "next.config.mjs", "webpack.config.js"
    };

    private readonly GlobalStorage _storage;
    private readonly ProjectContext _project;
    private readonly ProjectConfig _config;
    private readonly PlatformRegistries _registries;
    private readonly PluginManager _plugins;
    private readonly AioLogger _logger;
    private readonly object _cacheGate = new();
    private string? _lastFingerprint;
    private JsonObject? _lastSnapshot;

    public ProjectIntelligence(
        GlobalStorage storage,
        ProjectContext project,
        ProjectConfig config,
        PlatformRegistries registries,
        PluginManager plugins,
        AioLogger logger)
    {
        _storage = storage;
        _project = project;
        _config = config;
        _registries = registries;
        _plugins = plugins;
        _logger = logger;
    }

    private string CacheFile => Path.Combine(_storage.GetProjectCachePath(_project.RootPath), "context.json");

    public async Task<JsonObject> GetContextAsync(
        RuntimeConfig runtime,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        var scan = ScanProject();
        JsonObject? previousSnapshot = null;
        Dictionary<string, JsonNode?> previousContributions = new(StringComparer.OrdinalIgnoreCase);
        string? cachedFingerprint = null;

        lock (_cacheGate)
        {
            if (_lastSnapshot is not null)
            {
                cachedFingerprint = _lastFingerprint;
                previousSnapshot = (JsonObject)_lastSnapshot.DeepClone();
            }
        }

        if (previousSnapshot is null && File.Exists(CacheFile))
        {
            try
            {
                var cached = JsonNode.Parse(await File.ReadAllTextAsync(CacheFile, cancellationToken)) as JsonObject;
                cachedFingerprint = cached?["fingerprint"]?.GetValue<string>();
                previousSnapshot = cached?["snapshot"] as JsonObject;
                if (previousSnapshot?["contextProviders"] is JsonObject providers)
                {
                    foreach (var (key, value) in providers)
                    {
                        previousContributions[key] = value?.DeepClone();
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException)
            {
                _logger.Log(AioLogLevel.Warning, $"Ignoring unreadable project context cache: {ex.Message}");
            }
        }

        if (!refresh && cachedFingerprint == scan.Fingerprint && previousSnapshot is not null)
        {
            var hit = (JsonObject)previousSnapshot.DeepClone();
            hit["cache"] = new JsonObject
            {
                ["hit"] = true,
                ["fingerprint"] = scan.Fingerprint,
                ["refreshed"] = false
            };
            return hit;
        }

        var baseline = BuildBaseline(scan, cancellationToken);
        var contributions = new JsonObject();
        var contributors = new JsonArray();
        var providerErrors = new JsonArray();

        foreach (var provider in _registries.ContextProviders.All())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var evaluation = _registries.ContextProviders.Evaluate(provider);
            if (!evaluation.Allowed)
            {
                providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId,
                    $"Permission denied: {string.Join(" ", evaluation.Reasons)}"));
                continue;
            }

            var pluginContext = _plugins.Get(provider.PluginId)?.Context;
            if (pluginContext is null)
            {
                providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId, "Plugin context is unavailable."));
                continue;
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(Math.Max(100, runtime.ContextProviderTimeoutMs));
                var request = new ProjectContextRequest
                {
                    RootPath = _project.RootPath,
                    ProjectName = _project.Name,
                    Incremental = previousSnapshot is not null,
                    CachedContributions = previousContributions
                };
                var result = await provider.Handler(request, pluginContext, cts.Token);
                stopwatch.Stop();
                if (result is not null)
                {
                    contributions[provider.Descriptor.Id] = result.DeepClone();
                }

                contributors.Add(new JsonObject
                {
                    ["providerId"] = provider.Descriptor.Id,
                    ["pluginId"] = provider.PluginId,
                    ["durationMs"] = stopwatch.ElapsedMilliseconds,
                    ["categories"] = ToJsonArray(provider.Descriptor.Categories)
                });
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId,
                    $"Timed out after {runtime.ContextProviderTimeoutMs} ms."));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                providerErrors.Add(ProviderError(provider.Descriptor.Id, provider.PluginId, $"{ex.GetType().Name}: {ex.Message}"));
                _logger.Log(AioLogLevel.Warning,
                    $"Context provider '{provider.Descriptor.Id}' failed: {ex.Message}",
                    pluginId: provider.PluginId);
            }
        }

        var generatedAt = DateTimeOffset.UtcNow.ToString("O");
        var snapshot = new JsonObject
        {
            ["project"] = new JsonObject
            {
                ["name"] = _config.ProjectName,
                ["description"] = _config.ProjectDescription,
                ["root"] = _project.RootPath,
                ["configPath"] = _project.ConfigPath,
                ["configVersion"] = _config.Version,
                ["hasProjectConfig"] = _config.Exists
            },
            ["summary"] = baseline["summary"]!.DeepClone(),
            ["topLevelEntries"] = baseline["topLevelEntries"]!.DeepClone(),
            ["sourceFiles"] = baseline["sourceFiles"]!.DeepClone(),
            ["sourceFilesTruncated"] = baseline["sourceFilesTruncated"]!.DeepClone(),
            ["configFiles"] = baseline["configFiles"]!.DeepClone(),
            ["tests"] = baseline["tests"]!.DeepClone(),
            ["projects"] = baseline["projects"]!.DeepClone(),
            ["languages"] = baseline["languages"]!.DeepClone(),
            ["frameworks"] = baseline["frameworks"]!.DeepClone(),
            ["dependencies"] = baseline["dependencies"]!.DeepClone(),
            ["buildSystems"] = baseline["buildSystems"]!.DeepClone(),
            ["vcs"] = baseline["vcs"]!.DeepClone(),
            ["contextProviders"] = contributions,
            ["contextContributors"] = contributors,
            ["providerErrors"] = providerErrors,
            ["cache"] = new JsonObject
            {
                ["hit"] = false,
                ["fingerprint"] = scan.Fingerprint,
                ["generatedAt"] = generatedAt,
                ["refreshed"] = refresh
            }
        };

        lock (_cacheGate)
        {
            _lastFingerprint = scan.Fingerprint;
            _lastSnapshot = (JsonObject)snapshot.DeepClone();
        }

        try
        {
            var cacheEnvelope = new JsonObject
            {
                ["fingerprint"] = scan.Fingerprint,
                ["generatedAt"] = generatedAt,
                ["snapshot"] = snapshot.DeepClone()
            };
            var cachePath = CacheFile;
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
            var temp = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(temp, cacheEnvelope.ToJsonString(AioJson.IndentedOptions), cancellationToken);
            File.Move(temp, cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Log(AioLogLevel.Warning, $"Unable to write project context cache: {ex.Message}");
        }

        return snapshot;
    }

    public ProjectScanResult ScanProject()
    {
        var files = new List<ProjectScanFile>();
        var truncated = false;
        const int maxFiles = 20_000;
        var pending = new Stack<string>();
        var topLevel = new List<string>();

        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(_project.RootPath)
                         .OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry) && IgnoredDirectories.Contains(name))
                {
                    continue;
                }

                topLevel.Add(name + (Directory.Exists(entry) ? "/" : ""));
                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
                else
                {
                    AddFile(entry);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Log(AioLogLevel.Warning, $"Project scan failed at root: {ex.Message}");
        }

        while (pending.Count > 0 && !truncated)
        {
            var directory = pending.Pop();
            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(directory).OrderBy(e => e, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (files.Count >= maxFiles)
                {
                    truncated = true;
                    break;
                }

                var name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!IgnoredDirectories.Contains(name))
                    {
                        pending.Push(entry);
                    }
                }
                else
                {
                    AddFile(entry);
                }
            }
        }

        files.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        return new ProjectScanResult
        {
            Files = files,
            TopLevelEntries = topLevel,
            Truncated = truncated,
            Fingerprint = ComputeFingerprint(files, truncated)
        };

        void AddFile(string path)
        {
            try
            {
                var info = new FileInfo(path);
                files.Add(new ProjectScanFile(
                    Path.GetRelativePath(_project.RootPath, path).Replace('\\', '/'),
                    info.Extension.ToLowerInvariant(),
                    info.Length,
                    info.LastWriteTimeUtc));
            }
            catch
            {
                // Skip inaccessible files.
            }
        }
    }

    private string ComputeFingerprint(List<ProjectScanFile> files, bool truncated)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var builder = new StringBuilder();
        foreach (var file in files)
        {
            builder.Clear();
            builder.Append(file.RelativePath).Append('|').Append(file.Length).Append('|')
                .Append(file.LastWriteUtc.Ticks).Append('\n');
            sha.AppendData(Encoding.UTF8.GetBytes(builder.ToString()));
        }

        builder.Clear();
        builder.Append("truncated=").Append(truncated).Append('\n');
        // Git metadata changes (checkout, commit) should invalidate the cache even though .git is not scanned.
        foreach (var gitFile in new[] { ".git/HEAD", ".git/index", ".git/refs/heads" })
        {
            var path = Path.Combine(_project.RootPath, gitFile.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                if (File.Exists(path))
                {
                    var info = new FileInfo(path);
                    builder.Append(gitFile).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                }
                else if (Directory.Exists(path))
                {
                    foreach (var nested in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                                 .OrderBy(p => p, StringComparer.Ordinal).Take(100))
                    {
                        var info = new FileInfo(nested);
                        builder.Append(Path.GetRelativePath(_project.RootPath, nested)).Append('|')
                            .Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
                    }
                }
            }
            catch
            {
                // Ignore metadata fingerprint issues.
            }
        }

        sha.AppendData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    private JsonObject BuildBaseline(ProjectScanResult scan, CancellationToken cancellationToken)
    {
        var frameworkSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var buildSystemSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var dependencyMap = new SortedDictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        var projectList = new JsonArray();
        var testProjects = new List<string>();
        var languageCounts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var sourceFiles = new List<string>();
        var configFiles = new List<string>();
        var tests = new List<string>();

        foreach (var file in scan.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = file.RelativePath;
            var fileName = Path.GetFileName(path);
            var lowerPath = path.ToLowerInvariant();
            var lowerName = fileName.ToLowerInvariant();

            if (ExtensionLanguages.TryGetValue(file.Extension, out var languageInfo))
            {
                if (!languageCounts.TryGetValue(languageInfo.Language, out var extensions))
                {
                    extensions = [];
                    languageCounts[languageInfo.Language] = extensions;
                }

                if (!extensions.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                {
                    extensions.Add(file.Extension);
                }

                if (languageInfo.Source)
                {
                    sourceFiles.Add(path);
                }
            }

            if (ConfigFileNames.Contains(fileName) ||
                file.Extension is ".csproj" or ".fsproj" or ".vbproj" or ".sln" or ".slnx" or ".props" or ".targets" ||
                lowerName.StartsWith(".env", StringComparison.Ordinal) ||
                lowerName.EndsWith(".config", StringComparison.Ordinal))
            {
                if (configFiles.Count < 100)
                {
                    configFiles.Add(path);
                }
            }

            if (IsTestPath(lowerPath, lowerName) && languageInfo.Source)
            {
                tests.Add(path);
            }

            if (file.Extension is ".csproj" or ".fsproj" or ".vbproj")
            {
                buildSystemSet.Add("dotnet");
                frameworkSet.Add(".NET");
                ParseDotnetProject(file, frameworkSet, dependencyMap, projectList, testProjects, cancellationToken);
            }
            else if (file.Extension is ".sln" or ".slnx")
            {
                buildSystemSet.Add("dotnet");
                frameworkSet.Add(".NET");
            }
            else if (lowerName == "package.json")
            {
                buildSystemSet.Add("node");
                ParsePackageJson(file, frameworkSet, dependencyMap, cancellationToken);
            }
            else if (lowerName is "package-lock.json")
            {
                buildSystemSet.Add("npm");
            }
            else if (lowerName is "pnpm-lock.yaml")
            {
                buildSystemSet.Add("pnpm");
            }
            else if (lowerName is "yarn.lock")
            {
                buildSystemSet.Add("yarn");
            }
            else if (lowerName is "bun.lockb" or "bun.lock")
            {
                buildSystemSet.Add("bun");
            }
            else if (lowerName is "pyproject.toml" or "requirements.txt" or "setup.py" or "setup.cfg" or "pipfile")
            {
                buildSystemSet.Add("python");
                ParsePython(file, frameworkSet, dependencyMap, buildSystemSet, cancellationToken);
            }
            else if (lowerName == "cargo.toml")
            {
                buildSystemSet.Add("cargo");
                frameworkSet.Add("Rust");
                ParseTomlSectionDependencies(file, "dependencies", "cargo", dependencyMap, cancellationToken);
            }
            else if (lowerName == "go.mod")
            {
                buildSystemSet.Add("go-modules");
                frameworkSet.Add("Go");
                ParseGoMod(file, dependencyMap, cancellationToken);
            }
            else if (lowerName == "pom.xml")
            {
                buildSystemSet.Add("maven");
                frameworkSet.Add("Java");
            }
            else if (lowerName is "build.gradle" or "build.gradle.kts")
            {
                buildSystemSet.Add("gradle");
                frameworkSet.Add("Java");
            }
            else if (lowerName == "cmakelists.txt")
            {
                buildSystemSet.Add("cmake");
            }
            else if (lowerName is "makefile")
            {
                buildSystemSet.Add("make");
            }
            else if (lowerName.StartsWith("dockerfile", StringComparison.Ordinal) || lowerName.StartsWith("docker-compose", StringComparison.Ordinal) ||
                     lowerName.StartsWith("compose.", StringComparison.Ordinal))
            {
                buildSystemSet.Add("docker");
            }
            else if (lowerName is "composer.json")
            {
                buildSystemSet.Add("composer");
                frameworkSet.Add("PHP");
            }
            else if (lowerName is "gemfile")
            {
                buildSystemSet.Add("bundler");
                frameworkSet.Add("Ruby");
            }
        }

        var languageFileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var file in scan.Files)
        {
            if (ExtensionLanguages.TryGetValue(file.Extension, out var info))
            {
                languageFileCounts[info.Language] = languageFileCounts.GetValueOrDefault(info.Language) + 1;
            }
        }

        var languages = new JsonArray();
        foreach (var (language, extensions) in languageCounts
                     .OrderByDescending(pair => languageFileCounts.GetValueOrDefault(pair.Key))
                     .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            languages.Add(new JsonObject
            {
                ["name"] = language,
                ["fileCount"] = languageFileCounts.GetValueOrDefault(language),
                ["extensions"] = ToJsonArray(extensions.OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            });
        }

        var dependencies = new JsonObject();
        foreach (var (ecosystem, values) in dependencyMap)
        {
            dependencies[ecosystem] = ToJsonArray(values.Take(250));
        }

        var limitedSourceFiles = sourceFiles.Take(200).ToList();
        var testsJson = new JsonObject
        {
            ["count"] = tests.Count,
            ["files"] = ToJsonArray(tests.Take(100))
        };

        var summary = new JsonObject
        {
            ["fileCount"] = scan.Files.Count,
            ["sourceFileCount"] = sourceFiles.Count,
            ["testFileCount"] = tests.Count,
            ["languageCount"] = languages.Count,
            ["frameworkCount"] = frameworkSet.Count,
            ["buildSystemCount"] = buildSystemSet.Count,
            ["scanTruncated"] = scan.Truncated
        };

        return new JsonObject
        {
            ["summary"] = summary,
            ["topLevelEntries"] = ToJsonArray(scan.TopLevelEntries),
            ["sourceFiles"] = ToJsonArray(limitedSourceFiles),
            ["sourceFilesTruncated"] = sourceFiles.Count > limitedSourceFiles.Count,
            ["configFiles"] = ToJsonArray(configFiles),
            ["tests"] = testsJson,
            ["projects"] = projectList,
            ["testProjects"] = ToJsonArray(testProjects.Distinct(StringComparer.OrdinalIgnoreCase)),
            ["languages"] = languages,
            ["frameworks"] = ToJsonArray(frameworkSet),
            ["dependencies"] = dependencies,
            ["buildSystems"] = ToJsonArray(buildSystemSet),
            ["vcs"] = DetectVcs()
        };
    }

    private static bool IsTestPath(string lowerPath, string lowerName)
    {
        return lowerName.Contains(".test.", StringComparison.Ordinal) ||
               lowerName.Contains(".spec.", StringComparison.Ordinal) ||
               lowerName.Contains("_test.", StringComparison.Ordinal) ||
               lowerName.EndsWith("tests.cs", StringComparison.Ordinal) ||
               lowerName.EndsWith("test.cs", StringComparison.Ordinal) ||
               lowerPath.StartsWith("test/", StringComparison.Ordinal) ||
               lowerPath.StartsWith("tests/", StringComparison.Ordinal) ||
               lowerPath.Contains("/test/", StringComparison.Ordinal) ||
               lowerPath.Contains("/tests/", StringComparison.Ordinal) ||
               lowerPath.Contains("/__tests__/", StringComparison.Ordinal) ||
               lowerPath.StartsWith("spec/", StringComparison.Ordinal) ||
               lowerPath.Contains("/spec/", StringComparison.Ordinal);
    }

    private void ParseDotnetProject(
        ProjectScanFile file,
        SortedSet<string> frameworks,
        SortedDictionary<string, SortedSet<string>> dependencies,
        JsonArray projects,
        List<string> testProjects,
        CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (file.Length > 2_000_000)
            {
                return;
            }

            var document = XDocument.Load(path);
            var references = new List<string>();
            var isTest = false;
            foreach (var element in document.Descendants())
            {
                var local = element.Name.LocalName;
                if (local is "TargetFramework" or "TargetFrameworks")
                {
                    foreach (var tfm in element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        frameworks.Add(".NET " + tfm);
                        if (tfm.Contains("-windows", StringComparison.OrdinalIgnoreCase))
                        {
                            // Keep the base target framework; platform suffix is still visible in the string.
                        }
                    }
                }
                else if (local == "PackageReference")
                {
                    var include = element.Attribute("Include")?.Value;
                    if (!string.IsNullOrWhiteSpace(include))
                    {
                        dependencies.TryGetValue("nuget", out var set);
                        if (set is null)
                        {
                            set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                            dependencies["nuget"] = set;
                        }

                        set.Add(include);
                        if (include.Equals("Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase) ||
                            include.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ||
                            include.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase) ||
                            include.StartsWith("MSTest", StringComparison.OrdinalIgnoreCase))
                        {
                            isTest = true;
                            frameworks.Add(include.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ? "xUnit" :
                                include.StartsWith("NUnit", StringComparison.OrdinalIgnoreCase) ? "NUnit" : "MSTest");
                        }
                        else if (include.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase))
                        {
                            frameworks.Add("ASP.NET Core");
                        }
                    }
                }
                else if (local == "ProjectReference")
                {
                    var include = element.Attribute("Include")?.Value?.Replace('\\', '/');
                    if (!string.IsNullOrWhiteSpace(include))
                    {
                        var normalized = NormalizeRelativePath(Path.GetDirectoryName(file.RelativePath) ?? "", include);
                        references.Add(normalized);
                    }
                }
                else if (local == "IsTestProject" && bool.TryParse(element.Value.Trim(), out var flag) && flag)
                {
                    isTest = true;
                }
            }

            if (isTest)
            {
                testProjects.Add(file.RelativePath);
            }

            projects.Add(new JsonObject
            {
                ["path"] = file.RelativePath,
                ["references"] = ToJsonArray(references),
                ["isTestProject"] = isTest
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            // Malformed or unreadable project files do not fail context discovery.
        }
    }

    private void ParsePackageJson(
        ProjectScanFile file,
        SortedSet<string> frameworks,
        SortedDictionary<string, SortedSet<string>> dependencies,
        CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (file.Length > 2_000_000)
            {
                return;
            }

            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (root is null)
            {
                return;
            }

            if (!dependencies.TryGetValue("npm", out var set))
            {
                set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                dependencies["npm"] = set;
            }

            foreach (var section in new[] { "dependencies", "devDependencies", "peerDependencies" })
            {
                if (root[section] is JsonObject deps)
                {
                    foreach (var (name, _) in deps)
                    {
                        set.Add(name);
                        var framework = FrameworkForNpmPackage(name);
                        if (framework is not null)
                        {
                            frameworks.Add(framework);
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Ignore malformed package files.
        }
    }

    private static string? FrameworkForNpmPackage(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "react" or "react-dom" => "React",
            "next" => "Next.js",
            "vue" => "Vue",
            "@angular/core" => "Angular",
            "svelte" => "Svelte",
            "@sveltejs/kit" => "SvelteKit",
            "express" => "Express",
            "fastify" => "Fastify",
            "@nestjs/core" => "NestJS",
            "vite" => "Vite",
            "typescript" => "TypeScript",
            "jest" => "Jest",
            "vitest" => "Vitest",
            "mocha" => "Mocha",
            "electron" => "Electron",
            "react-native" => "React Native",
            "tailwindcss" => "Tailwind CSS",
            "webpack" => "Webpack",
            _ => null
        };
    }

    private void ParsePython(
        ProjectScanFile file,
        SortedSet<string> frameworks,
        SortedDictionary<string, SortedSet<string>> dependencies,
        SortedSet<string> buildSystems,
        CancellationToken cancellationToken)
    {
        var lowerName = Path.GetFileName(file.RelativePath).ToLowerInvariant();
        if (lowerName == "pyproject.toml")
        {
            if (FileContains(file, "[tool.poetry]", cancellationToken))
            {
                buildSystems.Add("poetry");
            }

            if (FileContains(file, "[tool.hatch]", cancellationToken) || FileContains(file, "hatchling", cancellationToken))
            {
                buildSystems.Add("hatch");
            }

            if (FileContains(file, "[tool.setuptools]", cancellationToken) || FileContains(file, "[project]", cancellationToken))
            {
                buildSystems.Add("pip");
            }
        }
        else if (lowerName == "pipfile")
        {
            buildSystems.Add("pipenv");
        }
        else
        {
            buildSystems.Add("pip");
        }

        List<string> lines;
        try
        {
            var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (file.Length > 2_000_000)
            {
                return;
            }

            lines = File.ReadLines(path).Take(1000).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (!dependencies.TryGetValue("python", out var set))
        {
            set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            dependencies["python"] = set;
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith('['))
            {
                continue;
            }

            string? candidate = null;
            if (lowerName == "requirements.txt")
            {
                candidate = line.Split(['=', '<', '>', '!', '~', '[', ';', ' '], 2)[0].Trim();
            }
            else if (lowerName == "pyproject.toml" || lowerName == "pipfile")
            {
                var match = System.Text.RegularExpressions.Regex.Match(line, "^\"?([A-Za-z0-9_.\\-]+)\"?\\s*=");
                if (match.Success)
                {
                    candidate = match.Groups[1].Value;
                }
            }

            if (string.IsNullOrWhiteSpace(candidate) || candidate is "name" or "version" or "description" or "python")
            {
                continue;
            }

            set.Add(candidate);
            var framework = FrameworkForPythonPackage(candidate);
            if (framework is not null)
            {
                frameworks.Add(framework);
            }
        }
    }

    private static string? FrameworkForPythonPackage(string name)
    {
        return name.ToLowerInvariant() switch
        {
            "django" => "Django",
            "flask" => "Flask",
            "fastapi" => "FastAPI",
            "numpy" => "NumPy",
            "pandas" => "pandas",
            "pytorch" or "torch" => "PyTorch",
            "tensorflow" => "TensorFlow",
            "scikit-learn" => "scikit-learn",
            "pytest" => "pytest",
            "transformers" => "Transformers",
            "langchain" => "LangChain",
            _ => null
        };
    }

    private void ParseTomlSectionDependencies(
        ProjectScanFile file,
        string section,
        string ecosystem,
        SortedDictionary<string, SortedSet<string>> dependencies,
        CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (file.Length > 2_000_000)
            {
                return;
            }

            var inSection = false;
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in File.ReadLines(path).Take(2000))
            {
                var line = raw.Trim();
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    inSection = line.Equals($"[{section}]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inSection || line.Length == 0 || line.StartsWith('#'))
                {
                    continue;
                }

                var name = line.Split('=', 2)[0].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(name))
                {
                    set.Add(name);
                }
            }

            if (set.Count > 0)
            {
                dependencies[ecosystem] = set;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable files.
        }
    }

    private void ParseGoMod(ProjectScanFile file, SortedDictionary<string, SortedSet<string>> dependencies, CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var inBlock = false;
            foreach (var raw in File.ReadLines(path).Take(2000))
            {
                var line = raw.Trim();
                if (line.StartsWith("require (", StringComparison.Ordinal))
                {
                    inBlock = true;
                    continue;
                }

                if (inBlock && line == ")")
                {
                    inBlock = false;
                    continue;
                }

                if (line.StartsWith("require ", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2)
                    {
                        set.Add(parts[1]);
                    }
                }
                else if (inBlock && line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 1)
                    {
                        set.Add(parts[0]);
                    }
                }
            }

            if (set.Count > 0)
            {
                dependencies["go"] = set;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore unreadable files.
        }
    }

    private bool FileContains(ProjectScanFile file, string text, CancellationToken cancellationToken)
    {
        try
        {
            var path = Path.Combine(_project.RootPath, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            return File.ReadLines(path).Take(500).Any(line => line.Contains(text, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private JsonObject DetectVcs()
    {
        var gitPath = Path.Combine(_project.RootPath, ".git");
        if (Directory.Exists(gitPath) || File.Exists(gitPath))
        {
            var gitDir = gitPath;
            if (File.Exists(gitPath))
            {
                try
                {
                    var content = File.ReadAllText(gitPath).Trim();
                    if (content.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                    {
                        var relative = content["gitdir:".Length..].Trim();
                        gitDir = Path.GetFullPath(Path.Combine(_project.RootPath, relative));
                    }
                }
                catch
                {
                    // Keep default.
                }
            }

            string? branch = null;
            string? commit = null;
            try
            {
                var headFile = Path.Combine(gitDir, "HEAD");
                if (File.Exists(headFile))
                {
                    var head = File.ReadAllText(headFile).Trim();
                    if (head.StartsWith("ref:", StringComparison.Ordinal))
                    {
                        var reference = head["ref:".Length..].Trim();
                        branch = reference.StartsWith("refs/heads/", StringComparison.Ordinal)
                            ? reference["refs/heads/".Length..]
                            : reference;
                        var refPath = Path.Combine(gitDir, reference.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(refPath))
                        {
                            commit = File.ReadAllText(refPath).Trim();
                        }
                    }
                    else
                    {
                        commit = head;
                        branch = "HEAD";
                    }
                }
            }
            catch
            {
                // Ignore malformed HEAD.
            }

            return new JsonObject
            {
                ["type"] = "git",
                ["root"] = gitDir,
                ["branch"] = branch,
                ["head"] = commit
            };
        }

        if (Directory.Exists(Path.Combine(_project.RootPath, ".hg")))
        {
            return new JsonObject { ["type"] = "mercurial" };
        }

        if (Directory.Exists(Path.Combine(_project.RootPath, ".svn")))
        {
            return new JsonObject { ["type"] = "svn" };
        }

        return new JsonObject { ["type"] = "none" };
    }

    private static string NormalizeRelativePath(string baseRelativeDirectory, string relativePath)
    {
        var combined = string.IsNullOrEmpty(baseRelativeDirectory)
            ? relativePath
            : baseRelativeDirectory.Replace('\\', '/') + "/" + relativePath;
        var parts = new List<string>();
        foreach (var part in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    private static JsonObject ProviderError(string providerId, string pluginId, string message)
    {
        return new JsonObject
        {
            ["providerId"] = providerId,
            ["pluginId"] = pluginId,
            ["message"] = message
        };
    }

    public static JsonArray ToJsonArray(IEnumerable<string> values)
    {
        var array = new JsonArray();
        foreach (var value in values)
        {
            array.Add(value);
        }

        return array;
    }
}

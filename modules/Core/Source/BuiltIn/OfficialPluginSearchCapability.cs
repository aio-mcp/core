using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Capabilities;

namespace AIO.Core.BuiltIn
{
    /// <summary>
    /// Host-internal capability that searches the official <c>aio-mcp</c> GitHub organisation for
    /// plugin repositories, pulls their READMEs and extracts installation commands. This capability
    /// exists only in the built-in <c>aio.core</c> plugin and is never available to third-party plugins.
    /// </summary>
    internal sealed partial class OfficialPluginSearchCapability : ICapability
    {
        public const string OfficialOwner = "aio-mcp";
        private const string CacheFileName = "official-plugins-cache-v1.json";
        private const string UserAgent = "aio-mcp-official-plugin-search";
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly SemaphoreSlim _fetchGate = new(1, 1);
        private OfficialPluginCache? _cache;
        private bool _cacheLoaded;

        public CapabilityDescriptor Describe() => new()
        {
            Id = BuiltInPlugin.OfficialPluginSearchCapabilityId,
            Name = "Search Official AIO MCP Plugins",
            Description =
                "Internal aio.core capability: searches the official aio-mcp GitHub organisation for plugin " +
                "repositories, pulls each README and returns plugin descriptions, installation commands, NuGet " +
                "packages, docs links and a prompt to ask the user whether they want to use any official plugins. " +
                "Only repositories in the official aio-mcp organisation are queried. Host-only: this capability " +
                "is never available to third-party plugins.",
            Version = "1.0.0",
            Tags =
            [
                "aio-mcp",
                "plugin",
                "official",
                "discover",
                "search",
                "catalog",
                "github",
                "readme",
                "install",
                "host-only",
                "internal"
            ],
            Categories = ["aio.official-plugins"],
            Inputs = ["query", "repo"],
            Outputs = ["plugin-candidates", "install-instructions"],
            Skills = [BuiltInPlugin.OfficialPluginsSkillId],
            Permissions =
            [
                AioPermission.NetworkAccess,
                AioPermission.FileSystemRead,
                AioPermission.FileSystemWrite
            ],
            InputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "query": {
                      "type": "string",
                      "description": "Natural-language description of the task or plugin capability you need (for example 'C# symbols and diagnostics' or 'git pull request review')."
                    },
                    "repo": {
                      "type": "string",
                      "description": "Optional exact official repository name or aio-mcp/<name> to inspect one plugin/readme directly."
                    },
                    "topic": {
                      "type": "string",
                      "description": "Optional topic/tag filter matched against repository topics and metadata."
                    },
                    "limit": {
                      "type": "integer",
                      "description": "Maximum candidates to return (default 5, max 25)."
                    },
                    "offset": {
                      "type": "integer",
                      "description": "Pagination offset."
                    },
                    "include_readme": {
                      "type": "boolean",
                      "description": "Include the full fetched README text in each candidate (default false; true automatically when repo is supplied)."
                    },
                    "refresh": {
                      "type": "boolean",
                      "description": "Bypass the cached official plugin catalogue and refetch from GitHub."
                    },
                    "timeout_ms": {
                      "type": "integer",
                      "description": "GitHub request timeout in milliseconds (default 15000, clamped 1000..60000)."
                    }
                  }
                }
                """),
            OutputSchema = JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "owner": { "type": "string" },
                    "officialOnly": { "type": "boolean" },
                    "source": { "type": "string" },
                    "fetchedAtUtc": { "type": "string" },
                    "cached": { "type": "boolean" },
                    "query": { "type": ["string", "null"] },
                    "total": { "type": "integer" },
                    "count": { "type": "integer" },
                    "offset": { "type": "integer" },
                    "candidates": { "type": "array", "items": { "type": "object" } },
                    "suggestions": { "type": "array", "items": { "type": "string" } },
                    "guidance": { "type": "object" }
                  }
                }
                """)
        };

        public async Task<CapabilityResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            if (!BuiltInPlugin.IsBuiltInPluginId(invocation.Services.PluginId))
            {
                return CapabilityResult.Fail(
                    "Official plugin search is restricted to the built-in aio.core plugin.",
                    "official_plugin_search_restricted");
            }

            if (!invocation.Services.HasPermission(AioPermission.NetworkAccess))
            {
                return CapabilityResult.Fail(
                    "Official plugin search requires the NetworkAccess permission.",
                    "permission_denied");
            }

            var args = invocation.Arguments;
            var query = JsonUtil.GetString(args, "query") ??
                        JsonUtil.GetString(args, "q") ??
                        JsonUtil.GetString(args, "search") ??
                        JsonUtil.GetString(args, "goal") ??
                        JsonUtil.GetString(args, "text");
            var topic = JsonUtil.GetString(args, "topic") ??
                        JsonUtil.GetString(args, "tag") ??
                        JsonUtil.GetString(args, "category");
            var repoArgument = JsonUtil.GetString(args, "repo") ??
                               JsonUtil.GetString(args, "repository") ??
                               JsonUtil.GetString(args, "name");
            var limit = Math.Clamp(JsonUtil.GetInt(args, "limit", 5), 1, 25);
            var offset = Math.Max(0, JsonUtil.GetInt(args, "offset", 0));
            var includeReadmeArg = JsonUtil.TryGetProperty(args, "include_readme", out _)
                ? JsonUtil.GetBool(args, "include_readme", false)
                : JsonUtil.GetBool(args, "includeReadme", false);
            var refresh = JsonUtil.GetBool(args, "refresh", false) || JsonUtil.GetBool(args, "force", false);
            var timeoutMs = Math.Clamp(
                JsonUtil.GetInt(args, "timeout_ms", 15_000),
                1_000,
                60_000);
            var cacheMinutes = Math.Clamp(
                JsonUtil.GetInt(invocation.Services.Configuration, "officialPluginCacheMinutes", 360),
                0,
                1440);

            string? normalizedRepo = null;
            if (!string.IsNullOrWhiteSpace(repoArgument))
            {
                if (!TryNormalizeOfficialRepo(repoArgument, out normalizedRepo, out var repoError))
                {
                    return CapabilityResult.Fail(repoError, "invalid_arguments");
                }

                if (string.Equals(normalizedRepo, "core", StringComparison.OrdinalIgnoreCase))
                {
                    return CapabilityResult.Fail(
                        "Repository 'core' is the AIO MCP host/runtime, not an installable plugin repository.",
                        "invalid_arguments");
                }
            }

            try
            {
                var (cache, fromCache) = await GetCacheAsync(
                    invocation.Services,
                    refresh,
                    cacheMinutes,
                    timeoutMs,
                    cancellationToken);
                var candidates = new List<RankedOfficialPlugin>();

                if (normalizedRepo is not null)
                {
                    var match = cache.Repositories.FirstOrDefault(item =>
                        string.Equals(item.Name, normalizedRepo, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(item.FullName, $"{OfficialOwner}/{normalizedRepo}", StringComparison.OrdinalIgnoreCase));
                    if (match is null)
                    {
                        var suggestions = TextSearch.Suggest(
                            normalizedRepo,
                            cache.Repositories.Select(item => (
                                item.Name,
                                (string?)(string.IsNullOrWhiteSpace(item.Title) ? item.Description : item.Title))),
                            3);
                        var message = $"Official repository '{normalizedRepo}' was not found under github.com/{OfficialOwner}.";
                        if (suggestions.Count > 0)
                        {
                            message += $" Did you mean {string.Join(", ", suggestions.Select(s => $"'{s}'"))}?";
                        }

                        return CapabilityResult.Fail(message, "official_plugin_not_found");
                    }

                    candidates.Add(new RankedOfficialPlugin(match, 0, ["requested official repository"]));
                }
                else
                {
                    candidates = RankRepositories(cache.Repositories, query, topic);
                }

                var total = candidates.Count;
                var selected = candidates.Skip(offset).Take(limit).ToList();
                var includeReadme = includeReadmeArg || normalizedRepo is not null;
                var payload = new JsonObject
                {
                    ["owner"] = OfficialOwner,
                    ["officialOnly"] = true,
                    ["source"] = $"https://github.com/{OfficialOwner}",
                    ["fetchedAtUtc"] = cache.FetchedAtUtc.ToString("O"),
                    ["cached"] = fromCache,
                    ["query"] = string.IsNullOrWhiteSpace(query) ? null : query,
                    ["topic"] = string.IsNullOrWhiteSpace(topic) ? null : topic,
                    ["total"] = total,
                    ["count"] = selected.Count,
                    ["offset"] = offset,
                    ["truncated"] = offset + selected.Count < total,
                    ["availableRepositories"] = new JsonArray(
                        cache.Repositories
                            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                            .Select(item => (JsonNode?)JsonValue.Create(item.Name))
                            .ToArray()),
                    ["candidates"] = BuildCandidatesJson(selected, includeReadme),
                    ["guidance"] = new JsonObject
                    {
                        ["askUser"] =
                            "Ask the user whether they would like to use or install any of these official aio-mcp plugins. " +
                            "Present each option with its purpose, why it fits the task, install command(s), docs link and " +
                            "permission/trust implications. Never install or run --grant/--trust without explicit consent.",
                        ["consentRequired"] = true,
                        ["installRule"] =
                            "Use the README installation commands only after the user confirms which plugin(s) they want. " +
                            "Prefer pinned versions shown in the README.",
                        ["afterInstall"] =
                            "After installation, ask the user to restart/reconnect the MCP client, then verify with " +
                            "get_plugin_information and search_capabilities/search_skills, and amend the binding tool shortlist " +
                            "with check_in if a newly installed capability is needed.",
                        ["hostOnly"] = "Official plugin discovery is an internal aio.core feature; third-party plugins cannot contribute it."
                    },
                    ["nextActions"] = new JsonArray
                    {
                        "Summarise 1-3 best official plugin matches and ask the user if they would like to use any.",
                        "If the user agrees, show the exact install command and ask for confirmation before running it.",
                        "After install and restart, verify plugin state and capabilities before using them."
                    }
                };

                if (total == 0)
                {
                    var suggestionSource = string.IsNullOrWhiteSpace(query) ? normalizedRepo ?? "" : query;
                    var suggestions = TextSearch.Suggest(
                        suggestionSource,
                        cache.Repositories.Select(item => (
                            item.Name,
                            (string?)(string.IsNullOrWhiteSpace(item.Title) ? item.Description : item.Title))),
                        5);
                    if (suggestions.Count > 0)
                    {
                        payload["suggestions"] = ToJsonArray(suggestions);
                        payload["hint"] = "No official plugins matched. Did you mean: " +
                                          string.Join(", ", suggestions.Select(s => $"'{s}'")) + "?";
                    }
                }

                return CapabilityResult.Ok(payload);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return CapabilityResult.Fail("Official plugin search was cancelled.", "cancelled");
            }
            catch (OperationCanceledException)
            {
                return CapabilityResult.Fail(
                    $"Official plugin search timed out after {timeoutMs} ms.",
                    "timeout");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                invocation.Services.Logger.Warn($"Official plugin search failed: {ex.Message}");
                return CapabilityResult.Fail(
                    $"Official plugin search failed: {ex.Message}",
                    "official_plugin_search_failed");
            }
        }

        private async Task<(OfficialPluginCache Cache, bool FromCache)> GetCacheAsync(
            IPluginContext services,
            bool refresh,
            int cacheMinutes,
            int timeoutMs,
            CancellationToken cancellationToken)
        {
            await _fetchGate.WaitAsync(cancellationToken);
            try
            {
                if (!_cacheLoaded)
                {
                    _cacheLoaded = true;
                    try
                    {
                        var cachedText = await services.Storage.ReadTextAsync(CacheFileName, cancellationToken);
                        if (!string.IsNullOrWhiteSpace(cachedText))
                        {
                            _cache = JsonSerializer.Deserialize<OfficialPluginCache>(cachedText, AioJson.Options);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
                    {
                        services.Logger.Warn($"Ignoring unreadable official plugin cache: {ex.Message}");
                        _cache = null;
                    }
                }

                if (!refresh &&
                    _cache is { } cached &&
                    string.Equals(cached.Owner, OfficialOwner, StringComparison.OrdinalIgnoreCase) &&
                    !ShouldRefresh(cached, cacheMinutes))
                {
                    return (cached, true);
                }

                var fetched = await FetchAllAsync(services, timeoutMs, cancellationToken);
                _cache = fetched;
                try
                {
                    await services.Storage.WriteTextAsync(
                        CacheFileName,
                        JsonSerializer.Serialize(fetched, AioJson.Options),
                        cancellationToken);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    services.Logger.Warn($"Unable to cache official plugin catalogue: {ex.Message}");
                }

                return (fetched, false);
            }
            finally
            {
                _fetchGate.Release();
            }
        }

        private static bool ShouldRefresh(OfficialPluginCache cache, int cacheMinutes)
        {
            if (cacheMinutes <= 0)
            {
                return true;
            }

            return DateTimeOffset.UtcNow - cache.FetchedAtUtc > TimeSpan.FromMinutes(cacheMinutes);
        }

        private static async Task<OfficialPluginCache> FetchAllAsync(
            IPluginContext services,
            int timeoutMs,
            CancellationToken cancellationToken)
        {
            var token = GetGitHubToken(services);
            var reposUrl = $"https://api.github.com/orgs/{OfficialOwner}/repos?per_page=100&type=public&sort=updated";
            var reposBody = await FetchStringAsync(
                reposUrl,
                token,
                "application/vnd.github+json",
                timeoutMs,
                cancellationToken);
            if (reposBody is null)
            {
                throw new InvalidOperationException("GitHub returned an empty repository list.");
            }

            JsonNode? root;
            try
            {
                root = JsonNode.Parse(reposBody);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"GitHub repository list was not valid JSON: {ex.Message}", ex);
            }

            if (root is not JsonArray repoArray)
            {
                throw new InvalidOperationException("GitHub repository list was not a JSON array.");
            }

            var repositories = new List<CachedOfficialPlugin>();
            foreach (var node in repoArray.OfType<JsonObject>())
            {
                var name = GetString(node, "name");
                if (string.IsNullOrWhiteSpace(name) ||
                    string.Equals(name, "core", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fullName = GetString(node, "full_name") ?? $"{OfficialOwner}/{name}";
                if (!fullName.StartsWith($"{OfficialOwner}/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var item = new CachedOfficialPlugin
                {
                    Name = name,
                    FullName = fullName,
                    Description = GetString(node, "description") ?? "",
                    RepoUrl = GetString(node, "html_url") ?? $"https://github.com/{fullName}",
                    Homepage = GetString(node, "homepage") ?? "",
                    DefaultBranch = GetString(node, "default_branch") ?? "main",
                    UpdatedAt = GetString(node, "updated_at") ?? "",
                    Archived = GetBool(node, "archived"),
                    Fork = GetBool(node, "fork"),
                    Topics = ReadStringArray(node["topics"]),
                    ReadmeUrl = $"https://github.com/{fullName}#readme"
                };

                // Pull the README once per cache refresh; it supplies installation commands and context.
                try
                {
                    item.Readme = await FetchStringAsync(
                        $"https://api.github.com/repos/{fullName}/readme",
                        token,
                        "application/vnd.github.raw+json",
                        timeoutMs,
                        cancellationToken);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
                {
                    item.Readme = null;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    services.Logger.Debug($"Could not fetch README for {fullName}: {ex.Message}");
                }

                EnrichFromReadme(item);
                repositories.Add(item);
            }

            if (repositories.Count == 0)
            {
                throw new InvalidOperationException($"No public repositories were returned by the {OfficialOwner} GitHub organisation.");
            }

            return new OfficialPluginCache
            {
                Owner = OfficialOwner,
                FetchedAtUtc = DateTimeOffset.UtcNow,
                Repositories = repositories
            };
        }

        private static async Task<string?> FetchStringAsync(
            string url,
            string? token,
            string accept,
            int timeoutMs,
            CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd(accept);
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            if (!string.IsNullOrWhiteSpace(token))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            if (response.IsSuccessStatusCode)
            {
                return body;
            }

            var status = (int)response.StatusCode;
            var detail = TextSearch.Truncate(TextSearch.CompactWhitespace(body), 200);
            var rateHint = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                ? " GitHub API rate limit may be exceeded; configure a GitHub token with 'githubToken' or GITHUB_TOKEN."
                : "";
            throw new HttpRequestException(
                $"GitHub request failed for '{url}' with HTTP {status}.{rateHint} {detail}",
                null,
                response.StatusCode);
        }

        private static List<RankedOfficialPlugin> RankRepositories(
            IReadOnlyList<CachedOfficialPlugin> repositories,
            string? query,
            string? topic)
        {
            var tokens = TextSearch.Tokenize(query);
            var topicTokens = TextSearch.Tokenize(topic);
            var results = new List<RankedOfficialPlugin>();

            foreach (var repo in repositories)
            {
                if (topicTokens.Count > 0)
                {
                    var topicBlob = $"{string.Join(' ', repo.Topics)} {repo.Description} {repo.Summary}";
                    var topicScore = TextSearch.ScoreTokens(
                        topicTokens,
                        repo.Name,
                        repo.Title,
                        topicBlob,
                        repo.Topics,
                        repo.Topics,
                        repo.NugetPackages);
                    if (topicScore <= 0)
                    {
                        continue;
                    }
                }

                if (tokens.Count == 0)
                {
                    results.Add(new RankedOfficialPlugin(repo, 0, ["official aio-mcp repository"]));
                    continue;
                }

                var searchable =
                    $"{repo.Description} {repo.Summary} {string.Join(' ', repo.Topics)} " +
                    $"{string.Join(' ', repo.NugetPackages)} {string.Join(' ', repo.InstallCommands)} " +
                    $"{TextSearch.Truncate(repo.Readme, 6000)}";
                var score = TextSearch.ScoreTokens(
                    tokens,
                    repo.Name,
                    repo.Title,
                    searchable,
                    repo.Topics.Concat(repo.NugetPackages),
                    repo.Topics,
                    repo.InstallCommands);
                if (score <= 0)
                {
                    continue;
                }

                var reasons = TextSearch.MatchReasons(
                    tokens,
                    repo.Name,
                    repo.Title,
                    searchable,
                    repo.Topics.Concat(repo.NugetPackages),
                    repo.Topics,
                    repo.InstallCommands);
                results.Add(new RankedOfficialPlugin(repo, score, reasons.ToList()));
            }

            return results
                .OrderByDescending(item => item.Score)
                .ThenByDescending(item => item.Plugin.LooksLikePlugin)
                .ThenBy(item => item.Plugin.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static JsonArray BuildCandidatesJson(IEnumerable<RankedOfficialPlugin> candidates, bool includeReadme)
        {
            var array = new JsonArray();
            foreach (var ranked in candidates)
            {
                var repo = ranked.Plugin;
                var item = new JsonObject
                {
                    ["repo"] = repo.Name,
                    ["fullName"] = repo.FullName,
                    ["title"] = string.IsNullOrWhiteSpace(repo.Title) ? repo.Name : repo.Title,
                    ["description"] = TextSearch.Truncate(repo.Description, 300),
                    ["summary"] = TextSearch.Truncate(repo.Summary, 500),
                    ["repoUrl"] = repo.RepoUrl,
                    ["homepage"] = string.IsNullOrWhiteSpace(repo.Homepage) ? null : repo.Homepage,
                    ["readmeUrl"] = repo.ReadmeUrl,
                    ["defaultBranch"] = repo.DefaultBranch,
                    ["topics"] = ToJsonArray(repo.Topics),
                    ["updatedAt"] = repo.UpdatedAt,
                    ["archived"] = repo.Archived,
                    ["fork"] = repo.Fork,
                    ["looksLikePlugin"] = repo.LooksLikePlugin,
                    ["installCommands"] = ToJsonArray(repo.InstallCommands),
                    ["nugetPackages"] = ToJsonArray(repo.NugetPackages),
                    ["docsLinks"] = ToJsonArray(repo.DocsLinks),
                    ["score"] = Math.Round(ranked.Score, 2),
                    ["reasons"] = ToJsonArray(ranked.Reasons),
                    ["readmeExcerpt"] = TextSearch.Truncate(TextSearch.CompactWhitespace(repo.Readme), 500)
                };
                if (includeReadme && !string.IsNullOrWhiteSpace(repo.Readme))
                {
                    item["readme"] = TextSearch.Truncate(repo.Readme, 60_000);
                }

                array.Add(item);
            }

            return array;
        }

        private static void EnrichFromReadme(CachedOfficialPlugin item)
        {
            var readme = (item.Readme ?? "").Replace("\r\n", "\n");
            var title = ExtractTitle(readme) ?? ToDisplayName(item.Name);
            var summary = ExtractSummary(readme) ?? item.Description;
            var installCommands = new List<string>();
            foreach (Match match in InstallCommandRegex().Matches(readme))
            {
                var command = CleanCommand(match.Value);
                if (!string.IsNullOrWhiteSpace(command) &&
                    !installCommands.Contains(command, StringComparer.OrdinalIgnoreCase))
                {
                    installCommands.Add(command);
                }
            }

            var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in NugetPackageRegex().Matches(readme))
            {
                var package = match.Groups[1].Value.Trim().TrimEnd('.', ',', ';', ')', ']');
                if (package.Length > 1)
                {
                    packages.Add(package);
                }
            }

            var docsLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in DocsLinkRegex().Matches(readme))
            {
                var link = match.Value.TrimEnd('.', ',', ';', ')', ']', '"', '\'');
                if (link.Length > 0)
                {
                    docsLinks.Add(link);
                }
            }

            item.Title = TextSearch.Truncate(TextSearch.CompactWhitespace(StripMarkdown(title)), 160);
            item.Summary = TextSearch.Truncate(TextSearch.CompactWhitespace(StripMarkdown(summary)), 500);
            item.InstallCommands = installCommands.Take(12).ToList();
            item.NugetPackages = packages.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).Take(20).ToList();
            item.DocsLinks = docsLinks.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).Take(10).ToList();
            item.ReadmeUrl = $"{item.RepoUrl}#readme";
            item.LooksLikePlugin =
                item.InstallCommands.Count > 0 ||
                item.NugetPackages.Any(package => package.Contains("Plugin", StringComparison.OrdinalIgnoreCase)) ||
                item.Description.Contains("plugin", StringComparison.OrdinalIgnoreCase) ||
                item.Topics.Any(topic => topic.Contains("plugin", StringComparison.OrdinalIgnoreCase)) ||
                readme.Contains("AIO MCP plugin", StringComparison.OrdinalIgnoreCase) ||
                readme.Contains("aio.plugin", StringComparison.OrdinalIgnoreCase);
        }

        private static string? ExtractTitle(string readme)
        {
            foreach (Match match in HeadingRegex().Matches(readme))
            {
                var title = match.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(title) && !title.StartsWith('<'))
                {
                    return title;
                }
            }

            return null;
        }

        private static string? ExtractSummary(string readme)
        {
            foreach (var rawLine in readme.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length < 30 ||
                    line.StartsWith('<') ||
                    line.StartsWith('!') ||
                    line.StartsWith('[') ||
                    line.StartsWith('|') ||
                    line.StartsWith('#') ||
                    line.StartsWith("```") ||
                    line.StartsWith("---") ||
                    line.StartsWith("aio-mcp "))
                {
                    continue;
                }

                return line;
            }

            return null;
        }

        private static string CleanCommand(string command)
        {
            return TextSearch.CompactWhitespace(command)
                .Trim()
                .Trim('`', '"', '\'', '.', ',', ';', ')', ']');
        }

        private static string StripMarkdown(string value)
        {
            var result = LinkRegex().Replace(value, "$1");
            result = HtmlTagRegex().Replace(result, " ");
            return result.Replace("`", "").Trim();
        }

        private static string ToDisplayName(string value)
        {
            return string.Join(' ', value
                .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));
        }

        private static bool TryNormalizeOfficialRepo(string raw, out string? repo, out string error)
        {
            repo = null;
            error = "";
            var trimmed = raw.Trim();
            if (trimmed.Contains("://", StringComparison.Ordinal) ||
                trimmed.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
            {
                error = "Supply an official repository name under aio-mcp (for example 'code-intelligence'), not an arbitrary URL.";
                return false;
            }

            if (trimmed.StartsWith("github:", StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed["github:".Length..];
            }

            if (trimmed.Contains('/'))
            {
                var parts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 2 || !string.Equals(parts[0], OfficialOwner, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"Only repositories in the official '{OfficialOwner}' GitHub organisation are supported.";
                    return false;
                }

                trimmed = parts[1];
            }

            if (!RepoNameRegex().IsMatch(trimmed))
            {
                error = "Repository name contains unsupported characters.";
                return false;
            }

            repo = trimmed;
            return true;
        }

        private static string? GetGitHubToken(IPluginContext services)
        {
            var token = JsonUtil.GetString(services.Configuration, "githubToken");
            if (string.IsNullOrWhiteSpace(token))
            {
                token = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ??
                        Environment.GetEnvironmentVariable("GH_TOKEN");
            }

            return string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }

        private static string? GetString(JsonObject obj, string name)
        {
            return obj[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        }

        private static bool GetBool(JsonObject obj, string name)
        {
            return obj[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
        }

        private static List<string> ReadStringArray(JsonNode? node)
        {
            if (node is not JsonArray array)
            {
                return [];
            }

            return array
                .OfType<JsonValue>()
                .Select(item => item.TryGetValue<string>(out var text) ? text : null)
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Select(text => text!)
                .ToList();
        }

        private static JsonArray ToJsonArray(IEnumerable<string> values)
        {
            return new JsonArray(values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(value => (JsonNode?)JsonValue.Create(value))
                .ToArray());
        }

        private static HttpClient CreateHttpClient()
        {
            var client = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            return client;
        }

        [GeneratedRegex(@"(?i)aio-mcp\s+install\s+[^\r\n`]+")]
        private static partial Regex InstallCommandRegex();

        [GeneratedRegex(@"(?i)(?:nuget:|img\.shields\.io/nuget/v/)([A-Za-z0-9][A-Za-z0-9._-]{1,100})")]
        private static partial Regex NugetPackageRegex();

        [GeneratedRegex(@"https://aio-mcp\.github\.io/[A-Za-z0-9._/?#=&%-]+")]
        private static partial Regex DocsLinkRegex();

        [GeneratedRegex(@"(?m)^#{1,3}\s+(.+?)\s*$")]
        private static partial Regex HeadingRegex();

        [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
        private static partial Regex LinkRegex();

        [GeneratedRegex(@"<[^>]+>")]
        private static partial Regex HtmlTagRegex();

        [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
        private static partial Regex RepoNameRegex();

        private sealed record RankedOfficialPlugin(
            CachedOfficialPlugin Plugin,
            double Score,
            IReadOnlyList<string> Reasons);

        private sealed class OfficialPluginCache
        {
            public OfficialPluginCache()
            {
            }

            public string Owner { get; set; } = OfficialOwner;
            public DateTimeOffset FetchedAtUtc { get; set; }
            public List<CachedOfficialPlugin> Repositories { get; set; } = [];
        }

        private sealed class CachedOfficialPlugin
        {
            public CachedOfficialPlugin()
            {
            }

            public string Name { get; set; } = "";
            public string FullName { get; set; } = "";
            public string Description { get; set; } = "";
            public string Title { get; set; } = "";
            public string Summary { get; set; } = "";
            public string RepoUrl { get; set; } = "";
            public string Homepage { get; set; } = "";
            public string DefaultBranch { get; set; } = "main";
            public string UpdatedAt { get; set; } = "";
            public bool Archived { get; set; }
            public bool Fork { get; set; }
            public List<string> Topics { get; set; } = [];
            public string ReadmeUrl { get; set; } = "";
            public string? Readme { get; set; }
            public List<string> InstallCommands { get; set; } = [];
            public List<string> NugetPackages { get; set; } = [];
            public List<string> DocsLinks { get; set; } = [];
            public bool LooksLikePlugin { get; set; }
        }
    }
}

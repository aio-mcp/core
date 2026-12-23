using System.Text;
using System.Text.RegularExpressions;

namespace AIO.Core.Utilities
{
    /// <summary>
    /// A query token with its relevance weight and the original token it was expanded from.
    /// </summary>
    /// <param name="Token">The normalized query or synonym token.</param>
    /// <param name="Weight">The scoring weight; original tokens use 1.0 and synonyms use a lower weight.</param>
    /// <param name="Via">The original user token when this token came from synonym expansion; otherwise null.</param>
    public readonly record struct WeightedToken(string Token, double Weight, string? Via = null);

    /// <summary>
    /// Deterministic keyword, synonym and field-weight matching used for progressive discovery. This avoids
    /// requiring a separate LLM or embeddings model for discovery.
    /// </summary>
    /// <example>
    /// <code>
    /// var tokens = TextSearch.Tokenize("read a markdown file");
    /// double score = TextSearch.ScoreTokens(tokens, "read_file", "Read File", "Reads a file", ["file"], ["io"]);
    /// </code>
    /// </example>
    public static partial class TextSearch
    {
        /// <summary>
        /// Common English filler words and generic request verbs that add noise to discovery scoring.
        /// </summary>
        private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "or", "of", "to", "for", "in", "on", "with", "my", "me", "this", "that",
            "these", "those", "please", "help", "can", "could", "would", "should", "you", "your", "we", "our",
            "i", "it", "its", "is", "are", "be", "been", "being", "do", "does", "did", "how", "what", "when",
            "where", "which", "who", "why", "using", "use", "want", "need", "needs", "make", "get", "let", "just",
            "also", "some", "any", "all", "more", "most", "very", "really", "from", "at", "by", "as", "into",
            "onto", "about", "if", "then", "than", "so", "not", "no", "yes", "aio", "mcp", "work", "working", "works"
        };

        /// <summary>
        /// Curated concept groups used for deterministic synonym expansion. Expanding a task query with
        /// related terms lets Core discover relevant plugins even when the user's wording differs from
        /// capability metadata wording (for example "bug" -> "fix", "error", "debug").
        /// </summary>
        private static readonly string[][] SynonymGroups =
        [
            ["fix", "bug", "error", "issue", "broken", "debug", "fault", "defect", "crash", "exception", "failure", "fail"],
            ["create", "build", "generate", "scaffold", "add", "new", "implement", "develop", "author"],
            ["refactor", "clean", "restructure", "improve", "simplify", "optimize", "rename", "reorganize"],
            ["test", "tests", "testing", "verify", "verification", "validate", "validation", "spec", "assert", "qa"],
            ["plugin", "plugins", "extension", "extensions", "package", "addon", "component", "capability", "capabilities", "skill", "skills"],
            ["discover", "find", "search", "locate", "lookup", "query", "explore", "scan", "inspect"],
            ["dependency", "dependencies", "deps", "library", "libraries", "requires", "require", "import", "references"],
            ["doc", "docs", "documentation", "readme", "guide", "explain", "comment", "comments"],
            ["git", "commit", "branch", "diff", "merge", "rebase", "repository", "repo", "version"],
            ["file", "files", "path", "paths", "source", "document", "artifact"],
            ["build", "compile", "dotnet", "msbuild", "project", "solution", "csproj", "restore"],
            ["analyze", "analysis", "analyse", "review", "audit", "examine", "evaluate", "assess", "check"],
            ["install", "setup", "configure", "register", "provision", "deploy"],
            ["parse", "read", "extract", "decode", "tokenize", "interpret", "load"],
            ["convert", "transform", "format", "map", "migrate", "serialize", "serialise"],
            ["run", "execute", "invoke", "call", "launch", "start", "trigger"],
            ["remove", "delete", "drop", "uninstall", "prune"],
            ["update", "modify", "edit", "change", "patch", "adjust", "revise"],
            ["list", "enumerate", "show", "display", "get"],
            ["explain", "describe", "document", "clarify", "summarize", "summarise", "overview"],
            ["performance", "speed", "fast", "profile", "profiling", "bottleneck"],
            ["security", "secure", "vulnerability", "permission", "permissions", "auth", "authentication"],
            ["database", "sql", "schema", "migration", "table", "datastore"],
            ["api", "endpoint", "route", "http", "rest", "request", "response"],
            ["ui", "frontend", "component", "page", "style", "css", "html", "layout"],
            ["config", "configuration", "settings", "environment", "env", "options"],
            ["log", "logs", "logging", "diagnostic", "diagnostics", "trace", "troubleshoot"],
            ["task", "goal", "objective", "request", "work"],
            ["code", "implement", "program", "script", "class", "method", "function"]
        ];

        /// <summary>
        /// Reverse lookup from every synonym token to its related terms, built once from <see cref="SynonymGroups"/>.
        /// </summary>
        private static readonly Dictionary<string, string[]> SynonymMap = BuildSynonymMap();

        /// <summary>
        /// Splits text into lowercase search tokens, splitting identifiers on camel case, punctuation and
        /// separators, removing single-character tokens and filler stop words.
        /// </summary>
        /// <param name="text">The text to tokenize; may be <see langword="null"/> or blank.</param>
        /// <returns>The list of search tokens, or an empty list when there is no usable text.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; tokens = TextSearch.Tokenize("Please read the file");
        /// </code>
        /// </example>
        public static IReadOnlyList<string> Tokenize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            // Split camelCase identifiers (ParseDotnetProject -> Parse Dotnet Project) before word matching.
            var normalizedText = CamelBoundaryRegex().Replace(text, " ");
            var tokens = new List<string>();
            foreach (Match match in WordRegex().Matches(normalizedText))
            {
                var token = match.Value.ToLowerInvariant();
                if (token.Length < 2 || StopWords.Contains(token))
                {
                    continue;
                }

                tokens.Add(token);
            }

            return tokens;
        }

        /// <summary>
        /// Expands query tokens with curated synonyms. Original tokens keep full weight (1.0) while related
        /// concept tokens receive a lower weight (0.45) so literal matches always outrank inferred ones.
        /// </summary>
        /// <param name="queryTokens">The tokenized user query.</param>
        /// <returns>Deduplicated weighted tokens ordered deterministically.</returns>
        public static IReadOnlyList<WeightedToken> ExpandTokens(IReadOnlyCollection<string> queryTokens)
        {
            if (queryTokens.Count == 0)
            {
                return [];
            }

            var expanded = new Dictionary<string, WeightedToken>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawToken in queryTokens)
            {
                var token = rawToken.Trim().ToLowerInvariant();
                if (token.Length == 0)
                {
                    continue;
                }

                if (!expanded.ContainsKey(token))
                {
                    expanded[token] = new WeightedToken(token, 1.0, null);
                }

                if (!SynonymMap.TryGetValue(token, out var related))
                {
                    continue;
                }

                foreach (var synonym in related)
                {
                    if (string.Equals(synonym, token, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!expanded.ContainsKey(synonym))
                    {
                        expanded[synonym] = new WeightedToken(synonym, 0.45, token);
                    }
                }
            }

            return expanded.Values
                .OrderByDescending(item => item.Weight)
                .ThenBy(item => item.Token, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Computes a weighted relevance score for a candidate based on query token matches across
        /// identifier, name, tags, categories, description, and example fields. Includes deterministic
        /// synonym expansion so natural-language goals match differently-worded plugin metadata.
        /// </summary>
        /// <param name="queryTokens">The tokenized query; an empty collection yields a score of zero.</param>
        /// <param name="id">The candidate identifier, scored with the highest weights.</param>
        /// <param name="name">The candidate display name.</param>
        /// <param name="description">The candidate description, scored with the lowest weight.</param>
        /// <param name="tags">The candidate tags.</param>
        /// <param name="categories">The candidate categories.</param>
        /// <param name="examples">Optional usage examples for the candidate.</param>
        /// <returns>The accumulated relevance score; higher values indicate a stronger match.</returns>
        /// <example>
        /// <code>
        /// double score = TextSearch.ScoreTokens(tokens, "read_file", "Read File", "Reads a file", ["file"], ["io"]);
        /// </code>
        /// </example>
        public static double ScoreTokens(
            IReadOnlyCollection<string> queryTokens,
            string? id,
            string? name,
            string? description,
            IEnumerable<string> tags,
            IEnumerable<string> categories,
            IEnumerable<string>? examples = null)
        {
            if (queryTokens.Count == 0)
            {
                return 0;
            }

            return ScoreWeightedTokens(ExpandTokens(queryTokens), id, name, description, tags, categories, examples);
        }

        /// <summary>
        /// Computes a weighted relevance score from pre-expanded weighted query tokens.
        /// </summary>
        /// <param name="queryTokens">Weighted query tokens produced by <see cref="ExpandTokens"/>.</param>
        /// <param name="id">The candidate identifier.</param>
        /// <param name="name">The candidate display name.</param>
        /// <param name="description">The candidate description.</param>
        /// <param name="tags">The candidate tags.</param>
        /// <param name="categories">The candidate categories.</param>
        /// <param name="examples">Optional usage examples.</param>
        /// <returns>The accumulated relevance score.</returns>
        public static double ScoreWeightedTokens(
            IReadOnlyCollection<WeightedToken> queryTokens,
            string? id,
            string? name,
            string? description,
            IEnumerable<string> tags,
            IEnumerable<string> categories,
            IEnumerable<string>? examples = null)
        {
            if (queryTokens.Count == 0)
            {
                return 0;
            }

            var lowerId = (id ?? "").ToLowerInvariant();
            var lowerName = (name ?? "").ToLowerInvariant();
            var idTokens = BuildTokenSet(id);
            var nameTokens = BuildTokenSet(name);
            var descriptionTokens = BuildTokenSet(description);
            var tagTokens = BuildTokenSet(tags);
            var categoryTokens = BuildTokenSet(categories);
            var exampleTokens = BuildTokenSet(examples);

            double score = 0;
            foreach (var weighted in queryTokens)
            {
                var raw = weighted.Token.ToLowerInvariant();
                var normalized = NormalizeToken(raw);
                var weight = Math.Max(0.01, weighted.Weight);

                if (string.Equals(lowerId, raw, StringComparison.Ordinal) ||
                    string.Equals(lowerName, raw, StringComparison.Ordinal))
                {
                    score += 20 * weight;
                    continue;
                }

                if (idTokens.Contains(normalized))
                {
                    score += 7 * weight;
                }
                else if (lowerId.Contains(raw, StringComparison.Ordinal))
                {
                    score += 4 * weight;
                }

                if (nameTokens.Contains(normalized))
                {
                    score += 6 * weight;
                }
                else if (lowerName.Contains(raw, StringComparison.Ordinal))
                {
                    score += 3 * weight;
                }

                if (tagTokens.Contains(normalized))
                {
                    score += 4 * weight;
                }

                if (categoryTokens.Contains(normalized))
                {
                    score += 3 * weight;
                }

                if (descriptionTokens.Contains(normalized))
                {
                    score += 1.5 * weight;
                }

                if (exampleTokens.Contains(normalized))
                {
                    score += 2 * weight;
                }
            }

            return score;
        }

        /// <summary>
        /// Produces human-readable explanations for why a candidate matched the query tokens, capped at eight entries.
        /// Literal token matches are reported directly; when a concept only matched through synonym expansion the
        /// reason shows the related term used.
        /// </summary>
        /// <param name="queryTokens">The tokenized query; an empty collection yields no reasons.</param>
        /// <param name="id">The candidate identifier.</param>
        /// <param name="name">The candidate display name.</param>
        /// <param name="description">The candidate description.</param>
        /// <param name="tags">The candidate tags.</param>
        /// <param name="categories">The candidate categories.</param>
        /// <param name="examples">Optional usage examples for the candidate.</param>
        /// <returns>A deduplicated list of match reasons, truncated to at most eight items.</returns>
        /// <example>
        /// <code>
        /// IReadOnlyList&lt;string&gt; reasons = TextSearch.MatchReasons(tokens, "read_file", "Read File", "Reads a file", ["file"], ["io"]);
        /// </code>
        /// </example>
        public static IReadOnlyList<string> MatchReasons(
            IReadOnlyCollection<string> queryTokens,
            string? id,
            string? name,
            string? description,
            IEnumerable<string> tags,
            IEnumerable<string> categories,
            IEnumerable<string>? examples = null)
        {
            var reasons = new List<string>();
            if (queryTokens.Count == 0)
            {
                return [];
            }

            var lowerId = (id ?? "").ToLowerInvariant();
            var lowerName = (name ?? "").ToLowerInvariant();
            var idTokens = BuildTokenSet(id);
            var nameTokens = BuildTokenSet(name);
            var descriptionTokens = BuildTokenSet(description);
            var tagTokens = BuildTokenSet(tags);
            var categoryTokens = BuildTokenSet(categories);
            var exampleTokens = BuildTokenSet(examples);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddReason(string reason)
            {
                if (reasons.Count < 8 && seen.Add(reason))
                {
                    reasons.Add(reason);
                }
            }

            void CollectForToken(string rawToken, string? relatedFrom)
            {
                var raw = rawToken.ToLowerInvariant();
                var normalized = NormalizeToken(raw);
                var prefix = relatedFrom is null ? "" : $"related({relatedFrom}): ";
                if (string.Equals(lowerId, raw, StringComparison.Ordinal) ||
                    string.Equals(lowerName, raw, StringComparison.Ordinal))
                {
                    AddReason($"{prefix}exact match: {rawToken}");
                    return;
                }

                var matchedAny = false;
                if (idTokens.Contains(normalized) || lowerId.Contains(raw, StringComparison.Ordinal))
                {
                    AddReason($"{prefix}id: {rawToken}");
                    matchedAny = true;
                }

                if (nameTokens.Contains(normalized) || lowerName.Contains(raw, StringComparison.Ordinal))
                {
                    AddReason($"{prefix}name: {rawToken}");
                    matchedAny = true;
                }

                if (tagTokens.Contains(normalized))
                {
                    AddReason($"{prefix}tag: {rawToken}");
                    matchedAny = true;
                }

                if (categoryTokens.Contains(normalized))
                {
                    AddReason($"{prefix}category: {rawToken}");
                    matchedAny = true;
                }

                if (descriptionTokens.Contains(normalized))
                {
                    AddReason($"{prefix}description: {rawToken}");
                    matchedAny = true;
                }

                if (exampleTokens.Contains(normalized))
                {
                    AddReason($"{prefix}example: {rawToken}");
                    matchedAny = true;
                }

                if (!matchedAny && relatedFrom is null &&
                    SynonymMap.TryGetValue(raw, out var related))
                {
                    foreach (var synonym in related)
                    {
                        if (string.Equals(synonym, raw, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var normalizedSynonym = NormalizeToken(synonym);
                        var relatedMatch = idTokens.Contains(normalizedSynonym) ||
                                           nameTokens.Contains(normalizedSynonym) ||
                                           tagTokens.Contains(normalizedSynonym) ||
                                           categoryTokens.Contains(normalizedSynonym) ||
                                           descriptionTokens.Contains(normalizedSynonym) ||
                                           exampleTokens.Contains(normalizedSynonym) ||
                                           lowerId.Contains(synonym, StringComparison.OrdinalIgnoreCase) ||
                                           lowerName.Contains(synonym, StringComparison.OrdinalIgnoreCase);
                        if (relatedMatch)
                        {
                            CollectForToken(synonym, rawToken);
                            break;
                        }
                    }
                }
            }

            foreach (var token in queryTokens)
            {
                CollectForToken(token, null);
                if (reasons.Count >= 8)
                {
                    break;
                }
            }

            return reasons.Take(8).ToList();
        }

        /// <summary>
        /// Determines whether the text contains any of the supplied terms using case-insensitive substring matching.
        /// </summary>
        /// <param name="text">The text to search; a null or blank value never matches.</param>
        /// <param name="terms">The terms to look for.</param>
        /// <returns><see langword="true"/> when at least one term occurs in the text; otherwise <see langword="false"/>.</returns>
        /// <example>
        /// <code>
        /// bool mentionsFile = TextSearch.ContainsAny("read the file", ["file", "image"]);
        /// </code>
        /// </example>
        public static bool ContainsAny(string? text, IEnumerable<string> terms)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            return terms.Any(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Truncates text to at most the specified length, appending an ellipsis when truncation occurs.
        /// </summary>
        /// <param name="text">The text to truncate; null or empty text yields an empty string.</param>
        /// <param name="maxLength">The maximum number of original characters to retain before the ellipsis.</param>
        /// <returns>The original text when short enough, otherwise the truncated prefix followed by an ellipsis.</returns>
        /// <example>
        /// <code>
        /// string shortText = TextSearch.Truncate("a long description", 4);
        /// </code>
        /// </example>
        public static string Truncate(string? text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
            {
                return text ?? "";
            }

            // Clamp the slice start to zero so negative limits cannot throw.
            return text[..Math.Max(0, maxLength)] + "…";
        }

        /// <summary>
        /// Replaces runs of whitespace with single spaces and trims the result.
        /// </summary>
        /// <param name="text">The text to normalize; null or blank text yields an empty string.</param>
        /// <returns>The whitespace-collapsed and trimmed text.</returns>
        /// <example>
        /// <code>
        /// string clean = TextSearch.CompactWhitespace("  read   the file \n");
        /// </code>
        /// </example>
        public static string CompactWhitespace(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return "";
            }

            var builder = new StringBuilder(text.Length);
            var previousWhitespace = false;
            foreach (var ch in text)
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!previousWhitespace)
                    {
                        builder.Append(' ');
                    }

                    previousWhitespace = true;
                }
                else
                {
                    builder.Append(ch);
                    previousWhitespace = false;
                }
            }

            return builder.ToString().Trim();
        }

        /// <summary>
        /// Finds the closest identifier candidates for a misspelled or partial query using edit distance,
        /// token overlap and substring/prefix similarity.
        /// </summary>
        /// <param name="query">The user-supplied identifier or phrase.</param>
        /// <param name="candidates">The valid identifiers to compare against.</param>
        /// <param name="limit">Maximum suggestions to return.</param>
        /// <returns>Best-matching identifiers ordered by descending similarity, excluding the exact query.</returns>
        public static IReadOnlyList<string> Suggest(string? query, IEnumerable<string> candidates, int limit = 5)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return [];
            }

            return Suggest(query, candidates.Select(candidate => (candidate, (string?)null)), limit);
        }

        /// <summary>
        /// Finds the closest labelled candidates for a misspelled or partial query. Each candidate has a
        /// canonical value (returned in results) and an optional human-readable label used for matching.
        /// </summary>
        /// <param name="query">The user-supplied identifier or phrase.</param>
        /// <param name="candidates">Candidate value/label pairs to compare against.</param>
        /// <param name="limit">Maximum suggestions to return.</param>
        /// <returns>Best-matching canonical values ordered by descending similarity, excluding exact matches.</returns>
        public static IReadOnlyList<string> Suggest(
            string? query,
            IEnumerable<(string Value, string? Label)> candidates,
            int limit = 5)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return [];
            }

            var normalizedQuery = CompactWhitespace(query).ToLowerInvariant();
            var queryTokens = Tokenize(query);
            var scored = new List<(string Value, double Score)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (value, label) in candidates)
            {
                if (string.IsNullOrWhiteSpace(value) || !seen.Add(value))
                {
                    continue;
                }

                var best = Similarity(normalizedQuery, queryTokens, value);
                if (!string.IsNullOrWhiteSpace(label))
                {
                    best = Math.Max(best, Similarity(normalizedQuery, queryTokens, label));
                }

                if (best >= 0.30)
                {
                    scored.Add((value, best));
                }
            }

            var boundedLimit = Math.Clamp(limit, 1, 25);
            return scored
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Value, StringComparer.OrdinalIgnoreCase)
                .Take(boundedLimit)
                .Select(item => item.Value)
                .ToList();
        }

        private static double Similarity(string query, IReadOnlyList<string> queryTokens, string candidate)
        {
            var target = CompactWhitespace(candidate).ToLowerInvariant();
            if (target.Length == 0)
            {
                return 0;
            }

            if (string.Equals(target, query, StringComparison.OrdinalIgnoreCase))
            {
                return 1.0;
            }

            var normalizedQuery = query.Replace('_', '.').Replace('-', '.').Replace(' ', '.');
            var normalizedTarget = target.Replace('_', '.').Replace('-', '.').Replace(' ', '.');
            double score = 0;
            if (normalizedTarget.Contains(normalizedQuery, StringComparison.Ordinal) ||
                normalizedQuery.Contains(normalizedTarget, StringComparison.Ordinal))
            {
                score = Math.Max(score, 0.72);
            }

            if (target.StartsWith(query, StringComparison.Ordinal) || query.StartsWith(target, StringComparison.Ordinal))
            {
                score = Math.Max(score, 0.82);
            }

            var maxLength = Math.Max(normalizedQuery.Length, normalizedTarget.Length);
            if (maxLength > 0)
            {
                var distance = LevenshteinDistance(normalizedQuery, normalizedTarget);
                score = Math.Max(score, 1.0 - (double)distance / maxLength);
            }

            if (queryTokens.Count > 0)
            {
                var queryStems = queryTokens.Select(NormalizeToken).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var targetStems = Tokenize(candidate).Select(NormalizeToken).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (targetStems.Count > 0)
                {
                    var matched = queryStems.Count(token => targetStems.Contains(token, StringComparer.OrdinalIgnoreCase));
                    if (matched > 0)
                    {
                        var denominator = Math.Max(queryStems.Count, targetStems.Count);
                        score = Math.Max(score, 0.5 + 0.4 * matched / denominator);
                    }
                }
            }

            return Math.Clamp(score, 0, 1);
        }

        private static int LevenshteinDistance(string source, string target)
        {
            if (source.Length == 0)
            {
                return target.Length;
            }

            if (target.Length == 0)
            {
                return source.Length;
            }

            var previous = new int[target.Length + 1];
            var current = new int[target.Length + 1];
            for (var j = 0; j <= target.Length; j++)
            {
                previous[j] = j;
            }

            for (var i = 1; i <= source.Length; i++)
            {
                current[0] = i;
                for (var j = 1; j <= target.Length; j++)
                {
                    var cost = source[i - 1] == target[j - 1] ? 0 : 1;
                    current[j] = Math.Min(
                        Math.Min(current[j - 1] + 1, previous[j] + 1),
                        previous[j - 1] + cost);
                }

                (previous, current) = (current, previous);
            }

            return previous[target.Length];
        }

        private static Dictionary<string, string[]> BuildSynonymMap()
        {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in SynonymGroups)
            {
                foreach (var token in group)
                {
                    if (!map.TryGetValue(token, out var related))
                    {
                        related = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        map[token] = related;
                    }

                    foreach (var other in group)
                    {
                        if (!string.Equals(token, other, StringComparison.OrdinalIgnoreCase))
                        {
                            related.Add(other);
                        }
                    }
                }
            }

            return map.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        }

        private static string NormalizeToken(string token)
        {
            var value = token.ToLowerInvariant();
            if (value.Length > 4 && value.EndsWith("ies", StringComparison.Ordinal))
            {
                return value[..^3] + "y";
            }

            if (value.Length > 4 && value.EndsWith("sses", StringComparison.Ordinal))
            {
                return value[..^2];
            }

            if (value.Length > 4 &&
                (value.EndsWith("xes", StringComparison.Ordinal) ||
                 value.EndsWith("zes", StringComparison.Ordinal) ||
                 value.EndsWith("ches", StringComparison.Ordinal) ||
                 value.EndsWith("shes", StringComparison.Ordinal)))
            {
                return value[..^2];
            }

            if (value.Length > 3 &&
                value.EndsWith("s", StringComparison.Ordinal) &&
                !value.EndsWith("ss", StringComparison.Ordinal) &&
                !value.EndsWith("us", StringComparison.Ordinal) &&
                !value.EndsWith("is", StringComparison.Ordinal) &&
                !value.EndsWith("as", StringComparison.Ordinal) &&
                !value.EndsWith("os", StringComparison.Ordinal))
            {
                return value[..^1];
            }

            if (value.Length > 5 && value.EndsWith("ing", StringComparison.Ordinal))
            {
                return value[..^3];
            }

            if (value.Length > 4 && value.EndsWith("ed", StringComparison.Ordinal))
            {
                return value[..^2];
            }

            return value;
        }

        private static HashSet<string> BuildTokenSet(string? value)
        {
            return Tokenize(value).Select(NormalizeToken).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        private static HashSet<string> BuildTokenSet(IEnumerable<string>? values)
        {
            if (values is null)
            {
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            return values.SelectMany(Tokenize).Select(NormalizeToken).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Matches alphanumeric word chunks after camel-case boundaries have been separated.
        /// </summary>
        [GeneratedRegex(@"[A-Za-z0-9]+")]
        private static partial Regex WordRegex();

        /// <summary>
        /// Inserts a space at camelCase boundaries so identifiers expose their component words.
        /// </summary>
        [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
        private static partial Regex CamelBoundaryRegex();
    }
}

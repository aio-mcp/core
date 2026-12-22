using System.Text;
using System.Text.RegularExpressions;

namespace AIO.Core.Utilities
{
    /// <summary>
    /// Deterministic keyword and field-weight matching used for progressive discovery. This avoids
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
        /// Common English filler words that are excluded from tokenized queries and searchable fields.
        /// </summary>
        private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        {
            "a", "an", "the", "and", "or", "of", "to", "for", "in", "on", "with", "my", "me", "this", "that",
            "please", "help", "can", "you", "i", "we", "it", "is", "are", "be", "do", "does", "using", "use"
        };

        /// <summary>
        /// Splits text into lowercase search tokens, removing single-character tokens and common stop words.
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

            var tokens = new List<string>();
            // Lowercase first so the token regex only needs to match lowercase character classes.
            foreach (Match match in TokenRegex().Matches(text.ToLowerInvariant()))
            {
                var token = match.Value;
                // Drop one-character tokens and filler stop words that add noise to scoring.
                if (token.Length < 2 || StopWords.Contains(token))
                {
                    continue;
                }

                tokens.Add(token);
            }

            return tokens;
        }

        /// <summary>
        /// Computes a weighted relevance score for a candidate based on query token matches across
        /// identifier, name, tags, categories, description, and example fields.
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

            var exactId = id ?? "";
            var exactName = (name ?? "").ToLowerInvariant();
            // Tokenize each field into case-insensitive sets once so every query token is checked cheaply.
            var idTokens = Tokenize(id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nameTokens = Tokenize(name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var descriptionTokens = Tokenize(description).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var tagTokens = tags.SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var categoryTokens = categories.SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var exampleTokens = (examples ?? []).SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);

            double score = 0;
            foreach (var token in queryTokens)
            {
                // An exact identifier or name match is the strongest signal and short-circuits the rest.
                if (string.Equals(exactId, token, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(exactName, token, StringComparison.OrdinalIgnoreCase))
                {
                    score += 20;
                    continue;
                }

                // Field weights: identifier token/substring, then name, tags, categories, examples, description.
                if (idTokens.Contains(token))
                {
                    score += 7;
                }
                else if (exactId.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    score += 4;
                }

                if (nameTokens.Contains(token))
                {
                    score += 6;
                }
                else if (exactName.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    score += 3;
                }

                if (tagTokens.Contains(token))
                {
                    score += 4;
                }

                if (categoryTokens.Contains(token))
                {
                    score += 3;
                }

                if (descriptionTokens.Contains(token))
                {
                    score += 1.5;
                }

                if (exampleTokens.Contains(token))
                {
                    score += 2;
                }
            }

            return score;
        }

        /// <summary>
        /// Produces human-readable explanations for why a candidate matched the query tokens, capped at eight entries.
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
            // Use a set to keep reasons unique while preserving insertion order for deterministic output.
            var reasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (queryTokens.Count == 0)
            {
                return [];
            }

            var lowerId = (id ?? "").ToLowerInvariant();
            var lowerName = (name ?? "").ToLowerInvariant();
            // Token lists mirror the fields evaluated by ScoreTokens so reasons align with scoring.
            var idTokens = Tokenize(id);
            var nameTokens = Tokenize(name);
            var descriptionTokens = Tokenize(description);
            var tagTokens = tags.SelectMany(Tokenize).ToList();
            var categoryTokens = categories.SelectMany(Tokenize).ToList();
            var exampleTokens = (examples ?? []).SelectMany(Tokenize).ToList();

            foreach (var token in queryTokens)
            {
                // Exact id or name equality is reported once and suppresses the weaker id/name reasons.
                if (lowerId == token || lowerName == token)
                {
                    reasons.Add($"exact match: {token}");
                }
                else
                {
                    if (idTokens.Contains(token, StringComparer.OrdinalIgnoreCase) ||
                        lowerId.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        reasons.Add($"id: {token}");
                    }

                    if (nameTokens.Contains(token, StringComparer.OrdinalIgnoreCase) ||
                        lowerName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        reasons.Add($"name: {token}");
                    }
                }

                if (tagTokens.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    reasons.Add($"tag: {token}");
                }

                if (categoryTokens.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    reasons.Add($"category: {token}");
                }

                if (descriptionTokens.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    reasons.Add($"description: {token}");
                }

                if (exampleTokens.Contains(token, StringComparer.OrdinalIgnoreCase))
                {
                    reasons.Add($"example: {token}");
                }
            }

            // Cap the number of reasons to keep tool responses compact.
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
            // Track whether the previous character was whitespace to collapse consecutive runs.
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
        /// Gets the source-generated regex used to extract search tokens, matching runs of
        /// alphanumeric characters optionally joined by hyphens, underscores, or dots.
        /// </summary>
        /// <returns>The compiled regular expression instance used for tokenization.</returns>
        /// <example>
        /// <code>
        /// bool matches = TokenRegex().IsMatch("read_file");
        /// </code>
        /// </example>
        [GeneratedRegex(@"[a-z0-9]+(?:[-_.][a-z0-9]+)*")]
        private static partial Regex TokenRegex();
    }
}

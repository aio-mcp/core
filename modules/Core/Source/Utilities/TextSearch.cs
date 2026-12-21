using System.Text;
using System.Text.RegularExpressions;

namespace AIO.Core.Utilities;

/// <summary>
/// Deterministic keyword and field-weight matching used for progressive discovery. This avoids
/// requiring a separate LLM or embeddings model for discovery.
/// </summary>
public static partial class TextSearch
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "of", "to", "for", "in", "on", "with", "my", "me", "this", "that",
        "please", "help", "can", "you", "i", "we", "it", "is", "are", "be", "do", "does", "using", "use"
    };

    public static IReadOnlyList<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var tokens = new List<string>();
        foreach (Match match in TokenRegex().Matches(text.ToLowerInvariant()))
        {
            var token = match.Value;
            if (token.Length < 2 || StopWords.Contains(token))
            {
                continue;
            }

            tokens.Add(token);
        }

        return tokens;
    }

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
        var idTokens = Tokenize(id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nameTokens = Tokenize(name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var descriptionTokens = Tokenize(description).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tagTokens = tags.SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var categoryTokens = categories.SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var exampleTokens = (examples ?? []).SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);

        double score = 0;
        foreach (var token in queryTokens)
        {
            if (string.Equals(exactId, token, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(exactName, token, StringComparison.OrdinalIgnoreCase))
            {
                score += 20;
                continue;
            }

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

    public static IReadOnlyList<string> MatchReasons(
        IReadOnlyCollection<string> queryTokens,
        string? id,
        string? name,
        string? description,
        IEnumerable<string> tags,
        IEnumerable<string> categories,
        IEnumerable<string>? examples = null)
    {
        var reasons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (queryTokens.Count == 0)
        {
            return [];
        }

        var lowerId = (id ?? "").ToLowerInvariant();
        var lowerName = (name ?? "").ToLowerInvariant();
        var idTokens = Tokenize(id);
        var nameTokens = Tokenize(name);
        var descriptionTokens = Tokenize(description);
        var tagTokens = tags.SelectMany(Tokenize).ToList();
        var categoryTokens = categories.SelectMany(Tokenize).ToList();
        var exampleTokens = (examples ?? []).SelectMany(Tokenize).ToList();

        foreach (var token in queryTokens)
        {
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

        return reasons.Take(8).ToList();
    }

    public static bool ContainsAny(string? text, IEnumerable<string> terms)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return terms.Any(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    public static string Truncate(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
        {
            return text ?? "";
        }

        return text[..Math.Max(0, maxLength)] + "…";
    }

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

    [GeneratedRegex(@"[a-z0-9]+(?:[-_.][a-z0-9]+)*")]
    private static partial Regex TokenRegex();
}

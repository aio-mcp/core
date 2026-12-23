using System.Text.Json;
using AIO.Core.Utilities;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Shared argument validation and project path resolution helpers used by core tool handlers.
    /// </summary>
    /// <remarks>
    /// These helpers centralize error code mapping so every tool reports consistent
    /// <c>invalid_arguments</c>, <c>path_outside_project</c> and <c>invalid_path</c> failures.
    /// </remarks>
    public sealed partial class CoreTools
    {
        /// <summary>
        /// Reads a required, non-blank string argument from the JSON arguments object or throws a
        /// structured tool exception when it is missing, not a string, or whitespace-only.
        /// </summary>
        /// <param name="args">The root JSON arguments object supplied to the tool.</param>
        /// <param name="name">The property name of the required string argument.</param>
        /// <param name="aliases">Optional alternative argument names accepted for forgiving API calls.</param>
        /// <returns>The trimmed-by-validation (non-blank) string value read from <paramref name="name"/>.</returns>
        /// <remarks>
        /// Delegates extraction to <see cref="JsonUtil.GetString"/> and then enforces the non-empty
        /// constraint; callers frequently chain <c>.Trim()</c> when whitespace normalization is
        /// additionally required.
        /// </remarks>
        /// <exception cref="AioToolException">
        /// Thrown with error code <c>invalid_arguments</c> when the property is absent, null, not a
        /// string, or contains only whitespace.
        /// </exception>
        /// <example>
        /// <code>
        /// // With args = { "skill_id": "skill.documents.extract" }:
        /// var skillId = RequireString(args, "skill_id");
        /// // With args = { "skill_id": "" }: throws AioToolException("invalid_arguments", ...)
        /// </code>
        /// </example>
        private static string RequireString(JsonElement args, string name, params string[] aliases)
        {
            // Read the optional property through the shared JSON utility using forgiving aliases.
            var value = GetStringArgument(args, name, aliases);
            if (string.IsNullOrWhiteSpace(value))
            {
                var aliasHint = aliases.Length > 0
                    ? $" Accepted aliases: {string.Join(", ", aliases)}."
                    : "";
                throw new AioToolException(
                    "invalid_arguments",
                    $"The '{name}' argument is required and must be a non-empty string.{aliasHint}");
            }

            return value;
        }

        /// <summary>
        /// Reads the first present JSON argument from a list of canonical and alias names using
        /// case-insensitive, separator-insensitive name matching.
        /// </summary>
        private static bool TryGetArgument(JsonElement args, out JsonElement value, params string[] names)
        {
            foreach (var name in names)
            {
                if (!string.IsNullOrWhiteSpace(name) && JsonUtil.TryGetProperty(args, name, out value))
                {
                    return true;
                }
            }

            value = default;
            return false;
        }

        /// <summary>
        /// Reads a string argument from the first present canonical or alias name.
        /// </summary>
        private static string? GetStringArgument(JsonElement args, string name, params string[] aliases)
        {
            var names = new[] { name }.Concat(aliases);
            foreach (var candidate in names)
            {
                if (string.IsNullOrWhiteSpace(candidate) || !JsonUtil.TryGetProperty(args, candidate, out _))
                {
                    continue;
                }

                var value = JsonUtil.GetString(args, candidate);
                if (value is not null)
                {
                    return value;
                }
            }

            return null;
        }

        /// <summary>
        /// Reads an integer argument from the first present canonical or alias name.
        /// </summary>
        private static int GetIntArgument(JsonElement args, string name, int defaultValue, params string[] aliases)
        {
            var names = new[] { name }.Concat(aliases);
            foreach (var candidate in names)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && JsonUtil.TryGetProperty(args, candidate, out _))
                {
                    return JsonUtil.GetInt(args, candidate, defaultValue);
                }
            }

            return defaultValue;
        }

        /// <summary>
        /// Reads a boolean argument from the first present canonical or alias name.
        /// </summary>
        private static bool GetBoolArgument(JsonElement args, string name, bool defaultValue, params string[] aliases)
        {
            var names = new[] { name }.Concat(aliases);
            foreach (var candidate in names)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && JsonUtil.TryGetProperty(args, candidate, out _))
                {
                    return JsonUtil.GetBool(args, candidate, defaultValue);
                }
            }

            return defaultValue;
        }

        /// <summary>
        /// Reads a string array argument from the first present canonical or alias name, accepting
        /// a single string or array items as strings or objects containing id/value/name.
        /// </summary>
        private static IReadOnlyList<string> GetStringArrayArgument(JsonElement args, string name, params string[] aliases)
        {
            var names = new[] { name }.Concat(aliases);
            foreach (var candidate in names)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && JsonUtil.TryGetProperty(args, candidate, out _))
                {
                    return JsonUtil.GetStringArray(args, candidate);
                }
            }

            return [];
        }

        private AioToolException NotFoundWithSuggestions(
            string errorCode,
            string subject,
            string identifier,
            string? hint,
            IEnumerable<(string Value, string? Label)> candidates)
        {
            var suggestions = TextSearch.Suggest(identifier, candidates, 3);
            var message = $"{subject} '{identifier}' was not found.";
            if (!string.IsNullOrWhiteSpace(hint))
            {
                message += " " + hint;
            }

            if (suggestions.Count > 0)
            {
                message += $" Did you mean {string.Join(", ", suggestions.Select(suggestion => $"'{suggestion}'"))}?";
            }

            return new AioToolException(errorCode, message, suggestions);
        }

        private IEnumerable<(string Value, string? Label)> CapabilityCandidates() =>
            _runtime.Registries.Capabilities.All()
                .Select(capability => (capability.Descriptor.Id, (string?)capability.Descriptor.Name));

        private IEnumerable<(string Value, string? Label)> SkillCandidates() =>
            _runtime.Registries.Skills.All()
                .Select(skill => (skill.Descriptor.Id, (string?)skill.Descriptor.Name));

        private IEnumerable<(string Value, string? Label)> CategoryCandidates() =>
            _runtime.Registries.Categories.All()
                .Select(category => (category.Id, (string?)category.Name));

        private IEnumerable<(string Value, string? Label)> PluginCandidates() =>
            _runtime.Plugins.Plugins
                .Select(plugin => (plugin.Manifest.Id, (string?)plugin.Manifest.DisplayName));

        private IEnumerable<(string Value, string? Label)> FileTypeCandidates() =>
            _runtime.Registries.FileTypes.AllTypes()
                .Select(type => (type.Id, (string?)type.Name));

        private IEnumerable<(string Value, string? Label)> FileHandlerCandidates() =>
            _runtime.Registries.FileTypes.AllHandlers()
                .Select(handler => (handler.Descriptor.Id, (string?)handler.Descriptor.Name));

        private IEnumerable<(string Value, string? Label)> StageCandidates() =>
            _runtime.Stages.Stages
                .Select(stage => (stage.StageName, (string?)null));

        /// <summary>
        /// Enforces that a discovery query includes at least one narrowing filter so callers cannot
        /// request an unfiltered catalogue dump that floods the model context.
        /// </summary>
        /// <param name="hasNarrowing">Whether at least one filter argument was supplied.</param>
        /// <param name="toolName">The tool name included in the error message.</param>
        /// <param name="filterDescription">A human-readable list of accepted narrowing filters.</param>
        /// <remarks>
        /// Throws a structured <see cref="AioToolException"/> with error code <c>narrowing_required</c>
        /// when no filter was provided. The message tells the caller which filters can be used so it can
        /// retry surgically instead of scanning the full registry.
        /// </remarks>
        /// <exception cref="AioToolException">
        /// Thrown with <c>narrowing_required</c> when <paramref name="hasNarrowing"/> is false.
        /// </exception>
        /// <example>
        /// <code>
        /// RequireNarrowing(
        ///     !string.IsNullOrWhiteSpace(query) || tags.Count &gt; 0,
        ///     "search_capabilities",
        ///     "query, tags, category, input_type, output_type or plugin_id");
        /// </code>
        /// </example>
        private static void RequireNarrowing(bool hasNarrowing, string toolName, string filterDescription)
        {
            if (hasNarrowing)
            {
                return;
            }

            throw new AioToolException(
                "narrowing_required",
                $"{toolName} requires at least one narrowing filter: {filterDescription}. " +
                "Unfiltered listing is disabled to protect the model context window.");
        }

        /// <summary>
        /// Resolves a caller-supplied path against the project root, enforcing the project boundary
        /// and mapping path failures to structured tool exceptions.
        /// </summary>
        /// <param name="path">
        /// An absolute path or a path relative to the project root. Relative paths are resolved
        /// against the project root by <c>ProjectContext.ResolvePath</c>.
        /// </param>
        /// <returns>The resolved absolute project path.</returns>
        /// <remarks>
        /// Project path resolution rejects traversal outside the project root with
        /// <c>path_outside_project</c>, while malformed, unsupported or excessively long paths map
        /// to <c>invalid_path</c>. All other exceptions propagate unchanged.
        /// </remarks>
        /// <exception cref="AioToolException">
        /// Thrown with <c>path_outside_project</c> when the resolved path escapes the project root, or
        /// <c>invalid_path</c> for argument, format or length errors.
        /// </exception>
        /// <example>
        /// <code>
        /// // With project root /repo and path "src/Program.cs":
        /// // resolves to /repo/src/Program.cs
        /// // With path "../../etc/passwd":
        /// // throws AioToolException("path_outside_project", ...)
        /// </code>
        /// </example>
        private string ResolveProjectPath(string path)
        {
            try
            {
                // Delegate boundary checks and normalization to the project context.
                return _runtime.Project.ResolvePath(path);
            }
            catch (UnauthorizedAccessException ex)
            {
                // The path attempted to escape the project root (permission/boundary check).
                throw new AioToolException("path_outside_project", ex.Message);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Malformed, unsupported or overly long paths are caller argument errors.
                throw new AioToolException("invalid_path", ex.Message);
            }
        }
    }
}

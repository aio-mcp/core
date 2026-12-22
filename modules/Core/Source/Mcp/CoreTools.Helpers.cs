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
        private static string RequireString(JsonElement args, string name)
        {
            // Read the optional property through the shared JSON utility.
            var value = JsonUtil.GetString(args, name);
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new AioToolException("invalid_arguments", $"The '{name}' argument is required and must be a non-empty string.");
            }

            return value;
        }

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

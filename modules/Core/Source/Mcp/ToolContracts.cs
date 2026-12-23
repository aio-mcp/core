using System.Text.Json.Nodes;

namespace AIO.Core.Mcp
{
    /// <summary>
    /// Represents the result of invoking an MCP tool, carrying the JSON payload produced by the tool
    /// together with a flag indicating whether the invocation failed from the protocol's perspective.
    /// </summary>
    /// <param name="Payload">
    /// The JSON payload returned by the tool. For successful calls this is the tool's structured result;
    /// for failures this typically contains an error object with a machine-readable code and message.
    /// </param>
    /// <param name="IsError">
    /// <see langword="true"/> when the tool invocation failed and the payload describes the failure;
    /// otherwise <see langword="false"/> for a successful invocation.
    /// </param>
    /// <remarks>
    /// MCP reports tool-level failures inside a normal JSON-RPC result using the <c>isError</c> flag
    /// rather than as a JSON-RPC error object. This record captures that distinction so callers can
    /// convert it cleanly into an MCP <c>tools/call</c> response via
    /// <see cref="McpServer"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var success = ToolCallOutcome.Ok(new JsonObject { ["value"] = 42 });
    /// var failure = ToolCallOutcome.Error(new JsonObject
    /// {
    ///     ["error"] = "permission_denied",
    ///     ["message"] = "Permission denied for tool 'execute_capability'."
    /// });
    /// </code>
    /// </example>
    public sealed record ToolCallOutcome(JsonNode? Payload, bool IsError = false)
    {
        /// <summary>
        /// Creates a successful tool outcome wrapping the supplied JSON payload.
        /// </summary>
        /// <param name="payload">The structured JSON result produced by the tool, or <see langword="null"/>.</param>
        /// <returns>A <see cref="ToolCallOutcome"/> with <see cref="IsError"/> set to <see langword="false"/>.</returns>
        /// <remarks>
        /// Use this factory for normal tool results, including results that carry empty JSON objects.
        /// </remarks>
        /// <example>
        /// <code>
        /// ToolCallOutcome outcome = ToolCallOutcome.Ok(new JsonObject
        /// {
        ///     ["summary"] = "Project contains 12 source files."
        /// });
        /// </code>
        /// </example>
        public static ToolCallOutcome Ok(JsonNode? payload) => new(payload, false);

        /// <summary>
        /// Creates a failed tool outcome wrapping an error description payload.
        /// </summary>
        /// <param name="payload">A JSON payload describing the failure, typically an object with error details.</param>
        /// <returns>A <see cref="ToolCallOutcome"/> with <see cref="IsError"/> set to <see langword="true"/>.</returns>
        /// <remarks>
        /// The MCP layer converts this outcome into a normal result whose <c>isError</c> member is
        /// <see langword="true"/> and whose textual content serializes the error payload.
        /// </remarks>
        /// <example>
        /// <code>
        /// ToolCallOutcome outcome = ToolCallOutcome.Error(new JsonObject
        /// {
        ///     ["error"] = "unknown_tool",
        ///     ["message"] = "Tool 'missing_tool' was not found."
        /// });
        /// </code>
        /// </example>
        public static ToolCallOutcome Error(JsonNode? payload) => new(payload, true);
    }

    /// <summary>
    /// Represents an application-level tool failure identified by a stable, machine-readable error code.
    /// </summary>
    /// <remarks>
    /// This exception is used by tool implementations and capability executors to signal expected failures
    /// that can be surfaced to MCP clients without exposing a generic internal error. The
    /// <see cref="ErrorCode"/> value lets clients branch on failure categories while
    /// <see cref="Exception.Message"/> supplies the human-readable explanation.
    /// </remarks>
    /// <example>
    /// <code>
    /// throw new AioToolException(
    ///     "invalid_arguments",
    ///     "Argument 'path' must be a non-empty string.");
    /// </code>
    /// </example>
    public sealed class AioToolException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="AioToolException"/> class.
        /// </summary>
        /// <param name="errorCode">
        /// A stable machine-readable code identifying the failure category, such as <c>invalid_arguments</c>.
        /// </param>
        /// <param name="message">A human-readable description of the failure.</param>
        /// <remarks>
        /// The exception intentionally does not accept an inner exception; tool failures are expected
        /// domain errors rather than wrapped runtime faults.
        /// </remarks>
        /// <example>
        /// <code>
        /// var exception = new AioToolException("not_found", "The requested capability does not exist.");
        /// string code = exception.ErrorCode;
        /// </code>
        /// </example>
        public AioToolException(string errorCode, string message)
            : this(errorCode, message, null)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="AioToolException"/> class with optional
        /// "did you mean" suggestions for unknown identifiers.
        /// </summary>
        /// <param name="errorCode">A stable machine-readable code identifying the failure category.</param>
        /// <param name="message">A human-readable description of the failure.</param>
        /// <param name="suggestions">Optional closest valid identifiers to surface to the caller.</param>
        public AioToolException(string errorCode, string message, IReadOnlyList<string>? suggestions)
            : base(message)
        {
            ErrorCode = errorCode;
            Suggestions = suggestions ?? [];
        }

        /// <summary>
        /// Gets the stable machine-readable error code associated with this failure.
        /// </summary>
        /// <value>
        /// A non-null string that identifies the failure category for programmatic handling by callers.
        /// </value>
        /// <remarks>
        /// Codes are part of the tool contract and should remain stable across releases so MCP clients
        /// can reliably distinguish expected failure modes.
        /// </remarks>
        public string ErrorCode { get; }

        /// <summary>
        /// Gets optional closest valid identifiers for a misspelled or unknown identifier argument.
        /// </summary>
        /// <value>A list of valid identifiers, or an empty list when no suggestions apply.</value>
        public IReadOnlyList<string> Suggestions { get; }
    }
}

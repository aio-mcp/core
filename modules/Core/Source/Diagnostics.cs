namespace AIO.Core
{
    /// <summary>
    /// Represents a single diagnostic message produced by the runtime or a plugin.
    /// </summary>
    /// <param name="Severity">The severity label, such as <c>info</c>, <c>warning</c> or <c>error</c>.</param>
    /// <param name="Code">A stable machine-readable diagnostic code.</param>
    /// <param name="Message">The human-readable diagnostic description.</param>
    /// <param name="PluginId">The identifier of the originating plugin, if any.</param>
    /// <param name="Timestamp">An optional timestamp; when omitted, <see cref="Time"/> falls back to the current UTC time.</param>
    /// <remarks>
    /// Diagnostics are immutable records that can be serialized uniformly for tool responses
    /// and logs. Use <see cref="ToJson"/> to obtain the wire representation.
    /// </remarks>
    /// <example>
    /// <code>
    /// var diagnostic = new AioDiagnostic("error", "plugin.load_failed", "Manifest is invalid", "sample.plugin");
    /// var json = diagnostic.ToJson();
    /// </code>
    /// </example>
    public sealed record AioDiagnostic(
        string Severity,
        string Code,
        string Message,
        string? PluginId = null,
        DateTimeOffset? Timestamp = null)
    {
        /// <summary>
        /// Gets the effective timestamp of the diagnostic.
        /// </summary>
        /// <value>
        /// The constructor-supplied timestamp when present, otherwise the UTC time at which the
        /// record was initialized.
        /// </value>
        public DateTimeOffset Time { get; init; } = Timestamp ?? DateTimeOffset.UtcNow;

        /// <summary>
        /// Converts the diagnostic into a structured JSON object.
        /// </summary>
        /// <returns>
        /// A <see cref="System.Text.Json.Nodes.JsonObject"/> containing the severity, code,
        /// message, plugin identifier and an ISO-8601 timestamp.
        /// </returns>
        /// <remarks>
        /// The timestamp is formatted with the round-trip <c>O</c> format so downstream
        /// consumers can parse it without losing precision.
        /// </remarks>
        /// <example>
        /// <code>
        /// var json = diagnostic.ToJson();
        /// Console.WriteLine(json["timestamp"]?.GetValue&lt;string&gt;());
        /// </code>
        /// </example>
        public System.Text.Json.Nodes.JsonObject ToJson()
        {
            return new System.Text.Json.Nodes.JsonObject
            {
                ["severity"] = Severity,
                ["code"] = Code,
                ["message"] = Message,
                ["pluginId"] = PluginId,
                ["timestamp"] = Time.ToString("O")
            };
        }
    }
}

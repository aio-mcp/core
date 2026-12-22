using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Sdk.Enrichment;

namespace AIO.Core.Execution
{
    /// <summary>
    /// Represents the lifecycle status of a capability execution.
    /// </summary>
    /// <remarks>
    /// The status transitions from <see cref="Pending"/> to <see cref="Running"/>, and finally
    /// to one of the terminal states (<see cref="Succeeded"/>, <see cref="Failed"/>,
    /// <see cref="Cancelled"/>, or <see cref="TimedOut"/>) or through <see cref="Cancelling"/>
    /// while a cancellation request is being honored.
    /// </remarks>
    /// <example>
    /// <code>
    /// ExecutionStatus status = ExecutionStatus.Running;
    /// if (status is ExecutionStatus.Running or ExecutionStatus.Cancelling)
    /// {
    ///     // Handle in-flight execution.
    /// }
    /// </code>
    /// </example>
    public enum ExecutionStatus
    {
        /// <summary>
        /// The execution has been created but has not started running yet.
        /// </summary>
        Pending,

        /// <summary>
        /// The execution is currently running the capability handler.
        /// </summary>
        Running,

        /// <summary>
        /// A cancellation has been requested and the execution is winding down.
        /// </summary>
        Cancelling,

        /// <summary>
        /// The execution completed successfully.
        /// </summary>
        Succeeded,

        /// <summary>
        /// The execution failed due to validation, permission, capability, or runtime errors.
        /// </summary>
        Failed,

        /// <summary>
        /// The execution was cancelled by a client or shutdown request.
        /// </summary>
        Cancelled,

        /// <summary>
        /// The execution exceeded its configured timeout and was cancelled.
        /// </summary>
        TimedOut
    }

    /// <summary>
    /// Options that configure how a capability execution is started.
    /// </summary>
    /// <remarks>
    /// All properties are optional; sensible defaults are supplied by
    /// <see cref="ExecutionEngine.Start"/> when values are omitted.
    /// </remarks>
    /// <example>
    /// <code>
    /// var options = new ExecutionOptions
    /// {
    ///     TaskId = "task_123",
    ///     TimeoutMs = 5000,
    ///     LoadedSkillIds = new[] { "skill-a" }
    /// };
    /// </code>
    /// </example>
    public sealed class ExecutionOptions
    {
        /// <summary>
        /// Gets the task identifier used to correlate related executions.
        /// </summary>
        /// <remarks>
        /// When unset or whitespace, the engine generates a new task identifier.
        /// </remarks>
        public string? TaskId { get; init; }

        /// <summary>
        /// Gets the identifier of the parent execution that spawned this execution.
        /// </summary>
        /// <remarks>
        /// When set, the parent execution records this execution as a child and appends a
        /// timeline event describing the dispatch.
        /// </remarks>
        public string? ParentExecutionId { get; init; }

        /// <summary>
        /// Gets the per-execution timeout in milliseconds.
        /// </summary>
        /// <remarks>
        /// Values less than or equal to zero cause the runtime default timeout to be used.
        /// </remarks>
        public int? TimeoutMs { get; init; }

        /// <summary>
        /// Gets the identifiers of skills that were loaded for this execution.
        /// </summary>
        /// <remarks>
        /// The list is copied into the execution record so later mutations to the caller's
        /// collection do not affect the execution.
        /// </remarks>
        public IReadOnlyList<string>? LoadedSkillIds { get; init; }

        /// <summary>
        /// Gets a cancellation token supplied by the caller to cancel the execution.
        /// </summary>
        /// <remarks>
        /// The token is linked with the engine shutdown token and the execution timeout token.
        /// </remarks>
        public CancellationToken CancellationToken { get; init; }

        /// <summary>
        /// Gets the shared state dictionary shared with child executions.
        /// </summary>
        /// <remarks>
        /// This property is internal to the engine and is used when a child capability is
        /// invoked through <see cref="AIO.Sdk.Execution.IExecutionContext"/>.
        /// </remarks>
        internal ConcurrentDictionary<string, JsonNode?>? SharedState { get; init; }
    }

    /// <summary>
    /// Represents a single timestamped event in an execution's timeline.
    /// </summary>
    /// <remarks>
    /// Timeline events provide an append-only audit trail of state transitions, capability
    /// results, enrichment activity, and cancellation or timeout handling.
    /// </remarks>
    /// <example>
    /// <code>
    /// var evt = new ExecutionTimelineEvent
    /// {
    ///     Timestamp = DateTimeOffset.UtcNow,
    ///     Type = "capability_started",
    ///     Message = "Executing capability."
    /// };
    /// </code>
    /// </example>
    public sealed record ExecutionTimelineEvent
    {
        /// <summary>
        /// Gets the UTC timestamp at which the event occurred.
        /// </summary>
        public required DateTimeOffset Timestamp { get; init; }

        /// <summary>
        /// Gets the machine-readable event type, for example <c>capability_started</c>.
        /// </summary>
        public required string Type { get; init; }

        /// <summary>
        /// Gets the human-readable message describing the event.
        /// </summary>
        public required string Message { get; init; }

        /// <summary>
        /// Gets the identifier of the plugin associated with the event, if any.
        /// </summary>
        public string? PluginId { get; init; }

        /// <summary>
        /// Gets the identifier of the capability associated with the event, if any.
        /// </summary>
        public string? CapabilityId { get; init; }

        /// <summary>
        /// Gets the duration in milliseconds associated with the event, if applicable.
        /// </summary>
        public long? DurationMs { get; init; }

        /// <summary>
        /// Gets optional structured JSON data attached to the event.
        /// </summary>
        public JsonObject? Data { get; init; }
    }

    /// <summary>
    /// Represents a persisted enrichment finding captured from an enrichment provider.
    /// </summary>
    /// <remarks>
    /// This model is a storage-friendly projection of <see cref="EnrichmentFinding"/> that can
    /// be serialized to JSON and retained on the execution record.
    /// </remarks>
    /// <example>
    /// <code>
    /// StoredEnrichmentFinding stored = StoredEnrichmentFinding.From(finding);
    /// JsonObject json = stored.ToJson();
    /// </code>
    /// </example>
    public sealed record StoredEnrichmentFinding
    {
        /// <summary>
        /// Gets the human-readable finding message.
        /// </summary>
        public required string Message { get; init; }

        /// <summary>
        /// Gets the severity of the finding, for example <c>warning</c> or <c>error</c>.
        /// </summary>
        public string? Severity { get; init; }

        /// <summary>
        /// Gets the file path to which the finding relates, if any.
        /// </summary>
        public string? File { get; init; }

        /// <summary>
        /// Gets the location within the file, such as a line or range, if any.
        /// </summary>
        public string? Location { get; init; }

        /// <summary>
        /// Gets the symbol name associated with the finding, if any.
        /// </summary>
        public string? Symbol { get; init; }

        /// <summary>
        /// Gets the category used to group related findings, if any.
        /// </summary>
        public string? Category { get; init; }

        /// <summary>
        /// Gets supporting evidence for the finding, if any.
        /// </summary>
        public string? Evidence { get; init; }

        /// <summary>
        /// Gets the suggested resolution for the finding, if any.
        /// </summary>
        public string? SuggestedResolution { get; init; }

        /// <summary>
        /// Gets the identifier of the rule that produced the finding, if any.
        /// </summary>
        public string? RuleId { get; init; }

        /// <summary>
        /// Creates a stored finding from a provider-supplied <see cref="EnrichmentFinding"/>.
        /// </summary>
        /// <param name="finding">The enrichment finding to project into storage form.</param>
        /// <returns>A new <see cref="StoredEnrichmentFinding"/> containing the same values.</returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="finding"/> is <see langword="null"/>.
        /// </exception>
        /// <example>
        /// <code>
        /// StoredEnrichmentFinding stored = StoredEnrichmentFinding.From(finding);
        /// </code>
        /// </example>
        public static StoredEnrichmentFinding From(EnrichmentFinding finding) => new()
        {
            Message = finding.Message,
            Severity = finding.Severity,
            File = finding.File,
            Location = finding.Location,
            Symbol = finding.Symbol,
            Category = finding.Category,
            Evidence = finding.Evidence,
            SuggestedResolution = finding.SuggestedResolution,
            RuleId = finding.RuleId
        };

        /// <summary>
        /// Serializes this finding to a JSON object suitable for persistence and API output.
        /// </summary>
        /// <returns>A <see cref="JsonObject"/> containing all finding fields.</returns>
        /// <example>
        /// <code>
        /// JsonObject json = stored.ToJson();
        /// string message = json["message"]?.GetValue&lt;string&gt;() ?? "";
        /// </code>
        /// </example>
        public JsonObject ToJson() => new()
        {
            ["message"] = Message,
            ["severity"] = Severity,
            ["file"] = File,
            ["location"] = Location,
            ["symbol"] = Symbol,
            ["category"] = Category,
            ["evidence"] = Evidence,
            ["suggestedResolution"] = SuggestedResolution,
            ["ruleId"] = RuleId
        };
    }

    /// <summary>
    /// Represents the outcome of a single enrichment provider run for an execution.
    /// </summary>
    /// <remarks>
    /// Enrichment records are mutated during provider execution and are serialized into the
    /// execution output and persisted snapshots.
    /// </remarks>
    /// <example>
    /// <code>
    /// var record = new EnrichmentRecord
    /// {
    ///     ProviderId = "provider-1",
    ///     PluginId = "plugin-1",
    ///     Name = "Sample Provider"
    /// };
    /// </code>
    /// </example>
    public sealed class EnrichmentRecord
    {
        /// <summary>
        /// Gets the identifier of the enrichment provider that produced this record.
        /// </summary>
        public required string ProviderId { get; init; }

        /// <summary>
        /// Gets the identifier of the plugin that owns the enrichment provider.
        /// </summary>
        public required string PluginId { get; init; }

        /// <summary>
        /// Gets the display name of the enrichment provider.
        /// </summary>
        public required string Name { get; init; }

        /// <summary>
        /// Gets or sets the enrichment status.
        /// </summary>
        /// <remarks>
        /// Known values are <c>pending</c>, <c>succeeded</c>, <c>no_contribution</c>,
        /// <c>failed</c>, <c>denied</c>, and <c>cancelled</c>.
        /// </remarks>
        public string Status { get; set; } = "pending"; // succeeded, no_contribution, failed, denied, cancelled

        /// <summary>
        /// Gets or sets the human-readable error message when the enrichment fails or is denied.
        /// </summary>
        public string? Error { get; set; }

        /// <summary>
        /// Gets or sets the machine-readable error code when the enrichment fails or is denied.
        /// </summary>
        public string? ErrorCode { get; set; }

        /// <summary>
        /// Gets or sets the structured data contributed by the enrichment provider.
        /// </summary>
        public JsonNode? Data { get; set; }

        /// <summary>
        /// Gets the stored findings reported by the enrichment provider.
        /// </summary>
        public List<StoredEnrichmentFinding> Findings { get; init; } = [];

        /// <summary>
        /// Gets or sets the confidence score reported by the enrichment provider.
        /// </summary>
        public double? Confidence { get; set; }

        /// <summary>
        /// Gets the warnings emitted by the enrichment provider.
        /// </summary>
        public List<string> Warnings { get; init; } = [];

        /// <summary>
        /// Gets the priority of the enrichment provider used for ordering.
        /// </summary>
        public int Priority { get; init; }

        /// <summary>
        /// Gets or sets the elapsed duration of the enrichment provider run in milliseconds.
        /// </summary>
        public long DurationMs { get; set; }

        /// <summary>
        /// Gets the UTC timestamp at which the enrichment record was created.
        /// </summary>
        public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

        /// <summary>
        /// Serializes this enrichment record to a JSON object.
        /// </summary>
        /// <remarks>
        /// Optional sections (<c>data</c>, <c>findings</c>, and <c>warnings</c>) are included
        /// only when they contain values.
        /// </remarks>
        /// <returns>A <see cref="JsonObject"/> representing the enrichment record.</returns>
        /// <example>
        /// <code>
        /// JsonObject json = record.ToJson();
        /// string status = json["status"]?.GetValue&lt;string&gt;() ?? "unknown";
        /// </code>
        /// </example>
        public JsonObject ToJson()
        {
            // Build the core scalar fields; optional collections and payloads are added below.
            var json = new JsonObject
            {
                ["providerId"] = ProviderId,
                ["pluginId"] = PluginId,
                ["name"] = Name,
                ["status"] = Status,
                ["error"] = Error,
                ["errorCode"] = ErrorCode,
                ["confidence"] = Confidence,
                ["priority"] = Priority,
                ["durationMs"] = DurationMs,
                ["timestamp"] = Timestamp.ToString("O")
            };

            // Include contributed data only when present to keep the payload compact.
            if (Data is not null)
            {
                json["data"] = Data.DeepClone();
            }

            // Emit findings only when the provider reported at least one.
            if (Findings.Count > 0)
            {
                var findings = new JsonArray();
                foreach (var finding in Findings)
                {
                    findings.Add(finding.ToJson());
                }

                json["findings"] = findings;
            }

            // Emit warnings only when non-empty.
            if (Warnings.Count > 0)
            {
                json["warnings"] = new JsonArray(Warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());
            }

            return json;
        }
    }

    /// <summary>
    /// Represents the full runtime state of a capability execution.
    /// </summary>
    /// <remarks>
    /// Mutable fields are protected by <see cref="Gate"/> in the execution engine. Instances are
    /// kept in memory for active and recently completed executions and are also serialized into
    /// persisted JSON snapshots.
    /// </remarks>
    /// <example>
    /// <code>
    /// var record = new ExecutionRecord
    /// {
    ///     Id = "exec_0123456789abcdef0123456789abcdef",
    ///     CapabilityId = "filesystem.read",
    ///     TaskId = "task_1"
    /// };
    /// bool terminal = record.IsTerminal;
    /// </code>
    /// </example>
    public sealed class ExecutionRecord
    {
        /// <summary>
        /// Gets the synchronization object guarding mutable state on this record.
        /// </summary>
        /// <remarks>
        /// Callers must hold this lock while reading or mutating timeline, output, and status fields
        /// that are shared across execution threads.
        /// </remarks>
        internal object Gate { get; } = new();

        /// <summary>
        /// Gets the shared state dictionary used to exchange values between parent and child executions.
        /// </summary>
        /// <remarks>
        /// Keys are compared using ordinal string comparison. Each execution may share this dictionary
        /// with its children through <see cref="ExecutionOptions.SharedState"/>.
        /// </remarks>
        internal ConcurrentDictionary<string, JsonNode?> SharedState { get; init; } = new();

        /// <summary>
        /// Gets the unique execution identifier.
        /// </summary>
        public required string Id { get; init; }

        /// <summary>
        /// Gets the identifier of the capability being executed.
        /// </summary>
        public required string CapabilityId { get; init; }

        /// <summary>
        /// Gets or sets the identifier of the plugin that owns the capability.
        /// </summary>
        /// <remarks>
        /// Initially empty until the capability is resolved from the registry.
        /// </remarks>
        public string PluginId { get; set; } = "";

        /// <summary>
        /// Gets the identifier of the parent execution that spawned this execution, if any.
        /// </summary>
        public string? ParentExecutionId { get; init; }

        /// <summary>
        /// Gets the task identifier used to correlate related executions.
        /// </summary>
        public required string TaskId { get; init; }

        /// <summary>
        /// Gets the immutable JSON arguments supplied to the capability.
        /// </summary>
        public JsonElement Arguments { get; init; }

        /// <summary>
        /// Gets or sets the current execution status.
        /// </summary>
        public ExecutionStatus Status { get; set; } = ExecutionStatus.Pending;

        /// <summary>
        /// Gets the UTC timestamp at which the execution record was created.
        /// </summary>
        public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

        /// <summary>
        /// Gets or sets the UTC timestamp at which the execution started running.
        /// </summary>
        public DateTimeOffset? StartedAt { get; set; }

        /// <summary>
        /// Gets or sets the UTC timestamp at which the execution reached a terminal state.
        /// </summary>
        public DateTimeOffset? CompletedAt { get; set; }

        /// <summary>
        /// Gets or sets the total execution duration in milliseconds.
        /// </summary>
        public long? DurationMs { get; set; }

        /// <summary>
        /// Gets or sets the execution progress percentage in the range 0 to 100.
        /// </summary>
        public double Progress { get; set; }

        /// <summary>
        /// Gets or sets the human-readable progress message.
        /// </summary>
        public string? ProgressMessage { get; set; }

        /// <summary>
        /// Gets or sets the capability output payload.
        /// </summary>
        public JsonNode? Output { get; set; }

        /// <summary>
        /// Gets or sets the human-readable error message when the execution fails.
        /// </summary>
        public string? Error { get; set; }

        /// <summary>
        /// Gets or sets the machine-readable error code when the execution fails.
        /// </summary>
        public string? ErrorCode { get; set; }

        /// <summary>
        /// Gets the warnings accumulated during execution.
        /// </summary>
        public List<string> Warnings { get; init; } = [];

        /// <summary>
        /// Gets the enrichment records collected for this execution.
        /// </summary>
        public List<EnrichmentRecord> Enrichments { get; init; } = [];

        /// <summary>
        /// Gets the conflicting findings detected across enrichment providers.
        /// </summary>
        public List<JsonObject> Conflicts { get; init; } = [];

        /// <summary>
        /// Gets the chronological timeline of execution events.
        /// </summary>
        public List<ExecutionTimelineEvent> Timeline { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of child executions spawned by this execution.
        /// </summary>
        public List<string> ChildExecutionIds { get; init; } = [];

        /// <summary>
        /// Gets the identifiers of skills that were loaded for this execution.
        /// </summary>
        public IReadOnlyList<string> LoadedSkillIds { get; init; } = [];

        /// <summary>
        /// Gets or sets the permission evaluation produced when the execution was started.
        /// </summary>
        public PermissionEvaluation? Permission { get; set; }

        /// <summary>
        /// Gets or sets the resource reference under which the full result is stored.
        /// </summary>
        public string? ResultRef { get; set; }

        /// <summary>
        /// Gets or sets the serialized output size in bytes, when output is present.
        /// </summary>
        public int? OutputBytes { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether cancellation has been requested.
        /// </summary>
        public bool CancelRequested { get; set; }

        /// <summary>
        /// Gets or sets the effective timeout for this execution in milliseconds.
        /// </summary>
        public int TimeoutMs { get; set; }

        /// <summary>
        /// Converts an <see cref="ExecutionStatus"/> value into its canonical lowercase name.
        /// </summary>
        /// <param name="status">The execution status to convert.</param>
        /// <returns>
        /// The canonical name of the status such as <c>timed_out</c>, or <c>unknown</c> for
        /// unrecognized values.
        /// </returns>
        /// <example>
        /// <code>
        /// string name = ExecutionRecord.StatusName(ExecutionStatus.TimedOut);
        /// // name == "timed_out"
        /// </code>
        /// </example>
        public static string StatusName(ExecutionStatus status) => status switch
        {
            ExecutionStatus.Pending => "pending",
            ExecutionStatus.Running => "running",
            ExecutionStatus.Cancelling => "cancelling",
            ExecutionStatus.Succeeded => "succeeded",
            ExecutionStatus.Failed => "failed",
            ExecutionStatus.Cancelled => "cancelled",
            ExecutionStatus.TimedOut => "timed_out",
            _ => "unknown"
        };

        /// <summary>
        /// Gets a value indicating whether the execution has reached a terminal state.
        /// </summary>
        /// <remarks>
        /// Terminal states are <see cref="ExecutionStatus.Succeeded"/>,
        /// <see cref="ExecutionStatus.Failed"/>, <see cref="ExecutionStatus.Cancelled"/>,
        /// and <see cref="ExecutionStatus.TimedOut"/>.
        /// </remarks>
        public bool IsTerminal => Status is ExecutionStatus.Succeeded or ExecutionStatus.Failed or
            ExecutionStatus.Cancelled or ExecutionStatus.TimedOut;
    }
}

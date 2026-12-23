using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIO.Core.Configuration;
using AIO.Core.Logging;
using AIO.Core.Plugins;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Capabilities;
using AIO.Sdk.Enrichment;
using AIO.Sdk.Execution;

namespace AIO.Core.Execution
{
    /// <summary>
    /// Represents a started execution and exposes handles to observe its completion.
    /// </summary>
    /// <remarks>
    /// An <see cref="ExecutionHandle"/> is returned by <see cref="ExecutionEngine.Start"/>.
    /// The <see cref="Completion"/> task completes when the execution reaches any terminal state,
    /// including validation failures that occur before the capability runs.
    /// </remarks>
    /// <example>
    /// <code>
    /// ExecutionHandle handle = engine.Start("capability.id", arguments);
    /// await handle.Completion;
    /// string id = handle.ExecutionId;
    /// </code>
    /// </example>
    public sealed class ExecutionHandle
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ExecutionHandle"/> class.
        /// </summary>
        /// <param name="executionId">The unique execution identifier.</param>
        /// <param name="completion">The task that completes when the execution finishes.</param>
        /// <param name="runner">The background runner task, or <see langword="null"/> for immediate failures.</param>
        internal ExecutionHandle(string executionId, Task completion, Task? runner)
        {
            ExecutionId = executionId;
            Completion = completion;
            Runner = runner;
        }

        /// <summary>
        /// Gets the unique identifier of the execution.
        /// </summary>
        public string ExecutionId { get; }

        /// <summary>
        /// Gets a task that completes when the execution reaches a terminal state.
        /// </summary>
        public Task Completion { get; }

        /// <summary>
        /// Gets the background runner task that drives the execution, or <see langword="null"/> for immediate failures.
        /// </summary>
        /// <remarks>
        /// This is primarily used internally for diagnostics and tests.
        /// </remarks>
        internal Task? Runner { get; }
    }

    /// <summary>
    /// Tracks the runtime resources associated with an in-flight execution.
    /// </summary>
    /// <remarks>
    /// Disposing this instance releases the linked cancellation token source and the timeout
    /// cancellation token source once the execution has finished.
    /// </remarks>
    internal sealed class ActiveExecution : IDisposable
    {
        /// <summary>
        /// Gets the execution record being tracked.
        /// </summary>
        public required ExecutionRecord Record { get; init; }

        /// <summary>
        /// Gets the registered capability being executed.
        /// </summary>
        public required RegisteredCapability Capability { get; init; }

        /// <summary>
        /// Gets the linked cancellation token source combining shutdown, caller, and timeout tokens.
        /// </summary>
        public required CancellationTokenSource Cancellation { get; init; }

        /// <summary>
        /// Gets the timeout cancellation token source that fires when the execution times out.
        /// </summary>
        public required CancellationTokenSource Timeout { get; init; }

        /// <summary>
        /// Gets the completion source signaled when the execution finishes.
        /// </summary>
        public required TaskCompletionSource Completion { get; init; }

        /// <summary>
        /// Releases the cancellation token sources owned by this active execution.
        /// </summary>
        /// <remarks>
        /// Cancellation source disposal is best-effort and safe to call after cancellation has
        /// already been triggered.
        /// </remarks>
        /// <example>
        /// <code>
        /// using var active = new ActiveExecution
        /// {
        ///     Record = record,
        ///     Capability = capability,
        ///     Cancellation = linkedCts,
        ///     Timeout = timeoutCts,
        ///     Completion = completionSource
        /// };
        /// </code>
        /// </example>
        public void Dispose()
        {
            // Release both token sources; the linked source does not own its source tokens.
            Cancellation.Dispose();
            Timeout.Dispose();
        }
    }

    /// <summary>
    /// Coordinates capability execution, shared context, timeouts, cancellation, enrichment,
    /// persistence and traceable result delivery.
    /// </summary>
    /// <remarks>
    /// The engine keeps active and recently created execution records in memory, persists
    /// completed snapshots to disk, and can reload status information for historical executions.
    /// State mutation is coordinated using per-record locks and a gate protecting the active set.
    /// </remarks>
    /// <example>
    /// <code>
    /// var engine = new ExecutionEngine(storage, runtime, registries, plugins, project, logger);
    /// ExecutionHandle handle = engine.Start("text.search", AioJson.EmptyObject(), new ExecutionOptions { TimeoutMs = 5000 });
    /// await handle.Completion;
    /// if (engine.TryGetResult(handle.ExecutionId, inline: true, 65536, out JsonObject result))
    /// {
    ///     Console.WriteLine(result.ToJsonString());
    /// }
    /// </code>
    /// </example>
    public sealed partial class ExecutionEngine
    {
        /// <summary>
        /// Provides persistence paths and storage helpers for execution snapshots.
        /// </summary>
        private readonly GlobalStorage _storage;

        /// <summary>
        /// Provides runtime configuration such as default and enrichment timeouts.
        /// </summary>
        private readonly RuntimeConfig _runtime;

        /// <summary>
        /// Provides access to capability and enricher registries.
        /// </summary>
        private readonly PlatformRegistries _registries;

        /// <summary>
        /// Provides access to loaded plugins and their service contexts.
        /// </summary>
        private readonly PluginManager _plugins;

        /// <summary>
        /// Provides project-level context passed to executions and enrichments.
        /// </summary>
        private readonly ProjectContext _project;

        /// <summary>
        /// Writes execution lifecycle and failure diagnostics.
        /// </summary>
        private readonly AioLogger _logger;

        /// <summary>
        /// Stores all execution records created by this engine, keyed case-insensitively by execution identifier.
        /// </summary>
        private readonly ConcurrentDictionary<string, ExecutionRecord> _records = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Tracks currently running executions, keyed case-insensitively by execution identifier.
        /// </summary>
        private readonly Dictionary<string, ActiveExecution> _active = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Guards access to <see cref="_active"/>.
        /// </summary>
        private readonly object _activeGate = new();

        /// <summary>
        /// Signals engine shutdown and is linked into every execution's cancellation token.
        /// </summary>
        private readonly CancellationTokenSource _shutdown = new();

        /// <summary>
        /// Initializes a new instance of the <see cref="ExecutionEngine"/> class.
        /// </summary>
        /// <param name="storage">The storage service used to persist execution snapshots.</param>
        /// <param name="runtime">The runtime configuration supplying timeout defaults.</param>
        /// <param name="registries">The capability and enricher registries.</param>
        /// <param name="plugins">The plugin manager used to access plugin contexts.</param>
        /// <param name="project">The project context provided to capabilities and enrichments.</param>
        /// <param name="logger">The logger used for execution diagnostics.</param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when any required dependency is <see langword="null"/>.
        /// </exception>
        /// <example>
        /// <code>
        /// var engine = new ExecutionEngine(storage, runtime, registries, plugins, project, logger);
        /// </code>
        /// </example>
        public ExecutionEngine(
            GlobalStorage storage,
            RuntimeConfig runtime,
            PlatformRegistries registries,
            PluginManager plugins,
            ProjectContext project,
            AioLogger logger)
        {
            // Store injected dependencies without additional validation to preserve constructor semantics.
            _storage = storage;
            _runtime = runtime;
            _registries = registries;
            _plugins = plugins;
            _project = project;
            _logger = logger;
        }

        /// <summary>
        /// Starts a capability execution and returns a handle that can be awaited.
        /// </summary>
        /// <remarks>
        /// Validation failures such as missing capabilities, denied permissions, or unavailable
        /// dependencies produce a failed record and a completed handle immediately rather than
        /// throwing. On success, the capability runs asynchronously on the thread pool.
        /// </remarks>
        /// <param name="capabilityId">The identifier of the capability to execute.</param>
        /// <param name="arguments">The JSON arguments for the capability; undefined or null values become an empty object.</param>
        /// <param name="options">Optional execution options such as task id, timeout, and cancellation token.</param>
        /// <returns>
        /// An <see cref="ExecutionHandle"/> representing the started or immediately failed execution.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="capabilityId"/> is <see langword="null"/>.
        /// </exception>
        /// <example>
        /// <code>
        /// var options = new ExecutionOptions { TaskId = "task_1", TimeoutMs = 10000 };
        /// ExecutionHandle handle = engine.Start("filesystem.read", AioJson.EmptyObject(), options);
        /// bool finished = await engine.WaitForCompletionAsync(handle, 2000);
        /// </code>
        /// </example>
        public ExecutionHandle Start(string capabilityId, JsonElement arguments, ExecutionOptions? options = null)
        {
            // Apply defaults for omitted options and normalize missing arguments to an empty object.
            options ??= new ExecutionOptions();
            if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                arguments = AioJson.EmptyObject();
            }

            // Generate unique execution and task identifiers.
            var id = "exec_" + Guid.NewGuid().ToString("N");
            var taskId = string.IsNullOrWhiteSpace(options.TaskId)
                ? "task_" + Guid.NewGuid().ToString("N")
                : options.TaskId!;

            // Create the execution record with copied arguments and resolved timeout/shared state.
            var record = new ExecutionRecord
            {
                Id = id,
                CapabilityId = capabilityId,
                TaskId = taskId,
                ParentExecutionId = options.ParentExecutionId,
                Arguments = arguments.Clone(),
                CreatedAt = DateTimeOffset.UtcNow,
                TimeoutMs = options.TimeoutMs is > 0 ? options.TimeoutMs.Value : Math.Max(1, _runtime.DefaultTimeoutMs),
                LoadedSkillIds = options.LoadedSkillIds?.ToList() ?? [],
                SharedState = options.SharedState ?? new ConcurrentDictionary<string, JsonNode?>(StringComparer.Ordinal)
            };
            _records[id] = record;

            // Register this execution with its parent, if the parent is known, under the parent's gate.
            if (!string.IsNullOrWhiteSpace(options.ParentExecutionId) &&
                _records.TryGetValue(options.ParentExecutionId!, out var parent))
            {
                lock (parent.Gate)
                {
                    parent.ChildExecutionIds.Add(id);
                    parent.Timeline.Add(new ExecutionTimelineEvent
                    {
                        Timestamp = DateTimeOffset.UtcNow,
                        Type = "child_dispatched",
                        Message = $"Child capability '{capabilityId}' dispatched.",
                        CapabilityId = capabilityId,
                        Data = new JsonObject { ["childExecutionId"] = id }
                    });
                }
            }

            // Resolve the capability; missing capabilities fail immediately with closest matches.
            var capability = _registries.Capabilities.Get(capabilityId);
            if (capability is null)
            {
                var suggestions = TextSearch.Suggest(
                    capabilityId,
                    _registries.Capabilities.All()
                        .Select(candidate => (candidate.Descriptor.Id, (string?)candidate.Descriptor.Name)),
                    3);
                var message = $"Capability '{capabilityId}' is not registered.";
                if (suggestions.Count > 0)
                {
                    message += $" Did you mean {string.Join(", ", suggestions.Select(s => $"'{s}'"))}?";
                }

                return CompleteImmediateFailure(record, "capability_not_found", message);
            }

            // Associate the plugin and evaluate permissions before scheduling work.
            record.PluginId = capability.PluginId;
            var evaluation = _registries.Capabilities.Evaluate(capability);
            record.Permission = evaluation;
            if (!evaluation.Allowed)
            {
                return CompleteImmediateFailure(record, "permission_denied",
                    $"Permission denied for capability '{capabilityId}': {string.Join(" ", evaluation.Reasons)}");
            }

            // Verify that all declared capability dependencies are available and permitted.
            var dependencyFailure = FindDependencyFailure(capability);
            if (dependencyFailure is not null)
            {
                return CompleteImmediateFailure(record, "capability_dependency_unavailable", dependencyFailure);
            }

            // Arm the execution timeout, if configured, and link shutdown/caller/timeout tokens.
            var timeoutCts = new CancellationTokenSource();
            if (record.TimeoutMs > 0)
            {
                timeoutCts.CancelAfter(record.TimeoutMs);
            }

            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                _shutdown.Token,
                options.CancellationToken,
                timeoutCts.Token);

            // Create the completion source and register the active execution under the active gate.
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var active = new ActiveExecution
            {
                Record = record,
                Capability = capability,
                Cancellation = linkedCts,
                Timeout = timeoutCts,
                Completion = completion
            };

            lock (_activeGate)
            {
                _active[id] = active;
            }

            // Append the creation event to the execution timeline.
            lock (record.Gate)
            {
                record.Timeline.Add(new ExecutionTimelineEvent
                {
                    Timestamp = DateTimeOffset.UtcNow,
                    Type = "execution_created",
                    Message = $"Execution created for capability '{capabilityId}'.",
                    PluginId = capability.PluginId,
                    CapabilityId = capabilityId
                });
            }

            // Kick off the runner on the thread pool; cancellation is managed via the linked token.
            var runner = Task.Run(() => RunAsync(active), CancellationToken.None);
            return new ExecutionHandle(id, completion.Task, runner);
        }

        /// <summary>
        /// Waits for an execution to complete, up to a specified number of milliseconds.
        /// </summary>
        /// <remarks>
        /// A non-positive wait duration returns immediately with the current completion state.
        /// </remarks>
        /// <param name="handle">The execution handle to wait on.</param>
        /// <param name="waitMs">The maximum number of milliseconds to wait.</param>
        /// <param name="cancellationToken">A token that cancels the wait operation.</param>
        /// <returns>
        /// <see langword="true"/> if the execution completed before the wait elapsed;
        /// otherwise <see langword="false"/>.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// Thrown when <paramref name="handle"/> is <see langword="null"/>.
        /// </exception>
        /// <exception cref="OperationCanceledException">
        /// Thrown when <paramref name="cancellationToken"/> is cancelled while waiting.
        /// </exception>
        /// <example>
        /// <code>
        /// ExecutionHandle handle = engine.Start("capability.id", AioJson.EmptyObject());
        /// bool completed = await engine.WaitForCompletionAsync(handle, 5000);
        /// </code>
        /// </example>
        public async Task<bool> WaitForCompletionAsync(ExecutionHandle handle, int waitMs, CancellationToken cancellationToken = default)
        {
            // Fast path: the execution has already finished.
            if (handle.Completion.IsCompleted)
            {
                return true;
            }

            // Non-positive wait durations do not wait; report not completed.
            if (waitMs <= 0)
            {
                return false;
            }

            // Race the completion task against a cancellable delay.
            var delay = Task.Delay(waitMs, cancellationToken);
            var completed = await Task.WhenAny(handle.Completion, delay);
            return completed == handle.Completion;
        }

        /// <summary>
        /// Checks whether all capabilities required by the specified capability are available and permitted.
        /// </summary>
        /// <param name="capability">The capability whose dependencies should be validated.</param>
        /// <returns>
        /// <see langword="null"/> when all dependencies are satisfied; otherwise a human-readable
        /// error message describing the first failing dependency.
        /// </returns>
        /// <example>
        /// <code>
        /// string? error = engine.FindDependencyFailure(capability);
        /// if (error is not null)
        /// {
        ///     Console.WriteLine(error);
        /// }
        /// </code>
        /// </example>
        private string? FindDependencyFailure(RegisteredCapability capability)
        {
            // Evaluate each declared requirement in order and stop at the first failure.
            foreach (var requiredId in capability.Descriptor.Requires)
            {
                var dependency = _registries.Capabilities.Get(requiredId);
                if (dependency is null)
                {
                    return $"Required capability '{requiredId}' is not available.";
                }

                // A dependency must also pass permission evaluation to be usable.
                var evaluation = _registries.Capabilities.Evaluate(dependency);
                if (!evaluation.Allowed)
                {
                    return $"Required capability '{requiredId}' is unavailable: {string.Join(" ", evaluation.Reasons)}";
                }
            }

            return null;
        }

        /// <summary>
        /// Marks an execution as failed before it is scheduled and persists the resulting snapshot.
        /// </summary>
        /// <param name="record">The execution record to fail.</param>
        /// <param name="code">The machine-readable error code.</param>
        /// <param name="error">The human-readable error message.</param>
        /// <returns>An <see cref="ExecutionHandle"/> whose completion task is already completed.</returns>
        /// <example>
        /// <code>
        /// ExecutionHandle failed = engine.CompleteImmediateFailure(record, "capability_not_found", "Missing capability.");
        /// </code>
        /// </example>
        private ExecutionHandle CompleteImmediateFailure(ExecutionRecord record, string code, string error)
        {
            // Snapshot the failed state under the record lock and record a timeline entry.
            var now = DateTimeOffset.UtcNow;
            JsonObject snapshot;
            lock (record.Gate)
            {
                record.Status = ExecutionStatus.Failed;
                record.ErrorCode = code;
                record.Error = error;
                record.CompletedAt = now;
                record.DurationMs = 0;
                record.ResultRef = ResultReference(record.Id);
                record.Timeline.Add(new ExecutionTimelineEvent
                {
                    Timestamp = now,
                    Type = "validation_failed",
                    Message = error,
                    PluginId = record.PluginId.Length == 0 ? null : record.PluginId,
                    CapabilityId = record.CapabilityId,
                    Data = new JsonObject { ["errorCode"] = code }
                });
                snapshot = BuildStoredJsonLocked(record);
            }

            // Persist and log the failure, then return an already-completed handle.
            PersistSnapshot(record.Id, snapshot);
            _logger.Log(AioLogLevel.Warning,
                $"Execution {record.Id} rejected before start: {error}",
                pluginId: record.PluginId.Length == 0 ? null : record.PluginId,
                executionId: record.Id);
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            completion.SetResult();
            return new ExecutionHandle(record.Id, completion.Task, null);
        }

        /// <summary>
        /// Executes the capability handler, runs enrichment providers, and finalizes the execution record.
        /// </summary>
        /// <remarks>
        /// This method handles cancellation, timeout classification, exception capture, snapshot
        /// persistence, active-set cleanup, completion signaling, and resource disposal.
        /// </remarks>
        /// <param name="active">The active execution context containing the record and tokens.</param>
        /// <returns>A task that completes when the execution has been fully finalized.</returns>
        /// <example>
        /// <code>
        /// // Invoked internally by ExecutionEngine.Start on the thread pool.
        /// await engine.RunAsync(active);
        /// </code>
        /// </example>
        private async Task RunAsync(ActiveExecution active)
        {
            var record = active.Record;
            var capability = active.Capability;
            var ct = active.Cancellation.Token;
            var startedAt = DateTimeOffset.UtcNow;

            // Transition the record to Running and append the start timeline event.
            lock (record.Gate)
            {
                record.Status = ExecutionStatus.Running;
                record.StartedAt = startedAt;
                record.Progress = 0;
                record.Timeline.Add(new ExecutionTimelineEvent
                {
                    Timestamp = startedAt,
                    Type = "capability_started",
                    Message = $"Executing capability '{capability.Descriptor.Id}'.",
                    PluginId = capability.PluginId,
                    CapabilityId = capability.Descriptor.Id
                });
            }

            _logger.Log(AioLogLevel.Info,
                $"Execution {record.Id} started capability '{capability.Descriptor.Id}'.",
                pluginId: capability.PluginId,
                executionId: record.Id);

            try
            {
                // Resolve the plugin context; a missing context is treated as an execution failure.
                var pluginContext = _plugins.Get(capability.PluginId)?.Context
                    ?? throw new InvalidOperationException($"Plugin context for '{capability.PluginId}' is unavailable.");

                // Build the execution context and invocation handed to the capability handler.
                var executionContext = new ExecutionContextImpl(this, record, pluginContext.Project, ct);
                var invocation = new CapabilityInvocation
                {
                    ExecutionId = record.Id,
                    CapabilityId = capability.Descriptor.Id,
                    Arguments = record.Arguments,
                    Services = pluginContext,
                    Execution = executionContext
                };

                // Run the capability handler while measuring its duration.
                var stopwatch = Stopwatch.StartNew();
                var result = await capability.Handler(invocation, ct);
                stopwatch.Stop();

                // If cancellation was requested while the handler ran, prefer the cancellation outcome.
                if (ct.IsCancellationRequested)
                {
                    throw new OperationCanceledException(ct);
                }

                // A null result is recorded as a capability failure.
                if (result is null)
                {
                    lock (record.Gate)
                    {
                        record.ErrorCode = "capability_returned_null";
                        record.Error = $"Capability '{capability.Descriptor.Id}' returned no result.";
                        record.Timeline.Add(new ExecutionTimelineEvent
                        {
                            Timestamp = DateTimeOffset.UtcNow,
                            Type = "capability_failed",
                            Message = record.Error,
                            PluginId = capability.PluginId,
                            CapabilityId = capability.Descriptor.Id,
                            DurationMs = stopwatch.ElapsedMilliseconds
                        });
                    }

                    // Mark the record failed; the finally block handles persistence and cleanup.
                    lock (record.Gate)
                    {
                        record.Status = ExecutionStatus.Failed;
                    }

                    return;
                }

                // A non-success result records the capability's error, warnings, and timeline entry.
                if (!result.Success)
                {
                    lock (record.Gate)
                    {
                        record.ErrorCode = result.ErrorCode ?? "capability_failed";
                        record.Error = result.Error ?? $"Capability '{capability.Descriptor.Id}' failed.";
                        record.Warnings.AddRange(result.Warnings);
                        record.Timeline.Add(new ExecutionTimelineEvent
                        {
                            Timestamp = DateTimeOffset.UtcNow,
                            Type = "capability_failed",
                            Message = record.Error,
                            PluginId = capability.PluginId,
                            CapabilityId = capability.Descriptor.Id,
                            DurationMs = stopwatch.ElapsedMilliseconds,
                            Data = new JsonObject { ["errorCode"] = record.ErrorCode }
                        });
                    }

                    // Mark the record failed; the finally block handles persistence and cleanup.
                    lock (record.Gate)
                    {
                        record.Status = ExecutionStatus.Failed;
                    }

                    return;
                }

                // Capture the successful output and advance progress before enrichment.
                lock (record.Gate)
                {
                    record.Output = result.Output?.DeepClone();
                    record.Warnings.AddRange(result.Warnings);
                    record.Progress = 90;
                    record.ProgressMessage = "Capability completed; running enrichment providers.";
                    record.Timeline.Add(new ExecutionTimelineEvent
                    {
                        Timestamp = DateTimeOffset.UtcNow,
                        Type = "capability_completed",
                        Message = $"Capability '{capability.Descriptor.Id}' completed successfully.",
                        PluginId = capability.PluginId,
                        CapabilityId = capability.Descriptor.Id,
                        DurationMs = stopwatch.ElapsedMilliseconds
                    });
                }

                // Run matching enrichment providers; cancellation here propagates to the catch block.
                await RunEnrichmentsAsync(record, capability, invocation, ct);

                // Finalize as succeeded only if the execution is still logically in flight.
                lock (record.Gate)
                {
                    if (!ct.IsCancellationRequested || record.Status is ExecutionStatus.Running or ExecutionStatus.Cancelling)
                    {
                        record.Status = ExecutionStatus.Succeeded;
                        record.Progress = 100;
                        record.ProgressMessage = "Completed.";
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Distinguish an execution timeout from a client or shutdown cancellation.
                lock (record.Gate)
                {
                    var timedOut = active.Timeout.IsCancellationRequested &&
                                   !record.CancelRequested &&
                                   !_shutdown.IsCancellationRequested;
                    record.Status = timedOut ? ExecutionStatus.TimedOut : ExecutionStatus.Cancelled;
                    record.ErrorCode = timedOut ? "timeout" : "cancelled";
                    record.Error = timedOut
                        ? $"Execution exceeded timeout of {record.TimeoutMs} ms."
                        : "Execution was cancelled.";
                    record.Timeline.Add(new ExecutionTimelineEvent
                    {
                        Timestamp = DateTimeOffset.UtcNow,
                        Type = timedOut ? "execution_timed_out" : "execution_cancelled",
                        Message = record.Error,
                        PluginId = capability.PluginId,
                        CapabilityId = capability.Descriptor.Id,
                        Data = new JsonObject { ["errorCode"] = record.ErrorCode }
                    });
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Capture unexpected failures without swallowing fatal out-of-memory conditions.
                lock (record.Gate)
                {
                    record.Status = ExecutionStatus.Failed;
                    record.ErrorCode = "capability_exception";
                    record.Error = $"{ex.GetType().Name}: {ex.Message}";
                    record.Timeline.Add(new ExecutionTimelineEvent
                    {
                        Timestamp = DateTimeOffset.UtcNow,
                        Type = "capability_exception",
                        Message = record.Error,
                        PluginId = capability.PluginId,
                        CapabilityId = capability.Descriptor.Id
                    });
                }

                _logger.Log(AioLogLevel.Error,
                    $"Execution {record.Id} failed in capability '{capability.Descriptor.Id}'.",
                    ex, capability.PluginId, record.Id);
            }
            finally
            {
                // Finalize the record under its gate: guarantee a terminal state, compute duration and
                // output size, append the completion event, and take a consistent snapshot.
                var completedAt = DateTimeOffset.UtcNow;
                JsonObject snapshot;
                lock (record.Gate)
                {
                    if (!record.IsTerminal)
                    {
                        record.Status = ExecutionStatus.Failed;
                        record.ErrorCode ??= "execution_incomplete";
                        record.Error ??= "Execution ended without a terminal state.";
                    }

                    record.CompletedAt = completedAt;
                    record.DurationMs = record.StartedAt is null
                        ? 0
                        : (long)(completedAt - record.StartedAt.Value).TotalMilliseconds;
                    record.ResultRef = ResultReference(record.Id);
                    if (record.Output is not null)
                    {
                        record.OutputBytes = Encoding.UTF8.GetByteCount(record.Output.ToJsonString(AioJson.Options));
                    }

                    record.Timeline.Add(new ExecutionTimelineEvent
                    {
                        Timestamp = completedAt,
                        Type = "execution_completed",
                        Message = $"Execution finished with status '{ExecutionRecord.StatusName(record.Status)}'.",
                        PluginId = capability.PluginId,
                        CapabilityId = capability.Descriptor.Id,
                        DurationMs = record.DurationMs,
                        Data = new JsonObject
                        {
                            ["status"] = ExecutionRecord.StatusName(record.Status),
                            ["enrichments"] = record.Enrichments.Count
                        }
                    });
                    snapshot = BuildStoredJsonLocked(record);
                }

                // Persist the final snapshot, remove the active entry, and signal completion.
                PersistSnapshot(record.Id, snapshot);

                lock (_activeGate)
                {
                    _active.Remove(record.Id);
                }

                // Signal waiters and release cancellation resources even if completion already ran.
                active.Completion.TrySetResult();
                active.Dispose();

                _logger.Log(AioLogLevel.Info,
                    $"Execution {record.Id} finished with status '{ExecutionRecord.StatusName(record.Status)}' " +
                    $"in {record.DurationMs} ms.",
                    pluginId: capability.PluginId,
                    executionId: record.Id);
            }
        }

        /// <summary>
        /// Runs all enrichment providers matching the capability and appends their results to the execution record.
        /// </summary>
        /// <remarks>
        /// Providers are evaluated and invoked in registry match order. Denied providers, missing
        /// plugin contexts, timeouts, and provider exceptions are recorded as enrichment failures
        /// without failing the overall capability execution. Cancellation of the execution is
        /// rethrown after recording the current provider as cancelled.
        /// </remarks>
        /// <param name="record">The execution record receiving enrichment results.</param>
        /// <param name="capability">The capability that completed successfully.</param>
        /// <param name="invocation">The capability invocation providing arguments to enrichments.</param>
        /// <param name="cancellationToken">The execution cancellation token.</param>
        /// <returns>A task that completes when all matching enrichments have been processed.</returns>
        /// <exception cref="OperationCanceledException">
        /// Thrown when <paramref name="cancellationToken"/> is cancelled during enrichment processing.
        /// </exception>
        /// <example>
        /// <code>
        /// await engine.RunEnrichmentsAsync(record, capability, invocation, cancellationToken);
        /// </code>
        /// </example>
        private async Task RunEnrichmentsAsync(
            ExecutionRecord record,
            RegisteredCapability capability,
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            // Locate matching providers; nothing to do when none match.
            var providers = _registries.Enrichers.FindMatchesForCapability(capability.PluginId, capability.Descriptor);
            if (providers.Count == 0)
            {
                return;
            }

            // Record the enrichment start event with the matched provider ids.
            lock (record.Gate)
            {
                record.Timeline.Add(new ExecutionTimelineEvent
                {
                    Timestamp = DateTimeOffset.UtcNow,
                    Type = "enrichment_started",
                    Message = $"{providers.Count} enrichment provider(s) matched.",
                    PluginId = capability.PluginId,
                    CapabilityId = capability.Descriptor.Id,
                    Data = new JsonObject
                    {
                        ["providers"] = ProjectIntelligence.ToJsonArray(providers.Select(p => p.Descriptor.Id))
                    }
                });
            }

            // Execute each provider sequentially, isolating failures to the individual provider.
            foreach (var provider in providers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var enrichment = new EnrichmentRecord
                {
                    ProviderId = provider.Descriptor.Id,
                    PluginId = provider.PluginId,
                    Name = provider.Descriptor.Name,
                    Priority = provider.Descriptor.Priority
                };

                // Re-evaluate permissions for each provider before invoking it.
                var evaluation = _registries.Enrichers.Evaluate(provider);
                if (!evaluation.Allowed)
                {
                    enrichment.Status = "denied";
                    enrichment.ErrorCode = "permission_denied";
                    enrichment.Error = string.Join(" ", evaluation.Reasons);
                    CompleteEnrichment(record, capability, enrichment);
                    continue;
                }

                // A provider requires an active plugin context.
                var pluginContext = _plugins.Get(provider.PluginId)?.Context;
                if (pluginContext is null)
                {
                    enrichment.Status = "failed";
                    enrichment.ErrorCode = "plugin_context_unavailable";
                    enrichment.Error = $"Plugin '{provider.PluginId}' is not active.";
                    CompleteEnrichment(record, capability, enrichment);
                    continue;
                }

                // Build the enrichment context from the target capability and current output.
                var context = new EnrichmentContext
                {
                    ExecutionId = record.Id,
                    TargetCapabilityId = capability.Descriptor.Id,
                    TargetPluginId = capability.PluginId,
                    Arguments = invocation.Arguments,
                    Output = record.Output?.DeepClone(),
                    TargetCategories = capability.Descriptor.Categories,
                    TargetOutputTypes = capability.Descriptor.Outputs,
                    Project = _project
                };

                // Give each provider its own timeout linked to the execution cancellation token.
                var stopwatch = Stopwatch.StartNew();
                using var enrichmentCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                enrichmentCts.CancelAfter(Math.Max(100, _runtime.EnrichmentTimeoutMs));

                try
                {
                    var contribution = await provider.Handler(context, pluginContext, enrichmentCts.Token);
                    stopwatch.Stop();
                    enrichment.DurationMs = stopwatch.ElapsedMilliseconds;
                    if (contribution is null)
                    {
                        // Null contribution means the provider ran successfully but had nothing to add.
                        enrichment.Status = "no_contribution";
                    }
                    else
                    {
                        // Copy contributed data, confidence, warnings, and findings into storage form.
                        enrichment.Status = "succeeded";
                        enrichment.Data = contribution.Data?.DeepClone();
                        enrichment.Confidence = contribution.Confidence;
                        enrichment.Warnings.AddRange(contribution.Warnings);
                        enrichment.Findings.AddRange(contribution.Findings.Select(StoredEnrichmentFinding.From));
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // The overall execution was cancelled; record this provider and propagate cancellation.
                    enrichment.DurationMs = stopwatch.ElapsedMilliseconds;
                    enrichment.Status = "cancelled";
                    enrichment.ErrorCode = "cancelled";
                    enrichment.Error = "Execution was cancelled.";
                    CompleteEnrichment(record, capability, enrichment);
                    throw;
                }
                catch (OperationCanceledException) when (enrichmentCts.IsCancellationRequested)
                {
                    // The per-provider timeout fired; record a timeout failure and continue with other providers.
                    enrichment.DurationMs = stopwatch.ElapsedMilliseconds;
                    enrichment.Status = "failed";
                    enrichment.ErrorCode = "enrichment_timeout";
                    enrichment.Error = $"Enrichment provider timed out after {_runtime.EnrichmentTimeoutMs} ms.";
                    _logger.Log(AioLogLevel.Warning,
                        $"Enrichment provider '{provider.Descriptor.Id}' timed out.",
                        pluginId: provider.PluginId, executionId: record.Id);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Isolate provider exceptions so one failing provider does not abort enrichment.
                    enrichment.DurationMs = stopwatch.ElapsedMilliseconds;
                    enrichment.Status = "failed";
                    enrichment.ErrorCode = "enrichment_failed";
                    enrichment.Error = $"{ex.GetType().Name}: {ex.Message}";
                    _logger.Log(AioLogLevel.Warning,
                        $"Enrichment provider '{provider.Descriptor.Id}' failed: {ex.Message}",
                        pluginId: provider.PluginId, executionId: record.Id);
                }

                CompleteEnrichment(record, capability, enrichment);
            }

            // Recompute cross-provider conflicts from the final set of successful enrichments.
            lock (record.Gate)
            {
                record.Conflicts.Clear();
                record.Conflicts.AddRange(ComputeConflicts(record.Enrichments));
            }
        }

        /// <summary>
        /// Appends an enrichment record to the execution and records a timeline event.
        /// </summary>
        /// <param name="record">The execution record to update.</param>
        /// <param name="capability">The capability that was enriched.</param>
        /// <param name="enrichment">The completed enrichment record to append.</param>
        /// <example>
        /// <code>
        /// engine.CompleteEnrichment(record, capability, enrichment);
        /// </code>
        /// </example>
        private void CompleteEnrichment(ExecutionRecord record, RegisteredCapability capability, EnrichmentRecord enrichment)
        {
            // Add the enrichment and its timeline summary atomically under the record gate.
            lock (record.Gate)
            {
                record.Enrichments.Add(enrichment);
                record.Timeline.Add(new ExecutionTimelineEvent
                {
                    Timestamp = DateTimeOffset.UtcNow,
                    Type = "enrichment_completed",
                    Message = $"Enrichment provider '{enrichment.ProviderId}' finished with status '{enrichment.Status}'.",
                    PluginId = enrichment.PluginId,
                    CapabilityId = capability.Descriptor.Id,
                    DurationMs = enrichment.DurationMs,
                    Data = new JsonObject
                    {
                        ["providerId"] = enrichment.ProviderId,
                        ["status"] = enrichment.Status,
                        ["findings"] = enrichment.Findings.Count,
                        ["errorCode"] = enrichment.ErrorCode
                    }
                });
            }
        }

        /// <summary>
        /// Computes conflicts between findings reported by different enrichment providers for the same target.
        /// </summary>
        /// <remarks>
        /// Findings are grouped by file, location, symbol, and category. A conflict is emitted when
        /// at least two distinct providers report findings for the same group with differing
        /// message, severity, or suggested resolution signatures.
        /// </remarks>
        /// <param name="enrichments">The enrichment records to inspect.</param>
        /// <returns>A list of JSON objects describing each detected conflict.</returns>
        /// <example>
        /// <code>
        /// List&lt;JsonObject&gt; conflicts = ExecutionEngine.ComputeConflicts(record.Enrichments);
        /// </code>
        /// </example>
        private static List<JsonObject> ComputeConflicts(IReadOnlyList<EnrichmentRecord> enrichments)
        {
            var conflicts = new List<JsonObject>();

            // Collect findings from successful enrichments that identify a file, location, or symbol,
            // then group them by their composite target key.
            var findings = enrichments
                .Where(e => e.Status == "succeeded")
                .SelectMany(e => e.Findings.Select(f => (Enrichment: e, Finding: f)))
                .Where(x => !string.IsNullOrWhiteSpace(x.Finding.File) ||
                            !string.IsNullOrWhiteSpace(x.Finding.Location) ||
                            !string.IsNullOrWhiteSpace(x.Finding.Symbol))
                .GroupBy(x => string.Join("|", new[]
                    {
                        x.Finding.File, x.Finding.Location, x.Finding.Symbol, x.Finding.Category
                    }.Where(part => !string.IsNullOrWhiteSpace(part))),
                    StringComparer.OrdinalIgnoreCase);

            foreach (var group in findings)
            {
                var list = group.ToList();

                // Only consider conflicts across at least two distinct providers.
                var providers = list.Select(x => x.Enrichment.ProviderId)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                if (providers.Count < 2)
                {
                    continue;
                }

                // Identical findings across providers do not constitute a conflict.
                var signatures = list
                    .Select(x => $"{x.Finding.Message}|{x.Finding.Severity}|{x.Finding.SuggestedResolution}")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (signatures.Count < 2)
                {
                    continue;
                }

                // Materialize each involved finding into the conflict payload.
                var jsonFindings = new JsonArray();
                foreach (var (enrichment, finding) in list)
                {
                    jsonFindings.Add(new JsonObject
                    {
                        ["providerId"] = enrichment.ProviderId,
                        ["pluginId"] = enrichment.PluginId,
                        ["message"] = finding.Message,
                        ["severity"] = finding.Severity,
                        ["suggestedResolution"] = finding.SuggestedResolution,
                        ["ruleId"] = finding.RuleId
                    });
                }

                // Use the first finding for the shared target metadata.
                var first = list[0].Finding;
                conflicts.Add(new JsonObject
                {
                    ["key"] = group.Key,
                    ["file"] = first.File,
                    ["location"] = first.Location,
                    ["symbol"] = first.Symbol,
                    ["category"] = first.Category,
                    ["providers"] = ProjectIntelligence.ToJsonArray(providers),
                    ["findings"] = jsonFindings
                });
            }

            return conflicts;
        }

        /// <summary>
        /// Requests cancellation of a running execution.
        /// </summary>
        /// <remarks>
        /// Cancellation marks the record as cancelling, appends a timeline event, and triggers the
        /// linked cancellation token source. If the execution has already completed or cannot be
        /// found, the method returns <see langword="false"/> with an explanatory error code.
        /// </remarks>
        /// <param name="executionId">The identifier of the execution to cancel.</param>
        /// <param name="errorCode">
        /// When unsuccessful, receives a machine-readable error code such as
        /// <c>execution_completed</c> or <c>execution_not_found</c>; otherwise an empty string.
        /// </param>
        /// <param name="message">Receives a human-readable description of the outcome.</param>
        /// <returns>
        /// <see langword="true"/> when cancellation was requested; otherwise <see langword="false"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// if (!engine.RequestCancel(executionId, out string errorCode, out string message))
        /// {
        ///     Console.WriteLine($"{errorCode}: {message}");
        /// }
        /// </code>
        /// </example>
        public bool RequestCancel(string executionId, out string errorCode, out string message)
        {
            // Hold the active gate while locating the execution and triggering cancellation so a
            // completion cannot dispose the token source underneath us.
            lock (_activeGate)
            {
                if (!_active.TryGetValue(executionId, out var active))
                {
                    // The execution may still be in the in-memory record cache as already completed.
                    if (_records.TryGetValue(executionId, out var completed))
                    {
                        lock (completed.Gate)
                        {
                            errorCode = "execution_completed";
                            message = $"Execution '{executionId}' is already {ExecutionRecord.StatusName(completed.Status)}.";
                            return false;
                        }
                    }

                    // Otherwise, check persisted historical state.
                    if (LoadStored(executionId) is not null)
                    {
                        errorCode = "execution_completed";
                        message = $"Execution '{executionId}' is not running.";
                        return false;
                    }

                    errorCode = "execution_not_found";
                    message = $"Execution '{executionId}' was not found.";
                    return false;
                }

                // Guard against a race where the record became terminal before removal from the active map.
                lock (active.Record.Gate)
                {
                    if (active.Record.IsTerminal)
                    {
                        errorCode = "execution_completed";
                        message = $"Execution '{executionId}' is already {ExecutionRecord.StatusName(active.Record.Status)}.";
                        return false;
                    }

                    active.Record.CancelRequested = true;
                    if (active.Record.Status is ExecutionStatus.Running or ExecutionStatus.Pending)
                    {
                        active.Record.Status = ExecutionStatus.Cancelling;
                    }

                    active.Record.Timeline.Add(new ExecutionTimelineEvent
                    {
                        Timestamp = DateTimeOffset.UtcNow,
                        Type = "cancel_requested",
                        Message = "Cancellation requested by client.",
                        PluginId = active.Record.PluginId,
                        CapabilityId = active.Record.CapabilityId
                    });
                }

                try
                {
                    active.Cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The execution completed between lookups.
                }
            }

            errorCode = "";
            message = "Cancellation requested.";
            return true;
        }

        /// <summary>
        /// Retrieves the status of an execution from memory or persisted storage.
        /// </summary>
        /// <param name="executionId">The identifier of the execution to look up.</param>
        /// <param name="result">Receives the status JSON object when found.</param>
        /// <returns>
        /// <see langword="true"/> when the execution was found; otherwise <see langword="false"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// if (engine.TryGetStatus(executionId, out JsonObject status))
        /// {
        ///     Console.WriteLine(status["status"]?.GetValue&lt;string&gt;());
        /// }
        /// </code>
        /// </example>
        public bool TryGetStatus(string executionId, out JsonObject result)
        {
            // Prefer the live record cache; snapshot under the record lock.
            if (_records.TryGetValue(executionId, out var record))
            {
                lock (record.Gate)
                {
                    result = BuildStatusJsonLocked(record);
                }

                return true;
            }

            // Fall back to persisted state for historical executions.
            var stored = LoadStored(executionId);
            if (stored is not null)
            {
                result = BuildStatusFromStored(stored);
                return true;
            }

            result = null!;
            return false;
        }

        /// <summary>
        /// Retrieves the result of an execution, optionally omitting large inline output.
        /// </summary>
        /// <param name="executionId">The identifier of the execution to look up.</param>
        /// <param name="inline">Whether to include the full output regardless of size.</param>
        /// <param name="maxInlineBytes">The maximum output size in bytes to inline when <paramref name="inline"/> is false.</param>
        /// <param name="result">Receives the result JSON object when found.</param>
        /// <returns>
        /// <see langword="true"/> when the execution was found; otherwise <see langword="false"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// if (engine.TryGetResult(executionId, inline: false, 4096, out JsonObject result))
        /// {
        ///     Console.WriteLine(result["status"]?.GetValue&lt;string&gt;());
        /// }
        /// </code>
        /// </example>
        public bool TryGetResult(string executionId, bool inline, int maxInlineBytes, out JsonObject result)
        {
            // Build the result from the live record when available.
            if (_records.TryGetValue(executionId, out var record))
            {
                lock (record.Gate)
                {
                    result = BuildResultJsonLocked(record, inline, maxInlineBytes);
                }

                return true;
            }

            // Fall back to the persisted snapshot for historical executions.
            var stored = LoadStored(executionId);
            if (stored is not null)
            {
                result = BuildResultFromStored(stored, inline, maxInlineBytes);
                return true;
            }

            result = null!;
            return false;
        }

        /// <summary>
        /// Retrieves the full persisted snapshot JSON for an execution.
        /// </summary>
        /// <param name="executionId">The identifier of the execution to inspect.</param>
        /// <param name="result">Receives the stored JSON snapshot when found.</param>
        /// <returns>
        /// <see langword="true"/> when the execution was found; otherwise <see langword="false"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// if (engine.TryInspect(executionId, out JsonObject snapshot))
        /// {
        ///     Console.WriteLine(snapshot["timeline"]?.ToJsonString());
        /// }
        /// </code>
        /// </example>
        public bool TryInspect(string executionId, out JsonObject result)
        {
            // Build a fresh stored-format snapshot from the live record.
            if (_records.TryGetValue(executionId, out var record))
            {
                lock (record.Gate)
                {
                    result = BuildStoredJsonLocked(record);
                }

                return true;
            }

            // Historical snapshots are already in stored format.
            var stored = LoadStored(executionId);
            if (stored is not null)
            {
                result = stored;
                return true;
            }

            result = null!;
            return false;
        }

        /// <summary>
        /// Retrieves the complete result of an execution with no inline output size limit.
        /// </summary>
        /// <param name="executionId">The identifier of the execution to look up.</param>
        /// <param name="result">Receives the result JSON object when found.</param>
        /// <returns>
        /// <see langword="true"/> when the execution was found; otherwise <see langword="false"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// if (engine.TryGetFullResult(executionId, out JsonObject result))
        /// {
        ///     Console.WriteLine(result["output"]?.ToJsonString());
        /// }
        /// </code>
        /// </example>
        public bool TryGetFullResult(string executionId, out JsonObject result)
        {
            // Delegate to TryGetResult with inline output enabled and no effective byte limit.
            return TryGetResult(executionId, inline: true, int.MaxValue, out result);
        }

        /// <summary>
        /// Lists recent executions, combining in-memory records with persisted snapshots.
        /// </summary>
        /// <remarks>
        /// Results are ordered by creation time descending from memory and by last write time
        /// descending from disk. Duplicate identifiers already present in memory are skipped.
        /// </remarks>
        /// <param name="limit">The maximum number of executions to return.</param>
        /// <returns>A <see cref="JsonArray"/> of status objects.</returns>
        /// <example>
        /// <code>
        /// JsonArray recent = engine.ListRecent(10);
        /// Console.WriteLine(recent.Count);
        /// </code>
        /// </example>
        public JsonArray ListRecent(int limit = 20)
        {
            var array = new JsonArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Add the most recent in-memory records first, tracking their ids to avoid duplicates.
            foreach (var record in _records.Values.OrderByDescending(r => r.CreatedAt).Take(limit))
            {
                lock (record.Gate)
                {
                    array.Add(BuildStatusJsonLocked(record));
                    seen.Add(record.Id);
                }
            }

            // Supplement with persisted snapshots when memory does not satisfy the limit.
            if (array.Count < limit && Directory.Exists(_storage.ExecutionsStatePath))
            {
                foreach (var file in Directory.EnumerateFiles(_storage.ExecutionsStatePath, "exec_*.json")
                             .Select(f => new FileInfo(f))
                             .OrderByDescending(f => f.LastWriteTimeUtc)
                             .Take(limit))
                {
                    var id = Path.GetFileNameWithoutExtension(file.Name);
                    if (!seen.Add(id))
                    {
                        continue;
                    }

                    try
                    {
                        var node = JsonNode.Parse(File.ReadAllText(file.FullName)) as JsonObject;
                        if (node is not null)
                        {
                            array.Add(BuildStatusFromStored(node));
                        }
                    }
                    catch
                    {
                        // Ignore malformed historical state.
                    }

                    if (array.Count >= limit)
                    {
                        break;
                    }
                }
            }

            return array;
        }

        /// <summary>
        /// Converts a completed child execution's record into a capability result for its parent.
        /// </summary>
        /// <param name="executionId">The identifier of the child execution.</param>
        /// <returns>
        /// A success result with cloned output and warnings when the child succeeded; otherwise a
        /// failure result containing the child's error and error code.
        /// </returns>
        /// <example>
        /// <code>
        /// CapabilityResult childResult = engine.GetCapabilityResultForChild(childExecutionId);
        /// </code>
        /// </example>
        private CapabilityResult GetCapabilityResultForChild(string executionId)
        {
            // A missing child record is reported as a failure result.
            if (!_records.TryGetValue(executionId, out var record))
            {
                return CapabilityResult.Fail($"Child execution '{executionId}' was not found.", "child_execution_not_found");
            }

            // Snapshot the child's outcome under its lock.
            lock (record.Gate)
            {
                return record.Status == ExecutionStatus.Succeeded
                    ? CapabilityResult.Ok(record.Output?.DeepClone(), record.Warnings.ToList())
                    : CapabilityResult.Fail(record.Error ?? $"Child execution ended with status {ExecutionRecord.StatusName(record.Status)}.",
                        record.ErrorCode ?? "child_execution_failed");
            }
        }

        /// <summary>
        /// Builds the compact status JSON representation for a live execution record.
        /// </summary>
        /// <param name="record">The execution record to serialize.</param>
        /// <returns>A <see cref="JsonObject"/> describing the execution status and progress.</returns>
        /// <example>
        /// <code>
        /// JsonObject status = engine.BuildStatusJsonLocked(record);
        /// </code>
        /// </example>
        private JsonObject BuildStatusJsonLocked(ExecutionRecord record)
        {
            // Callers are expected to hold record.Gate; timestamps use round-trip "O" format.
            return new JsonObject
            {
                ["executionId"] = record.Id,
                ["status"] = ExecutionRecord.StatusName(record.Status),
                ["capabilityId"] = record.CapabilityId,
                ["pluginId"] = record.PluginId,
                ["taskId"] = record.TaskId,
                ["parentExecutionId"] = record.ParentExecutionId,
                ["progress"] = record.Progress,
                ["progressMessage"] = record.ProgressMessage,
                ["createdAt"] = record.CreatedAt.ToString("O"),
                ["startedAt"] = record.StartedAt?.ToString("O"),
                ["completedAt"] = record.CompletedAt?.ToString("O"),
                ["durationMs"] = record.DurationMs,
                ["resultRef"] = record.ResultRef,
                ["error"] = record.Error,
                ["errorCode"] = record.ErrorCode,
                ["enrichmentsCount"] = record.Enrichments.Count,
                ["childExecutionIds"] = ProjectIntelligence.ToJsonArray(record.ChildExecutionIds)
            };
        }

        /// <summary>
        /// Builds the result JSON representation for a live execution record.
        /// </summary>
        /// <param name="record">The execution record to serialize.</param>
        /// <param name="inline">Whether to inline output regardless of size.</param>
        /// <param name="maxInlineBytes">The maximum output size in bytes to inline when <paramref name="inline"/> is false.</param>
        /// <returns>A <see cref="JsonObject"/> describing the execution result.</returns>
        /// <example>
        /// <code>
        /// JsonObject result = engine.BuildResultJsonLocked(record, inline: false, maxInlineBytes: 4096);
        /// </code>
        /// </example>
        private JsonObject BuildResultJsonLocked(ExecutionRecord record, bool inline, int maxInlineBytes)
        {
            // Executions that have not finished return a status payload with a success=false marker.
            if (!record.IsTerminal)
            {
                var pending = BuildStatusJsonLocked(record);
                pending["success"] = false;
                pending["message"] = "Execution has not completed yet.";
                return pending;
            }

            // Serialize the core result metadata for a terminal execution.
            var result = new JsonObject
            {
                ["executionId"] = record.Id,
                ["status"] = ExecutionRecord.StatusName(record.Status),
                ["success"] = record.Status == ExecutionStatus.Succeeded,
                ["capabilityId"] = record.CapabilityId,
                ["pluginId"] = record.PluginId,
                ["taskId"] = record.TaskId,
                ["parentExecutionId"] = record.ParentExecutionId,
                ["resultRef"] = record.ResultRef,
                ["createdAt"] = record.CreatedAt.ToString("O"),
                ["startedAt"] = record.StartedAt?.ToString("O"),
                ["completedAt"] = record.CompletedAt?.ToString("O"),
                ["durationMs"] = record.DurationMs,
                ["error"] = record.Error,
                ["errorCode"] = record.ErrorCode
            };

            // Inline the output when requested or small enough; otherwise include a preview and hint.
            if (record.Output is not null)
            {
                var bytes = record.OutputBytes ?? Encoding.UTF8.GetByteCount(record.Output.ToJsonString(AioJson.Options));
                result["outputBytes"] = bytes;
                if (inline || bytes <= maxInlineBytes)
                {
                    result["output"] = record.Output.DeepClone();
                }
                else
                {
                    result["outputOmitted"] = true;
                    result["outputPreview"] = TextSearch.Truncate(record.Output.ToJsonString(AioJson.Options), 1000);
                    result["hint"] = $"Output exceeds {maxInlineBytes} bytes. Read resource '{record.ResultRef}' or call get_execution_result with inline=true.";
                }
            }
            else
            {
                result["output"] = null;
            }

            // Include warnings only when present.
            if (record.Warnings.Count > 0)
            {
                result["warnings"] = ProjectIntelligence.ToJsonArray(record.Warnings);
            }

            // Attach enrichment payloads and detach conflict objects from the record's live state.
            result["enrichments"] = BuildEnrichmentsJson(record.Enrichments);
            result["conflicts"] = new JsonArray(record.Conflicts.Select(c => (JsonNode?)c.DeepClone()).ToArray());
            return result;
        }

        /// <summary>
        /// Builds the persisted snapshot JSON for a live execution record.
        /// </summary>
        /// <param name="record">The execution record to serialize.</param>
        /// <returns>
        /// A <see cref="JsonObject"/> containing the full execution state, including arguments,
        /// output, shared state, enrichments, conflicts, timeline, and permissions.
        /// </returns>
        /// <example>
        /// <code>
        /// JsonObject snapshot = engine.BuildStoredJsonLocked(record);
        /// File.WriteAllText(path, snapshot.ToJsonString());
        /// </code>
        /// </example>
        private JsonObject BuildStoredJsonLocked(ExecutionRecord record)
        {
            // Clone shared state into a deterministic, key-ordered JSON object.
            var shared = new JsonObject();
            foreach (var (key, value) in record.SharedState.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                shared[key] = value?.DeepClone();
            }

            // Serialize the complete record; cloned nodes detach the snapshot from live mutations.
            var json = new JsonObject
            {
                ["executionId"] = record.Id,
                ["capabilityId"] = record.CapabilityId,
                ["pluginId"] = record.PluginId,
                ["taskId"] = record.TaskId,
                ["parentExecutionId"] = record.ParentExecutionId,
                ["status"] = ExecutionRecord.StatusName(record.Status),
                ["success"] = record.Status == ExecutionStatus.Succeeded,
                ["createdAt"] = record.CreatedAt.ToString("O"),
                ["startedAt"] = record.StartedAt?.ToString("O"),
                ["completedAt"] = record.CompletedAt?.ToString("O"),
                ["durationMs"] = record.DurationMs,
                ["progress"] = record.Progress,
                ["progressMessage"] = record.ProgressMessage,
                ["timeoutMs"] = record.TimeoutMs,
                ["cancelRequested"] = record.CancelRequested,
                ["arguments"] = JsonNode.Parse(record.Arguments.GetRawText()),
                ["output"] = record.Output?.DeepClone(),
                ["outputBytes"] = record.OutputBytes,
                ["resultRef"] = record.ResultRef,
                ["error"] = record.Error,
                ["errorCode"] = record.ErrorCode,
                ["warnings"] = ProjectIntelligence.ToJsonArray(record.Warnings),
                ["childExecutionIds"] = ProjectIntelligence.ToJsonArray(record.ChildExecutionIds),
                ["loadedSkillIds"] = ProjectIntelligence.ToJsonArray(record.LoadedSkillIds),
                ["sharedState"] = shared,
                ["enrichments"] = BuildEnrichmentsJson(record.Enrichments),
                ["conflicts"] = new JsonArray(record.Conflicts.Select(c => (JsonNode?)c.DeepClone()).ToArray()),
                ["timeline"] = BuildTimelineJson(record.Timeline)
            };

            // Include detailed permission diagnostics when an evaluation is present.
            if (record.Permission is not null)
            {
                json["permission"] = new JsonObject
                {
                    ["allowed"] = record.Permission.Allowed,
                    ["required"] = PermissionPolicyNames(record.Permission.Required),
                    ["declared"] = PermissionPolicyNames(record.Permission.Declared),
                    ["effectiveGranted"] = PermissionPolicyNames(record.Permission.EffectiveGranted),
                    ["missing"] = ProjectIntelligence.ToJsonArray(record.Permission.MissingNames),
                    ["undeclared"] = ProjectIntelligence.ToJsonArray(record.Permission.UndeclaredNames),
                    ["reasons"] = ProjectIntelligence.ToJsonArray(record.Permission.Reasons)
                };
            }

            return json;
        }

        /// <summary>
        /// Converts a permission flags value into a JSON array of flag names.
        /// </summary>
        /// <param name="permissions">The permission flags to convert.</param>
        /// <returns>
        /// A <see cref="JsonArray"/> containing each set flag name, excluding <see cref="AioPermission.None"/>.
        /// </returns>
        /// <example>
        /// <code>
        /// JsonArray names = ExecutionEngine.PermissionPolicyNames(record.Permission.Required);
        /// </code>
        /// </example>
        private static JsonArray PermissionPolicyNames(AioPermission permissions)
        {
            var array = new JsonArray();

            // Iterate defined flags in enum declaration order and include each set non-None flag.
            foreach (var value in Enum.GetValues<AioPermission>())
            {
                if (value != AioPermission.None && permissions.HasFlag(value))
                {
                    array.Add(value.ToString());
                }
            }

            return array;
        }

        /// <summary>
        /// Serializes a sequence of enrichment records into a JSON array.
        /// </summary>
        /// <param name="enrichments">The enrichment records to serialize.</param>
        /// <returns>A <see cref="JsonArray"/> of enrichment JSON objects.</returns>
        /// <example>
        /// <code>
        /// JsonArray json = ExecutionEngine.BuildEnrichmentsJson(record.Enrichments);
        /// </code>
        /// </example>
        private static JsonArray BuildEnrichmentsJson(IEnumerable<EnrichmentRecord> enrichments)
        {
            // Project each enrichment record through its ToJson method.
            return new JsonArray(enrichments.Select(e => (JsonNode?)e.ToJson()).ToArray());
        }

        /// <summary>
        /// Serializes timeline events into a JSON array.
        /// </summary>
        /// <param name="events">The timeline events to serialize.</param>
        /// <returns>A <see cref="JsonArray"/> of timeline event JSON objects.</returns>
        /// <example>
        /// <code>
        /// JsonArray timeline = ExecutionEngine.BuildTimelineJson(record.Timeline);
        /// </code>
        /// </example>
        private static JsonArray BuildTimelineJson(IEnumerable<ExecutionTimelineEvent> events)
        {
            var array = new JsonArray();

            // Map each event to its canonical JSON shape, cloning any attached data.
            foreach (var item in events)
            {
                array.Add(new JsonObject
                {
                    ["timestamp"] = item.Timestamp.ToString("O"),
                    ["type"] = item.Type,
                    ["message"] = item.Message,
                    ["pluginId"] = item.PluginId,
                    ["capabilityId"] = item.CapabilityId,
                    ["durationMs"] = item.DurationMs,
                    ["data"] = item.Data?.DeepClone()
                });
            }

            return array;
        }

        /// <summary>
        /// Projects a persisted execution snapshot into the compact status JSON shape.
        /// </summary>
        /// <param name="stored">The stored execution snapshot.</param>
        /// <returns>A <see cref="JsonObject"/> containing the status fields.</returns>
        /// <example>
        /// <code>
        /// JsonObject status = ExecutionEngine.BuildStatusFromStored(stored);
        /// </code>
        /// </example>
        private static JsonObject BuildStatusFromStored(JsonObject stored)
        {
            // Copy only status-related fields, deriving enrichment count and child ids defensively.
            return new JsonObject
            {
                ["executionId"] = stored["executionId"]?.DeepClone(),
                ["status"] = stored["status"]?.DeepClone(),
                ["capabilityId"] = stored["capabilityId"]?.DeepClone(),
                ["pluginId"] = stored["pluginId"]?.DeepClone(),
                ["taskId"] = stored["taskId"]?.DeepClone(),
                ["parentExecutionId"] = stored["parentExecutionId"]?.DeepClone(),
                ["progress"] = stored["progress"]?.DeepClone(),
                ["progressMessage"] = stored["progressMessage"]?.DeepClone(),
                ["createdAt"] = stored["createdAt"]?.DeepClone(),
                ["startedAt"] = stored["startedAt"]?.DeepClone(),
                ["completedAt"] = stored["completedAt"]?.DeepClone(),
                ["durationMs"] = stored["durationMs"]?.DeepClone(),
                ["resultRef"] = stored["resultRef"]?.DeepClone(),
                ["error"] = stored["error"]?.DeepClone(),
                ["errorCode"] = stored["errorCode"]?.DeepClone(),
                ["enrichmentsCount"] = stored["enrichments"] is JsonArray enrichments ? enrichments.Count : 0,
                ["childExecutionIds"] = stored["childExecutionIds"]?.DeepClone() ?? new JsonArray()
            };
        }

        /// <summary>
        /// Projects a persisted execution snapshot into the result JSON shape.
        /// </summary>
        /// <param name="stored">The stored execution snapshot.</param>
        /// <param name="inline">Whether to inline output regardless of size.</param>
        /// <param name="maxInlineBytes">The maximum output size in bytes to inline when <paramref name="inline"/> is false.</param>
        /// <returns>A <see cref="JsonObject"/> containing the execution result.</returns>
        /// <example>
        /// <code>
        /// JsonObject result = ExecutionEngine.BuildResultFromStored(stored, inline: false, maxInlineBytes: 4096);
        /// </code>
        /// </example>
        private static JsonObject BuildResultFromStored(JsonObject stored, bool inline, int maxInlineBytes)
        {
            // Determine success from the stored status string, defaulting to "unknown".
            var status = stored["status"]?.GetValue<string>() ?? "unknown";
            var result = new JsonObject
            {
                ["executionId"] = stored["executionId"]?.DeepClone(),
                ["status"] = status,
                ["success"] = string.Equals(status, "succeeded", StringComparison.OrdinalIgnoreCase),
                ["capabilityId"] = stored["capabilityId"]?.DeepClone(),
                ["pluginId"] = stored["pluginId"]?.DeepClone(),
                ["taskId"] = stored["taskId"]?.DeepClone(),
                ["parentExecutionId"] = stored["parentExecutionId"]?.DeepClone(),
                ["resultRef"] = stored["resultRef"]?.DeepClone(),
                ["createdAt"] = stored["createdAt"]?.DeepClone(),
                ["startedAt"] = stored["startedAt"]?.DeepClone(),
                ["completedAt"] = stored["completedAt"]?.DeepClone(),
                ["durationMs"] = stored["durationMs"]?.DeepClone(),
                ["error"] = stored["error"]?.DeepClone(),
                ["errorCode"] = stored["errorCode"]?.DeepClone(),
                ["enrichments"] = stored["enrichments"]?.DeepClone() ?? new JsonArray(),
                ["conflicts"] = stored["conflicts"]?.DeepClone() ?? new JsonArray()
            };

            // Include warnings only when stored warnings exist.
            if (stored["warnings"] is JsonArray warnings && warnings.Count > 0)
            {
                result["warnings"] = warnings.DeepClone();
            }

            // Apply the same inline/output-preview policy as the live result builder.
            if (stored["output"] is JsonNode output)
            {
                var bytes = stored["outputBytes"]?.GetValue<int>() ??
                            Encoding.UTF8.GetByteCount(output.ToJsonString(AioJson.Options));
                result["outputBytes"] = bytes;
                if (inline || bytes <= maxInlineBytes)
                {
                    result["output"] = output.DeepClone();
                }
                else
                {
                    result["outputOmitted"] = true;
                    result["outputPreview"] = TextSearch.Truncate(output.ToJsonString(AioJson.Options), 1000);
                }
            }
            else
            {
                result["output"] = null;
            }

            return result;
        }

        /// <summary>
        /// Writes an execution snapshot to disk using an atomic temp-file replacement.
        /// </summary>
        /// <remarks>
        /// I/O and access failures are logged as warnings and do not propagate.
        /// </remarks>
        /// <param name="executionId">The identifier used to name the snapshot file.</param>
        /// <param name="snapshot">The snapshot JSON to persist.</param>
        /// <example>
        /// <code>
        /// engine.PersistSnapshot(record.Id, snapshot);
        /// </code>
        /// </example>
        private void PersistSnapshot(string executionId, JsonObject snapshot)
        {
            try
            {
                // Write to a unique temporary file first, then atomically move it into place.
                var path = Path.Combine(_storage.ExecutionsStatePath, executionId + ".json");
                var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
                File.WriteAllText(temp, snapshot.ToJsonString(AioJson.IndentedOptions));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Persistence is best-effort; log and continue without failing the execution.
                _logger.Log(AioLogLevel.Warning,
                    $"Unable to persist execution state for {executionId}: {ex.Message}",
                    executionId: executionId);
            }
        }

        /// <summary>
        /// Loads a persisted execution snapshot from disk.
        /// </summary>
        /// <param name="executionId">The execution identifier to load.</param>
        /// <returns>
        /// The stored snapshot as a <see cref="JsonObject"/>, or <see langword="null"/> when the
        /// identifier is invalid, the file does not exist, or the file cannot be parsed.
        /// </returns>
        /// <example>
        /// <code>
        /// JsonObject? stored = engine.LoadStored(executionId);
        /// </code>
        /// </example>
        private JsonObject? LoadStored(string executionId)
        {
            // Reject identifiers that do not match the safe execution id pattern to prevent path traversal.
            if (!ExecutionIdRegex().IsMatch(executionId))
            {
                return null;
            }

            var path = Path.Combine(_storage.ExecutionsStatePath, executionId + ".json");
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                // Parse the snapshot; malformed or inaccessible files are treated as missing.
                return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>
        /// Cancels all active executions and waits briefly for them to finish.
        /// </summary>
        /// <remarks>
        /// The shutdown token is cancelled immediately. The method waits up to five seconds for
        /// active completion tasks before returning, even if some executions are still winding down.
        /// </remarks>
        /// <returns>A task that completes when shutdown has been signaled and active executions settled or timed out.</returns>
        /// <example>
        /// <code>
        /// await engine.ShutdownAsync();
        /// </code>
        /// </example>
        public async Task ShutdownAsync()
        {
            // Signal shutdown, then snapshot the active completion tasks under the active gate.
            _shutdown.Cancel();
            List<Task> completions;
            lock (_activeGate)
            {
                completions = _active.Values.Select(a => (Task)a.Completion.Task).ToList();
            }

            // Wait for all active completions, bounded by a five-second grace period.
            if (completions.Count > 0)
            {
                await Task.WhenAny(Task.WhenAll(completions), Task.Delay(TimeSpan.FromSeconds(5)));
            }
        }

        /// <summary>
        /// Builds the canonical resource reference for an execution result.
        /// </summary>
        /// <param name="executionId">The execution identifier.</param>
        /// <returns>A resource URI of the form <c>aio://results/{executionId}</c>.</returns>
        /// <example>
        /// <code>
        /// string reference = ExecutionEngine.ResultReference("exec_0123456789abcdef0123456789abcdef");
        /// </code>
        /// </example>
        private static string ResultReference(string executionId) => $"aio://results/{executionId}";

        /// <summary>
        /// Provides the compiled regular expression validating execution identifiers.
        /// </summary>
        /// <returns>A regular expression matching identifiers of the form <c>exec_</c> followed by 32 hex characters.</returns>
        /// <example>
        /// <code>
        /// bool valid = ExecutionEngine.ExecutionIdRegex().IsMatch("exec_0123456789abcdef0123456789abcdef");
        /// </code>
        /// </example>
        [GeneratedRegex("^exec_[a-fA-F0-9]{32}$")]
        private static partial Regex ExecutionIdRegex();

        /// <summary>
        /// Implements <see cref="IExecutionContext"/> for a single capability invocation.
        /// </summary>
        /// <remarks>
        /// Exposes progress reporting, shared state access, and child capability invocation scoped
        /// to the owning <see cref="ExecutionEngine"/> and <see cref="ExecutionRecord"/>.
        /// </remarks>
        /// <example>
        /// <code>
        /// var context = new ExecutionContextImpl(engine, record, projectContext, cancellationToken);
        /// context.ReportProgress(50, "Halfway done.");
        /// </code>
        /// </example>
        private sealed class ExecutionContextImpl : IExecutionContext
        {
            /// <summary>
            /// The engine used to start child executions.
            /// </summary>
            private readonly ExecutionEngine _engine;

            /// <summary>
            /// The execution record whose state is exposed through this context.
            /// </summary>
            private readonly ExecutionRecord _record;

            /// <summary>
            /// The cancellation token associated with the parent execution.
            /// </summary>
            private readonly CancellationToken _executionToken;

            /// <summary>
            /// Initializes a new instance of the <see cref="ExecutionContextImpl"/> class.
            /// </summary>
            /// <param name="engine">The engine used to start child executions.</param>
            /// <param name="record">The execution record backing this context.</param>
            /// <param name="project">The project context exposed to the capability.</param>
            /// <param name="executionToken">The cancellation token for the parent execution.</param>
            /// <example>
            /// <code>
            /// var context = new ExecutionContextImpl(engine, record, projectContext, executionToken);
            /// context.SetValue("step", JsonValue.Create("completed"));
            /// </code>
            /// </example>
            public ExecutionContextImpl(ExecutionEngine engine, ExecutionRecord record, IProjectContext project, CancellationToken executionToken)
            {
                // Retain the engine, record, and token; expose the project context directly.
                _engine = engine;
                _record = record;
                Project = project;
                _executionToken = executionToken;
            }

            /// <summary>
            /// Gets the unique identifier of the current execution.
            /// </summary>
            public string ExecutionId => _record.Id;

            /// <summary>
            /// Gets the task identifier shared with related executions.
            /// </summary>
            public string TaskId => _record.TaskId;

            /// <summary>
            /// Gets the identifier of the parent execution, if any.
            /// </summary>
            public string? ParentExecutionId => _record.ParentExecutionId;

            /// <summary>
            /// Gets the project context available to the capability.
            /// </summary>
            public IProjectContext Project { get; }

            /// <summary>
            /// Reports execution progress as a percentage and an optional message.
            /// </summary>
            /// <remarks>
            /// Progress updates are ignored once the execution has reached a terminal state. Non-finite
            /// percentages preserve the previous progress value, and values are clamped to 0 through 100.
            /// </remarks>
            /// <param name="percent">The progress percentage to report.</param>
            /// <param name="message">An optional progress message; when <see langword="null"/> the previous message is kept.</param>
            /// <example>
            /// <code>
            /// context.ReportProgress(75, "Processing files.");
            /// </code>
            /// </example>
            public void ReportProgress(double percent, string? message = null)
            {
                // Update progress under the record lock, ignoring updates after termination.
                lock (_record.Gate)
                {
                    if (_record.IsTerminal)
                    {
                        return;
                    }

                    // Preserve prior progress for non-finite inputs and clamp to a valid percentage range.
                    _record.Progress = Math.Clamp(double.IsFinite(percent) ? percent : _record.Progress, 0, 100);
                    if (message is not null)
                    {
                        _record.ProgressMessage = message;
                    }
                }
            }

            /// <summary>
            /// Sets a shared state value that is also visible to child executions.
            /// </summary>
            /// <param name="key">The non-empty shared state key.</param>
            /// <param name="value">The JSON value to store; the value is cloned before storage.</param>
            /// <exception cref="ArgumentException">
            /// Thrown when <paramref name="key"/> is <see langword="null"/>, empty, or whitespace.
            /// </exception>
            /// <example>
            /// <code>
            /// context.SetValue("stage", JsonValue.Create("analysis"));
            /// </code>
            /// </example>
            public void SetValue(string key, JsonNode? value)
            {
                // Reject missing keys to avoid corrupting the shared state dictionary.
                if (string.IsNullOrWhiteSpace(key))
                {
                    throw new ArgumentException("Shared state key is required.", nameof(key));
                }

                // Clone the node so callers cannot mutate stored state through their reference.
                _record.SharedState[key] = value?.DeepClone();
            }

            /// <summary>
            /// Attempts to read a shared state value by key.
            /// </summary>
            /// <param name="key">The shared state key to look up.</param>
            /// <param name="value">Receives a cloned copy of the stored value when found.</param>
            /// <returns>
            /// <see langword="true"/> when the key exists; otherwise <see langword="false"/>.
            /// </returns>
            /// <example>
            /// <code>
            /// if (context.TryGetValue("stage", out JsonNode? stage))
            /// {
            ///     Console.WriteLine(stage?.ToJsonString());
            /// }
            /// </code>
            /// </example>
            public bool TryGetValue(string key, out JsonNode? value)
            {
                // Return a defensive clone so the caller cannot mutate shared state directly.
                if (_record.SharedState.TryGetValue(key, out var stored))
                {
                    value = stored?.DeepClone();
                    return true;
                }

                value = null;
                return false;
            }

            /// <summary>
            /// Returns a snapshot of all shared state entries using ordinal key comparison.
            /// </summary>
            /// <returns>
            /// A read-only dictionary containing cloned values keyed by their original names.
            /// </returns>
            /// <example>
            /// <code>
            /// IReadOnlyDictionary&lt;string, JsonNode?&gt; values = context.SnapshotValues();
            /// </code>
            /// </example>
            public IReadOnlyDictionary<string, JsonNode?> SnapshotValues()
            {
                // Build a detached dictionary of cloned values for safe enumeration by the caller.
                return _record.SharedState.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value?.DeepClone(),
                    StringComparer.Ordinal);
            }

            /// <summary>
            /// Invokes a child capability and returns its result once it completes.
            /// </summary>
            /// <remarks>
            /// The child execution shares this execution's task identifier and shared state, links its
            /// cancellation token with the parent execution token, and is recorded as a child execution.
            /// </remarks>
            /// <param name="capabilityId">The identifier of the child capability to invoke.</param>
            /// <param name="arguments">Optional JSON arguments; defaults to an empty object.</param>
            /// <param name="cancellationToken">An additional token that cancels the child execution.</param>
            /// <returns>
            /// A <see cref="CapabilityResult"/> reflecting the child execution's outcome.
            /// </returns>
            /// <example>
            /// <code>
            /// CapabilityResult child = await context.InvokeAsync("web.fetch", arguments);
            /// </code>
            /// </example>
            public async Task<CapabilityResult> InvokeAsync(
                string capabilityId,
                JsonElement? arguments = null,
                CancellationToken cancellationToken = default)
            {
                // Normalize arguments and link the child cancellation to parent and caller tokens.
                var args = arguments ?? AioJson.EmptyObject();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(_executionToken, cancellationToken);
                var handle = _engine.Start(capabilityId, args, new ExecutionOptions
                {
                    TaskId = _record.TaskId,
                    ParentExecutionId = _record.Id,
                    CancellationToken = linked.Token,
                    SharedState = _record.SharedState
                });

                // Wait for the child to finish and project its outcome into a capability result.
                await handle.Completion;
                return _engine.GetCapabilityResultForChild(handle.ExecutionId);
            }
        }
    }
}

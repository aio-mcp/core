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

namespace AIO.Core.Execution;

public sealed class ExecutionHandle
{
    internal ExecutionHandle(string executionId, Task completion, Task? runner)
    {
        ExecutionId = executionId;
        Completion = completion;
        Runner = runner;
    }

    public string ExecutionId { get; }
    public Task Completion { get; }

    internal Task? Runner { get; }
}

internal sealed class ActiveExecution : IDisposable
{
    public required ExecutionRecord Record { get; init; }
    public required RegisteredCapability Capability { get; init; }
    public required CancellationTokenSource Cancellation { get; init; }
    public required CancellationTokenSource Timeout { get; init; }
    public required TaskCompletionSource Completion { get; init; }

    public void Dispose()
    {
        Cancellation.Dispose();
        Timeout.Dispose();
    }
}

/// <summary>
/// Coordinates capability execution, shared context, timeouts, cancellation, enrichment,
/// persistence and traceable result delivery.
/// </summary>
public sealed partial class ExecutionEngine
{
    private readonly GlobalStorage _storage;
    private readonly RuntimeConfig _runtime;
    private readonly PlatformRegistries _registries;
    private readonly PluginManager _plugins;
    private readonly ProjectContext _project;
    private readonly AioLogger _logger;
    private readonly ConcurrentDictionary<string, ExecutionRecord> _records = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ActiveExecution> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _activeGate = new();
    private readonly CancellationTokenSource _shutdown = new();

    public ExecutionEngine(
        GlobalStorage storage,
        RuntimeConfig runtime,
        PlatformRegistries registries,
        PluginManager plugins,
        ProjectContext project,
        AioLogger logger)
    {
        _storage = storage;
        _runtime = runtime;
        _registries = registries;
        _plugins = plugins;
        _project = project;
        _logger = logger;
    }

    public ExecutionHandle Start(string capabilityId, JsonElement arguments, ExecutionOptions? options = null)
    {
        options ??= new ExecutionOptions();
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            arguments = AioJson.EmptyObject();
        }

        var id = "exec_" + Guid.NewGuid().ToString("N");
        var taskId = string.IsNullOrWhiteSpace(options.TaskId)
            ? "task_" + Guid.NewGuid().ToString("N")
            : options.TaskId!;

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

        var capability = _registries.Capabilities.Get(capabilityId);
        if (capability is null)
        {
            return CompleteImmediateFailure(record, "capability_not_found",
                $"Capability '{capabilityId}' is not registered.");
        }

        record.PluginId = capability.PluginId;
        var evaluation = _registries.Capabilities.Evaluate(capability);
        record.Permission = evaluation;
        if (!evaluation.Allowed)
        {
            return CompleteImmediateFailure(record, "permission_denied",
                $"Permission denied for capability '{capabilityId}': {string.Join(" ", evaluation.Reasons)}");
        }

        var dependencyFailure = FindDependencyFailure(capability);
        if (dependencyFailure is not null)
        {
            return CompleteImmediateFailure(record, "capability_dependency_unavailable", dependencyFailure);
        }

        var timeoutCts = new CancellationTokenSource();
        if (record.TimeoutMs > 0)
        {
            timeoutCts.CancelAfter(record.TimeoutMs);
        }

        var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            _shutdown.Token,
            options.CancellationToken,
            timeoutCts.Token);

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

        var runner = Task.Run(() => RunAsync(active), CancellationToken.None);
        return new ExecutionHandle(id, completion.Task, runner);
    }

    public async Task<bool> WaitForCompletionAsync(ExecutionHandle handle, int waitMs, CancellationToken cancellationToken = default)
    {
        if (handle.Completion.IsCompleted)
        {
            return true;
        }

        if (waitMs <= 0)
        {
            return false;
        }

        var delay = Task.Delay(waitMs, cancellationToken);
        var completed = await Task.WhenAny(handle.Completion, delay);
        return completed == handle.Completion;
    }

    private string? FindDependencyFailure(RegisteredCapability capability)
    {
        foreach (var requiredId in capability.Descriptor.Requires)
        {
            var dependency = _registries.Capabilities.Get(requiredId);
            if (dependency is null)
            {
                return $"Required capability '{requiredId}' is not available.";
            }

            var evaluation = _registries.Capabilities.Evaluate(dependency);
            if (!evaluation.Allowed)
            {
                return $"Required capability '{requiredId}' is unavailable: {string.Join(" ", evaluation.Reasons)}";
            }
        }

        return null;
    }

    private ExecutionHandle CompleteImmediateFailure(ExecutionRecord record, string code, string error)
    {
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

        PersistSnapshot(record.Id, snapshot);
        _logger.Log(AioLogLevel.Warning,
            $"Execution {record.Id} rejected before start: {error}",
            pluginId: record.PluginId.Length == 0 ? null : record.PluginId,
            executionId: record.Id);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        completion.SetResult();
        return new ExecutionHandle(record.Id, completion.Task, null);
    }

    private async Task RunAsync(ActiveExecution active)
    {
        var record = active.Record;
        var capability = active.Capability;
        var ct = active.Cancellation.Token;
        var startedAt = DateTimeOffset.UtcNow;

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
            var pluginContext = _plugins.Get(capability.PluginId)?.Context
                ?? throw new InvalidOperationException($"Plugin context for '{capability.PluginId}' is unavailable.");

            var executionContext = new ExecutionContextImpl(this, record, pluginContext.Project, ct);
            var invocation = new CapabilityInvocation
            {
                ExecutionId = record.Id,
                CapabilityId = capability.Descriptor.Id,
                Arguments = record.Arguments,
                Services = pluginContext,
                Execution = executionContext
            };

            var stopwatch = Stopwatch.StartNew();
            var result = await capability.Handler(invocation, ct);
            stopwatch.Stop();

            if (ct.IsCancellationRequested)
            {
                throw new OperationCanceledException(ct);
            }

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

                lock (record.Gate)
                {
                    record.Status = ExecutionStatus.Failed;
                }

                return;
            }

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

                lock (record.Gate)
                {
                    record.Status = ExecutionStatus.Failed;
                }

                return;
            }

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

            await RunEnrichmentsAsync(record, capability, invocation, ct);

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

            PersistSnapshot(record.Id, snapshot);

            lock (_activeGate)
            {
                _active.Remove(record.Id);
            }

            active.Completion.TrySetResult();
            active.Dispose();

            _logger.Log(AioLogLevel.Info,
                $"Execution {record.Id} finished with status '{ExecutionRecord.StatusName(record.Status)}' " +
                $"in {record.DurationMs} ms.",
                pluginId: capability.PluginId,
                executionId: record.Id);
        }
    }

    private async Task RunEnrichmentsAsync(
        ExecutionRecord record,
        RegisteredCapability capability,
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        var providers = _registries.Enrichers.FindMatchesForCapability(capability.PluginId, capability.Descriptor);
        if (providers.Count == 0)
        {
            return;
        }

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

            var evaluation = _registries.Enrichers.Evaluate(provider);
            if (!evaluation.Allowed)
            {
                enrichment.Status = "denied";
                enrichment.ErrorCode = "permission_denied";
                enrichment.Error = string.Join(" ", evaluation.Reasons);
                CompleteEnrichment(record, capability, enrichment);
                continue;
            }

            var pluginContext = _plugins.Get(provider.PluginId)?.Context;
            if (pluginContext is null)
            {
                enrichment.Status = "failed";
                enrichment.ErrorCode = "plugin_context_unavailable";
                enrichment.Error = $"Plugin '{provider.PluginId}' is not active.";
                CompleteEnrichment(record, capability, enrichment);
                continue;
            }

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
                    enrichment.Status = "no_contribution";
                }
                else
                {
                    enrichment.Status = "succeeded";
                    enrichment.Data = contribution.Data?.DeepClone();
                    enrichment.Confidence = contribution.Confidence;
                    enrichment.Warnings.AddRange(contribution.Warnings);
                    enrichment.Findings.AddRange(contribution.Findings.Select(StoredEnrichmentFinding.From));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                enrichment.DurationMs = stopwatch.ElapsedMilliseconds;
                enrichment.Status = "cancelled";
                enrichment.ErrorCode = "cancelled";
                enrichment.Error = "Execution was cancelled.";
                CompleteEnrichment(record, capability, enrichment);
                throw;
            }
            catch (OperationCanceledException) when (enrichmentCts.IsCancellationRequested)
            {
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

        lock (record.Gate)
        {
            record.Conflicts.Clear();
            record.Conflicts.AddRange(ComputeConflicts(record.Enrichments));
        }
    }

    private void CompleteEnrichment(ExecutionRecord record, RegisteredCapability capability, EnrichmentRecord enrichment)
    {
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

    private static List<JsonObject> ComputeConflicts(IReadOnlyList<EnrichmentRecord> enrichments)
    {
        var conflicts = new List<JsonObject>();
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
            var providers = list.Select(x => x.Enrichment.ProviderId)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            if (providers.Count < 2)
            {
                continue;
            }

            var signatures = list
                .Select(x => $"{x.Finding.Message}|{x.Finding.Severity}|{x.Finding.SuggestedResolution}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (signatures.Count < 2)
            {
                continue;
            }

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

    public bool RequestCancel(string executionId, out string errorCode, out string message)
    {
        lock (_activeGate)
        {
            if (!_active.TryGetValue(executionId, out var active))
            {
                if (_records.TryGetValue(executionId, out var completed))
                {
                    lock (completed.Gate)
                    {
                        errorCode = "execution_completed";
                        message = $"Execution '{executionId}' is already {ExecutionRecord.StatusName(completed.Status)}.";
                        return false;
                    }
                }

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

    public bool TryGetStatus(string executionId, out JsonObject result)
    {
        if (_records.TryGetValue(executionId, out var record))
        {
            lock (record.Gate)
            {
                result = BuildStatusJsonLocked(record);
            }

            return true;
        }

        var stored = LoadStored(executionId);
        if (stored is not null)
        {
            result = BuildStatusFromStored(stored);
            return true;
        }

        result = null!;
        return false;
    }

    public bool TryGetResult(string executionId, bool inline, int maxInlineBytes, out JsonObject result)
    {
        if (_records.TryGetValue(executionId, out var record))
        {
            lock (record.Gate)
            {
                result = BuildResultJsonLocked(record, inline, maxInlineBytes);
            }

            return true;
        }

        var stored = LoadStored(executionId);
        if (stored is not null)
        {
            result = BuildResultFromStored(stored, inline, maxInlineBytes);
            return true;
        }

        result = null!;
        return false;
    }

    public bool TryInspect(string executionId, out JsonObject result)
    {
        if (_records.TryGetValue(executionId, out var record))
        {
            lock (record.Gate)
            {
                result = BuildStoredJsonLocked(record);
            }

            return true;
        }

        var stored = LoadStored(executionId);
        if (stored is not null)
        {
            result = stored;
            return true;
        }

        result = null!;
        return false;
    }

    public bool TryGetFullResult(string executionId, out JsonObject result)
    {
        return TryGetResult(executionId, inline: true, int.MaxValue, out result);
    }

    public JsonArray ListRecent(int limit = 20)
    {
        var array = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in _records.Values.OrderByDescending(r => r.CreatedAt).Take(limit))
        {
            lock (record.Gate)
            {
                array.Add(BuildStatusJsonLocked(record));
                seen.Add(record.Id);
            }
        }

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

    private CapabilityResult GetCapabilityResultForChild(string executionId)
    {
        if (!_records.TryGetValue(executionId, out var record))
        {
            return CapabilityResult.Fail($"Child execution '{executionId}' was not found.", "child_execution_not_found");
        }

        lock (record.Gate)
        {
            return record.Status == ExecutionStatus.Succeeded
                ? CapabilityResult.Ok(record.Output?.DeepClone(), record.Warnings.ToList())
                : CapabilityResult.Fail(record.Error ?? $"Child execution ended with status {ExecutionRecord.StatusName(record.Status)}.",
                    record.ErrorCode ?? "child_execution_failed");
        }
    }

    private JsonObject BuildStatusJsonLocked(ExecutionRecord record)
    {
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

    private JsonObject BuildResultJsonLocked(ExecutionRecord record, bool inline, int maxInlineBytes)
    {
        if (!record.IsTerminal)
        {
            var pending = BuildStatusJsonLocked(record);
            pending["success"] = false;
            pending["message"] = "Execution has not completed yet.";
            return pending;
        }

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

        if (record.Warnings.Count > 0)
        {
            result["warnings"] = ProjectIntelligence.ToJsonArray(record.Warnings);
        }

        result["enrichments"] = BuildEnrichmentsJson(record.Enrichments);
        result["conflicts"] = new JsonArray(record.Conflicts.Select(c => (JsonNode?)c.DeepClone()).ToArray());
        return result;
    }

    private JsonObject BuildStoredJsonLocked(ExecutionRecord record)
    {
        var shared = new JsonObject();
        foreach (var (key, value) in record.SharedState.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            shared[key] = value?.DeepClone();
        }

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

    private static JsonArray PermissionPolicyNames(AioPermission permissions)
    {
        var array = new JsonArray();
        foreach (var value in Enum.GetValues<AioPermission>())
        {
            if (value != AioPermission.None && permissions.HasFlag(value))
            {
                array.Add(value.ToString());
            }
        }

        return array;
    }

    private static JsonArray BuildEnrichmentsJson(IEnumerable<EnrichmentRecord> enrichments)
    {
        return new JsonArray(enrichments.Select(e => (JsonNode?)e.ToJson()).ToArray());
    }

    private static JsonArray BuildTimelineJson(IEnumerable<ExecutionTimelineEvent> events)
    {
        var array = new JsonArray();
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

    private static JsonObject BuildStatusFromStored(JsonObject stored)
    {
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

    private static JsonObject BuildResultFromStored(JsonObject stored, bool inline, int maxInlineBytes)
    {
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

        if (stored["warnings"] is JsonArray warnings && warnings.Count > 0)
        {
            result["warnings"] = warnings.DeepClone();
        }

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

    private void PersistSnapshot(string executionId, JsonObject snapshot)
    {
        try
        {
            var path = Path.Combine(_storage.ExecutionsStatePath, executionId + ".json");
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, snapshot.ToJsonString(AioJson.IndentedOptions));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Log(AioLogLevel.Warning,
                $"Unable to persist execution state for {executionId}: {ex.Message}",
                executionId: executionId);
        }
    }

    private JsonObject? LoadStored(string executionId)
    {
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
            return JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task ShutdownAsync()
    {
        _shutdown.Cancel();
        List<Task> completions;
        lock (_activeGate)
        {
            completions = _active.Values.Select(a => (Task)a.Completion.Task).ToList();
        }

        if (completions.Count > 0)
        {
            await Task.WhenAny(Task.WhenAll(completions), Task.Delay(TimeSpan.FromSeconds(5)));
        }
    }

    private static string ResultReference(string executionId) => $"aio://results/{executionId}";

    [GeneratedRegex("^exec_[a-fA-F0-9]{32}$")]
    private static partial Regex ExecutionIdRegex();

    private sealed class ExecutionContextImpl : IExecutionContext
    {
        private readonly ExecutionEngine _engine;
        private readonly ExecutionRecord _record;
        private readonly CancellationToken _executionToken;

        public ExecutionContextImpl(ExecutionEngine engine, ExecutionRecord record, IProjectContext project, CancellationToken executionToken)
        {
            _engine = engine;
            _record = record;
            Project = project;
            _executionToken = executionToken;
        }

        public string ExecutionId => _record.Id;
        public string TaskId => _record.TaskId;
        public string? ParentExecutionId => _record.ParentExecutionId;
        public IProjectContext Project { get; }

        public void ReportProgress(double percent, string? message = null)
        {
            lock (_record.Gate)
            {
                if (_record.IsTerminal)
                {
                    return;
                }

                _record.Progress = Math.Clamp(double.IsFinite(percent) ? percent : _record.Progress, 0, 100);
                if (message is not null)
                {
                    _record.ProgressMessage = message;
                }
            }
        }

        public void SetValue(string key, JsonNode? value)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("Shared state key is required.", nameof(key));
            }

            _record.SharedState[key] = value?.DeepClone();
        }

        public bool TryGetValue(string key, out JsonNode? value)
        {
            if (_record.SharedState.TryGetValue(key, out var stored))
            {
                value = stored?.DeepClone();
                return true;
            }

            value = null;
            return false;
        }

        public IReadOnlyDictionary<string, JsonNode?> SnapshotValues()
        {
            return _record.SharedState.ToDictionary(
                pair => pair.Key,
                pair => pair.Value?.DeepClone(),
                StringComparer.Ordinal);
        }

        public async Task<CapabilityResult> InvokeAsync(
            string capabilityId,
            JsonElement? arguments = null,
            CancellationToken cancellationToken = default)
        {
            var args = arguments ?? AioJson.EmptyObject();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_executionToken, cancellationToken);
            var handle = _engine.Start(capabilityId, args, new ExecutionOptions
            {
                TaskId = _record.TaskId,
                ParentExecutionId = _record.Id,
                CancellationToken = linked.Token,
                SharedState = _record.SharedState
            });
            await handle.Completion;
            return _engine.GetCapabilityResultForChild(handle.ExecutionId);
        }
    }
}

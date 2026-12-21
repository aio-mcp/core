using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Core.Execution;
using AIO.Core.Logging;
using AIO.Core.Plugins;
using AIO.Core.Project;
using AIO.Core.Registries;
using AIO.Core.Session;
using AIO.Core.Utilities;
using AIO.Sdk;
using AIO.Sdk.Files;
using AIO.Sdk.Tools;

namespace AIO.Core.Mcp;

public sealed partial class CoreTools
{
    private async Task<ToolCallOutcome> ExecuteFileHandlerAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var requestedHandlerId = JsonUtil.GetString(args, "handler_id");
        var path = RequireString(args, "path");
        var operation = JsonUtil.GetString(args, "operation") ?? "inspect";
        var options = args.TryGetProperty("options", out var optionsElement) && optionsElement.ValueKind == JsonValueKind.Object
            ? optionsElement.Clone()
            : AioJson.EmptyObject();
        var timeoutMs = Math.Clamp(JsonUtil.GetInt(args, "timeout_ms", 30_000), 1, 86_400_000);
        var absolutePath = ResolveProjectPath(path);
        var relativePath = _runtime.Project.ToProjectRelativePath(absolutePath);
        if (!File.Exists(absolutePath))
        {
            throw new AioToolException("file_not_found", $"File '{relativePath}' was not found in the project.");
        }

        RegisteredFileHandler? handler;
        JsonArray? candidateHandlers = null;
        if (!string.IsNullOrWhiteSpace(requestedHandlerId))
        {
            handler = _runtime.Registries.FileTypes.GetHandler(requestedHandlerId)
                ?? throw new AioToolException("file_handler_not_found", $"File handler '{requestedHandlerId}' is not registered.");
            if (!handler.Descriptor.Operations.Contains(operation, StringComparer.OrdinalIgnoreCase))
            {
                throw new AioToolException("operation_not_supported",
                    $"File handler '{handler.Descriptor.Id}' does not support operation '{operation}'. " +
                    $"Supported operations: {string.Join(", ", handler.Descriptor.Operations)}.");
            }
        }
        else
        {
            var detected = _runtime.Registries.FileTypes.Detect(absolutePath, relativePath);
            var typeIds = detected.Select(d => d.FileType.Id).ToList();
            var candidates = _runtime.Registries.FileTypes.GetHandlersForTypes(typeIds, operation)
                .Where(h => _runtime.Registries.FileTypes.Evaluate(h).Allowed)
                .ToList();
            if (candidates.Count == 0)
            {
                throw new AioToolException("no_file_handler",
                    $"No available file handler supports operation '{operation}' for '{relativePath}'.");
            }

            handler = candidates[0];
            candidateHandlers = new JsonArray();
            foreach (var candidate in candidates)
            {
                candidateHandlers.Add(candidate.Descriptor.Id);
            }
        }

        var evaluation = _runtime.Registries.FileTypes.Evaluate(handler);
        if (!evaluation.Allowed)
        {
            throw new AioToolException("permission_denied",
                $"Permission denied for file handler '{handler.Descriptor.Id}': {string.Join(" ", evaluation.Reasons)}");
        }

        var pluginContext = _runtime.Plugins.Get(handler.PluginId)?.Context
            ?? throw new AioToolException("plugin_unavailable", $"Plugin '{handler.PluginId}' is not active.");

        var request = new FileHandlerRequest
        {
            AbsolutePath = absolutePath,
            ProjectRelativePath = relativePath,
            Operation = operation,
            Options = options
        };

        var stopwatch = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeoutMs);
        try
        {
            var result = await handler.Handler(request, pluginContext, cts.Token);
            stopwatch.Stop();
            var payload = new JsonObject
            {
                ["success"] = result.Success,
                ["handlerId"] = handler.Descriptor.Id,
                ["pluginId"] = handler.PluginId,
                ["fileTypeId"] = handler.Descriptor.FileTypeId,
                ["operation"] = operation,
                ["path"] = relativePath,
                ["durationMs"] = stopwatch.ElapsedMilliseconds,
                ["output"] = result.Output?.DeepClone(),
                ["error"] = result.Error,
                ["errorCode"] = result.ErrorCode
            };
            if (candidateHandlers is not null)
            {
                payload["candidateHandlers"] = candidateHandlers;
            }

            return result.Success ? ToolCallOutcome.Ok(payload) : ToolCallOutcome.Error(payload);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ToolCallOutcome.Error(new JsonObject
            {
                ["success"] = false,
                ["handlerId"] = handler.Descriptor.Id,
                ["path"] = relativePath,
                ["operation"] = operation,
                ["error"] = $"File handler timed out after {timeoutMs} ms.",
                ["errorCode"] = "handler_timeout"
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _runtime.Logger.Log(AioLogLevel.Warning,
                $"File handler '{handler.Descriptor.Id}' threw: {ex.Message}",
                pluginId: handler.PluginId);
            return ToolCallOutcome.Error(new JsonObject
            {
                ["success"] = false,
                ["handlerId"] = handler.Descriptor.Id,
                ["path"] = relativePath,
                ["operation"] = operation,
                ["error"] = $"{ex.GetType().Name}: {ex.Message}",
                ["errorCode"] = "handler_exception"
            });
        }
    }

    private Task<ToolCallOutcome> PrepareTaskAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var description = RequireString(args, "description").Trim();
        var contextText = "";
        if (args.TryGetProperty("context", out var contextElement) &&
            contextElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            contextText = contextElement.ValueKind == JsonValueKind.String
                ? contextElement.GetString() ?? ""
                : contextElement.GetRawText();
        }

        var combinedText = TextSearch.Truncate($"{description} {contextText}", 4000);
        var tokens = TextSearch.Tokenize(combinedText);
        var maxCapabilities = Math.Clamp(JsonUtil.GetInt(args, "max_capabilities", 12), 1, 30);
        var maxSkills = Math.Clamp(JsonUtil.GetInt(args, "max_skills", 5), 0, 20);

        var categoryHits = _runtime.Registries.Categories.Search(new CategoryQuery
        {
            Query = combinedText,
            Limit = 5,
            Offset = 0
        }).Where(hit => hit.Score > 0).ToList();

        var selectedCategories = new JsonArray();
        foreach (var hit in categoryHits)
        {
            var category = hit.Category;
            selectedCategories.Add(new JsonObject
            {
                ["id"] = category.Id,
                ["name"] = category.Name,
                ["description"] = TextSearch.Truncate(category.Description, 240),
                ["tags"] = ProjectIntelligence.ToJsonArray(category.Tags),
                ["parent"] = category.Parent,
                ["capabilityCount"] = category.Capabilities.Count,
                ["skillCount"] = category.Skills.Count,
                ["contributingPlugins"] = ProjectIntelligence.ToJsonArray(category.ContributingPlugins),
                ["score"] = Math.Round(hit.Score, 2),
                ["reasons"] = ProjectIntelligence.ToJsonArray(hit.Reasons)
            });
        }

        var capabilityCandidates = new List<(RegisteredCapability Capability, double Score, List<string> Reasons, PermissionEvaluation Availability)>();
        foreach (var capability in _runtime.Registries.Capabilities.All())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var availability = _runtime.Registries.Capabilities.Evaluate(capability);
            if (!availability.Allowed)
            {
                continue;
            }

            var descriptor = capability.Descriptor;
            var searchable = $"{descriptor.Description} {string.Join(' ', descriptor.Tags)} " +
                             $"{string.Join(' ', descriptor.Categories)} {string.Join(' ', descriptor.Inputs)} " +
                             $"{string.Join(' ', descriptor.Outputs)}";
            var ownScore = tokens.Count == 0
                ? 0
                : TextSearch.ScoreTokens(tokens, descriptor.Id, descriptor.Name, searchable,
                    descriptor.Tags, descriptor.Categories, descriptor.Skills);
            var reasons = TextSearch.MatchReasons(tokens, descriptor.Id, descriptor.Name, searchable,
                descriptor.Tags, descriptor.Categories).ToList();
            double score = ownScore;

            foreach (var categoryHit in categoryHits)
            {
                if (descriptor.Categories.Contains(categoryHit.Category.Id, StringComparer.OrdinalIgnoreCase))
                {
                    score += categoryHit.Score * 0.35 + 2.0;
                    reasons.Add($"category: {categoryHit.Category.Id}");
                }
            }

            if (score <= 0)
            {
                continue;
            }

            capabilityCandidates.Add((capability, score, reasons.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList(), availability));
        }

        var topCapabilities = capabilityCandidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Capability.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .Take(maxCapabilities)
            .ToList();
        var selectedCapabilityIds = topCapabilities
            .Select(c => c.Capability.Descriptor.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var capabilitiesJson = new JsonArray();
        foreach (var candidate in topCapabilities)
        {
            var item = CompactCapability(candidate.Capability, candidate.Availability);
            item["score"] = Math.Round(candidate.Score, 2);
            item["reasons"] = ProjectIntelligence.ToJsonArray(candidate.Reasons);
            capabilitiesJson.Add(item);
        }

        var skillCandidates = new List<(RegisteredSkill Skill, double Score, List<string> Reasons)>();
        foreach (var skill in _runtime.Registries.Skills.All())
        {
            var descriptor = skill.Descriptor;
            var searchable = $"{descriptor.Description} {string.Join(' ', descriptor.Examples)} " +
                             $"{string.Join(' ', descriptor.WorkflowGuidance)} {string.Join(' ', descriptor.Categories)} " +
                             $"{string.Join(' ', descriptor.RequiredCapabilities)}";
            var score = tokens.Count == 0
                ? 0
                : TextSearch.ScoreTokens(tokens, descriptor.Id, descriptor.Name, searchable,
                    descriptor.Categories, descriptor.Categories, descriptor.Examples);
            var reasons = TextSearch.MatchReasons(tokens, descriptor.Id, descriptor.Name, searchable,
                descriptor.Categories, descriptor.Categories, descriptor.Examples).ToList();

            foreach (var categoryHit in categoryHits)
            {
                if (descriptor.Categories.Contains(categoryHit.Category.Id, StringComparer.OrdinalIgnoreCase))
                {
                    score += categoryHit.Score * 0.25 + 1.0;
                    reasons.Add($"category: {categoryHit.Category.Id}");
                }
            }

            var relatedCapability = descriptor.RequiredCapabilities
                .Concat(descriptor.RecommendedCapabilities)
                .FirstOrDefault(id => selectedCapabilityIds.Contains(id));
            if (relatedCapability is not null)
            {
                score += 2.5;
                reasons.Add($"capability: {relatedCapability}");
            }

            if (score <= 0)
            {
                continue;
            }

            skillCandidates.Add((skill, score, reasons.Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList()));
        }

        var topSkills = skillCandidates
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Skill.Descriptor.Id, StringComparer.OrdinalIgnoreCase)
            .Take(maxSkills)
            .ToList();
        var skillsJson = new JsonArray();
        foreach (var candidate in topSkills)
        {
            var item = CompactSkill(candidate.Skill);
            item["score"] = Math.Round(candidate.Score, 2);
            item["reasons"] = ProjectIntelligence.ToJsonArray(candidate.Reasons);
            skillsJson.Add(item);
        }

        var workflow = BuildSuggestedWorkflow(topCapabilities.Select(c => c.Capability).ToList());
        var taskId = "task_" + Guid.NewGuid().ToString("N");
        var createdAt = DateTimeOffset.UtcNow;
        var plan = new JsonObject
        {
            ["taskId"] = taskId,
            ["description"] = description,
            ["contextProvided"] = contextText.Length > 0,
            ["createdAt"] = createdAt.ToString("O"),
            ["categories"] = selectedCategories.DeepClone(),
            ["capabilities"] = capabilitiesJson.DeepClone(),
            ["skills"] = skillsJson.DeepClone(),
            ["suggestedWorkflow"] = ProjectIntelligence.ToJsonArray(workflow),
            ["loadedSkills"] = ProjectIntelligence.ToJsonArray(_runtime.Session.SnapshotLoadedSkills()),
            ["notes"] = ProjectIntelligence.ToJsonArray(
            [
                "Selection is deterministic and based on task text, metadata, tags and categories.",
                "Use get_capability for input schemas and full metadata before executing a capability.",
                "Load recommended skills with load_skill to obtain procedural guidance.",
                "Pass this taskId when executing capabilities to keep execution traces linked to the plan."
            ])
        };

        _runtime.Session.SaveTask(new PreparedTaskRecord
        {
            TaskId = taskId,
            Description = description,
            CreatedAt = createdAt,
            Plan = (JsonObject)plan.DeepClone()
        });

        return Task.FromResult(ToolCallOutcome.Ok(plan));
    }

    private List<string> BuildSuggestedWorkflow(IReadOnlyList<RegisteredCapability> selected)
    {
        var result = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string capabilityId)
        {
            if (!visited.Add(capabilityId))
            {
                return;
            }

            var capability = _runtime.Registries.Capabilities.Get(capabilityId);
            if (capability is null)
            {
                return;
            }

            foreach (var dependency in capability.Descriptor.Requires)
            {
                Visit(dependency);
            }

            result.Add(capabilityId);
        }

        foreach (var capability in selected)
        {
            Visit(capability.Descriptor.Id);
        }

        return result;
    }

    private async Task<ToolCallOutcome> ExecuteCapabilityAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var capabilityId = RequireString(args, "capability_id");
        var capabilityArgs = AioJson.EmptyObject();
        if (args.TryGetProperty("arguments", out var argumentsElement) &&
            argumentsElement.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            if (argumentsElement.ValueKind != JsonValueKind.Object)
            {
                throw new AioToolException("invalid_arguments", "The 'arguments' field must be a JSON object.");
            }

            capabilityArgs = argumentsElement.Clone();
        }

        var taskId = JsonUtil.GetString(args, "task_id");
        var asyncMode = JsonUtil.GetBool(args, "async", false);
        var waitMs = Math.Clamp(JsonUtil.GetInt(args, "wait_ms", _runtime.GlobalConfig.Runtime.DefaultWaitMs), 0, 86_400_000);
        int? timeoutMs = null;
        if (args.TryGetProperty("timeout_ms", out var timeoutElement) &&
            timeoutElement.ValueKind == JsonValueKind.Number &&
            timeoutElement.TryGetInt32(out var requestedTimeout))
        {
            timeoutMs = Math.Clamp(requestedTimeout, 1, 86_400_000);
        }

        var handle = _runtime.Executions.Start(capabilityId, capabilityArgs, new ExecutionOptions
        {
            TaskId = taskId,
            TimeoutMs = timeoutMs,
            LoadedSkillIds = _runtime.Session.SnapshotLoadedSkills(),
            CancellationToken = cancellationToken
        });

        var completed = handle.Completion.IsCompleted;
        if (!asyncMode && !completed)
        {
            completed = await _runtime.Executions.WaitForCompletionAsync(handle, waitMs, cancellationToken);
        }

        if (!_runtime.Executions.TryGetResult(handle.ExecutionId, inline: false,
                _runtime.GlobalConfig.Runtime.MaxInlineResultBytes, out var payload))
        {
            throw new AioToolException("execution_not_found",
                $"Execution '{handle.ExecutionId}' was not found after starting.");
        }

        var status = payload["status"]?.GetValue<string>() ?? "unknown";
        var terminal = status is not ("pending" or "running" or "cancelling");
        payload["completed"] = terminal;
        if (!terminal)
        {
            payload["waitTimedOut"] = true;
            payload["hint"] = "Execution is still running. Poll get_execution_status(execution_id), " +
                              "retrieve it later with get_execution_result, or stop it with cancel_execution.";
        }
        else
        {
            payload.Remove("waitTimedOut");
            payload["hint"] = status == "succeeded"
                ? "Result retrieved. Enrichment contributions are included under 'enrichments'."
                : "Inspect the execution with inspect_execution for full traceability.";
        }

        var isError = terminal && status is "failed" or "timed_out" or "cancelled";
        return new ToolCallOutcome(payload, isError);
    }

    private Task<ToolCallOutcome> GetExecutionStatusAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var executionId = RequireString(args, "execution_id");
        if (!_runtime.Executions.TryGetStatus(executionId, out var payload))
        {
            throw new AioToolException("execution_not_found", $"Execution '{executionId}' was not found.");
        }

        return Task.FromResult(ToolCallOutcome.Ok(payload));
    }

    private Task<ToolCallOutcome> GetExecutionResultAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var executionId = RequireString(args, "execution_id");
        var inline = JsonUtil.GetBool(args, "inline", false);
        if (!_runtime.Executions.TryGetResult(executionId, inline,
                _runtime.GlobalConfig.Runtime.MaxInlineResultBytes, out var payload))
        {
            throw new AioToolException("execution_not_found", $"Execution '{executionId}' was not found.");
        }

        return Task.FromResult(ToolCallOutcome.Ok(payload));
    }

    private Task<ToolCallOutcome> CancelExecutionAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var executionId = RequireString(args, "execution_id");
        var cancelled = _runtime.Executions.RequestCancel(executionId, out var errorCode, out var message);
        if (!cancelled && errorCode == "execution_not_found")
        {
            throw new AioToolException("execution_not_found", message);
        }

        var payload = _runtime.Executions.TryGetStatus(executionId, out var status)
            ? status
            : new JsonObject { ["executionId"] = executionId };
        payload["cancelRequested"] = cancelled;
        payload["message"] = message;
        if (!cancelled)
        {
            payload["errorCode"] = errorCode;
        }

        return Task.FromResult(ToolCallOutcome.Ok(payload));
    }

    private Task<ToolCallOutcome> InspectExecutionAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var executionId = RequireString(args, "execution_id");
        if (!_runtime.Executions.TryInspect(executionId, out var payload))
        {
            throw new AioToolException("execution_not_found", $"Execution '{executionId}' was not found.");
        }

        return Task.FromResult(ToolCallOutcome.Ok(payload));
    }

    private Task<ToolCallOutcome> GetPlatformStatusAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var plugins = _runtime.Plugins.Plugins;
        var pluginDetails = new JsonArray();
        foreach (var plugin in plugins)
        {
            pluginDetails.Add(PluginSummary(plugin));
        }

        var diagnostics = new JsonArray();
        foreach (var diagnostic in _runtime.Plugins.Diagnostics)
        {
            diagnostics.Add(diagnostic.ToJson());
        }

        var payload = new JsonObject
        {
            ["name"] = "aio-mcp",
            ["version"] = AioSdkInfo.Version,
            ["sdkVersion"] = AioSdkInfo.Version,
            ["startedAt"] = _runtime.StartedAt.ToString("O"),
            ["uptimeMs"] = (long)(DateTimeOffset.UtcNow - _runtime.StartedAt).TotalMilliseconds,
            ["storage"] = new JsonObject
            {
                ["root"] = _runtime.Storage.RootPath,
                ["configPath"] = _runtime.Storage.ConfigPath,
                ["logPath"] = _runtime.Logger.LogFilePath
            },
            ["project"] = new JsonObject
            {
                ["name"] = _runtime.Project.Name,
                ["root"] = _runtime.Project.RootPath,
                ["configPath"] = _runtime.Project.ConfigPath,
                ["hasProjectConfig"] = _runtime.ProjectConfig.Exists
            },
            ["runtime"] = new JsonObject
            {
                ["defaultTimeoutMs"] = _runtime.GlobalConfig.Runtime.DefaultTimeoutMs,
                ["defaultWaitMs"] = _runtime.GlobalConfig.Runtime.DefaultWaitMs,
                ["maxInlineResultBytes"] = _runtime.GlobalConfig.Runtime.MaxInlineResultBytes,
                ["enrichmentTimeoutMs"] = _runtime.GlobalConfig.Runtime.EnrichmentTimeoutMs,
                ["contextProviderTimeoutMs"] = _runtime.GlobalConfig.Runtime.ContextProviderTimeoutMs
            },
            ["plugins"] = new JsonObject
            {
                ["discovered"] = plugins.Count,
                ["active"] = plugins.Count(p => p.State == PluginState.Active),
                ["skipped"] = plugins.Count(p => p.State == PluginState.Skipped),
                ["failed"] = plugins.Count(p => p.State == PluginState.Failed),
                ["details"] = pluginDetails
            },
            ["registries"] = new JsonObject
            {
                ["capabilities"] = _runtime.Registries.Capabilities.Count,
                ["categories"] = _runtime.Registries.Categories.Count,
                ["skills"] = _runtime.Registries.Skills.Count,
                ["fileTypes"] = _runtime.Registries.FileTypes.TypeCount,
                ["fileHandlers"] = _runtime.Registries.FileTypes.HandlerCount,
                ["enrichers"] = _runtime.Registries.Enrichers.Count,
                ["contextProviders"] = _runtime.Registries.ContextProviders.Count,
                ["coreTools"] = ReservedToolNames.Length,
                ["pluginTools"] = _runtime.Registries.Tools.Count,
                ["pluginResources"] = _runtime.Registries.Resources.All().Count
            },
            ["loadedSkills"] = ProjectIntelligence.ToJsonArray(_runtime.Session.SnapshotLoadedSkills()),
            ["recentExecutions"] = _runtime.Executions.ListRecent(5),
            ["diagnostics"] = diagnostics
        };

        return Task.FromResult(ToolCallOutcome.Ok(payload));
    }
}

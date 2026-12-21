using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIO.Core.Configuration;
using AIO.Sdk.Enrichment;

namespace AIO.Core.Execution;

public enum ExecutionStatus
{
    Pending,
    Running,
    Cancelling,
    Succeeded,
    Failed,
    Cancelled,
    TimedOut
}

public sealed class ExecutionOptions
{
    public string? TaskId { get; init; }
    public string? ParentExecutionId { get; init; }
    public int? TimeoutMs { get; init; }
    public IReadOnlyList<string>? LoadedSkillIds { get; init; }
    public CancellationToken CancellationToken { get; init; }

    internal ConcurrentDictionary<string, JsonNode?>? SharedState { get; init; }
}

public sealed record ExecutionTimelineEvent
{
    public required DateTimeOffset Timestamp { get; init; }
    public required string Type { get; init; }
    public required string Message { get; init; }
    public string? PluginId { get; init; }
    public string? CapabilityId { get; init; }
    public long? DurationMs { get; init; }
    public JsonObject? Data { get; init; }
}

public sealed record StoredEnrichmentFinding
{
    public required string Message { get; init; }
    public string? Severity { get; init; }
    public string? File { get; init; }
    public string? Location { get; init; }
    public string? Symbol { get; init; }
    public string? Category { get; init; }
    public string? Evidence { get; init; }
    public string? SuggestedResolution { get; init; }
    public string? RuleId { get; init; }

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

public sealed class EnrichmentRecord
{
    public required string ProviderId { get; init; }
    public required string PluginId { get; init; }
    public required string Name { get; init; }
    public string Status { get; set; } = "pending"; // succeeded, no_contribution, failed, denied, cancelled
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
    public JsonNode? Data { get; set; }
    public List<StoredEnrichmentFinding> Findings { get; init; } = [];
    public double? Confidence { get; set; }
    public List<string> Warnings { get; init; } = [];
    public int Priority { get; init; }
    public long DurationMs { get; set; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public JsonObject ToJson()
    {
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

        if (Data is not null)
        {
            json["data"] = Data.DeepClone();
        }

        if (Findings.Count > 0)
        {
            var findings = new JsonArray();
            foreach (var finding in Findings)
            {
                findings.Add(finding.ToJson());
            }

            json["findings"] = findings;
        }

        if (Warnings.Count > 0)
        {
            json["warnings"] = new JsonArray(Warnings.Select(w => (JsonNode?)JsonValue.Create(w)).ToArray());
        }

        return json;
    }
}

public sealed class ExecutionRecord
{
    internal object Gate { get; } = new();
    internal ConcurrentDictionary<string, JsonNode?> SharedState { get; init; } = new();

    public required string Id { get; init; }
    public required string CapabilityId { get; init; }
    public string PluginId { get; set; } = "";
    public string? ParentExecutionId { get; init; }
    public required string TaskId { get; init; }
    public JsonElement Arguments { get; init; }
    public ExecutionStatus Status { get; set; } = ExecutionStatus.Pending;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long? DurationMs { get; set; }
    public double Progress { get; set; }
    public string? ProgressMessage { get; set; }
    public JsonNode? Output { get; set; }
    public string? Error { get; set; }
    public string? ErrorCode { get; set; }
    public List<string> Warnings { get; init; } = [];
    public List<EnrichmentRecord> Enrichments { get; init; } = [];
    public List<JsonObject> Conflicts { get; init; } = [];
    public List<ExecutionTimelineEvent> Timeline { get; init; } = [];
    public List<string> ChildExecutionIds { get; init; } = [];
    public IReadOnlyList<string> LoadedSkillIds { get; init; } = [];
    public PermissionEvaluation? Permission { get; set; }
    public string? ResultRef { get; set; }
    public int? OutputBytes { get; set; }
    public bool CancelRequested { get; set; }
    public int TimeoutMs { get; set; }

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

    public bool IsTerminal => Status is ExecutionStatus.Succeeded or ExecutionStatus.Failed or
        ExecutionStatus.Cancelled or ExecutionStatus.TimedOut;
}

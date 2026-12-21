namespace AIO.Core;

public sealed record AioDiagnostic(
    string Severity,
    string Code,
    string Message,
    string? PluginId = null,
    DateTimeOffset? Timestamp = null)
{
    public DateTimeOffset Time { get; init; } = Timestamp ?? DateTimeOffset.UtcNow;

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

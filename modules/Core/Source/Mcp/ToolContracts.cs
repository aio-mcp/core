using System.Text.Json.Nodes;

namespace AIO.Core.Mcp;

public sealed record ToolCallOutcome(JsonNode? Payload, bool IsError = false)
{
    public static ToolCallOutcome Ok(JsonNode? payload) => new(payload, false);
    public static ToolCallOutcome Error(JsonNode? payload) => new(payload, true);
}

public sealed class AioToolException : Exception
{
    public AioToolException(string errorCode, string message)
        : base(message)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

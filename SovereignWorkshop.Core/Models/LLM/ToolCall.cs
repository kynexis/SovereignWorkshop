namespace SovereignWorkshop.Core.Models.LLM;

public record ToolCall(
    string Id,
    string FunctionName,
    string ArgumentsJson
);

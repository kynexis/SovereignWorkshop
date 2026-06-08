namespace SovereignWorkshop.Core.Models.LLM;

public class LLMRequest
{
    public List<LLMMessage> History { get; set; } = new();
    // Grouped model/tool settings (provider-agnostic)
    public ModelSettings? ModelSettings { get; set; }

    // Optional model-adapter metadata bag (adapter-specific flags / function defs / extras)
    // Consumers (adapters) may use this to carry function definitions or other provider-specific payloads.
    public Dictionary<string, object>? Metadata { get; set; }

    // Optional OpenAI/GPT-OSS-style function definitions JSON string (convenience).
    // Adapters may prefer to read from Metadata["function_definitions"] instead.
    public string? FunctionDefinitionsJson { get; set; }
}

public class LLMMessage
{
    public string Role { get; set; } = string.Empty;
    public object Content { get; set; } = string.Empty;

    // For tool result messages: the ID of the tool call this result corresponds to.
    public string? ToolCallId { get; set; }

    // For assistant messages that invoked tools: the list of tool calls made.
    public List<ToolCall>? ToolCalls { get; set; }
}
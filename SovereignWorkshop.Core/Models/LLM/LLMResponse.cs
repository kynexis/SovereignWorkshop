namespace SovereignWorkshop.Core.Models.LLM;

public class LLMResponse
{
    public string Content { get; set; } = string.Empty;

    // Reasoning/thinking content from models that support chain-of-thought.
    // Populated when the adapter separates reasoning from final output.
    public string ReasoningContent { get; set; } = string.Empty;

    // Optional metadata returned from adapters (response id, model version, finish reasons, etc.)
    public Dictionary<string, string>? Metadata { get; set; }

    // Optional token usage / count reported by adapter
    public int? TokenCount { get; set; }

    // Tool calls from models that support native function/tool calling.
    // Populated when the LLM returns tool_calls in its response.
    public List<ToolCall>? ToolCalls { get; set; }
}

/// <summary>
/// Result of a streaming LLM call with post-hoc tool call extraction.
/// Accumulates full text, separates thinking/reasoning, and extracts <tool_call>...</tool_call> tool calls.
/// </summary>
public sealed record StreamingResponse(
    string FullContent,
    string DisplayContent,
    string ReasoningContent,
    List<ToolCall> ToolCalls,
    bool StopRequested)
{
    public StreamingResponse() : this(string.Empty, string.Empty, string.Empty, new List<ToolCall>(), false) { }
}


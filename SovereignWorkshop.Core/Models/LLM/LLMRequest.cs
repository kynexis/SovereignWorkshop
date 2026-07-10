namespace SovereignWorkshop.Core.Models.LLM;

public class LLMRequest
{
    public List<LLMMessage> History { get; set; } = new();
    // Grouped model/tool settings (provider-agnostic)
    public ModelSettings? ModelSettings { get; set; }

    // Optional model-adapter metadata bag (adapter-specific flags / extras)
    public Dictionary<string, object>? Metadata { get; set; }
}

public class LLMMessage
{
    public string Role { get; set; } = string.Empty;
    public object Content { get; set; } = string.Empty;
}

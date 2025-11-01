using System.Collections.Generic;

namespace SovereignWorkshopServer.Models.Requests;

public class LLMRequest
{
    public List<LLMMessage> History { get; set; } = new();
    // Grouped model/tool settings (provider-agnostic)
    public ModelSettings? ModelSettings { get; set; }
}

public class LLMMessage
{
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
}
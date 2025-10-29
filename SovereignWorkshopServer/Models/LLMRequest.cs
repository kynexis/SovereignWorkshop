using System.Collections.Generic;

namespace SovereignWorkshopServer.Models
{
    public class LLMRequest
    {
        public List<LLMMessage> History { get; set; } = new();
        // Add other request parameters like temperature, etc. here as needed
    }

    public class LLMMessage
    {
        public string Role { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
    }
}

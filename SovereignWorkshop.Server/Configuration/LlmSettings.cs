namespace SovereignWorkshop.Server.Configuration
{
    public class LlmSettings
    {
        public bool UseLocalLlm { get; set; }
        public bool UseGemini { get; set; }
        public bool UseVertexAi { get; set; }
        public string? GeminiApiKey { get; set; }
        public string? GeminiModelName { get; set; }
        
        // when true, client/system instructions are sent to model as "developer" role
        public bool UseDeveloperRole { get; set; } = false;
    }
}

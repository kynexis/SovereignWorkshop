namespace SovereignWorkshopServer.Models.Requests;

public class LLMSettingsRequest
{
    public bool UseLocalLLM { get; set; }
    public string? LocalLLMModelName { get; set; }
    public bool UseGemini { get; set; }
    public bool UseVertexAI { get; set; }
    public string? GeminiModelName { get; set; }
    public string ActiveModelName { get; set; } = string.Empty;
}
namespace SovereignWorkshopServer.Models.Requests;

public class LlmSettingsRequest
{
    public bool UseLocalLlm { get; set; }
    public bool UseGemini { get; set; }
    public bool UseVertexAi { get; set; }
    public string? GeminiModelName { get; set; }
    public string ActiveModelName { get; set; } = string.Empty;
}
namespace SovereignWorkshop.Core.Models.LLM;

public class LlmSettingsRequest
{
    public bool UseLocalLlm { get; set; }
    public string ActiveModelName { get; set; } = string.Empty;
}

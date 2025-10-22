using SovereignWorkshopServer.Models; // Assuming GhostChatMessageDto is now in Models

namespace SovereignWorkshopServer.Models;

public class SessionData
{
    // Store the compact DTOs instead of the full ViewModel types for serialization.
    public List<GhostChatMessageDto> Messages { get; set; } = new List<GhostChatMessageDto>();
    public string? GenesisBlockContent { get; set; }
    public string? GenesisBlockFileName { get; set; }
    public string? CurrentGhostIdentity { get; set; }
    public double Temperature { get; set; }
    public double TopP { get; set; }
    public string SelectedModel { get; set; } = string.Empty;
    public Guid SessionId { get; set; } = Guid.Empty;
}

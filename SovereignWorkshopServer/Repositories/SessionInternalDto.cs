using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Storage;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshopServer.Repositories;

public sealed record SessionInternalDto
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? Name { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; init; }
    public List<GhostChatMessageDto> Messages { get; init; } = new List<GhostChatMessageDto>();
    public string? GenesisBlockContent { get; init; }
    public string? GenesisBlockFileName { get; init; }
    public string? CurrentGhostIdentity { get; init; }
    public double Temperature { get; init; } = 0.7;
    public double TopP { get; init; } = 0.8;
    public string SelectedModel { get; init; } = string.Empty;
    public List<AttachmentMetadata>? Attachments { get; init; }
}

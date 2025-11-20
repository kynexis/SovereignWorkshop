using SovereignWorkshopServer.Models;
using SovereignWorkshopServer.Storage;
using System.ComponentModel.DataAnnotations.Schema;
using SovereignWorkshop.Chat.Storage;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshopServer.Models.Internal;

public sealed record SessionInternalDto
{
    public Guid Id { get; init; }
    public string? Name { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? UpdatedUtc { get; init; }
    public List<ServerMessage> Messages { get; init; } = new();
    public string? GenesisBlockContent { get; init; }
    public string? GenesisBlockFileName { get; init; }
    public string? CurrentGhostIdentity { get; init; }
    public string? SystemInstructions { get; set; }
    public double Temperature { get; init; } = 0.7;
    public double TopP { get; init; } = 0.8;
    public List<AttachmentMetadata>? Attachments { get; init; }
}

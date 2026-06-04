using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;

namespace SovereignWorkshop.Server.Models;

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

    // Linked collections (multi-collection support). Populated from SessionCollectionLink rows.
    public List<SessionCollectionLinkDto> CollectionLinks { get; init; } = new();

    // Legacy fields — kept for backward compatibility, derived from first link.
    public Guid? CollectionId { get; init; }
    public string? CachedCollectionName { get; init; }
}

public sealed record SessionCollectionLinkDto(Guid CollectionId, string CollectionName, bool IsWarm);
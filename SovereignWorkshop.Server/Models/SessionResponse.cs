using SovereignWorkshop.Core.Interfaces;
using SovereignWorkshop.Core.Models.Domain;
using SovereignWorkshop.Server.Repositories;

namespace SovereignWorkshop.Server.Models;

public sealed record SessionResponse
{
    public Guid Id { get; init; }
    public string? Name { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? UpdatedUtc { get; init; }
    public List<ServerMessage> Messages { get; init; } = new();
    public string? GenesisBlockContent { get; init; }
    public string? GenesisBlockFileName { get; init; }
    public string? CurrentGhostIdentity { get; init; }
     public double Temperature { get; init; }
    public double TopP { get; init; }
    public string? SystemInstructions { get; init; }
    public string? CustomInstructions { get; init; }
    public List<AttachmentMetadata>? Attachments { get; init; }

    // Linked collections (multi-collection support)
    public List<SessionCollectionLinkDto> CollectionLinks { get; init; } = new();

    // Factory method to create from SessionEntityDto
    public static SessionResponse FromSessionEntityDto(SessionEntityDto entityDto)
    {
        return new SessionResponse
        {
            Id = entityDto.Id,
            Name = entityDto.Name,
            CreatedUtc = entityDto.CreatedUtc,
            UpdatedUtc = entityDto.UpdatedUtc,
            Messages = entityDto.SessionData.Messages,
            GenesisBlockContent = entityDto.SessionData.GenesisBlockContent,
            GenesisBlockFileName = entityDto.SessionData.GenesisBlockFileName,
            CurrentGhostIdentity = entityDto.SessionData.CurrentGhostIdentity,
            Temperature = entityDto.SessionData.Temperature,
            TopP = entityDto.SessionData.TopP,
            SystemInstructions = entityDto.SessionData.SystemInstructions,
            CustomInstructions = entityDto.SessionData.CustomInstructions,
            Attachments = entityDto.SessionData.Attachments,
            CollectionLinks = entityDto.SessionData.CollectionLinks,
        };
    }
}

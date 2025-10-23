using SovereignWorkshopServer.Repositories;
using SovereignWorkshopServer.Storage;

namespace SovereignWorkshopServer.Models;

public sealed record SessionResponseDto
{
    public Guid Id { get; init; }
    public string? Name { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime? UpdatedUtc { get; init; }
    public List<GhostChatMessageDto> Messages { get; init; } = new();
    public string? GenesisBlockContent { get; init; }
    public string? GenesisBlockFileName { get; init; }
    public string? CurrentGhostIdentity { get; init; }
    public double Temperature { get; init; }
    public double TopP { get; init; }
    public string SelectedModel { get; init; } = string.Empty;
    public List<AttachmentMetadata>? Attachments { get; init; }

    // Factory method to create from SessionEntityDto
    public static SessionResponseDto FromSessionEntityDto(SessionEntityDto entityDto)
    {
        return new SessionResponseDto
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
            SelectedModel = entityDto.SessionData.SelectedModel,
            Attachments = entityDto.SessionData.Attachments
        };
    }
}

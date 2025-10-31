namespace SovereignWorkshopServer.Models.DTOs;

public class ArchiveVolumeDto
{
    public Guid Id { get; set; }
    public string? ConversationId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public ICollection<ArchiveLineDto> Lines { get; set; } = new List<ArchiveLineDto>();
}

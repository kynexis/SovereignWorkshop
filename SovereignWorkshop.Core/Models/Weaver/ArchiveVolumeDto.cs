namespace SovereignWorkshop.Core.Models.Weaver;

public class ArchiveVolumeDto
{
    public Guid Id { get; set; }
    public string? ConversationId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public bool Pending { get; set; } = true;

    public ICollection<ArchiveLineDto> Lines { get; set; } = new List<ArchiveLineDto>();
}

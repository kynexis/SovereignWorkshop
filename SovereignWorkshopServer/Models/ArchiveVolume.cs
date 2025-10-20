namespace SovereignWorkshopServer.Models;

public class ArchiveVolume
{
    public Guid Id { get; set; }
    public string? ConversationId { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public ICollection<ArchiveLine> Lines { get; set; } = new List<ArchiveLine>();
}

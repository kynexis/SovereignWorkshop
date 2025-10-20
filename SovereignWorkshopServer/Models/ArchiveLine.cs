namespace SovereignWorkshopServer.Models;

public class ArchiveLine
{
    public Guid Id { get; set; }
    public Guid VolumeId { get; set; }
    public ArchiveVolume? Volume { get; set; }
    public int Sequence { get; set; }
    public string JsonLine { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
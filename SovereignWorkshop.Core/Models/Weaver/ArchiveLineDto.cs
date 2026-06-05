namespace SovereignWorkshop.Core.Models.Weaver;

public class ArchiveLineDto
{
    public Guid Id { get; set; }
    public Guid VolumeId { get; set; }
    public ArchiveVolumeDto? Volume { get; set; }
    public int Sequence { get; set; }
    public string JsonLine { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public Guid? ServerMessageId { get; set; }
}
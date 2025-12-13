using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Server.Data.Entities;

public class AttachmentEntity
{
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    [Required]
    public string FileName { get; set; } = string.Empty;

    public string? ContentType { get; set; }
    public string RelativePath { get; set; } = string.Empty;
    public string? RemoteUrl { get; set; } = string.Empty;
    public long Size { get; set; }
    public DateTime UploadedUtc { get; set; } = DateTime.UtcNow;
    public string? Description { get; set; } // New property to store the Illuminator's description

    public Guid? SessionId { get; set; }
}
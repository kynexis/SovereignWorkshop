using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Server.Data.Entities;

public class SessionEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    // Human friendly name (optional; e.g., file name)
    [MaxLength(200)] public string? Name { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; set; }
    public string? CurrentGhostIdentity { get; set; }
    public double Temperature { get; set; }
    public double TopP { get; set; }
    public string? SystemInstructions { get; set; }
    public string? CustomInstructions { get; set; }

    public virtual ICollection<AttachmentEntity> Attachments { get; set; } = new List<AttachmentEntity>();
    public virtual ICollection<SessionCollectionLink> CollectionLinks { get; set; } = new List<SessionCollectionLink>();
}
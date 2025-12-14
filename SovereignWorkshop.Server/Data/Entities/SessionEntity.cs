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
    
    // Logical link to the Librarian-owned Collection (store Librarian.CollectionEntity.Id)
    // This is a cross-service application-level reference (no DB FK enforced across databases).
    public Guid? CollectionId { get; set; }

    // Optional cached collection display name to avoid an extra roundtrip in UI in common cases.
    public string? CachedCollectionName { get; set; }
    public virtual ICollection<AttachmentEntity> Attachments { get; set; } = new List<AttachmentEntity>();
    public virtual ICollection<SessionCollectionLink> CollectionLinks { get; set; } = new List<SessionCollectionLink>();
}
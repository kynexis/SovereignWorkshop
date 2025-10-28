using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshopServer.Data.Entities;

public class SessionEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    // Human friendly name (optional; e.g., file name)
    [MaxLength(200)]
    public string? Name { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedUtc { get; set; }

    public string? CurrentGhostIdentity { get; set; }
    public double Temperature { get; set; }
    public double TopP { get; set; }
    public string SelectedModel { get; set; } = string.Empty;

    // The name of the ChromaDB collection associated with this session for RAG.
    // If null, no specific collection is linked.
    public string? CodexCollectionName { get; set; }

    public virtual CodexEntity? Codex { get; set; }

    public virtual ICollection<AttachmentEntity> Attachments { get; set; } = new List<AttachmentEntity>();
}
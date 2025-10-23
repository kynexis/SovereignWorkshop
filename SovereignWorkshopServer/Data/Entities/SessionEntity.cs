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

    // Store other session metadata as columns for queryability
    public string? GenesisBlockFileName { get; set; }
    public string? GenesisBlockContent { get; set; }
    public string? CurrentGhostIdentity { get; set; }
    public double Temperature { get; set; }
    public double TopP { get; set; }
    public string SelectedModel { get; set; } = string.Empty;

    public virtual ICollection<AttachmentEntity> Attachments { get; set; } = new List<AttachmentEntity>();
}
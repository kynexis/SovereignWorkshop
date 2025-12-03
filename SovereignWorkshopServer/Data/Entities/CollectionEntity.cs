using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshopServer.Data.Entities;

public class CollectionEntity
{
    public CollectionEntity()
    {
        Session = null!;
        CollectionName = null!;
        ExternalCollectionId = null!;
    }

    [Key]
    public Guid Id { get; set; }

    [Required]
    public Guid SessionId { get; set; }

    [ForeignKey(nameof(SessionId))]
    public SessionEntity Session { get; set; }

    // The librarian-facing collection identifier (human-friendly name)
    [Required]
    public string CollectionName { get; set; }

    // Optional external id (for Librarian/Chroma collection id)
    public string? ExternalCollectionId { get; set; }

    public DateTime ImportedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}


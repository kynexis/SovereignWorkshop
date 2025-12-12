using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Librarian.Data.Entities;

// Collection entity now lives in the Librarian project and DB (canonical owner of Chroma collections).
public class CollectionEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    // Human-friendly collection name (display)
    [Required]
    public string CollectionName { get; set; } = null!;

    // Chroma / external DB assigned id for the collection (string id returned by Chroma)
    public string? ExternalCollectionId { get; set; }
    
    // Optional book/chunk counts for admin/UI
    public int? BookCount { get; set; }
    public int? ChunkCount { get; set; }
    
    // Embedding dimension if known (nullable for older collections)
    public int? Dimension { get; set; }

    // Optional free-form JSON for any Chroma-specific configuration captured at creation time
    public string? ConfigurationJson { get; set; }

    // Timestamps for bookkeeping
    public DateTime ImportedUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    
    // Backref: Books that belong to this Collection (optional, helpful for queries/admin UI)
    public virtual ICollection<Book>? Books { get; set; } = new List<Book>();
}
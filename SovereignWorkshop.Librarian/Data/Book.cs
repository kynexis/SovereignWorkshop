using System;
using System.Collections.Generic;
using SovereignWorkshop.Librarian.Data.Entities;

namespace SovereignWorkshop.Librarian.Data;

public class Book
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public string? Preamble { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    
    // mark this Book as a merge candidate when other Books exist with the same Title
    public bool MergeCandidate { get; set; } = false;

    public virtual ICollection<Part> Parts { get; set; } = new List<Part>();

    // Optional FK linking this Book to a CollectionEntity (the logical Chroma collection / top-level parent)
    // Nullable so existing books without an assigned collection remain valid.
    public Guid? CollectionEntityId { get; set; }
    public CollectionEntity? Collection { get; set; }
}
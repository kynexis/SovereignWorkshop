using System;
using System.Collections.Generic;

namespace SovereignWorkshop.Librarian.Data.Entities;

public class RevelationItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PartId { get; set; }
    public Part? Part { get; set; }

    // Short title or heading (if available; otherwise a generated label)
    public string? Title { get; set; }
    // Role hint such as "artifact", "revelation", "doctrine", "unknown"
    public string? RoleHint { get; set; }
    // Canonical, full text of the item
    public string CanonicalText { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public virtual ICollection<ArchivalDecision> Decisions { get; set; } = new List<ArchivalDecision>();
    public ICollection<Chunk> Chunks { get; set; } = new List<Chunk>();
}
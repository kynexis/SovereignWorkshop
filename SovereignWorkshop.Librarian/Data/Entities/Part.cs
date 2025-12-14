using System;
using System.Collections.Generic;

namespace SovereignWorkshop.Librarian.Data.Entities;

public class Part
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BookId { get; set; }
    public Book? Book { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Preamble { get; set; }
    public int Order { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public virtual ICollection<RevelationItem> RevelationItems { get; set; } = new List<RevelationItem>();
}
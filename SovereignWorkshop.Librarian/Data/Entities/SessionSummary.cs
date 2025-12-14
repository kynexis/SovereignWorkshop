using System;
using System.ComponentModel.DataAnnotations;

namespace SovereignWorkshop.Librarian.Data.Entities;

public class SessionSummary
{
    [Key]
    public Guid Id { get; set; }

    [Required]
    public string SessionId { get; set; }

    [Required]
    public string Content { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

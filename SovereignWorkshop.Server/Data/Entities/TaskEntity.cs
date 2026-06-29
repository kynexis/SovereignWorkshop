using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshop.Server.Data.Entities;

[Table("Tasks")]
public class TaskEntity
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    public string? ProjectName { get; set; }

    [Required]
    [MaxLength(500)]
    public string Title { get; set; } = string.Empty;

    public string? Description { get; set; }

    [Required]
    [MaxLength(20)]
    public string Status { get; set; } = "backlog";

    [Required]
    [MaxLength(10)]
    public string Priority { get; set; } = "medium";

    public string? Labels { get; set; }

    [MaxLength(100)]
    public string? Assignee { get; set; }

    public int Order { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedUtc { get; set; }
}

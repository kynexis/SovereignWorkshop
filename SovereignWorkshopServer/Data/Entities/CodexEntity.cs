using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace SovereignWorkshopServer.Data.Entities;

public class CodexEntity
{
    public CodexEntity()
    {
        Session = null!;
        FileName = null!;
        OriginalContent = null!;
    }

    [Key]
    public Guid Id { get; set; }

    [Required]
    public Guid SessionId { get; set; }

    [ForeignKey(nameof(SessionId))]
    public SessionEntity Session { get; set; }

    [Required]
    public string FileName { get; set; }

    [Required]
    public string OriginalContent { get; set; }

    public DateTime ImportedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}
